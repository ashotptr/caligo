using System.Globalization;
using Microsoft.Extensions.Options;
using Caligo.Api.MachineLearning;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Infrastructure;

namespace Caligo.Api.Meaning;

public record MeaningHitDto(string Kind, int Id, string Title, string Subtitle, string Url, float Score);

public record MeaningResultsDto(bool Enabled, IReadOnlyList<MeaningHitDto> Hits);

public class MeaningSearch : ISiteContext
{
    public const float MinScore = 0.25f;
    public const float ContextScore = 0.4f;
    public const int MaxLimit = 20;

    private static readonly string[] Kinds = { "post", "title", "artist" };
    private static readonly MeaningResultsDto Off = new(false, Array.Empty<MeaningHitDto>());

    private readonly MachineLearningClient _embedder;
    private readonly VectorClient _vectors;
    private readonly ICatalogViewer _viewer;
    private readonly CatalogOptions _catalog;

    public MeaningSearch(MachineLearningClient embedder, VectorClient vectors, ICatalogViewer viewer, IOptions<CatalogOptions> catalog)
    {
        _embedder = embedder;
        _vectors = vectors;
        _viewer = viewer;
        _catalog = catalog.Value;
    }

    public async Task<MeaningResultsDto> SearchAsync(string query, int limit, CancellationToken cancellationToken = default)
    {
        if (!_embedder.IsConfigured || !_vectors.IsConfigured)
        {
            return Off;
        }

        limit = Math.Clamp(limit, 1, MaxLimit);

        if (await _embedder.EmbedAsync(new[] { query }, cancellationToken) is not { } vectors ||
            await _vectors.SearchAsync(vectors[0], limit * 2, Kinds, cancellationToken) is not { } hits)
        {
            return Off;
        }

        var hidden = _catalog.Enabled ? (await _viewer.HiddenAsync(cancellationToken)).ContentIds.ToHashSet() : new HashSet<int>();

        return new MeaningResultsDto(true, hits
            .Where(hit => hit.Score >= MinScore)
            .Select(Hit)
            .OfType<MeaningHitDto>()
            .Where(hit => hit.Kind != "title" || !hidden.Contains(hit.Id))
            .Take(limit)
            .ToList());
    }

    public async Task<string?> ForQuestionAsync(string question, CancellationToken cancellationToken = default)
    {
        var results = await SearchAsync(question, 3, cancellationToken);
        var close = results.Hits.Where(hit => hit.Score >= ContextScore).ToList();

        return close.Count == 0
            ? null
            : "From this site:\n" + string.Join("\n", close.Select(hit => $"- {hit.Title} ({hit.Url})"));
    }

    private static MeaningHitDto? Hit(VectorHit hit)
    {
        var parts = hit.Id.Split(':');

        if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            return null;
        }

        var url = parts[0] switch
        {
            "post" => $"/posts/{id}",
            "title" => $"/thesaurarium/titles/{id}",
            "artist" => $"/thesaurarium/artists/{id}",
            _ => null
        };

        return url is null
            ? null
            : new MeaningHitDto(
                parts[0],
                id,
                hit.Payload.GetValueOrDefault("title") ?? string.Empty,
                hit.Payload.GetValueOrDefault("subtitle") ?? string.Empty,
                url,
                hit.Score);
    }
}
