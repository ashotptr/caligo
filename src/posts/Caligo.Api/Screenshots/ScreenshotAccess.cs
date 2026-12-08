using System.ClientModel;
using System.Net.Http.Headers;
using System.Text.Json;
using Caligo.Catalog.Application.Music;
using Caligo.Catalog.Infrastructure;
using Caligo.Catalog.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using OpenAI;

namespace Caligo.Api.Screenshots;

public sealed class ScreenshotOptions
{
    public const string SectionName = "Screenshots";

    public string? ApiKey { get; set; }

    public string Endpoint { get; set; } = "https://openrouter.ai/api/v1";

    public string Model { get; set; } = "nvidia/nemotron-3.5-super-vl:free";

    public int DailyReads { get; set; } = 5;

    public int OcrThreads { get; set; } = 2;

    public bool Configured => !string.IsNullOrWhiteSpace(ApiKey);
}

public sealed class ScreenshotKeyCheck
{
    public SemaphoreSlim Gate { get; } = new(1, 1);

    public SourceCheck? Last { get; set; }
}

public sealed class ScreenshotAccess(
    HttpClient http,
    ScreenshotKeyCheck check,
    IOptions<ScreenshotOptions> options,
    IOptions<CatalogOptions> catalog,
    StreamingDbContext db,
    TimeProvider time)
{
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(15);

    private readonly ScreenshotOptions _options = options.Value;

    public int DailyReads => _options.DailyReads;

    public async Task<bool> OpenAsync(CancellationToken cancellationToken)
    {
        if (!_options.Configured || !catalog.Value.Enabled)
        {
            return false;
        }

        if (Known() is { } known)
        {
            return known;
        }

        await check.Gate.WaitAsync(cancellationToken);

        try
        {
            if (Known() is { } again)
            {
                return again;
            }

            var working = await KeyWorksAsync();
            check.Last = new SourceCheck(working, time.GetUtcNow());

            return working;
        }
        finally
        {
            check.Gate.Release();
        }
    }

    public void Refused() => check.Last = new SourceCheck(false, time.GetUtcNow());

    public Task<int?> UserIdAsync(string? identityId, CancellationToken cancellationToken) =>
        db.BlogUsers.AsNoTracking()
            .Where(link => link.IdentityId == identityId)
            .Select(link => (int?)link.UserId)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<int> ReadsUsedAsync(int userId, CancellationToken cancellationToken)
    {
        var today = Today();

        return db.ScreenshotUses.AsNoTracking()
            .Where(use => use.UserId == userId && use.Day == today)
            .Select(use => use.Reads)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> TakeReadAsync(int userId, CancellationToken cancellationToken) =>
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO streamingservice.screenshotuse (user_id, day, reads) VALUES ({userId}, {Today()}, 1)
            ON CONFLICT (user_id, day) DO UPDATE SET reads = screenshotuse.reads + 1
            WHERE screenshotuse.reads < {_options.DailyReads}
            """, cancellationToken) > 0;

    public Task GiveBackAsync(int userId)
    {
        var today = Today();

        return db.ScreenshotUses
            .Where(use => use.UserId == userId && use.Day == today && use.Reads > 0)
            .ExecuteUpdateAsync(set => set.SetProperty(use => use.Reads, use => use.Reads - 1), CancellationToken.None);
    }

    private DateOnly Today() => DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);

    private bool? Known() =>
        check.Last is { } last && time.GetUtcNow() - last.CheckedAt < Fresh ? last.Working : null;

    private async Task<bool> KeyWorksAsync()
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _options.Endpoint.TrimEnd('/') + "/key");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);

            using var response = await http.SendAsync(request);

            if (!response.IsSuccessStatusCode)
            {
                return false;
            }

            using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());

            return !(document.RootElement.ValueKind == JsonValueKind.Object
                     && document.RootElement.TryGetProperty("data", out var data)
                     && data.ValueKind == JsonValueKind.Object
                     && data.TryGetProperty("limit_remaining", out var left)
                     && left.ValueKind == JsonValueKind.Number
                     && left.GetDouble() <= 0);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            return false;
        }
    }
}

public static class ScreenshotSetup
{
    public static IServiceCollection AddScreenshotReading(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ScreenshotOptions>(configuration.GetSection(ScreenshotOptions.SectionName));
        services.AddSingleton<IScreenOcr, ScreenOcr>();
        services.AddSingleton(provider => new ScreenshotAi(ChatClient(provider.GetRequiredService<IOptions<ScreenshotOptions>>().Value)));
        services.AddSingleton<ScreenshotKeyCheck>();
        services.AddHttpClient<ScreenshotAccess>(http => http.Timeout = TimeSpan.FromSeconds(10));
        services.AddScoped<IMusicLinks, CatalogMusicLinks>();
        services.AddScoped<ScreenshotReader>();

        return services;
    }

    internal static IChatClient ChatClient(ScreenshotOptions options) =>
        new OpenAIClient(
                new ApiKeyCredential(options.Configured ? options.ApiKey! : "unset"),
                new OpenAIClientOptions { Endpoint = new Uri(options.Endpoint), NetworkTimeout = TimeSpan.FromSeconds(60) })
            .GetChatClient(options.Model)
            .AsIChatClient();
}
