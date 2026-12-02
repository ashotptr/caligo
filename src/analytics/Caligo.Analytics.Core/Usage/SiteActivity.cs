namespace Caligo.Analytics.Core.Usage;

public class ActivityRow
{
    public string EventId { get; set; } = string.Empty;

    public string Kind { get; set; } = string.Empty;

    public string UserId { get; set; } = string.Empty;

    public string Subject { get; set; } = string.Empty;

    public DateTime OccurredAt { get; set; }
}

public record ActivityCount(DateOnly Day, string Kind, long Count);

public record ActivityItem(DateTime OccurredAt, string Kind, string UserId, string Subject);

public record ActiveUser(string UserId, long Actions);

public record ActivityReport(IReadOnlyList<ActivityCount> Daily, IReadOnlyList<ActivityItem> Latest, IReadOnlyList<ActiveUser> People);

public interface IActivityStore
{
    bool IsConfigured { get; }

    Task WriteAsync(IReadOnlyList<ActivityRow> rows, string batchId, CancellationToken cancellationToken = default);

    Task<ActivityReport> ReportAsync(int days, int latest, int people, CancellationToken cancellationToken = default);
}
