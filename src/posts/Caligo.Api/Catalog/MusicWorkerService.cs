using Microsoft.Extensions.Options;
using Caligo.Catalog.Application.Music;
using Caligo.Catalog.Infrastructure;

namespace Caligo.Api.Catalog;

public sealed class MusicWorkerService : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AfterError = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan Stagger = TimeSpan.FromSeconds(3);
    public const int MaxWorkers = 4;

    private readonly IServiceScopeFactory _scopes;
    private readonly IOptions<CatalogOptions> _options;
    private readonly MusicRules _rules;
    private readonly ILogger<MusicWorkerService> _logger;

    public MusicWorkerService(IServiceScopeFactory scopes, IOptions<CatalogOptions> options, MusicRules rules, ILogger<MusicWorkerService> logger)
    {
        _scopes = scopes;
        _options = options;
        _rules = rules;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Value.Enabled || string.IsNullOrWhiteSpace(_options.Value.CaligoEngineUrl))
        {
            return;
        }

        try
        {
            await Task.Delay(StartupDelay, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        var workers = Math.Clamp(_rules.Workers, 1, MaxWorkers);

        await Task.WhenAll(Enumerable.Range(0, workers).Select(index => LoopAsync(index, stoppingToken)));
    }

    private async Task LoopAsync(int index, CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(Stagger * index, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var pause = Idle;

            try
            {
                using var scope = _scopes.CreateScope();

                if (await scope.ServiceProvider.GetRequiredService<MusicWorker>().RunOnceAsync(stoppingToken))
                {
                    pause = TimeSpan.Zero;
                }
                else if (index == 0)
                {
                    await scope.ServiceProvider.GetRequiredService<NewReleaseScanner>().ScanIfDueAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "The music worker failed; it tries again shortly");
                pause = AfterError;
            }

            if (pause > TimeSpan.Zero)
            {
                try
                {
                    await Task.Delay(pause, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }
}
