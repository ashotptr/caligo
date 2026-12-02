using Grpc.Core;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Caligo.Contracts.Analytics;
using Caligo.Posts.Infrastructure.Identity;
using Caligo.Posts.Infrastructure.Messaging;

namespace Caligo.Api.Usage;

public record ActivityCountDto(string Day, string Kind, long Count);

public record ActivityItemDto(DateTime OccurredAt, string Kind, string? User, string Subject);

public record ActiveUserDto(string User, long Actions);

public record ActivityReportDto(
    bool Enabled, int Days, IReadOnlyList<ActivityCountDto> Daily, IReadOnlyList<ActivityItemDto> Latest, IReadOnlyList<ActiveUserDto> People);

public class SiteActivityReport
{
    public const int DefaultDays = 7;
    public const int MaxDays = 90;

    private readonly AnalyticsReader.AnalyticsReaderClient _analytics;
    private readonly AnalyticsClientOptions _options;
    private readonly UserManager<ApplicationUser> _users;
    private readonly ILogger<SiteActivityReport> _logger;

    public SiteActivityReport(
        AnalyticsReader.AnalyticsReaderClient analytics,
        IOptions<AnalyticsClientOptions> options,
        UserManager<ApplicationUser> users,
        ILogger<SiteActivityReport> logger)
    {
        _analytics = analytics;
        _options = options.Value;
        _users = users;
        _logger = logger;
    }

    public async Task<ActivityReportDto> ReportAsync(int days, CancellationToken cancellationToken = default)
    {
        days = Math.Clamp(days, 1, MaxDays);

        var off = new ActivityReportDto(false, days, Array.Empty<ActivityCountDto>(), Array.Empty<ActivityItemDto>(), Array.Empty<ActiveUserDto>());

        if (!_options.Enabled)
        {
            return off;
        }

        ActivityReport reply;

        try
        {
            reply = await _analytics.GetActivityAsync(
                new GetActivityRequest { Days = days, Latest = 50, People = 10 },
                new CallOptions(deadline: DateTime.UtcNow.Add(_options.OlapDeadline), cancellationToken: cancellationToken));
        }
        catch (RpcException ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Site activity is unavailable.");

            return off;
        }

        var ids = reply.Latest.Select(item => item.UserId)
            .Concat(reply.People.Select(person => person.UserId))
            .Where(id => id.Length > 0)
            .Distinct()
            .ToList();

        var names = ids.Count == 0
            ? new Dictionary<string, string>()
            : await _users.Users.AsNoTracking()
                .Where(user => ids.Contains(user.Id))
                .ToDictionaryAsync(user => user.Id, user => user.UserName ?? user.Id, cancellationToken);

        string? Name(string id) => id.Length == 0 ? null : names.GetValueOrDefault(id, "a removed account");

        return new ActivityReportDto(
            reply.Enabled,
            reply.Days,
            reply.Daily.Select(count => new ActivityCountDto(count.Day, count.Kind, count.Count)).ToList(),
            reply.Latest.Select(item => new ActivityItemDto(item.OccurredAt.ToDateTime(), item.Kind, Name(item.UserId), item.Subject)).ToList(),
            reply.People.Select(person => new ActiveUserDto(Name(person.UserId)!, person.Actions)).ToList());
    }
}
