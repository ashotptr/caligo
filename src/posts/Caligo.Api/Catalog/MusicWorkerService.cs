using Microsoft.Extensions.Options;
using Caligo.Catalog.Application.Music;
using Caligo.Catalog.Infrastructure;

namespace Caligo.Api.Catalog;

public sealed class MusicWorkerService : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AfterError = TimeSpan.FromSeconds(30);

    private readonly IServiceScopeFactory _scopes;
    private readonly IOptions<CatalogOptions> _options;
    private readonly ILogger<MusicWorkerService> _logger;

    public MusicWorkerService(IServiceScopeFactory scopes, IOptions<CatalogOptions> options, ILogger<MusicWorkerService> logger)
    {
        _scopes = scopes;
        _options = options;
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
                else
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
