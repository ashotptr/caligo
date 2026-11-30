using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Infrastructure.Engine;
using Caligo.Catalog.Infrastructure.Persistence;

namespace Caligo.Catalog.Infrastructure.Music
{
    public class PendingMusicReader : IPendingMusic
    {
        private readonly StreamingDbContext _db;
        private readonly CatalogOptions _options;

        public PendingMusicReader(StreamingDbContext db, IOptions<CatalogOptions> options)
        {
            _db = db;
            _options = options.Value;
        }

        public async Task<IReadOnlyList<PendingFolder>> ListAsync(CancellationToken cancellationToken = default)
        {
            var root = _options.CaligoPublicRoot is { } publicRoot ? Path.Combine(publicRoot, "mixtape") : null;

            if (root is null || !Directory.Exists(root))
            {
                return Array.Empty<PendingFolder>();
            }

            var found = new List<(string Folder, string Title, string Artist, List<string> Owners, int Tracks, string? Cover)>();

            foreach (var folder in Directory.GetDirectories(root).OrderBy(d => d, StringComparer.Ordinal))
            {
                var name = Path.GetFileName(folder);
                var metadata = Path.Combine(folder, "metadata.json");

                if (!File.Exists(metadata))
                {
                    continue;
                }

                try
                {
                    using var document = JsonDocument.Parse(await File.ReadAllTextAsync(metadata, cancellationToken));
                    var album = document.RootElement;

                    if (album.ValueKind != JsonValueKind.Object ||
                        !album.TryGetProperty("owners", out var owners) ||
                        owners.ValueKind != JsonValueKind.Array ||
                        owners.GetArrayLength() == 0)
                    {
                        continue;
                    }

                    found.Add((
                        name,
                        Text(album, "albumTitle") ?? name,
                        Text(album, "albumArtist") ?? "Unknown",
                        owners.EnumerateArray().Where(o => o.ValueKind == JsonValueKind.String).Select(o => o.GetString()!).ToList(),
                        album.TryGetProperty("tracks", out var tracks) && tracks.ValueKind == JsonValueKind.Array ? tracks.GetArrayLength() : 0,
                        Text(album, "coverFile")));
                }
                catch (Exception exception) when (exception is JsonException or IOException)
                {
                }
            }

            if (found.Count == 0)
            {
                return Array.Empty<PendingFolder>();
            }

            var prefix = _options.MixtapeUrlPrefix;

            var albums = (await _db.Albums.AsNoTracking()
                    .Where(a => a.CoverUri != null && a.CoverUri.StartsWith(prefix))
                    .Select(a => new { a.AlbumId, a.CoverUri })
                    .ToListAsync(cancellationToken))
                .GroupBy(a => MixtapePaths.Folder(a.CoverUri, prefix) ?? string.Empty, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Min(a => a.AlbumId), StringComparer.Ordinal);

            var singles = (await _db.Singles.AsNoTracking()
                    .Where(s => s.CoverUri != null && s.CoverUri.StartsWith(prefix))
                    .Select(s => new { s.SingleId, s.CoverUri })
                    .ToListAsync(cancellationToken))
                .GroupBy(s => MixtapePaths.Folder(s.CoverUri, prefix) ?? string.Empty, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Min(s => s.SingleId), StringComparer.Ordinal);

            return found
                .Select(item => new PendingFolder(
                    item.Folder,
                    item.Title,
                    item.Artist,
                    item.Owners,
                    item.Tracks,
                    albums.TryGetValue(item.Folder, out var albumId) ? albumId : null,
                    singles.TryGetValue(item.Folder, out var singleId) ? singleId : null,
                    item.Cover is null ? null : prefix + MixtapePaths.Segment(item.Folder) + "/" + MixtapePaths.Segment(item.Cover)))
                .ToList();
        }

        private static string? Text(JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    public class MusicDisk : IMusicDisk
    {
        private readonly CatalogOptions _options;

        public MusicDisk(IOptions<CatalogOptions> options)
        {
            _options = options.Value;
        }

        public long? AvailableBytes()
        {
            if (string.IsNullOrWhiteSpace(_options.CaligoPublicRoot) || !Directory.Exists(_options.CaligoPublicRoot))
            {
                return null;
            }

            try
            {
                return new DriveInfo(_options.CaligoPublicRoot).AvailableFreeSpace;
            }
            catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }
}
