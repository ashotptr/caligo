using System.Text.Json;

namespace Caligo.Vector.Service;

public record PointRequest(float[] Vector, Dictionary<string, string>? Payload);

public record SearchRequest(float[] Vector, int K = 10, string[]? Kinds = null);

public record SearchHit(string Id, float Score, Dictionary<string, string> Payload);

public record PointInfo(string Id, string Hash);

public record VectorStats(int Points, bool Indexed);

public sealed class VectorStore
{
    public const int Dimensions = 384;
    public const int MaxResults = 50;
    private const int FirstIndex = 50;

    private readonly object _gate = new();
    private readonly string _file;
    private readonly InMemoryVectorStorage _storage = new();
    private readonly IVFIndex _index = new();
    private readonly VectorDatabase _database;
    private int _indexedAt;
    private bool _dirty;

    public VectorStore(string folder)
    {
        _file = Path.Combine(folder, "points.json");
        _database = new VectorDatabase(_storage, _index);

        if (File.Exists(_file))
        {
            _database.LoadFromDisk(_file, _ => new IVFIndex());
            _indexedAt = Count;
        }
    }

    private int Count => _storage.GetAllPoints().Count();

    public static bool Valid(float[]? vector) =>
        vector is { Length: Dimensions } && vector.All(float.IsFinite) && vector.Any(value => value != 0);

    public VectorStats Stats()
    {
        lock (_gate)
        {
            return new VectorStats(Count, _index.IsBuilt);
        }
    }

    public IReadOnlyList<PointInfo> Points()
    {
        lock (_gate)
        {
            return _storage.GetAllPoints().Select(point => new PointInfo(point.Id, Text(point.Payload, "hash"))).ToList();
        }
    }

    public void Upsert(string id, float[] vector, IReadOnlyDictionary<string, string> payload)
    {
        lock (_gate)
        {
            _database.RemovePoint(id);
            _database.AddPoint(new VectorPoint
            {
                Id = id,
                Vector = vector,
                Payload = payload.ToDictionary(entry => entry.Key, entry => (object)entry.Value)
            });
            _dirty = true;

            if (Count >= Math.Max(FirstIndex, _indexedAt * 2))
            {
                _database.RebuildIndex();
                _indexedAt = Count;
            }
        }
    }

    public bool Remove(string id)
    {
        lock (_gate)
        {
            if (_storage.GetPoint(id) is null)
            {
                return false;
            }

            _database.RemovePoint(id);
            _dirty = true;

            return true;
        }
    }

    public IReadOnlyList<SearchHit> Search(float[] vector, int k, IReadOnlyCollection<string>? kinds)
    {
        lock (_gate)
        {
            return _database
                .HybridSearch(
                    vector,
                    Math.Clamp(k, 1, MaxResults),
                    point => kinds is null || kinds.Count == 0 || kinds.Contains(Text(point.Payload, "kind")),
                    SimilarityMetric.Cosine)
                .Select(point => new SearchHit(
                    point.Id,
                    VectorMath.CalculateSimilarity(vector, point.Vector, SimilarityMetric.Cosine),
                    point.Payload.ToDictionary(entry => entry.Key, entry => Text(point.Payload, entry.Key))))
                .ToList();
        }
    }

    public void SaveIfChanged()
    {
        lock (_gate)
        {
            if (!_dirty)
            {
                return;
            }

            var temporary = _file + ".tmp";

            _database.SaveToDisk(temporary);
            File.Move(temporary, _file, overwrite: true);
            _dirty = false;
        }
    }

    private static string Text(Dictionary<string, object> payload, string key) =>
        payload.TryGetValue(key, out var value)
            ? value switch
            {
                string text => text,
                JsonElement { ValueKind: JsonValueKind.String } element => element.GetString() ?? string.Empty,
                JsonElement element => element.ToString(),
                _ => value?.ToString() ?? string.Empty
            }
            : string.Empty;
}

public sealed class VectorSaver : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(30);

    private readonly VectorStore _store;
    private readonly ILogger<VectorSaver> _logger;

    public VectorSaver(VectorStore store, ILogger<VectorSaver> logger)
    {
        _store = store;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                Save();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        Save();
    }

    private void Save()
    {
        try
        {
            _store.SaveIfChanged();
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "Could not save the vector points.");
        }
    }
}
