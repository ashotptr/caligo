using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace Caligo.Catalog.Infrastructure.Music
{
    public sealed class MixtapeFolders
    {
        private const string Metadata = "metadata.json";

        private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(5);

        private readonly ConcurrentDictionary<string, Known> _known = new(StringComparer.Ordinal);
        private readonly object _gate = new();
        private readonly TimeProvider _time;
        private DateTimeOffset? _scanned;

        public MixtapeFolders(TimeProvider time)
        {
            _time = time;
        }

        public string Scan(string root)
        {
            var print = new StringBuilder();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            if (Directory.Exists(root))
            {
                foreach (var folder in Directory.GetDirectories(root).OrderBy(folder => folder, StringComparer.Ordinal))
                {
                    var name = Path.GetFileName(folder);
                    var metadata = new FileInfo(Path.Combine(folder, Metadata));

                    print.Append(name).Append(':');

                    if (metadata.Exists)
                    {
                        print.Append(metadata.LastWriteTimeUtc.Ticks).Append('/').Append(metadata.Length);
                        Remember(name, metadata);
                        seen.Add(name);
                    }

                    print.Append(';');
                }
            }

            foreach (var gone in _known.Where(entry => !seen.Contains(entry.Key)).ToList())
            {
                _known.TryRemove(gone);
            }

            lock (_gate)
            {
                _scanned = _time.GetUtcNow();
            }

            return print.ToString();
        }

        public IReadOnlyList<WaitingAlbum> Waiting(string root)
        {
            DateTimeOffset? scanned;

            lock (_gate)
            {
                scanned = _scanned;
            }

            if (scanned is null || _time.GetUtcNow() - scanned.Value >= Fresh)
            {
                Scan(root);
            }

            var waiting = new List<WaitingAlbum>();

            foreach (var entry in _known.ToArray())
            {
                if (entry.Value.Album is null)
                {
                    continue;
                }

                var metadata = new FileInfo(Path.Combine(root, entry.Key, Metadata));

                if (!metadata.Exists)
                {
                    _known.TryRemove(entry);

                    continue;
                }

                if (Remember(entry.Key, metadata)?.Album is { } album)
                {
                    waiting.Add(album);
                }
            }

            return waiting.OrderBy(album => album.Folder, StringComparer.Ordinal).ToList();
        }

        private Known? Remember(string name, FileInfo metadata)
        {
            var stamp = new Stamp(metadata.LastWriteTimeUtc.Ticks, metadata.Length);

            if (_known.TryGetValue(name, out var known) && known.Stamp == stamp)
            {
                return known;
            }

            if (!TryRead(name, metadata.FullName, out var album))
            {
                _known.TryRemove(name, out _);

                return null;
            }

            known = new Known(stamp, album);
            _known[name] = known;

            return known;
        }

        private static bool TryRead(string name, string path, out WaitingAlbum? album)
        {
            album = null;

            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                var root = document.RootElement;

                if (root.ValueKind == JsonValueKind.Object &&
                    root.TryGetProperty("owners", out var owners) &&
                    owners.ValueKind == JsonValueKind.Array &&
                    owners.GetArrayLength() > 0)
                {
                    album = new WaitingAlbum(
                        name,
                        Text(root, "albumTitle") ?? name,
                        Text(root, "albumArtist") ?? "Unknown",
                        owners.EnumerateArray().Where(o => o.ValueKind == JsonValueKind.String).Select(o => o.GetString()!).ToList(),
                        root.TryGetProperty("tracks", out var tracks) && tracks.ValueKind == JsonValueKind.Array
                            ? tracks.GetArrayLength()
                            : 0,
                        Text(root, "coverFile"));
                }

                return true;
            }
            catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static string? Text(JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        private readonly record struct Stamp(long Ticks, long Length);

        private sealed record Known(Stamp Stamp, WaitingAlbum? Album);
    }

    public sealed record WaitingAlbum(string Folder, string Title, string Artist, IReadOnlyList<string> Owners, int Tracks, string? Cover);
}
