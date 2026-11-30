using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Music;

namespace Caligo.Catalog.Infrastructure.Music
{
    public class SpotifyOptions
    {
        public const string SectionName = "Music:Spotify";

        public string? ClientId { get; set; }

        public string? ClientSecret { get; set; }
    }

    public class SpotifyTokenCache
    {
        public string? Token { get; set; }

        public DateTimeOffset ExpiresAt { get; set; }

        public SemaphoreSlim Gate { get; } = new(1, 1);
    }

    public class SpotifyCatalog : ISpotifyCatalog
    {
        private const string Api = "https://api.spotify.com/v1/";
        private const string Accounts = "https://accounts.spotify.com/api/token";
        private const int AlbumPages = 5;

        private readonly HttpClient _http;
        private readonly SpotifyOptions _options;
        private readonly MusicRules _rules;
        private readonly SpotifyTokenCache _token;
        private readonly TimeProvider _time;

        public SpotifyCatalog(
            HttpClient http, IOptions<SpotifyOptions> options, IOptions<MusicRules> rules, SpotifyTokenCache token, TimeProvider time)
        {
            _http = http;
            _options = options.Value;
            _rules = rules.Value;
            _token = token;
            _time = time;
        }

        public bool IsConfigured => !string.IsNullOrWhiteSpace(_options.ClientId) && !string.IsNullOrWhiteSpace(_options.ClientSecret);

        public async Task<SpotifyAlbum?> FindAlbumAsync(string artist, string album, CancellationToken cancellationToken = default)
        {
            using var document = await GetAsync(
                $"search?q={Uri.EscapeDataString($"album:{album} artist:{artist}")}&type=album&limit=10&market={Market}",
                cancellationToken);

            var found = Albums(document.RootElement.GetProperty("albums"));

            return found.FirstOrDefault(a => Same(a.Name, album) && Same(a.Artist, artist))
                ?? found.FirstOrDefault(a => Same(a.Name, album))
                ?? found.FirstOrDefault(a => Same(a.Artist, artist));
        }

        public async Task<SpotifyArtist?> FindArtistAsync(string name, CancellationToken cancellationToken = default)
        {
            using var document = await GetAsync(
                $"search?q={Uri.EscapeDataString($"artist:{name}")}&type=artist&limit=10&market={Market}", cancellationToken);

            if (!document.RootElement.TryGetProperty("artists", out var artists) || !artists.TryGetProperty("items", out var items))
            {
                return null;
            }

            return items.EnumerateArray()
                .Select(item => new SpotifyArtist(Text(item, "id") ?? string.Empty, Text(item, "name") ?? string.Empty))
                .FirstOrDefault(artist => artist.Id.Length > 0 && Same(artist.Name, name));
        }

        public async Task<IReadOnlyList<SpotifyAlbum>> ArtistAlbumsAsync(string artistId, CancellationToken cancellationToken = default)
        {
            var albums = new List<SpotifyAlbum>();

            for (var page = 0; page < AlbumPages; page++)
            {
                using var document = await GetAsync(
                    $"artists/{Uri.EscapeDataString(artistId)}/albums?include_groups=album,single&limit=10&offset={page * 10}&market={Market}",
                    cancellationToken);

                var found = Albums(document.RootElement);
                albums.AddRange(found);

                if (found.Count < 10 || !document.RootElement.TryGetProperty("next", out var next) || next.ValueKind != JsonValueKind.String)
                {
                    break;
                }
            }

            return albums;
        }

        private string Market => Uri.EscapeDataString(_rules.SpotifyMarket);

        private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

        private static List<SpotifyAlbum> Albums(JsonElement page)
        {
            if (!page.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            {
                return new List<SpotifyAlbum>();
            }

            return items.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.Object)
                .Select(item => new SpotifyAlbum(
                    Text(item, "id") ?? string.Empty,
                    Text(item, "name") ?? string.Empty,
                    item.TryGetProperty("artists", out var artists) && artists.ValueKind == JsonValueKind.Array && artists.GetArrayLength() > 0
                        ? Text(artists[0], "name") ?? string.Empty
                        : string.Empty,
                    item.TryGetProperty("external_urls", out var urls) ? Text(urls, "spotify") ?? string.Empty : string.Empty,
                    Text(item, "release_date"),
                    item.TryGetProperty("total_tracks", out var total) && total.TryGetInt32(out var count) ? count : 0,
                    Text(item, "album_type") ?? "album"))
                .Where(album => album.Id.Length > 0 && album.Url.StartsWith("https://open.spotify.com/", StringComparison.Ordinal))
                .ToList();
        }

        private async Task<JsonDocument> GetAsync(string path, CancellationToken cancellationToken)
        {
            if (!IsConfigured)
            {
                throw new InvalidOperationException("Spotify keys aren't set up.");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, Api + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(cancellationToken));

            using var response = await _http.SendAsync(request, cancellationToken);

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                throw new MusicSourceBusyException("Spotify", response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1));
            }

            response.EnsureSuccessStatusCode();

            return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        }

        private async Task<string> TokenAsync(CancellationToken cancellationToken)
        {
            await _token.Gate.WaitAsync(cancellationToken);

            try
            {
                if (_token.Token is { } token && _time.GetUtcNow() < _token.ExpiresAt)
                {
                    return token;
                }

                using var request = new HttpRequestMessage(HttpMethod.Post, Accounts)
                {
                    Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "client_credentials" })
                };
                request.Headers.Authorization = new AuthenticationHeaderValue(
                    "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_options.ClientId}:{_options.ClientSecret}")));

                using var response = await _http.SendAsync(request, cancellationToken);

                response.EnsureSuccessStatusCode();

                using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);

                var fresh = Text(document.RootElement, "access_token") ?? throw new InvalidOperationException("Spotify sent no token.");
                var seconds = document.RootElement.TryGetProperty("expires_in", out var expires) && expires.TryGetInt32(out var value) ? value : 3600;

                _token.Token = fresh;
                _token.ExpiresAt = _time.GetUtcNow().AddSeconds(Math.Max(seconds - 60, 60));

                return fresh;
            }
            finally
            {
                _token.Gate.Release();
            }
        }

        private static string? Text(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
    }
}
