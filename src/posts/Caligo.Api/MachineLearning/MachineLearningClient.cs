using System.Net.Http.Json;
using System.Text.Json;
using Caligo.Catalog.Application.Contents;

namespace Caligo.Api.MachineLearning;

public class MachineLearningClient
{
    public static readonly TimeSpan CommentBudget = TimeSpan.FromMilliseconds(300);
    public static readonly TimeSpan AdminBudget = TimeSpan.FromSeconds(10);

    private static readonly JsonSerializerOptions SnakeCase = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    private readonly HttpClient _http;
    private readonly ILogger<MachineLearningClient> _logger;

    public MachineLearningClient(HttpClient http, ILogger<MachineLearningClient> logger)
    {
        _http = http;
        _logger = logger;
    }

    public bool IsConfigured => _http.BaseAddress is not null;

    public async Task ScoreCommentAsync(CommentDto comment, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
        {
            return;
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(CommentBudget);

        try
        {
            using var response = await _http.PostAsJsonAsync(
                "moderation/comments",
                new CommentScore(comment.CommentId, comment.ContentId, comment.Comment),
                SnakeCase,
                budget.Token);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogInformation(
                    "Comment {CommentId} was not scored ({Status}); the next moderation run will score it",
                    comment.CommentId, (int)response.StatusCode);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            _logger.LogInformation(
                "Comment {CommentId} was not scored ({Reason}); the next moderation run will score it",
                comment.CommentId, exception.GetType().Name);
        }
    }

    public async Task<(int Status, string Body)> SendAsync(
        HttpMethod method, string path, object? body, CancellationToken cancellationToken = default)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(AdminBudget);

        using var request = new HttpRequestMessage(method, path)
        {
            Content = body is null ? null : JsonContent.Create(body, options: SnakeCase)
        };
        using var response = await _http.SendAsync(request, budget.Token);

        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(budget.Token));
    }

    public async Task<IReadOnlyList<float[]>?> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured || texts.Count == 0)
        {
            return null;
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(AdminBudget);

        try
        {
            using var response = await _http.PostAsJsonAsync("embed/text", new { texts }, SnakeCase, budget.Token);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogInformation("Texts were not embedded ({Status})", (int)response.StatusCode);

                return null;
            }

            var reply = await response.Content.ReadFromJsonAsync<EmbedReply>(SnakeCase, budget.Token);

            return reply?.Vectors is { } vectors && vectors.Count == texts.Count ? vectors : null;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or JsonException)
        {
            _logger.LogInformation("Texts were not embedded ({Reason})", exception.GetType().Name);

            return null;
        }
    }

    public async Task<IReadOnlyList<ArtistSummary>> ArtistSummariesAsync(CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
        {
            return Array.Empty<ArtistSummary>();
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(AdminBudget);

        try
        {
            using var response = await _http.GetAsync("info/artists", budget.Token);

            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<List<ArtistSummary>>(budget.Token) ?? new List<ArtistSummary>()
                : Array.Empty<ArtistSummary>();
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or JsonException)
        {
            _logger.LogInformation("Artist details were not read ({Reason})", exception.GetType().Name);

            return Array.Empty<ArtistSummary>();
        }
    }

    public async Task<IReadOnlyList<ArtistNews>> RecentNewsAsync(
        DateTimeOffset since, DateTimeOffset until, int limit, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
        {
            return Array.Empty<ArtistNews>();
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(AdminBudget);

        try
        {
            using var response = await _http.GetAsync(
                $"news/recent?since={Uri.EscapeDataString(since.ToString("O"))}&until={Uri.EscapeDataString(until.ToString("O"))}&limit={limit}",
                budget.Token);

            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<List<ArtistNews>>(budget.Token) ?? new List<ArtistNews>()
                : Array.Empty<ArtistNews>();
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or JsonException)
        {
            _logger.LogInformation("Artist news was not read ({Reason})", exception.GetType().Name);

            return Array.Empty<ArtistNews>();
        }
    }

    private sealed record CommentScore(int CommentId, int ContentId, string Text);

    private sealed record EmbedReply(int Dimensions, List<float[]> Vectors);
}

public record ArtistSummary(int ArtistId, string Name, string Summary);

public record ArtistNews(int ArtistId, string Title, string Link, string Source, DateTimeOffset? PublishedAt);
