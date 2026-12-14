using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Caligo.Vector;

public class VectorPoint
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public float[] Vector { get; set; } = Array.Empty<float>();
    public Dictionary<string, object> Payload { get; set; } = new();
}

public enum SimilarityMetric
{
    Cosine,
    Euclidean,
    DotProduct
}

public static class VectorMath
{
    public static float CalculateSimilarity(float[] v1, float[] v2, SimilarityMetric metric)
    {
        if (v1.Length != v2.Length)
            throw new ArgumentException("Vectors must be the same length");

        return metric switch
        {
            SimilarityMetric.Cosine => CosineSimilarity(v1, v2),
            SimilarityMetric.Euclidean => EuclideanDistance(v1, v2),
            SimilarityMetric.DotProduct => DotProduct(v1, v2),
            _ => throw new ArgumentException("Invalid similarity metric")
        };
    }

    private static float CosineSimilarity(float[] v1, float[] v2)
    {
        float dot = 0, mag1 = 0, mag2 = 0;
        for (int i = 0; i < v1.Length; i++)
        {
            dot += v1[i] * v2[i];
            mag1 += v1[i] * v1[i];
            mag2 += v2[i] * v2[i];
        }
        return dot / (MathF.Sqrt(mag1) * MathF.Sqrt(mag2));
    }

    public static float EuclideanDistance(float[] v1, float[] v2)
    {
        float sum = 0;
        for (int i = 0; i < v1.Length; i++)
        {
            float diff = v1[i] - v2[i];
            sum += diff * diff;
        }
        return MathF.Sqrt(sum);
    }

    public static float DotProduct(float[] v1, float[] v2)
    {
        float result = 0;
        for (int i = 0; i < v1.Length; i++)
            result += v1[i] * v2[i];
        return result;
    }
}

public interface IVectorStorage
{
    void AddPoint(VectorPoint point);
    void RemovePoint(string id);
    VectorPoint GetPoint(string id);
    IEnumerable<VectorPoint> GetAllPoints();
}

public class InMemoryVectorStorage : IVectorStorage
{
    private readonly Dictionary<string, VectorPoint> _points = new();

    public void AddPoint(VectorPoint point) => _points[point.Id] = point;
    public void RemovePoint(string id) => _points.Remove(id);
    public VectorPoint GetPoint(string id) => _points.TryGetValue(id, out var point) ? point : null;
    public IEnumerable<VectorPoint> GetAllPoints() => _points.Values;
}

public interface IVectorIndex
{
    void BuildIndex(IEnumerable<VectorPoint> points);
    void AddPoint(VectorPoint point);
    void RemovePoint(string id);
    IEnumerable<(string Id, float Score)> Search(float[] queryVector, int k, SimilarityMetric metric);
    bool IsBuilt { get; }
    int PointsCount { get; }
}

public class IVFIndex : IVectorIndex
{
    private const int NumClusters = 100;
    private const int MinPointsToBuild = 50;
    private readonly Random _random = new();
    private readonly Dictionary<int, List<VectorPoint>> _clusters = new();
    private readonly List<VectorPoint> _unindexedPoints = new();
    private float[][] _centroids = Array.Empty<float[]>();
    public bool IsBuilt { get; private set; } = false;
    public int PointsCount => _clusters.Values.Sum(c => c.Count) + _unindexedPoints.Count;

    public void BuildIndex(IEnumerable<VectorPoint> points)
    {
        var pointList = points.ToList();

        _clusters.Clear();
        _unindexedPoints.Clear();
        _centroids = Array.Empty<float[]>();

        if (pointList.Count < MinPointsToBuild)
        {
            _unindexedPoints.AddRange(pointList);
            IsBuilt = false;
            return;
        }

        InitializeCentroids(pointList);
        AssignToClusters(pointList);
        IsBuilt = true;
    }

