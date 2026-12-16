using System.Net;
using System.Text;
using System.Text.Json;
using Caligo.Catalog.Application.Abstractions;

namespace Caligo.Catalog.Infrastructure.Music
{
    public class ListenBrainzPlays : ISongPlaysSource
    {
        public const string Name = "ListenBrainz";

        private const string Lookup = "https://labs.api.listenbrainz.org/acr-lookup/json";
        private const string Popularity = "https://api.listenbrainz.org/1/popularity/recording";
        private static readonly TimeSpan BusyWait = TimeSpan.FromMinutes(10);

        private readonly HttpClient _http;

        public ListenBrainzPlays(HttpClient http)
        {
            _http = http;
        }

        public bool Ready => true;

        public async Task<SongPlaysFound?> PlaysAsync(string artist, string title, CancellationToken cancellationToken = default)
        {
            var recording = await RecordingAsync(artist, title, cancellationToken);

            if (recording is null)
            {
                return null;
            }

            using var body = new StringContent(
                JsonSerializer.Serialize(new { recording_mbids = new[] { recording } }), Encoding.UTF8, "application/json");
            using var response = await _http.PostAsync(Popularity, body, cancellationToken);
            using var answer = await ReadAsync(response, cancellationToken);

            foreach (var row in Rows(answer))
            {
                if (Text(row, "recording_mbid") == recording)
                {
                    return new SongPlaysFound(Number(row, "total_listen_count"), Number(row, "total_user_count"), Name);
                }
            }

            return null;
        }

        private async Task<string?> RecordingAsync(string artist, string title, CancellationToken cancellationToken)
        {
            var url = $"{Lookup}?artist_credit_name={Uri.EscapeDataString(artist)}&recording_name={Uri.EscapeDataString(title)}";

            using var response = await _http.GetAsync(url, cancellationToken);
            using var answer = await ReadAsync(response, cancellationToken);

            return Rows(answer).Select(row => Text(row, "recording_mbid")).FirstOrDefault(id => Guid.TryParse(id, out _));
        }

        private static async Task<JsonDocument> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
            {
                throw new MusicSourceBusyException(Name, BusyWait);
            }

            response.EnsureSuccessStatusCode();

            try
            {
                return JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            }
            catch (JsonException ex)
            {
                throw new HttpRequestException("ListenBrainz did not answer with JSON.", ex);
            }
        }

        private static IEnumerable<JsonElement> Rows(JsonDocument document) =>
            document.RootElement.ValueKind == JsonValueKind.Array
                ? document.RootElement.EnumerateArray().Where(row => row.ValueKind == JsonValueKind.Object)
                : Enumerable.Empty<JsonElement>();

        private static string? Text(JsonElement row, string name) =>
            row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        private static long Number(JsonElement row, string name) =>
            row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out var number) && number > 0
                ? number
                : 0;
    }
}
