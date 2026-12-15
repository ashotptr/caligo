using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Options;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Music;
using Caligo.Catalog.Infrastructure;
using Caligo.Catalog.Infrastructure.Engine;
using Caligo.Catalog.Infrastructure.Music;

namespace Caligo.Api.Catalog;

public sealed class MusicSyncService : BackgroundService, IMusicSync
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    private readonly Channel<bool> _requests = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    private readonly IServiceScopeFactory _scopes;
    private readonly IOptions<CatalogOptions> _options;
    private readonly MixtapeVisibilityCache _visibility;
    private readonly MixtapeFolders _folders;
    private readonly ILogger<MusicSyncService> _logger;
    private string? _fingerprint;

    public MusicSyncService(
        IServiceScopeFactory scopes,
        IOptions<CatalogOptions> options,
        MixtapeVisibilityCache visibility,
        MixtapeFolders folders,
        ILogger<MusicSyncService> logger)
    {
        _scopes = scopes;
        _options = options;
        _visibility = visibility;
        _folders = folders;
        _logger = logger;
    }

    public void Request() => _requests.Writer.TryWrite(true);

    public async Task PublishedAsync(string folder)
    {
        try
        {
            await LinkAsync(CancellationToken.None);
        }
        finally
        {
            _visibility.Publish(folder);
            Request();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var catalog = _options.Value;

        if (!catalog.Enabled || !catalog.SyncMusic || string.IsNullOrWhiteSpace(catalog.CaligoPublicRoot))
        {
            return;
        }

        var requested = true;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!_visibility.Known)
                {
                    await RefreshVisibleAsync();
                }

                var fingerprint = await Task.Run(() => Fingerprint(catalog.CaligoPublicRoot), stoppingToken);

                if (requested || fingerprint != _fingerprint)
                {
                    var watch = Stopwatch.StartNew();

                    await ImportAsync(stoppingToken);

                    _logger.LogInformation("Caligo's music was checked in {Seconds} s", (int)watch.Elapsed.TotalSeconds);
                    _fingerprint = fingerprint;
                    _visibility.Forget();
                    await RefreshVisibleAsync();
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Bringing Caligo's music into the Thesaurarium failed; trying again later");
            }

            requested = await WaitAsync(stoppingToken);
        }
    }

    private async Task<bool> WaitAsync(CancellationToken stoppingToken)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);

        timer.CancelAfter(Every);

        try
        {
            await _requests.Reader.ReadAsync(timer.Token);

            return true;
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private async Task ImportAsync(CancellationToken stoppingToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var music = scope.ServiceProvider.GetRequiredService<MusicImportService>();

        if (!music.IsConfigured)
        {
            return;
        }

        var result = await music.ImportAsync(stoppingToken);

        await LinkAsync(stoppingToken);

        if (result.SongsAdded + result.AlbumsAdded + result.SinglesAdded + result.ArtistsAdded > 0)
        {
            _logger.LogInformation(
                "Thesaurarium now has {Albums} new albums, {Singles} new singles and {Songs} new songs from Caligo",
                result.AlbumsAdded, result.SinglesAdded, result.SongsAdded);
        }

        if (result.LengthsFixed > 0)
        {
            _logger.LogInformation("The length of {Songs} songs was taken again from their files", result.LengthsFixed);
        }
    }

    private async Task LinkAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<IMusicRequestStore>()
            .LinkPublishedAsync(_options.Value.MixtapeUrlPrefix, cancellationToken);
    }

    private async Task RefreshVisibleAsync()
    {
        await using var scope = _scopes.CreateAsyncScope();
        var engine = scope.ServiceProvider.GetRequiredService<ICaligoEngine>();

        if (engine.IsConfigured)
        {
            await _visibility.RefreshAsync(null, engine);
        }
    }

    private string Fingerprint(string root)
    {
        var print = new StringBuilder(_folders.Scan(Path.Combine(root, "mixtape")));

        var playlist = new FileInfo(CaligoMusicLibrary.RadioPlaylistPath(Path.Combine(root, "music")));

        if (playlist.Exists)
        {
            print.Append("playlist:").Append(playlist.LastWriteTimeUtc.Ticks).Append('/').Append(playlist.Length);
        }

        return print.ToString();
    }
}
