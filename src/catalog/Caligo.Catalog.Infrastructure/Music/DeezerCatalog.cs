using System.Globalization;
using System.Net;
using System.Text.Json;
using Caligo.Catalog.Application.Abstractions;

namespace Caligo.Catalog.Infrastructure.Music
{
    public class DeezerCatalog : IDeezerCatalog
    {
        private const string Api = "https://api.deezer.com/";
        private const string Site = "https://www.deezer.com/";
        private const int QuotaExceeded = 4;
        private const int NoData = 800;
        private static readonly TimeSpan QuotaWait = TimeSpan.FromSeconds(10);

        private readonly HttpClient _http;

        public DeezerCatalog(HttpClient http)
        {
            _http = http;
        }

        public async Task<SpotifyAlbum?> FindAlbumAsync(string artist, string album, CancellationToken cancellationToken = default)
        {
            var query = $"artist:\"{Plain(artist)}\" album:\"{Plain(album)}\"";

            using var document = await GetAsync($"search/album?q={Uri.EscapeDataString(query)}&limit=10", cancellationToken);

            var found = Items(document)
                .Select(item => Album(item, item.TryGetProperty("artist", out var by) ? Text(by, "name") : null))
                .OfType<SpotifyAlbum>()
                .ToList();

            return found.FirstOrDefault(a => Same(a.Name, album) && Same(a.Artist, artist))
                ?? found.FirstOrDefault(a => Same(a.Name, album))
                ?? found.FirstOrDefault(a => Same(a.Artist, artist));
        }

        public async Task<SpotifyArtist?> FindArtistAsync(string name, CancellationToken cancellationToken = default)
        {
            using var document = await GetAsync($"search/artist?q={Uri.EscapeDataString(Plain(name))}&limit=10", cancellationToken);

            return Items(document)
                .Select(item => new SpotifyArtist(Id(item) ?? string.Empty, Text(item, "name") ?? string.Empty))
                .FirstOrDefault(artist => artist.Id.Length > 0 && Same(artist.Name, name));
        }

        public async Task<SpotifyAlbum?> FindSongAlbumAsync(string artist, string title, CancellationToken cancellationToken = default)
        {
            var query = $"artist:\"{Plain(artist)}\" track:\"{Plain(title)}\"";

            using var document = await GetAsync($"search?q={Uri.EscapeDataString(query)}&limit=10", cancellationToken);

            return Items(document)
                .Where(item => item.TryGetProperty("album", out _))
                .Select(item => Album(item.GetProperty("album"), item.TryGetProperty("artist", out var by) ? Text(by, "name") : null))
                .OfType<SpotifyAlbum>()
                .FirstOrDefault(album => Same(album.Artist, artist));
        }

        public async Task<IReadOnlyList<SpotifyAlbum>> ArtistAlbumsAsync(SpotifyArtist artist, CancellationToken cancellationToken = default)
        {
            if (artist.Id.Length == 0 || !artist.Id.All(char.IsAsciiDigit))
            {
                return Array.Empty<SpotifyAlbum>();
            }

            using var document = await GetAsync($"artist/{artist.Id}/albums?limit=100", cancellationToken);

            return Items(document).Select(item => Album(item, artist.Name)).OfType<SpotifyAlbum>().ToList();
        }

        private static SpotifyAlbum? Album(JsonElement item, string? artist)
        {
            var id = Id(item);
            var title = Text(item, "title");

            if (id is null || string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(artist))
            {
                return null;
            }

            return new SpotifyAlbum(
                id,
                title,
                artist,
                $"{Site}album/{id}",
                Text(item, "release_date"),
                item.TryGetProperty("nb_tracks", out var tracks) && tracks.TryGetInt32(out var count) ? count : 0,
                Text(item, "record_type") switch
                {
                    "single" or "ep" => "single",
                    "compile" => "compilation",
                    _ => "album"
                });
        }

        private async Task<JsonDocument> GetAsync(string path, CancellationToken cancellationToken)
        {
            using var response = await _http.GetAsync(Api + path, cancellationToken);

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                throw new MusicSourceBusyException("Deezer", QuotaWait);
            }

            response.EnsureSuccessStatusCode();

            var document = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);

            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("error", out var error))
            {
                return document;
            }

            var code = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("code", out var value) && value.TryGetInt32(out var number)
                ? number
                : 0;

            document.Dispose();

            return code switch
            {
                QuotaExceeded => throw new MusicSourceBusyException("Deezer", QuotaWait),
                NoData => JsonDocument.Parse("{\"data\":[]}"),
                _ => throw new HttpRequestException($"Deezer refused the request ({code}).")
            };
        }

        private static List<JsonElement> Items(JsonDocument document) =>
            document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty("data", out var data)
            && data.ValueKind == JsonValueKind.Array
                ? data.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object).ToList()
                : new List<JsonElement>();

        private static string? Id(JsonElement item) =>
            item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out var number) && number > 0
                ? number.ToString(CultureInfo.InvariantCulture)
                : null;

        private static string Plain(string text) => text.Replace('"', ' ').Trim();

        private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

        private static string? Text(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
    }
}
