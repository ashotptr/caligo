using System.Text.Json;
using System.Text.Json.Nodes;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Engine;
using Caligo.Catalog.Domain.Music;
using Caligo.SharedKernel;

namespace Caligo.Catalog.Application.Music;

public record RemovalStatsDto(int Plays, int Ratings, int Comments, int Collections, int Files, long Bytes);

public record RemovalPreviewDto(
    string Kind,
    int Id,
    string Title,
    string? Artist,
    string Folder,
    IReadOnlyList<string> Songs,
    IReadOnlyList<string> SharedSongs,
    IReadOnlyList<string> RadioSongs,
    RemovalStatsDto Stats);

public record RemovalDto(
    int RemovalId,
    string Kind,
    int? AlbumId,
    int? SingleId,
    string Title,
    string? Artist,
    string Folder,
    string Reason,
    string? RemovedByName,
    DateTime RemovedAt,
    string Status,
    string? Message,
    RemovalStatsDto Stats,
    bool HasCover,
    DateTime? RestoredAt);

public record RemoveMusicCommand(string? Kind, int Id, string? Reason, bool Notify);

public record EngineAlbumFacts(bool Exists, int Files, long Bytes, IReadOnlyList<string> Radio, string? Metadata, string? Cover);

public class MusicRemovalService
{
    public const int ListLimit = 200;
    private const int MessageLines = 40;
    private const string ResultPrefix = "RESULT ";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private readonly IMusicRemovalStore _store;
    private readonly ICaligoEngine _engine;
    private readonly ICatalogViewer _viewer;
    private readonly IMusicSync _sync;
    private readonly TimeProvider _time;

    public MusicRemovalService(
        IMusicRemovalStore store, ICaligoEngine engine, ICatalogViewer viewer, IMusicSync sync, TimeProvider time)
    {
        _store = store;
        _engine = engine;
        _viewer = viewer;
        _sync = sync;
        _time = time;
    }

    public async Task<Result<RemovalPreviewDto>> PreviewAsync(
        string? kind, int id, Caller caller, CancellationToken cancellationToken = default)
    {
        var (release, facts, failure) = await ReadyAsync<RemovalPreviewDto>(kind, id, caller, cancellationToken);

        if (failure is { } failed)
        {
            return failed;
        }

        var hidden = release!.Songs.Where(song => !song.Shared).ToList();
        var counts = await _store.CountsAsync(hidden.Select(song => song.ContentId).ToList(), cancellationToken);

        return Result<RemovalPreviewDto>.Ok(new RemovalPreviewDto(
            release.Kind,
            release.Id,
            release.Title,
            release.Artist,
            release.Folder,
            hidden.Select(song => song.Title).ToList(),
            release.Songs.Where(song => song.Shared).Select(song => song.Title).ToList(),
            facts!.Radio,
            Stats(counts, facts)));
    }

    public async Task<Result<RemovalDto>> RemoveAsync(
        RemoveMusicCommand command, Caller caller, CancellationToken cancellationToken = default)
    {
        var reason = MusicRemoval.CleanReason(command.Reason);

        if (MusicRights.CanRemove(caller) && reason is null)
        {
            return Result<RemovalDto>.Invalid($"Say why it's removed, in up to {MusicRemoval.MaxReasonLength} characters.");
        }

        var (release, facts, failure) = await ReadyAsync<RemovalDto>(command.Kind, command.Id, caller, cancellationToken);

        if (failure is { } failed)
        {
            return failed;
        }

        var hidden = release!.Songs.Where(song => !song.Shared).ToList();
        var counts = await _store.CountsAsync(hidden.Select(song => song.ContentId).ToList(), cancellationToken);
        var now = Now();

        var removal = new MusicRemoval
        {
            Kind = release.Kind,
            AlbumId = release.Kind == MusicRemoval.AlbumKind ? release.Id : null,
            SingleId = release.Kind == MusicRemoval.SingleKind ? release.Id : null,
            Folder = release.Folder,
            Title = release.Title,
            Artist = release.Artist,
            SourceKind = "search",
            RestorePayload = JsonSerializer.Serialize(new { query = SearchFor(release) }),
            Snapshot = Snapshot(release, facts!),
            Stats = JsonSerializer.Serialize(Stats(counts, facts!), Web),
            Reason = reason!,
            RemovedBy = caller.UserId!,
            RemovedByName = _viewer.UserName,
            RemovedAt = now,
            Status = MusicRemoval.Removing
        };

        var removalId = await _store.StartAsync(removal, hidden, cancellationToken);

        if (removalId is null)
        {
            return Result<RemovalDto>.Conflict("It's already removed.");
        }

        var removed = await RunRemovalAsync(removalId.Value, release.Folder, facts!.Cover);

        if (removed && command.Notify)
        {
            await _store.NotifyListenersAsync(hidden.Select(song => song.ContentId).ToList(), now, CancellationToken.None);
        }

        _sync.Request();

        return Result<RemovalDto>.Ok(ToDto((await _store.GetAsync(removalId.Value, CancellationToken.None))!));
    }

