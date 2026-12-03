using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Caligo.Api.MachineLearning;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Music;
using Caligo.Catalog.Domain.Music;
using Caligo.Catalog.Infrastructure;
using Caligo.Posts.Application.Posts;
using Caligo.Posts.Infrastructure.Identity;
using Caligo.SharedKernel;

namespace Caligo.Api.Digest;

public class DigestOptions
{
    public const string SectionName = "Digest";

    public bool Enabled { get; set; } = true;

    public DayOfWeek Day { get; set; } = DayOfWeek.Monday;

    public int Hour { get; set; } = 9;

    public string Author { get; set; } = "Caligo";

    public int News { get; set; } = 8;

    public TimeSpan CheckEvery { get; set; } = TimeSpan.FromHours(1);
}

public sealed record DigestWeek(DateOnly Start, DateTime FromUtc, DateTime ToUtc)
{
    public DateOnly End => Start.AddDays(6);

    public string Key => Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public string Title => Start.Month == End.Month
        ? $"New on Caligo, {Start.Day} to {Day(End)}"
        : $"New on Caligo, {Day(Start)} to {Day(End)}";

    public static DigestWeek Latest(DateTimeOffset now, TimeZoneInfo zone, DayOfWeek day, int hour)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        var today = DateOnly.FromDateTime(local);
        var due = today.AddDays(-(((int)local.DayOfWeek - (int)day + 7) % 7));

        if (due == today && local.Hour < hour)
        {
            due = due.AddDays(-7);
        }

        var start = due.AddDays(-7);

        return new DigestWeek(start, Utc(start, zone), Utc(due, zone));
    }

    private static string Day(DateOnly date) => date.ToString("d MMMM", CultureInfo.InvariantCulture);

    private static DateTime Utc(DateOnly date, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), zone);
}

public static class DigestText
{
    public static string? Write(IReadOnlyList<RecentRelease> releases, IReadOnlyList<ArtistNews> news)
    {
        var links = news
            .Select(item => (Item: item, Link: SafeLink(item.Link)))
            .Where(item => item.Link is not null)
            .ToList();

        if (releases.Count == 0 && links.Count == 0)
        {
            return null;
        }

        var text = new StringBuilder();

        if (releases.Count > 0)
        {
            text.Append(Opening(releases)).Append("\n\n");

            foreach (var release in releases)
            {
                text.Append("- [").Append(Escape(release.Title)).Append("](").Append(PageOf(release)).Append(')');

                if (release.Artists.Count > 0)
                {
                    text.Append(" by ").Append(Escape(Join(release.Artists)));
                }

                text.Append('\n');
            }
        }

        if (links.Count > 0)
        {
            if (releases.Count > 0)
            {
                text.Append('\n');
            }

            text.Append(releases.Count > 0
                ? "Also some news about artists you can find here."
                : "Some news about artists you can find here.").Append("\n\n");

            foreach (var (item, link) in links)
            {
                text.Append("- [").Append(Escape(item.Title)).Append("](").Append(link).Append(')');

                if (!string.IsNullOrWhiteSpace(item.Source))
                {
                    text.Append(" from ").Append(Escape(item.Source));
                }

                text.Append('\n');
            }
        }

        return text.ToString();
    }

    public static string? SafeLink(string? link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? uri.AbsoluteUri.Replace("(", "%28").Replace(")", "%29")
            : null;

    private static string Opening(IReadOnlyList<RecentRelease> releases)
    {
        var albums = releases.Count(release => release.Kind == MusicRemoval.AlbumKind);
        var singles = releases.Count - albums;

        var what = (albums, singles) switch
        {
            ( > 0, > 0) => "These albums and singles",
            (1, 0) => "This album",
            ( > 1, 0) => "These albums",
            (0, 1) => "This single",
            _ => "These singles"
        };

        return $"{what} came to Caligo this week.";
    }

    private static string PageOf(RecentRelease release) => release.Kind == MusicRemoval.AlbumKind
        ? $"/thesaurarium/albums/{release.Id}"
        : $"/thesaurarium/singles/{release.Id}";

    private static string Join(IReadOnlyList<string> names) => names.Count switch
    {
        1 => names[0],
        _ => $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}"
    };

    private static string Escape(string text)
    {
        var escaped = new StringBuilder(text.Length);

        foreach (var character in text.ReplaceLineEndings(" "))
        {
            if ("\\[]*_`<>~|".Contains(character))
            {
                escaped.Append('\\');
            }

            escaped.Append(character);
        }

        return escaped.ToString();
    }
}

public sealed record DigestRun(string Week, int? PostId, int Releases, int News);

public sealed class WeeklyDigest : BackgroundService
{
    public const string AccountClaim = "caligo:site-account";
    public const string WeekClaim = "caligo:digest-week";

