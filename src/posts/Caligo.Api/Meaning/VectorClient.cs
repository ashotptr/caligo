using System.Net.Http.Json;
using System.Text.Json;

namespace Caligo.Api.Meaning;

public class MeaningOptions
{
    public const string SectionName = "Meaning";

    public string? VectorUrl { get; set; }

    public TimeSpan IndexEvery { get; set; } = TimeSpan.FromMinutes(10);

    public bool IncludeVideo { get; set; }
}

public record VectorPointInfo(string Id, string Hash);

public record VectorHit(string Id, float Score, Dictionary<string, string> Payload);

public class VectorClient
{
    private readonly HttpClient _http;
    private readonly ILogger<VectorClient> _logger;

    public VectorClient(HttpClient http, ILogger<VectorClient> logger)
    {
        _http = http;
        _logger = logger;
    }

    public bool IsConfigured => _http.BaseAddress is not null;

    public Task<List<VectorPointInfo>?> PointsAsync(CancellationToken cancellationToken = default) =>
        Try(async () => await _http.GetFromJsonAsync<List<VectorPointInfo>>("points", cancellationToken));

    public async Task<bool> UpsertAsync(
        string id, float[] vector, IReadOnlyDictionary<string, string> payload, CancellationToken cancellationToken = default) =>
        await Try(async () =>
        {
            using var response = await _http.PutAsJsonAsync($"points/{id}", new { vector, payload }, cancellationToken);

            return (bool?)response.IsSuccessStatusCode;
        }) ?? false;

    public async Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) =>
        await Try(async () =>
        {
            using var response = await _http.DeleteAsync($"points/{id}", cancellationToken);

            return (bool?)response.IsSuccessStatusCode;
        }) ?? false;

    public Task<List<VectorHit>?> SearchAsync(
        float[] vector, int k, IReadOnlyCollection<string> kinds, CancellationToken cancellationToken = default) =>
        Try(async () =>
        {
            using var response = await _http.PostAsJsonAsync("search", new { vector, k, kinds }, cancellationToken);

            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<List<VectorHit>>(cancellationToken)
                : null;
        });

    private async Task<T?> Try<T>(Func<Task<T?>> call)
    {
        if (!IsConfigured)
        {
            return default;
        }

        try
        {
            return await call();
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            _logger.LogInformation("The vector service did not answer ({Reason})", exception.GetType().Name);

            return default;
        }
    }
}
