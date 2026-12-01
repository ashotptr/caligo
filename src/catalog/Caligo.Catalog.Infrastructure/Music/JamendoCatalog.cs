using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Caligo.Catalog.Application.Abstractions;

namespace Caligo.Catalog.Infrastructure.Music
{
    public class JamendoOptions
    {
        public const string SectionName = "Music:Jamendo";

        public string? ClientId { get; set; }
    }

    public class JamendoCatalog : IJamendoCatalog
    {
        private const string Api = "https://api.jamendo.com/v3.0/";
        private const int SearchLimit = 10;

        private readonly HttpClient _http;
        private readonly JamendoOptions _options;

        public JamendoCatalog(HttpClient http, IOptions<JamendoOptions> options)
        {
            _http = http;
            _options = options.Value;
        }

        public bool IsConfigured => !string.IsNullOrWhiteSpace(_options.ClientId);

        public async Task<IReadOnlyList<JamendoAlbum>> SearchAsync(string query, CancellationToken cancellationToken = default)
        {
            var albums = await AlbumsAsync($"namesearch={Uri.EscapeDataString(query)}", cancellationToken);

            if (albums.Count == 0)
            {
                albums = await AlbumsAsync($"artist_name={Uri.EscapeDataString(query)}", cancellationToken);
            }

            return await WithTracksAsync(albums, cancellationToken);
        }

        public async Task<JamendoAlbum?> AlbumAsync(string albumId, CancellationToken cancellationToken = default)
        {
            var albums = await AlbumsAsync($"id={Uri.EscapeDataString(albumId)}", cancellationToken);

            return (await WithTracksAsync(albums, cancellationToken)).FirstOrDefault();
        }

        private async Task<List<JamendoAlbum>> AlbumsAsync(string filter, CancellationToken cancellationToken)
        {
            using var document = await GetAsync($"albums/?{filter}&limit={SearchLimit}&imagesize=300", cancellationToken);

            return Results(document)
                .Select(album => new JamendoAlbum(
                    Text(album, "id") ?? string.Empty,
                    Text(album, "name") ?? string.Empty,
                    Text(album, "artist_name") ?? "Unknown",
                    Https(Text(album, "image")),
                    Text(album, "releasedate"),
                    Https(Text(album, "shareurl")) ?? $"https://www.jamendo.com/album/{Text(album, "id")}",
                    Array.Empty<JamendoTrack>()))
                .Where(album => album.Id.Length > 0 && album.Id.All(char.IsAsciiDigit))
                .ToList();
        }

        private async Task<IReadOnlyList<JamendoAlbum>> WithTracksAsync(List<JamendoAlbum> albums, CancellationToken cancellationToken)
        {
            if (albums.Count == 0)
            {
                return albums;
            }

            var ids = string.Join('+', albums.Select(album => album.Id));

            using var document = await GetAsync($"albums/tracks/?id={ids}&limit={SearchLimit}&audiodlformat=mp32", cancellationToken);

            var tracks = Results(document)
                .SelectMany(album => DownloadableTracks(album).Select(track => (
                    AlbumId: Text(album, "id") ?? string.Empty,
                    Track: new JamendoTrack(
                        Text(track, "id") ?? string.Empty,
                        Text(track, "name") ?? "Untitled",
                        Text(track, "artist_name") ?? Text(album, "artist_name") ?? "Unknown",
                        Number(track, "position"),
                        Https(Text(track, "audiodownload")) ?? string.Empty,
                        Text(track, "license_ccurl"),
                        Https(Text(track, "shareurl")) ?? $"https://www.jamendo.com/track/{Text(track, "id")}"))))
                .Where(pair => pair.Track.DownloadUrl.Length > 0)
                .ToLookup(pair => pair.AlbumId, pair => pair.Track);

            return albums.Select(album => album with { Tracks = tracks[album.Id].OrderBy(track => track.Position).ToList() }).ToList();
        }

        private static IEnumerable<JsonElement> DownloadableTracks(JsonElement album) =>
            album.TryGetProperty("tracks", out var tracks) && tracks.ValueKind == JsonValueKind.Array
                ? tracks.EnumerateArray().Where(track =>
                    track.ValueKind == JsonValueKind.Object &&
                    track.TryGetProperty("audiodownload_allowed", out var allowed) &&
                    allowed.ValueKind == JsonValueKind.True)
                : Enumerable.Empty<JsonElement>();

        private async Task<JsonDocument> GetAsync(string path, CancellationToken cancellationToken)
        {
            if (!IsConfigured)
            {
                throw new InvalidOperationException("Jamendo isn't set up.");
            }

            var separator = path.Contains('?') ? '&' : '?';
            using var response = await _http.GetAsync(
                $"{Api}{path}{separator}client_id={Uri.EscapeDataString(_options.ClientId!)}&format=json", cancellationToken);

            if ((int)response.StatusCode == 429)
            {
                throw new MusicSourceBusyException("Jamendo", response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1));
            }

            response.EnsureSuccessStatusCode();

            return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        }

        private static IEnumerable<JsonElement> Results(JsonDocument document) =>
            document.RootElement.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array
                ? results.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object).ToList()
                : Enumerable.Empty<JsonElement>();

        private static string? Https(string? url) =>
            url is not null && url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? "https://" + url[7..]
            : url is not null && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? url
            : null;

        private static int Number(JsonElement element, string name)
        {
            if (!element.TryGetProperty(name, out var value))
            {
                return int.MaxValue;
            }

            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
            {
                return number;
            }

            return value.ValueKind == JsonValueKind.String &&
                   int.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : int.MaxValue;
        }

        private static string? Text(JsonElement element, string name) =>
            element.TryGetProperty(name, out var value)
                ? value.ValueKind switch
                {
                    JsonValueKind.String => value.GetString(),
                    JsonValueKind.Number => value.GetRawText(),
                    _ => null
                }
                : null;
    }
}