    private static readonly TimeSpan FirstRunAfter = TimeSpan.FromMinutes(2);

    private readonly IServiceScopeFactory _scopes;
    private readonly DigestOptions _options;
    private readonly MusicRules _rules;
    private readonly TimeProvider _time;
    private readonly ILogger<WeeklyDigest> _logger;

    public WeeklyDigest(
        IServiceScopeFactory scopes,
        IOptions<DigestOptions> options,
        IOptions<MusicRules> rules,
        TimeProvider time,
        ILogger<WeeklyDigest> logger)
    {
        _scopes = scopes;
        _options = options.Value;
        _rules = rules.Value;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            return;
        }

        try
        {
            await Task.Delay(FirstRunAfter, _time, stoppingToken);

            using var timer = new PeriodicTimer(_options.CheckEvery, _time);

            do
            {
                try
                {
                    if (await RunOnceAsync(stoppingToken) is { PostId: { } postId } run)
                    {
                        _logger.LogInformation("The weekly post for {Week} waits as draft {PostId}", run.Week, postId);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    _logger.LogWarning(exception, "The weekly post could not be written; the next check will try again");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async Task<DigestRun?> RunOnceAsync(CancellationToken cancellationToken)
    {
        var week = DigestWeek.Latest(_time.GetUtcNow(), _rules.Zone(), _options.Day, _options.Hour);

        using var scope = _scopes.CreateScope();

        var services = scope.ServiceProvider;
        var users = services.GetRequiredService<UserManager<ApplicationUser>>();

        if (await AccountAsync(users) is not { } account)
        {
            return null;
        }

        var done = account.Claims.FirstOrDefault(claim => claim.Type == WeekClaim);

        if (done is not null && string.CompareOrdinal(done.Value, week.Key) >= 0)
        {
            return null;
        }

        var catalogOn = services.GetRequiredService<IOptions<CatalogOptions>>().Value.Enabled;
        var recent = services.GetRequiredService<IRecentMusic>();
        var releases = catalogOn
            ? await recent.PublishedAsync(week.FromUtc, week.ToUtc, cancellationToken)
            : Array.Empty<RecentRelease>();
        var hidden = catalogOn ? await recent.HiddenArtistsAsync(cancellationToken) : new HashSet<int>();
        var news = (await services.GetRequiredService<MachineLearningClient>()
                .RecentNewsAsync(week.FromUtc, week.ToUtc, _options.News * 2, cancellationToken))
            .Where(item => !hidden.Contains(item.ArtistId) && DigestText.SafeLink(item.Link) is not null)
            .Take(_options.News)
            .ToList();

        int? postId = null;

        if (DigestText.Write(releases, news) is { } text)
        {
            var saved = await services.GetRequiredService<PostService>().CreateAsync(
                new WritePostCommand(week.Title, text, new[] { "music" }, Draft: true),
                new Caller(account.User.Id, false, true),
                cancellationToken);

            if (saved.Value is not { } post)
            {
                _logger.LogWarning("The weekly post was refused: {Status} {Error}", saved.Status, saved.Error);

                return null;
            }

            postId = post.Id;
        }

        var marker = new Claim(WeekClaim, week.Key);
        var stored = done is null
            ? await users.AddClaimAsync(account.User, marker)
            : await users.ReplaceClaimAsync(account.User, done, marker);

        if (!stored.Succeeded)
        {
            _logger.LogWarning("The weekly post for {Week} was not marked as done", week.Key);
        }

        return new DigestRun(week.Key, postId, releases.Count, news.Count);
    }

    private async Task<SiteAccount?> AccountAsync(UserManager<ApplicationUser> users)
    {
        if (await users.FindByNameAsync(_options.Author) is { } found)
        {
            var claims = await users.GetClaimsAsync(found);

            if (claims.Any(claim => claim.Type == AccountClaim))
            {
                return new SiteAccount(found, claims);
            }

            _logger.LogWarning("The name {Name} belongs to someone else, so no weekly post is written", _options.Author);

            return null;
        }

        var account = new ApplicationUser
        {
            UserName = _options.Author,
            Email = $"{_options.Author.ToLowerInvariant()}@caligo.invalid",
            EmailConfirmed = true,
            LockoutEnabled = true,
            LockoutEnd = _time.GetUtcNow().AddYears(100)
        };

        var created = await users.CreateAsync(account);

        if (!created.Succeeded)
        {
            _logger.LogWarning(
                "The {Name} account could not be made: {Errors}",
                _options.Author,
                string.Join(" ", created.Errors.Select(error => error.Description)));

            return null;
        }

        var mark = new Claim(AccountClaim, "digest");

        await users.AddClaimAsync(account, mark);

        return new SiteAccount(account, new List<Claim> { mark });
    }

    private sealed record SiteAccount(ApplicationUser User, IList<Claim> Claims);
}
