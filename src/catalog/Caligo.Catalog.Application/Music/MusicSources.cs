using Caligo.Catalog.Application.Abstractions;

namespace Caligo.Catalog.Application.Music;

public record MusicSourcesDto(bool Spotify, bool Jamendo);

public sealed record SourceCheck(bool Working, DateTimeOffset CheckedAt);

public class MusicSourceChecks
{
    public SemaphoreSlim Gate { get; } = new(1, 1);

    public SourceCheck? Spotify { get; set; }
}

public class MusicSources
{
    public static readonly TimeSpan Fresh = TimeSpan.FromMinutes(15);

    private const string Probe = "Radiohead";

    private readonly ISpotifyCatalog _spotify;
    private readonly IJamendoCatalog _jamendo;
    private readonly MusicSourceChecks _checks;
    private readonly TimeProvider _time;

    public MusicSources(ISpotifyCatalog spotify, IJamendoCatalog jamendo, MusicSourceChecks checks, TimeProvider time)
    {
        _spotify = spotify;
        _jamendo = jamendo;
        _checks = checks;
        _time = time;
    }

    public async Task<MusicSourcesDto> CheckAsync(CancellationToken cancellationToken = default) =>
        new(await SpotifyWorksAsync(cancellationToken), _jamendo.IsConfigured);

    public async Task<bool> SpotifyWorksAsync(CancellationToken cancellationToken = default)
    {
        if (!_spotify.IsConfigured)
        {
            return false;
        }

        if (Known() is { } known)
        {
            return known;
        }

        await _checks.Gate.WaitAsync(cancellationToken);

        try
        {
            if (Known() is { } again)
            {
                return again;
            }

            var working = await AnswersAsync();

            _checks.Spotify = new SourceCheck(working, _time.GetUtcNow());

            return working;
        }
        finally
        {
            _checks.Gate.Release();
        }
    }

    private bool? Known() =>
        _checks.Spotify is { } check && _time.GetUtcNow() - check.CheckedAt < Fresh ? check.Working : null;

    private async Task<bool> AnswersAsync()
    {
        try
        {
            await _spotify.FindArtistAsync(Probe, CancellationToken.None);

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
