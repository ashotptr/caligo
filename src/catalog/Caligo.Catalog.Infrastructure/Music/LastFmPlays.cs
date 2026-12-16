using System.Globalization;
using System.Net;
using System.Text.Json;
using Caligo.Catalog.Application.Abstractions;
using Microsoft.Extensions.Options;

namespace Caligo.Catalog.Infrastructure.Music
{
    public class LastFmOptions
    {
        public const string SectionName = "Music:LastFm";

        public string? ApiKey { get; set; }
    }

    public class LastFmPlays : ISongPlaysSource
    {
        public const string Name = "Last.fm";

        private const string Api = "https://ws.audioscrobbler.com/2.0/";
        private const int TrackNotFound = 6;
        private static readonly int[] Busy = [8, 11, 16, 29];
        private static readonly TimeSpan BusyWait = TimeSpan.FromMinutes(10);
        private static readonly int[] KeyRefused = [10, 26, 33];
        private static readonly TimeSpan KeyWait = TimeSpan.FromDays(1);

        private readonly HttpClient _http;
        private readonly string? _key;

        public LastFmPlays(HttpClient http, IOptions<LastFmOptions> options)
        {
            _http = http;
            _key = string.IsNullOrWhiteSpace(options.Value.ApiKey) ? null : options.Value.ApiKey.Trim();
        }

        public bool Ready => _key is not null;

        public async Task<SongPlaysFound?> PlaysAsync(string artist, string title, CancellationToken cancellationToken = default)
        {
            if (_key is null)
            {
                return null;
            }

            var url = $"{Api}?method=track.getInfo&format=json&autocorrect=1&api_key={Uri.EscapeDataString(_key)}"
                      + $"&artist={Uri.EscapeDataString(artist)}&track={Uri.EscapeDataString(title)}";

            using var response = await _http.GetAsync(url, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);

            using var document = Parse(body);
            var root = document?.RootElement;

            if (root is { ValueKind: JsonValueKind.Object } answer)
            {
                if (answer.TryGetProperty("error", out var error) && error.TryGetInt32(out var code))
                {
                    if (code == TrackNotFound)
                    {
                        return null;
                    }

                    if (Busy.Contains(code))
                    {
                        throw new MusicSourceBusyException("Last.fm", BusyWait);
                    }

                    if (KeyRefused.Contains(code))
                    {
                        throw new MusicSourceBusyException("Last.fm", KeyWait);
                    }

                    throw new HttpRequestException($"Last.fm refused the request ({code}).");
                }

                if (response.IsSuccessStatusCode && answer.TryGetProperty("track", out var track) && track.ValueKind == JsonValueKind.Object)
                {
                    return new SongPlaysFound(Number(track, "playcount"), Number(track, "listeners"), Name);
                }
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
            {
                throw new MusicSourceBusyException("Last.fm", BusyWait);
            }

            response.EnsureSuccessStatusCode();

            return null;
        }

        private static JsonDocument? Parse(string body)
        {
            try
            {
                return JsonDocument.Parse(body);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static long Number(JsonElement element, string name)
        {
            if (!element.TryGetProperty(name, out var value))
            {
                return 0;
            }

            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) && number >= 0)
            {
                return number;
            }

            return value.ValueKind == JsonValueKind.String
                   && long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var text)
                ? text
                : 0;
        }
    }
}