    public async Task<Result<RemovalDto>> RetryAsync(int removalId, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!MusicRights.CanRemove(caller))
        {
            return Result<RemovalDto>.Forbidden();
        }

        if (!_engine.IsConfigured)
        {
            return Result<RemovalDto>.Unavailable("Caligo isn't connected here.");
        }

        var removal = await _store.GetAsync(removalId, cancellationToken);

        if (removal is null)
        {
            return Result<RemovalDto>.NotFound();
        }

        if (!await _store.MarkRetryingAsync(removalId, cancellationToken))
        {
            return Result<RemovalDto>.Conflict("Only a removal that failed can be tried again.");
        }

        await RunRemovalAsync(removalId, removal.Folder, CoverOf(removal.Snapshot));

        _sync.Request();

        return Result<RemovalDto>.Ok(ToDto((await _store.GetAsync(removalId, CancellationToken.None))!));
    }

    public async Task<Result<IReadOnlyList<RemovalDto>>> ListAsync(Caller caller, CancellationToken cancellationToken = default)
    {
        if (!MusicRights.CanRemove(caller))
        {
            return Result<IReadOnlyList<RemovalDto>>.Forbidden();
        }

        var removals = await _store.ListAsync(ListLimit, cancellationToken);

        return Result<IReadOnlyList<RemovalDto>>.Ok(removals.Select(ToDto).ToList());
    }

    public async Task<Result<(string Folder, string File)>> ArchivedCoverAsync(
        int removalId, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!MusicRights.CanRemove(caller))
        {
            return Result<(string, string)>.Forbidden();
        }

        var removal = await _store.GetAsync(removalId, cancellationToken);

        return removal?.ArchivedCover is { } cover
            ? Result<(string, string)>.Ok((removal.RemovalId.ToString(System.Globalization.CultureInfo.InvariantCulture), cover))
            : Result<(string, string)>.NotFound();
    }

    public static EngineAlbumFacts? ReadFacts(IEnumerable<string> lines)
    {
        var result = lines.LastOrDefault(line => line.StartsWith(ResultPrefix, StringComparison.Ordinal));

        if (result is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(result[ResultPrefix.Length..]);
            var root = document.RootElement;
            var metadata = root.TryGetProperty("metadata", out var found) && found.ValueKind == JsonValueKind.Object ? found : (JsonElement?)null;

            return new EngineAlbumFacts(
                root.TryGetProperty("exists", out var exists) && exists.ValueKind == JsonValueKind.True,
                root.TryGetProperty("files", out var files) && files.TryGetInt32(out var count) ? count : 0,
                root.TryGetProperty("bytes", out var bytes) && bytes.TryGetInt64(out var size) ? size : 0,
                root.TryGetProperty("radio", out var radio) && radio.ValueKind == JsonValueKind.Array
                    ? radio.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList()
                    : new List<string>(),
                metadata?.GetRawText(),
                metadata is { } album && album.TryGetProperty("coverFile", out var cover) && cover.ValueKind == JsonValueKind.String
                    ? cover.GetString()
                    : null);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<(ReleaseToRemove? Release, EngineAlbumFacts? Facts, Result<T>? Failure)> ReadyAsync<T>(
        string? kind, int id, Caller caller, CancellationToken cancellationToken)
    {
        if (!MusicRights.CanRemove(caller))
        {
            return (null, null, Result<T>.Forbidden());
        }

        if (!_engine.IsConfigured)
        {
            return (null, null, Result<T>.Unavailable("Caligo isn't connected here."));
        }

        var normalized = kind?.Trim().ToLowerInvariant();

        if (normalized is not (MusicRemoval.AlbumKind or MusicRemoval.SingleKind))
        {
            return (null, null, Result<T>.Invalid("Choose an album or a single."));
        }

        var release = await _store.FindReleaseAsync(normalized, id, cancellationToken);

        if (release is null)
        {
            return (null, null, Result<T>.NotFound("Only albums and singles from the music folders can be removed."));
        }

        if (await _store.IsRemovedAsync(normalized, id, cancellationToken))
        {
            return (null, null, Result<T>.Conflict("It's already removed."));
        }

        var lines = new List<string>();

        await foreach (var line in _engine.MusicAdminAsync(new MusicAdminRequest("preview", release.Folder), cancellationToken))
        {
            lines.Add(line);
        }

        return ReadFacts(lines) is { } facts
            ? (release, facts, null)
            : (null, null, Result<T>.Unavailable("Caligo couldn't look at the album folder."));
    }

    private async Task<bool> RunRemovalAsync(int removalId, string folder, string? cover)
    {
        var lines = new List<string>();

        await using (await _store.LockFilesAsync(CancellationToken.None))
        {
            await foreach (var line in _engine.MusicAdminAsync(new MusicAdminRequest("remove", folder, removalId), CancellationToken.None))
            {
                lines.Add(line);
            }
        }

        var removed = lines.LastOrDefault()?.StartsWith("SUCCESS", StringComparison.Ordinal) == true;

        await _store.FinishAsync(
            removalId,
            removed ? MusicRemoval.Removed : MusicRemoval.Failed,
            string.Join('\n', lines.TakeLast(MessageLines)),
            removed ? cover : null,
            CancellationToken.None);

        return removed;
    }

    private static string SearchFor(ReleaseToRemove release) =>
        string.IsNullOrWhiteSpace(release.Artist) ? release.Title : $"{release.Artist} - {release.Title}";

    private static string Snapshot(ReleaseToRemove release, EngineAlbumFacts facts)
    {
        var snapshot = new JsonObject
        {
            ["metadata"] = facts.Metadata is null ? null : JsonNode.Parse(facts.Metadata),
            ["songs"] = new JsonArray(release.Songs
                .Select(song => (JsonNode)new JsonObject
                {
                    ["songId"] = song.SongId,
                    ["contentId"] = song.ContentId,
                    ["title"] = song.Title,
                    ["shared"] = song.Shared
                })
                .ToArray()),
            ["radio"] = new JsonArray(facts.Radio.Select(title => (JsonNode)JsonValue.Create(title)!).ToArray())
        };

        return snapshot.ToJsonString();
    }

    private static string? CoverOf(string snapshot)
    {
        try
        {
            var metadata = JsonNode.Parse(snapshot)?["metadata"];

            return metadata?["coverFile"]?.GetValue<string>();
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static RemovalStatsDto Stats(RemovalCounts counts, EngineAlbumFacts facts) =>
        new(counts.Plays, counts.Ratings, counts.Comments, counts.Collections, facts.Files, facts.Bytes);

    private static RemovalDto ToDto(MusicRemoval removal)
    {
        RemovalStatsDto stats;

        try
        {
            stats = JsonSerializer.Deserialize<RemovalStatsDto>(removal.Stats, Web) ?? new RemovalStatsDto(0, 0, 0, 0, 0, 0);
        }
        catch (JsonException)
        {
            stats = new RemovalStatsDto(0, 0, 0, 0, 0, 0);
        }

        return new RemovalDto(
            removal.RemovalId,
            removal.Kind,
            removal.AlbumId,
            removal.SingleId,
            removal.Title,
            removal.Artist,
            removal.Folder,
            removal.Reason,
            removal.RemovedByName,
            removal.RemovedAt,
            removal.Status,
            removal.Message,
            stats,
            removal.ArchivedCover is not null,
            removal.RestoredAt);
    }

    private DateTime Now() => DateTime.SpecifyKind(_time.GetUtcNow().UtcDateTime, DateTimeKind.Unspecified);
}
