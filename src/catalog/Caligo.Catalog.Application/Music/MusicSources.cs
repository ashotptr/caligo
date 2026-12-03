using Caligo.Catalog.Application.Abstractions;

namespace Caligo.Catalog.Application.Music;

public record MusicSourcesDto(bool Spotify, bool Jamendo, bool Deezer = false);

public sealed record SourceCheck(bool Working, DateTimeOffset CheckedAt);

public class MusicSourceChecks
{
    public SemaphoreSlim Gate { get; } = new(1, 1);

    public SourceCheck? Spotify { get; set; }

    public SourceCheck? Deezer { get; set; }
}

public class MusicSources
{
    public static readonly TimeSpan Fresh = TimeSpan.FromMinutes(15);

    private const string Probe = "Radiohead";

    private readonly ISpotifyCatalog _spotify;
    private readonly IJamendoCatalog _jamendo;
    private readonly MusicSourceChecks _checks;
    private readonly TimeProvider _time;
    private readonly IDeezerCatalog? _deezer;

    public MusicSources(
        ISpotifyCatalog spotify, IJamendoCatalog jamendo, MusicSourceChecks checks, TimeProvider time, IDeezerCatalog? deezer = null)
    {
        _spotify = spotify;
        _jamendo = jamendo;
        _checks = checks;
        _time = time;
        _deezer = deezer;
    }

    public async Task<MusicSourcesDto> CheckAsync(CancellationToken cancellationToken = default) =>
        new(await SpotifyWorksAsync(cancellationToken), _jamendo.IsConfigured, await DeezerWorksAsync(cancellationToken));

    public Task<bool> SpotifyWorksAsync(CancellationToken cancellationToken = default) =>
        _spotify.IsConfigured
            ? WorksAsync(() => _checks.Spotify, check => _checks.Spotify = check,
                () => _spotify.FindArtistAsync(Probe, CancellationToken.None), cancellationToken)
            : Task.FromResult(false);

    public Task<bool> DeezerWorksAsync(CancellationToken cancellationToken = default) =>
        _deezer is { } deezer
            ? WorksAsync(() => _checks.Deezer, check => _checks.Deezer = check,
                () => deezer.FindArtistAsync(Probe, CancellationToken.None), cancellationToken)
            : Task.FromResult(false);

    private async Task<bool> WorksAsync(
        Func<SourceCheck?> last, Action<SourceCheck> save, Func<Task> probe, CancellationToken cancellationToken)
    {
        if (Known(last()) is { } known)
        {
            return known;
        }

        await _checks.Gate.WaitAsync(cancellationToken);

        try
        {
            if (Known(last()) is { } again)
            {
                return again;
            }

            var working = await AnswersAsync(probe);

            save(new SourceCheck(working, _time.GetUtcNow()));

            return working;
        }
        finally
        {
            _checks.Gate.Release();
        }
    }

    private bool? Known(SourceCheck? check) =>
        check is { } last && _time.GetUtcNow() - last.CheckedAt < Fresh ? last.Working : null;

    private static async Task<bool> AnswersAsync(Func<Task> probe)
    {
        try
        {
            await probe();

            return true;
        }
        catch (MusicSourceBusyException)
        {
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
