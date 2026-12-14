using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Caligo.Catalog.Application.Music;
using Caligo.Catalog.Domain.Music;
using Caligo.Catalog.Infrastructure.Engine;

namespace Caligo.Catalog.Infrastructure.Music
{
    public class CaligoMusicLibrary : IMusicLibrary
    {
        private const string MixtapeFolder = "mixtape";
        private const string MusicFolder = "music";
        private const string AlbumMetadata = "metadata.json";
        private const string RadioPlaylist = "playlist.json";
        public const string OriginalRadioPlaylist = "playlist.original.json";

        private static readonly char[] Separators = { '/', '\\', '\0' };

        private readonly CatalogOptions _options;
        private readonly ConcurrentDictionary<string, KnownFolder> _known = new(StringComparer.Ordinal);

        public CaligoMusicLibrary(IOptions<CatalogOptions> options)
        {
            _options = options.Value;
        }

        public bool IsConfigured =>
            !string.IsNullOrWhiteSpace(_options.CaligoPublicRoot) && Directory.Exists(_options.CaligoPublicRoot);

        public Task<MusicLibrary> ReadAsync(CancellationToken cancellationToken = default) =>
            Task.Run(() => Read(cancellationToken), cancellationToken);

        private MusicLibrary Read(CancellationToken cancellationToken)
        {
            var releases = new List<LibraryRelease>();
            var problems = new List<string>();

            if (!IsConfigured)
            {
                problems.Add("The Caligo public folder is not configured or does not exist.");

                return new MusicLibrary(releases, problems);
            }

            ReadMixtape(releases, problems, cancellationToken);
            ReadRadioPlaylist(releases, problems, cancellationToken);

            return new MusicLibrary(releases, problems);
        }

        private void ReadMixtape(List<LibraryRelease> releases, List<string> problems, CancellationToken cancellationToken)
        {
            var root = Path.Combine(_options.CaligoPublicRoot!, MixtapeFolder);

            if (!Directory.Exists(root))
            {
                return;
            }

            foreach (var folder in Directory.GetDirectories(root).OrderBy(d => d, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();

                var name = Path.GetFileName(folder);
                var metadata = new FileInfo(Path.Combine(folder, AlbumMetadata));

                if (!metadata.Exists)
                {
                    problems.Add($"mixtape/{name}: no {AlbumMetadata}.");

                    continue;
                }

                var stamp = new FolderStamp(Directory.GetLastWriteTimeUtc(folder), metadata.LastWriteTimeUtc, metadata.Length);

                if (!_known.TryGetValue(name, out var known) || known.Stamp != stamp)
                {
                    var found = new List<string>();

                    known = new KnownFolder(stamp, ReadRelease(folder, name, metadata.FullName, found));
                    problems.AddRange(found);

                    if (found.Count == 0)
                    {
                        _known[name] = known;
                    }
                }

                if (known.Release is { } release)
                {
                    releases.Add(release);
                }
            }
        }

        private LibraryRelease? ReadRelease(string folder, string name, string metadataPath, List<string> problems)
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(metadataPath));

                var album = document.RootElement;
                var title = Text(album, "albumTitle");
                var artist = Text(album, "albumArtist");
                var cover = Text(album, "coverFile");

                if (title is null || artist is null ||
                    !album.TryGetProperty("tracks", out var listed) || listed.ValueKind != JsonValueKind.Array)
                {
                    problems.Add($"mixtape/{name}: {AlbumMetadata} is missing albumTitle, albumArtist or tracks.");

                    return null;
                }

                var tracks = new List<LibraryTrack>();
                var albumLicence = Licence(album, null);

                foreach (var entry in listed.EnumerateArray())
                {
                    var file = Text(entry, "file");

                    if (file is null)
                    {
                        continue;
                    }

                    var track = Track(
                        folder,
                        file,
                        _options.MixtapeUrlPrefix + MixtapePaths.Segment(name) + "/" + MixtapePaths.Segment(file),
                        Text(entry, "title") ?? Path.GetFileNameWithoutExtension(file),
                        artist,
                        $"mixtape/{name}/{file}",
                        problems,
                        Licence(entry, albumLicence));

                    if (track is not null)
                    {
                        tracks.Add(track);
                    }
                }