    private void InitializeCentroids(List<VectorPoint> points)
    {
        _centroids = new float[NumClusters][];
        var dimensions = points[0].Vector.Length;

        _centroids[0] = points[_random.Next(points.Count)].Vector.ToArray();

        for (int i = 1; i < NumClusters; i++)
        {
            float[] weights = new float[points.Count];
            for (int j = 0; j < points.Count; j++)
            {
                float minDist = float.MaxValue;
                for (int c = 0; c < i; c++)
                {
                    float dist = VectorMath.EuclideanDistance(points[j].Vector, _centroids[c]);
                    if (dist < minDist) minDist = dist;
                }
                weights[j] = minDist * minDist;
            }

            float sum = weights.Sum();
            float rnd = (float)_random.NextDouble() * sum;
            float cumulative = 0;
            for (int j = 0; j < weights.Length; j++)
            {
                cumulative += weights[j];
                if (cumulative >= rnd)
                {
                    _centroids[i] = points[j].Vector.ToArray();
                    break;
                }
            }
        }
    }

    private void AssignToClusters(List<VectorPoint> points)
    {
        for (int i = 0; i < NumClusters; i++)
            _clusters[i] = new List<VectorPoint>();

        foreach (var point in points)
        {
            var clusterId = FindNearestCluster(point.Vector);
            _clusters[clusterId].Add(point);
        }
    }

    private int FindNearestCluster(float[] vector)
    {
        int nearestCluster = 0;
        float minDistance = float.MaxValue;

        for (int i = 0; i < _centroids.Length; i++)
        {
            var distance = VectorMath.EuclideanDistance(vector, _centroids[i]);
            if (distance < minDistance)
            {
                minDistance = distance;
                nearestCluster = i;
            }
        }
        return nearestCluster;
    }

    public void AddPoint(VectorPoint point)
    {
        if (!IsBuilt)
        {
            _unindexedPoints.Add(point);

            if (_unindexedPoints.Count >= MinPointsToBuild)
            {
                BuildIndex(_unindexedPoints);
            }
            return;
        }

        var clusterId = FindNearestCluster(point.Vector);
        _clusters[clusterId].Add(point);
    }

    public void RemovePoint(string id)
    {
        if (!IsBuilt)
        {
            var point = _unindexedPoints.FirstOrDefault(p => p.Id == id);
            if (point != null) _unindexedPoints.Remove(point);
            return;
        }

        foreach (var cluster in _clusters.Values)
        {
            var point = cluster.FirstOrDefault(p => p.Id == id);
            if (point != null)
            {
                cluster.Remove(point);
                return;
            }
        }
    }

    public IEnumerable<(string Id, float Score)> Search(float[] queryVector, int k, SimilarityMetric metric)
    {
        if (!IsBuilt)
        {
            return _unindexedPoints
                .Select(p => (p.Id, Score: VectorMath.CalculateSimilarity(queryVector, p.Vector, metric)))
                .OrderByDescending(x => x.Score)
                .Take(k);
        }

        var nearestClusters = GetNearestClusters(queryVector, 5);
        var candidates = new List<VectorPoint>();

        foreach (var clusterId in nearestClusters)
        {
            candidates.AddRange(_clusters[clusterId]);
        }

        if (candidates.Count < k)
        {
            foreach (var cluster in _clusters.Values)
            {
                candidates.AddRange(cluster);
                if (candidates.Count >= k * 3) break;
            }
        }

        var results = candidates
            .Select(p => (p.Id, Score: VectorMath.CalculateSimilarity(queryVector, p.Vector, metric)));

        if (metric == SimilarityMetric.Euclidean)
        {
            return results.OrderBy(x => x.Score).Take(k);
        }
        else
        {
            return results.OrderByDescending(x => x.Score).Take(k);
        }
    }

    private IEnumerable<int> GetNearestClusters(float[] vector, int n)
    {
        return Enumerable.Range(0, _centroids.Length)
            .Select(i => (ClusterId: i, Distance: VectorMath.EuclideanDistance(vector, _centroids[i])))
            .OrderBy(x => x.Distance)
            .Select(x => x.ClusterId)
            .Take(n);
    }
}

public class VectorDatabase : IDisposable
{
    private readonly IVectorStorage _storage;
    private readonly IVectorIndex _index;
    private bool _indexNeedsRebuild = false;

    public VectorDatabase(IVectorStorage storage, IVectorIndex index)
    {
        _storage = storage;
        _index = index;
        InitializeIndex();
    }

