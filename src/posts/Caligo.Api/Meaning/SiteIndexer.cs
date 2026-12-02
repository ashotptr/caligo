using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Caligo.Api.MachineLearning;
using Caligo.Catalog.Application.Contents;
using Caligo.Catalog.Infrastructure;
using Caligo.Posts.Application.Posts;
using Caligo.SharedKernel;

namespace Caligo.Api.Meaning;

public record SiteDocument(string Id, string Text, IReadOnlyDictionary<string, string> Payload);

public record IndexRun(int Documents, int Embedded, int Removed);

public static class SiteDocuments
{
    private const int Page = 50;
    private const int MaxText = 1500;

    public static string KindLabel(string kind) => kind switch
    {
        ContentKinds.Movie => "Film",
        ContentKinds.Episode => "Episode",
        ContentKinds.Song => "Song",
        _ => "Title"
    };

    public static SiteDocument Artist(ArtistSummary artist) =>
        Document($"artist:{artist.ArtistId}", $"{artist.Name}. {artist.Summary}", "artist", artist.Name, "Artist");

    public static SiteDocument Post(PostSummaryDto post) =>
        Document($"post:{post.Id}", $"{post.Title}. {post.Excerpt}", "post", post.Title, string.Empty);

    public static SiteDocument Title(ContentSummaryDto content)
    {
        var subtitle = string.Join(" · ", new[] { KindLabel(content.Kind) }.Concat(content.Genres.Take(3)));

        return Document($"title:{content.ContentId}", $"{content.Title}. {subtitle}.", "title", content.Title, subtitle);
    }

    public static async Task<List<SiteDocument>> CollectAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var documents = new List<SiteDocument>();
        var posts = services.GetRequiredService<PostService>();
        string? cursor = null;

        do
        {
            var page = await posts.GetPageAsync(cursor, Page, false, Caller.Anonymous, cancellationToken);

            if (page.Value is not { } found)
            {
                break;
            }

            documents.AddRange(found.Items.Select(Post));
            cursor = found.NextCursor;
        }
        while (cursor is not null);

        if (!services.GetRequiredService<IOptions<CatalogOptions>>().Value.Enabled)
        {
            return documents;
        }

        var catalog = services.GetRequiredService<CatalogService>();
        var kind = services.GetRequiredService<IOptions<MeaningOptions>>().Value.IncludeVideo ? null : ContentKinds.Song;

        cursor = null;

        do
        {
            var page = await catalog.GetPageAsync(kind, null, null, cursor, Page, cancellationToken);

            if (page.Value is not { } found)
            {
                break;
            }

            documents.AddRange(found.Items.Select(Title));
            cursor = found.NextCursor;
        }
        while (cursor is not null);

        var artists = await services.GetRequiredService<MachineLearningClient>().ArtistSummariesAsync(cancellationToken);

        documents.AddRange(artists.Where(artist => !string.IsNullOrWhiteSpace(artist.Summary)).Select(Artist));

        return documents;
    }

    private static SiteDocument Document(string id, string text, string kind, string title, string subtitle)
    {
        var clipped = text.Length > MaxText ? text[..MaxText] : text;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(clipped)), 0, 8).ToLowerInvariant();

        return new SiteDocument(id, clipped, new Dictionary<string, string>
        {
            ["kind"] = kind,
            ["title"] = title,
            ["subtitle"] = subtitle,
            ["hash"] = hash
        });
    }
}

public sealed class SiteIndexer : BackgroundService
{
    private const int Batch = 32;
    private static readonly TimeSpan FirstRunAfter = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopes;
    private readonly MeaningOptions _options;
    private readonly ILogger<SiteIndexer> _logger;

    public SiteIndexer(IServiceScopeFactory scopes, IOptions<MeaningOptions> options, ILogger<SiteIndexer> logger)
    {
        _scopes = scopes;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(_options.VectorUrl))
        {
            return;
        }

        try
        {
            await Task.Delay(FirstRunAfter, stoppingToken);

            using var timer = new PeriodicTimer(_options.IndexEvery);

            do
            {
                try
                {
                    var run = await RunOnceAsync(stoppingToken);

                    if (run.Embedded > 0 || run.Removed > 0)
                    {
                        _logger.LogInformation(
                            "Site index: {Documents} documents, {Embedded} embedded, {Removed} removed",
                            run.Documents, run.Embedded, run.Removed);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    _logger.LogWarning(exception, "The site index run failed; the next run will try again");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async Task<IndexRun> RunOnceAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopes.CreateScope();

        var services = scope.ServiceProvider;
        var vectors = services.GetRequiredService<VectorClient>();
        var embedder = services.GetRequiredService<MachineLearningClient>();

        if (!vectors.IsConfigured || !embedder.IsConfigured || await vectors.PointsAsync(cancellationToken) is not { } stored)
        {
            return new IndexRun(0, 0, 0);
        }

        var documents = await SiteDocuments.CollectAsync(services, cancellationToken);
        var known = stored.ToDictionary(point => point.Id, point => point.Hash);
        var changed = documents
            .Where(document => !known.TryGetValue(document.Id, out var hash) || hash != document.Payload["hash"])
            .ToList();
        var embedded = 0;

        foreach (var batch in changed.Chunk(Batch))
        {
            if (await embedder.EmbedAsync(batch.Select(document => document.Text).ToList(), cancellationToken) is not { } found)
            {
                break;
            }

            for (var i = 0; i < batch.Length; i++)
            {
                if (await vectors.UpsertAsync(batch[i].Id, found[i], batch[i].Payload, cancellationToken))
                {
                    embedded++;
                }
            }
        }

        var current = documents.Select(document => document.Id).ToHashSet();
        var removed = 0;

        foreach (var stale in known.Keys.Where(id => !current.Contains(id)))
        {
            if (await vectors.DeleteAsync(stale, cancellationToken))
            {
                removed++;
            }
        }

        return new IndexRun(documents.Count, embedded, removed);
    }
}