                return tracks.Count == 0
                    ? null
                    : new LibraryRelease(
                        title,
                        artist,
                        cover is null
                            ? null
                            : _options.MixtapeUrlPrefix + MixtapePaths.Segment(name) + "/" + MixtapePaths.Segment(cover),
                        tracks.Count == 1,
                        tracks);
            }
            catch (JsonException)
            {
                problems.Add($"mixtape/{name}: {AlbumMetadata} is not valid JSON.");

                return null;
            }
        }

        public static string RadioPlaylistPath(string musicFolder)
        {
            var original = Path.Combine(musicFolder, OriginalRadioPlaylist);

            return File.Exists(original) ? original : Path.Combine(musicFolder, RadioPlaylist);
        }

        private void ReadRadioPlaylist(List<LibraryRelease> releases, List<string> problems, CancellationToken cancellationToken)
        {
            var folder = Path.Combine(_options.CaligoPublicRoot!, MusicFolder);
            var playlistPath = RadioPlaylistPath(folder);

            if (!File.Exists(playlistPath))
            {
                return;
            }

            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(playlistPath));

                if (document.RootElement.ValueKind != JsonValueKind.Array)
                {
                    problems.Add($"music/{RadioPlaylist}: expected a list.");

                    return;
                }

                var groups = new Dictionary<(string Artist, string Album), List<LibraryTrack>>();
                var order = new List<(string Artist, string Album)>();

                foreach (var entry in document.RootElement.EnumerateArray())
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var file = Text(entry, "file");
                    var artist = Text(entry, "artist");
                    var title = Text(entry, "title");

                    if (file is null || artist is null || title is null || file.Contains('/', StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var track = Track(
                        folder,
                        file,
                        _options.MusicUrlPrefix + MixtapePaths.Segment(file),
                        title,
                        artist,
                        $"music/{file}",
                        problems);

                    if (track is null)
                    {
                        continue;
                    }

                    var key = (artist, Text(entry, "album") ?? title);

                    if (!groups.TryGetValue(key, out var tracks))
                    {
                        groups[key] = tracks = new List<LibraryTrack>();

                        order.Add(key);
                    }

                    tracks.Add(track);
                }

                releases.AddRange(order.Select(key => new LibraryRelease(key.Album, key.Artist, null, false, groups[key])));
            }
            catch (JsonException)
            {
                problems.Add($"music/{RadioPlaylist} is not valid JSON.");
            }
        }

        private static bool IsPlainFileName(string file) =>
            file is not ("." or "..") &&
            file == Path.GetFileName(file) &&
            file.IndexOfAny(Separators) < 0;

        private static TrackLicence? Licence(JsonElement element, TrackLicence? fallback)
        {
            JsonElement? Part(string name) =>
                element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object
                    ? value
                    : null;

            var licence = Part("licence");
            var source = Part("source");
            var name = MusicLicence.Fit(licence is { } named ? Text(named, "name") : null, MusicLicence.MaxNameLength) ?? fallback?.Name;

            if (name is null)
            {
                return null;
            }

            return new TrackLicence(
                name,
                licence is { } linked ? MusicLicence.Link(Text(linked, "url")) : fallback?.Url,
                MusicLicence.Fit(Text(element, "attribution"), MusicLicence.MaxTextLength) ?? fallback?.Attribution,
                source is { } from ? MusicLicence.Fit(Text(from, "name"), MusicLicence.MaxNameLength) : fallback?.SourceName,
                source is { } page ? MusicLicence.Link(Text(page, "url")) : fallback?.SourceUrl);
        }

        private static LibraryTrack? Track(
            string folder, string file, string uri, string title, string artist, string label, List<string> problems,
            TrackLicence? licence = null)
        {
            if (!IsPlainFileName(file))
            {
                problems.Add($"{label}: not a file of this folder.");

                return null;
            }

            var path = Path.Combine(folder, file);

            if (!File.Exists(path))
            {
                problems.Add($"{label}: the file is missing.");

                return null;
            }

            try
            {
                var facts = Mp3Probe.Read(path);

                return new LibraryTrack(
                    uri,
                    title,
                    artist,
                    facts.DurationMinutes,
                    facts.Released,
                    DateOnly.FromDateTime(File.GetLastWriteTimeUtc(path)),
                    facts.TrackNumber,
                    facts.Label,
                    facts.Genres,
                    licence);
            }
            catch (IOException ex)
            {
                problems.Add($"{label}: {ex.Message}");

                return null;
            }
        }

        private static string? Text(JsonElement element, string property) =>
            element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(property, out var value) &&
            value.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(value.GetString())
                ? value.GetString()!.Trim()
                : null;

        private readonly record struct FolderStamp(DateTime Folder, DateTime Metadata, long Length);

        private sealed record KnownFolder(FolderStamp Stamp, LibraryRelease? Release);
    }
}