    private void InitializeIndex()
    {
        _index.BuildIndex(_storage.GetAllPoints());
        _indexNeedsRebuild = false;
    }

    public void AddPoint(VectorPoint point)
    {
        _storage.AddPoint(point);
        _index.AddPoint(point);
    }

    public void RemovePoint(string id)
    {
        _storage.RemovePoint(id);
        _index.RemovePoint(id);
    }

    public IEnumerable<VectorPoint> Search(
        float[] queryVector,
        int k,
        SimilarityMetric metric = SimilarityMetric.Cosine,
        Func<VectorPoint, bool> filter = null)
    {
        var vectorResults = _index.Search(queryVector, k * 2, metric)
            .Select(r => _storage.GetPoint(r.Id))
            .Where(p => p != null);

        var filteredResults = filter != null
            ? vectorResults.Where(filter)
            : vectorResults;

        var rescored = filteredResults
            .Select(p => (Point: p, Score: VectorMath.CalculateSimilarity(queryVector, p.Vector, metric)));

        IEnumerable<VectorPoint> orderedResults;
        if (metric == SimilarityMetric.Euclidean)
        {
            orderedResults = rescored
                .OrderBy(x => x.Score)
                .Select(x => x.Point)
                .Take(k);
        }
        else
        {
            orderedResults = rescored
                .OrderByDescending(x => x.Score)
                .Select(x => x.Point)
                .Take(k);
        }

        return orderedResults;
    }

    public IEnumerable<VectorPoint> HybridSearch(
        float[] queryVector,
        int k,
        Func<VectorPoint, bool> metadataFilter,
        SimilarityMetric metric = SimilarityMetric.Cosine)
    {
        var filteredPoints = _storage.GetAllPoints().Where(metadataFilter).ToList();

        if (filteredPoints.Count < 1000 || !_index.IsBuilt)
        {
            var results = filteredPoints
                .Select(p => (Point: p, Score: VectorMath.CalculateSimilarity(queryVector, p.Vector, metric)));

            if (metric == SimilarityMetric.Euclidean)
            {
                return results.OrderBy(x => x.Score).Select(x => x.Point).Take(k);
            }
            else
            {
                return results.OrderByDescending(x => x.Score).Select(x => x.Point).Take(k);
            }
        }

        var candidateIds = new HashSet<string>(filteredPoints.Select(p => p.Id));
        var indexResults = _index.Search(queryVector, k * 3, metric)
            .Select(r => _storage.GetPoint(r.Id))
            .Where(p => p != null && candidateIds.Contains(p.Id))
            .Take(k);

        var rescored = indexResults
            .Select(p => (Point: p, Score: VectorMath.CalculateSimilarity(queryVector, p.Vector, metric)));

        if (metric == SimilarityMetric.Euclidean)
        {
            return rescored.OrderBy(x => x.Score).Select(x => x.Point).Take(k);
        }
        else
        {
            return rescored.OrderByDescending(x => x.Score).Select(x => x.Point).Take(k);
        }
    }

    public void RebuildIndex()
    {
        _index.BuildIndex(_storage.GetAllPoints());
        _indexNeedsRebuild = false;
    }

    public void SaveToDisk(string filePath)
    {
        var options = new JsonSerializerOptions { WriteIndented = true };
        var data = new
        {
            Points = _storage.GetAllPoints().ToList(),
            IndexType = _index.GetType().Name
        };

        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var stream = File.Create(filePath);
        JsonSerializer.Serialize(stream, data, options);
    }

    public void LoadFromDisk(string filePath, Func<IEnumerable<VectorPoint>, IVectorIndex> indexBuilder)
    {
        using var stream = File.OpenRead(filePath);
        var data = JsonSerializer.Deserialize<DiskData>(stream);

        if (_storage is InMemoryVectorStorage memStorage)
        {
            memStorage = new InMemoryVectorStorage();
        }

        foreach (var point in data.Points)
        {
            _storage.AddPoint(point);
        }

        _index.BuildIndex(data.Points);
    }

    private class DiskData
    {
        public List<VectorPoint> Points { get; set; }
        public string IndexType { get; set; }
    }

    public void Dispose()
    {
        if (_storage is IDisposable disposable)
            disposable.Dispose();
    }
}
