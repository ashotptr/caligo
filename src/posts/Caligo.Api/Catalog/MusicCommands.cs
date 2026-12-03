using System.Globalization;
using Microsoft.AspNetCore.Identity;
using Caligo.Api.Services;
using Caligo.Catalog.Application.Music;
using Caligo.Posts.Application.Posts;
using Caligo.Posts.Infrastructure.Identity;
using Caligo.SharedKernel;

namespace Caligo.Api.Catalog;

public static class MusicCommands
{
    public const string SetRole = "set-role";
    public const string Add = "music-add";
    public const string Run = "music-run";
    public const string Pause = "music-pause";
    public const string Resume = "music-resume";
    public const string Status = "music-status";
    public const string Scan = "music-scan";
    public const string PostDraft = "post-draft";

    public const string Usage = "usage: set-role <user name or email> <Admin|Writer|Reader>";
    public const string DraftUsage = "usage: post-draft <user name or email> <title> < text.md";

    private static readonly string[] All = { SetRole, Add, Run, Pause, Resume, Status, Scan, PostDraft };

    public static bool Requested(string[] args) => All.Any(args.Contains);

    public static async Task<(bool Ok, string Message)> RunAsync(IServiceProvider services, string[] args, TextReader? input = null)
    {
        var at = Array.FindIndex(args, All.Contains);
        var command = at < 0 ? null : args[at];
        var rest = at < 0 ? Array.Empty<string>() : args[(at + 1)..];

        switch (command)
        {
            case SetRole:
                return await SetRoleAsync(services, rest);

            case Add:
                var added = await services.GetRequiredService<MusicBatchService>().AddCuratorListAsync((input ?? Console.In).ReadToEnd());

                return added.Value is { } list
                    ? (true, string.Join('\n', list.Lines.Select(line => $"{line.Line}: {line.Outcome}{(line.Message is null ? "" : $" ({line.Message})")}")
                        .Append($"queued {list.Queued}, already waiting {list.AlreadyWaiting}, refused {list.Refused}")))
                    : (false, added.Error ?? added.Status.ToString());

            case Run:
                var count = rest.Length > 0 && int.TryParse(rest[0], NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : 20;
                await services.GetRequiredService<MusicBatchService>().SetRunNowAsync(count);

                return (true, $"The next {count} list items may run now, for the next few hours.");

            case Pause:
            case Resume:
                await services.GetRequiredService<MusicBatchService>().SetPausedAsync(command == Pause);

                return (true, command == Pause ? "Music downloads are paused." : "Music downloads run again.");

            case Status:
                var status = await services.GetRequiredService<MusicBatchService>().StatusAsync();

                return (true, string.Join('\n',
                    $"paused: {status.Paused}",
                    $"window: {status.WindowStart}-{status.WindowEnd} {status.TimeZone}, {status.UsedThisWindow}/{status.BatchPerWindow} used, in window now: {status.InWindow}",
                    $"run now: {status.RunNowLeft} left{(status.RunNowUntil is { } until ? $" until {until:yyyy-MM-dd HH:mm} UTC" : "")}",
                    $"waiting: {status.WaitingNow} single adds, {status.WaitingLists} list items, {status.WaitingNewReleases} new releases",
                    $"spotify: {(status.SpotifyReady ? "working" : "not working")}",
                    $"deezer: {(status.DeezerReady ? "working" : "not working")}"));

            case Scan:
                var scan = await services.GetRequiredService<NewReleaseScanner>().ScanAsync();

                return (scan.Ran, string.Join('\n', new[] { scan.Summary }.Concat(scan.Found)));

            case PostDraft:
                return await PostDraftAsync(services, rest, input ?? Console.In);

            default:
                return (false, Usage);
        }
    }

    private static async Task<(bool Ok, string Message)> PostDraftAsync(IServiceProvider services, string[] rest, TextReader input)
    {
        if (rest.Length != 2 || string.IsNullOrWhiteSpace(rest[1]))
        {
            return (false, DraftUsage);
        }

        var users = services.GetRequiredService<UserManager<ApplicationUser>>();

        if ((await users.FindByNameAsync(rest[0]) ?? await users.FindByEmailAsync(rest[0])) is not { } user)
        {
            return (false, "There's no such account.");
        }

        var text = input.ReadToEnd().Trim();

        if (text.Length == 0)
        {
            return (false, DraftUsage);
        }

        var roles = await users.GetRolesAsync(user);
        var admin = roles.Contains(UserRoles.Admin);
        var saved = await services.GetRequiredService<PostService>().CreateAsync(
            new WritePostCommand(rest[1].Trim(), text, null, Draft: true),
            new Caller(user.Id, admin, admin || roles.Contains(UserRoles.Writer)));

        return saved.Value is { } post
            ? (true, $"Draft {post.Id} saved: {post.Title}")
            : (false, saved.Error ?? saved.Status.ToString());
    }

    private static async Task<(bool Ok, string Message)> SetRoleAsync(IServiceProvider services, string[] rest)
    {
        if (rest.Length != 2)
        {
            return (false, Usage);
        }

        var result = await services.GetRequiredService<UserRoles>().SetByNameAsync(rest[0], rest[1]);

        return result.Status == ResultStatus.Ok && result.Value is { } person
            ? (true, $"{person.UserName} is now {person.Role}.")
            : (false, result.Error ?? result.Status.ToString());
    }
}
