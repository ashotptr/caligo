using Caligo.Catalog.Domain.Music;

namespace Caligo.Catalog.Application.Music;

public class MusicRules
{
    public const string SectionName = "Music";

    public string TimeZone { get; set; } = "Asia/Yerevan";

    public TimeOnly WindowStart { get; set; } = new(1, 0);

    public TimeOnly WindowEnd { get; set; } = new(6, 0);

    public int BatchPerWindow { get; set; } = 20;

    public int MaxListLines { get; set; } = 200;

    public TimeSpan RunNowFor { get; set; } = TimeSpan.FromHours(6);

    public TimeSpan RunAllFor { get; set; } = TimeSpan.FromHours(24);

    public int MaxRunNow { get; set; } = 200;

    public bool NewReleasesEnabled { get; set; }

    public int NewReleasesPerScan { get; set; } = 5;

    public string SpotifyMarket { get; set; } = "US";

    public int MinFreeGigabytes { get; set; } = 10;

    public int Workers { get; set; } = 2;

    public long MinFreeBytes => Math.Max(0, MinFreeGigabytes) * 1024L * 1024 * 1024;

    public TimeZoneInfo Zone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(TimeZone);
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.CreateCustomTimeZone("Yerevan", TimeSpan.FromHours(4), "Yerevan", "Yerevan");
        }
    }
}

public record WorkerState(
    bool Paused,
    int RunNowLeft,
    DateTime? RunNowUntil,
    DateTime? WindowStartedAt,
    int WindowUsed,
    DateTime? LastScanAt,
    string? LastScan);

public record SchedulePlan(short? MaxPriority, bool UsesRunNow, DateTime? WindowStart);

public static class MusicSchedule
{
    public static DateTime? WindowStart(DateTime local, TimeOnly start, TimeOnly end)
    {
        var time = TimeOnly.FromDateTime(local);

        if (start <= end)
        {
            return time >= start && time < end ? local.Date + start.ToTimeSpan() : null;
        }

        if (time >= start)
        {
            return local.Date + start.ToTimeSpan();
        }

        return time < end ? local.Date.AddDays(-1) + start.ToTimeSpan() : null;
    }

    public static DateTime NextWindow(DateTime local, TimeOnly start, TimeOnly end)
    {
        if (WindowStart(local, start, end) is { } current)
        {
            return current;
        }

        var today = local.Date + start.ToTimeSpan();

        return today > local ? today : today.AddDays(1);
    }

    public static SchedulePlan Plan(WorkerState state, DateTime utcNow, MusicRules rules)
    {
        if (state.Paused)
        {
            return new SchedulePlan(null, false, null);
        }

        if (state.RunNowLeft > 0 && state.RunNowUntil > utcNow)
        {
            return new SchedulePlan(MusicRequest.PriorityNewReleases, true, null);
        }

        var zone = rules.Zone();
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc), zone);

        if (WindowStart(local, rules.WindowStart, rules.WindowEnd) is { } startLocal)
        {
            var startUtc = DateTime.SpecifyKind(
                TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(startLocal, DateTimeKind.Unspecified), zone), DateTimeKind.Unspecified);
            var used = state.WindowStartedAt == startUtc ? state.WindowUsed : 0;

            if (used < rules.BatchPerWindow)
            {
                return new SchedulePlan(MusicRequest.PriorityNewReleases, false, startUtc);
            }
        }

        return new SchedulePlan(MusicRequest.PriorityNow, false, null);
    }
}
