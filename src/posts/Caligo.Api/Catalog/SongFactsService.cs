using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Music;
using Caligo.Catalog.Infrastructure;
using Microsoft.Extensions.Options;

namespace Caligo.Api.Catalog;

public sealed class SongFactsService : BackgroundService
{
    public static readonly TimeSpan FirstWait = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan Pause = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan Rest = TimeSpan.FromHours(1);
    public static readonly TimeSpan AfterError = TimeSpan.FromMinutes(30);

    private readonly IServiceScopeFactory _scopes;
    private readonly IOptions<CatalogOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<SongFactsService> _logger;

    public SongFactsService(
        IServiceScopeFactory scopes, IOptions<CatalogOptions> options, TimeProvider time, ILogger<SongFactsService> logger)
    {
        _scopes = scopes;
        _options = options;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var catalog = _options.Value;

        if (!catalog.Enabled || !catalog.SyncMusic || string.IsNullOrWhiteSpace(catalog.CaligoPublicRoot))
        {
            return;
        }

        await Task.Delay(FirstWait, _time, stoppingToken);

        var releases = new Half("album facts", (facts, token) => facts.FindFactsAsync(token));
        var songs = new Half("play numbers", (facts, token) => facts.CountPlaysAsync(token));

        while (!stoppingToken.IsCancellationRequested)
        {
            var worked = false;

            foreach (var half in new[] { releases, songs })
            {
                if (_time.GetUtcNow() >= half.NextAt)
                {
                    worked |= await StepAsync(half, stoppingToken);
                }
            }

            if (!worked && releases.Done + songs.Done > 0)
            {
                _logger.LogInformation(
                    "Song facts were looked up for {Releases} albums and singles and {Songs} songs", releases.Done, songs.Done);
                releases.Done = 0;
                songs.Done = 0;
            }

            var next = releases.NextAt < songs.NextAt ? releases.NextAt : songs.NextAt;
            var wait = next - _time.GetUtcNow();

            await Task.Delay(wait > Pause ? wait : Pause, _time, stoppingToken);
        }
    }

    private async Task<bool> StepAsync(Half half, CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = _scopes.CreateAsyncScope();

            var worked = await half.Step(scope.ServiceProvider.GetRequiredService<SongFacts>(), stoppingToken);
            half.Blips = 0;

            if (worked)
            {
                half.Done++;
                half.NextAt = _time.GetUtcNow();

                return true;
            }

            half.NextAt = _time.GetUtcNow() + Rest;
        }
        catch (MusicSourceBusyException ex)
        {
            half.Blips = 0;
            _logger.LogInformation("Looking up {Facts} waits: {Reason}", half.Name, ex.Message);
            half.NextAt = _time.GetUtcNow() + ex.RetryAfter;
        }
        catch (Exception ex) when (SongFacts.Unreachable(ex) && !stoppingToken.IsCancellationRequested)
        {
            var wait = SongFacts.RetryIn(half.Blips++);
            _logger.LogInformation(
                "Looking up {Facts} could not reach the service ({Reason}); trying the same one again in {Minutes} min",
                half.Name, ex.Message, wait.TotalMinutes);
            half.NextAt = _time.GetUtcNow() + wait;
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            half.Blips = 0;
            _logger.LogWarning(ex, "Looking up {Facts} failed; trying again later", half.Name);
            half.NextAt = _time.GetUtcNow() + AfterError;
        }

        return false;
    }

    private sealed class Half
    {
        public Half(string name, Func<SongFacts, CancellationToken, Task<bool>> step)
        {
            Name = name;
            Step = step;
        }

        public string Name { get; }

        public Func<SongFacts, CancellationToken, Task<bool>> Step { get; }

        public DateTimeOffset NextAt { get; set; } = DateTimeOffset.MinValue;

        public int Done { get; set; }

        public int Blips { get; set; }
    }
}
