using System.Text.Json;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Domain.Music;
using Caligo.SharedKernel;

namespace Caligo.Catalog.Application.Music;

public record WatchedArtistDto(
    int ArtistId,
    string Name,
    bool Enabled,
    bool Matched,
    DateOnly? WatchingSince,
    DateTime? LastCheckedAt,
    string? LastFound,
    string? Message);

public record ScanResultDto(bool Ran, string Summary, int Checked, int Queued, IReadOnlyList<string> Found);

public class NewReleaseScanner
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private readonly IArtistWatchStore _watch;
    private readonly IMusicWorkerStore _worker;
    private readonly ISpotifyCatalog _spotify;
    private readonly MusicRequestService _requests;
    private readonly MusicRules _rules;
    private readonly TimeProvider _time;

    public NewReleaseScanner(
        IArtistWatchStore watch,
        IMusicWorkerStore worker,
        ISpotifyCatalog spotify,
        MusicRequestService requests,
        MusicRules rules,
        TimeProvider time)
    {
        _watch = watch;
        _worker = worker;
        _spotify = spotify;
        _requests = requests;
        _rules = rules;
        _time = time;
    }

    public async Task<Result<IReadOnlyList<WatchedArtistDto>>> ArtistsAsync(Caller caller, CancellationToken cancellationToken = default)
    {
        if (!MusicRights.CanRemove(caller))
        {
            return Result<IReadOnlyList<WatchedArtistDto>>.Forbidden();
        }

        var artists = await _watch.ListAsync(cancellationToken);

        return Result<IReadOnlyList<WatchedArtistDto>>.Ok(artists
            .Select(artist => new WatchedArtistDto(
                artist.ArtistId,
                artist.Name,
                artist.Watch?.Enabled ?? true,
                artist.Watch?.SpotifyArtistId is not null,
                artist.Watch?.WatchingSince,
                artist.Watch?.LastCheckedAt,
                artist.Watch?.LastFound,
                artist.Watch?.Message))
            .ToList());
    }

    public async Task<Result> SetEnabledAsync(int artistId, bool enabled, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!MusicRights.CanRemove(caller))
        {
            return Result.Forbidden();
        }

        return await _watch.SetEnabledAsync(artistId, enabled, cancellationToken) ? Result.Ok() : Result.NotFound();
    }

    public async Task<Result<ScanResultDto>> ScanNowAsync(Caller caller, CancellationToken cancellationToken = default) =>
        MusicRights.CanRemove(caller)
            ? Result<ScanResultDto>.Ok(await ScanAsync(cancellationToken))
            : Result<ScanResultDto>.Forbidden();

    public async Task<bool> ScanIfDueAsync(CancellationToken cancellationToken = default)
    {
        if (!_rules.NewReleasesEnabled || !_spotify.IsConfigured)
        {
            return false;
        }

        var state = await _worker.GetAsync(cancellationToken);
        var plan = MusicSchedule.Plan(state with { RunNowLeft = 0, WindowUsed = 0 }, Now(), _rules);

        if (state.Paused || plan.WindowStart is not { } windowStart || state.LastScanAt >= windowStart)
        {
            return false;
        }

        await ScanAsync(cancellationToken);

        return true;
    }

    public async Task<ScanResultDto> ScanAsync(CancellationToken cancellationToken = default)
    {
        if (!_rules.NewReleasesEnabled)
        {
            return await SavedAsync(new ScanResultDto(false, "New releases are switched off.", 0, 0, Array.Empty<string>()));
        }

        if (!_spotify.IsConfigured)
        {
            return await SavedAsync(new ScanResultDto(false, "Spotify keys aren't set up.", 0, 0, Array.Empty<string>()));
        }

        var today = DateOnly.FromDateTime(Now());
        var queued = 0;
        var checkedArtists = 0;
        var found = new List<string>();
        string? stopped = null;

        var artists = (await _watch.ListAsync(cancellationToken))
            .Where(artist => artist.Watch?.Enabled ?? true)
            .OrderBy(artist => artist.Watch?.LastCheckedAt ?? DateTime.MinValue)
            .ToList();

        foreach (var artist in artists)
        {
            if (queued >= _rules.NewReleasesPerScan)
            {
                break;
            }

            var watch = artist.Watch ?? new MusicArtistWatch { ArtistId = artist.ArtistId };

            try
            {
                checkedArtists++;
                watch.SpotifyArtistId ??= (await _spotify.FindArtistAsync(artist.Name, cancellationToken))?.Id;
                watch.LastCheckedAt = Now();

                if (watch.SpotifyArtistId is null)
                {
                    watch.Message = "No artist with exactly this name on Spotify.";
                }
                else if (watch.WatchingSince is null)
                {
                    watch.WatchingSince = today;
                    watch.Message = "Watching from today on.";
                }
                else
                {
                    var fresh = (await _spotify.ArtistAlbumsAsync(watch.SpotifyArtistId, cancellationToken))
                        .Select(album => (Album: album, Day: MusicArtistWatch.ReleaseDay(album.ReleaseDate)))
                        .Where(item => item.Day >= watch.WatchingSince)
                        .OrderBy(item => item.Day)
                        .ToList();
                    var added = new List<string>();

                    foreach (var (album, _) in fresh)
                    {
                        if (queued >= _rules.NewReleasesPerScan)
                        {
                            break;
                        }

                        if (await _watch.AlbumKnownAsync(album.Name, album.Artist, album.Id, cancellationToken))
                        {
                            continue;
                        }

                        var result = await _requests.QueueAsync(
                            new MusicRequest
                            {
                                Source = MusicRequest.NewReleaseSource,
                                Priority = MusicRequest.PriorityNewReleases,
                                Query = album.Url,
                                ResolvedUrl = album.Url,
                                SpotifyAlbumId = album.Id,
                                Title = album.Name,
                                Artist = album.Artist,
                                RequestedBy = MusicRequest.Curator,
                                OwnerName = MusicRequest.Curator
                            },
                            checkRemovals: true,
                            cancellationToken);

                        if (result.Value is not null)
                        {
                            queued++;
                            added.Add($"{album.Artist} - {album.Name}");
                        }
                    }

                    found.AddRange(added);
                    watch.LastFound = added.Count > 0 ? string.Join(", ", added) : watch.LastFound;
                    watch.Message = null;
                }

                await _watch.SaveAsync(watch, cancellationToken);
            }
            catch (MusicSourceBusyException busy)
            {
                stopped = $"Stopped early: {busy.Message}";

                break;
            }
            catch (HttpRequestException)
            {
                stopped = "Stopped early: Spotify didn't answer.";

                break;
            }
        }

        var summary = stopped ?? (queued > 0 ? $"Queued {queued} new releases." : "No new releases.");

        return await SavedAsync(new ScanResultDto(true, summary, checkedArtists, queued, found));
    }

    private async Task<ScanResultDto> SavedAsync(ScanResultDto result)
    {
        await _worker.SaveScanAsync(JsonSerializer.Serialize(result, Web), Now(), CancellationToken.None);

        return result;
    }

    private DateTime Now() => DateTime.SpecifyKind(_time.GetUtcNow().UtcDateTime, DateTimeKind.Unspecified);
}
