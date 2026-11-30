namespace Caligo.Catalog.Domain.Music;

public class MusicRemoval
{
    public const int MaxReasonLength = 500;

    public const string AlbumKind = "album";
    public const string SingleKind = "single";

    public const string Removing = "removing";
    public const string Removed = "removed";
    public const string Failed = "failed";
    public const string Restoring = "restoring";
    public const string Restored = "restored";

    public int RemovalId { get; set; }

    public string Kind { get; set; } = AlbumKind;

    public int? AlbumId { get; set; }

    public int? SingleId { get; set; }

    public string Folder { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string? Artist { get; set; }

    public string? SourceKind { get; set; }

    public string? SourceUrl { get; set; }

    public string? RestorePayload { get; set; }

    public string Snapshot { get; set; } = "{}";

    public string Stats { get; set; } = "{}";

    public string? ArchivedCover { get; set; }

    public string Reason { get; set; } = string.Empty;

    public string RemovedBy { get; set; } = string.Empty;

    public string? RemovedByName { get; set; }

    public DateTime RemovedAt { get; set; }

    public string Status { get; set; } = Removing;

    public string? Message { get; set; }

    public DateTime? RestoredAt { get; set; }

    public string? RestoredBy { get; set; }

    public static string? CleanReason(string? reason)
    {
        var trimmed = reason?.Trim();

        return string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxReasonLength ? null : trimmed;
    }

    public string? RestoreQuery()
    {
        if (RestorePayload is null)
        {
            return null;
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(RestorePayload);

            return document.RootElement.TryGetProperty("query", out var query) &&
                   query.ValueKind == System.Text.Json.JsonValueKind.String
                ? query.GetString()
                : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}

public class MusicRemovalItem
{
    public int RemovalId { get; set; }

    public int SongId { get; set; }

    public int ContentId { get; set; }
}
