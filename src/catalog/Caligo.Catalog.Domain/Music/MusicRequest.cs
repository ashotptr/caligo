namespace Caligo.Catalog.Domain.Music;

public class MusicRequest
{
    public const int MaxQueryLength = 500;
    public const int MaxAttempts = 3;
    public const string Curator = "#curator";

    public const string SingleSource = "single";
    public const string ListSource = "list";
    public const string RestoreSource = "restore";
    public const string NewReleaseSource = "new_release";
    public const string JamendoSource = "jamendo";
    public const string LinkSource = "link";

    public const string EngineFetch = "engine";
    public const string LicensedFetch = "licensed";

    public const short PriorityNow = 0;
    public const short PriorityLists = 1;
    public const short PriorityNewReleases = 2;

    public const string Queued = "queued";
    public const string Fetching = "fetching";
    public const string AwaitingApproval = "awaiting_approval";
    public const string Duplicate = "duplicate";
    public const string Published = "published";
    public const string Rejected = "rejected";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";
    public const string Unresolved = "unresolved";
    public const string Removed = "removed";

    public int RequestId { get; set; }

    public string Source { get; set; } = SingleSource;

    public string FetchKind { get; set; } = EngineFetch;

    public short Priority { get; set; }

    public string Query { get; set; } = string.Empty;

    public string? ResolvedUrl { get; set; }

    public string? SpotifyAlbumId { get; set; }

    public string? JamendoAlbumId { get; set; }

    public string? Title { get; set; }

    public string? Artist { get; set; }

    public string? Payload { get; set; }

    public string RequestedBy { get; set; } = string.Empty;

    public string OwnerName { get; set; } = string.Empty;

    public string Status { get; set; } = Queued;

    public int Attempts { get; set; }

    public DateTime NextAttemptAt { get; set; }

    public DateTime? ClaimedUntil { get; set; }

    public string? Folder { get; set; }

    public int? AlbumId { get; set; }

    public int? SingleId { get; set; }

    public int? TracksExpected { get; set; }

    public int? TracksFetched { get; set; }

    public string? Progress { get; set; }

    public string? Message { get; set; }

    public string? Log { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public string? DecidedBy { get; set; }

    public DateTime? DecidedAt { get; set; }

    public int? RemovalId { get; set; }

    public static string? CleanQuery(string? query)
    {
        var trimmed = query?.Trim();

        return string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxQueryLength ? null : trimmed;
    }

    public static TimeSpan Backoff(int attempts) => TimeSpan.FromMinutes(5 * Math.Pow(3, Math.Max(attempts - 1, 0)));
}
