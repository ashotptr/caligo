using System.Text;
using System.Text.Json;
using Caligo.Vector;
using Caligo.Vector.Service;
using Xunit;

namespace Caligo.Vector.Tests;

public class VectorTests
{
    private static float[] Unit(float[] vector)
    {
        var length = MathF.Sqrt(vector.Sum(value => value * value));

        return vector.Select(value => value / length).ToArray();
    }

    private static float[] Random(Random random, int dimensions) =>
        Unit(Enumerable.Range(0, dimensions).Select(_ => (float)(random.NextDouble() * 2 - 1)).ToArray());

    private static float[] Near(Random random, float[] center, float spread) =>
        Unit(center.Select(value => value + (float)((random.NextDouble() * 2 - 1) * spread)).ToArray());

    [Fact]
    public void PointsAddedOneByOne_StayFindableAfterTheIndexIsFirstBuilt()
    {
        var random = new Random(7);
        var database = new VectorDatabase(new InMemoryVectorStorage(), new IVFIndex());
        var points = Enumerable.Range(0, 60).Select(i => new VectorPoint { Id = $"p{i}", Vector = Random(random, 16) }).ToList();

        points.ForEach(database.AddPoint);

        Assert.All(points.Take(50), point => Assert.Equal(point.Id, database.Search(point.Vector, 1).Single().Id));
    }

    [Fact]
    public void SavingToDisk_WritesTheSameFileAsBefore_AndLoadsBack()
    {
        var random = new Random(3);
        var storage = new InMemoryVectorStorage();
        var database = new VectorDatabase(storage, new IVFIndex());
        var points = Enumerable.Range(0, 40)
            .Select(i => new VectorPoint
            {
                Id = $"p{i}",
                Vector = Random(random, 8),
                Payload = new Dictionary<string, object> { ["kind"] = "song", ["title"] = $"Song \"{i}\" café" },
            })
            .ToList();
        points.ForEach(database.AddPoint);
        var file = Path.Combine(Path.GetTempPath(), $"vector-{Guid.NewGuid():N}.json");

        try
        {
            database.SaveToDisk(file);

            var before = JsonSerializer.Serialize(
                new { Points = storage.GetAllPoints().ToList(), IndexType = nameof(IVFIndex) },
                new JsonSerializerOptions { WriteIndented = true });
            Assert.Equal(new UTF8Encoding(false).GetBytes(before), File.ReadAllBytes(file));

            var loaded = new VectorDatabase(new InMemoryVectorStorage(), new IVFIndex());
            loaded.LoadFromDisk(file, _ => new IVFIndex());
            Assert.All(points.Take(30), point => Assert.Equal(point.Id, loaded.Search(point.Vector, 1).Single().Id));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void TheIndex_FindsMostTrueNeighbours_OnClusteredData()
    {
        var random = new Random(11);
        var centers = Enumerable.Range(0, 30).Select(_ => Random(random, 32)).ToList();
        var points = Enumerable.Range(0, 1200)
            .Select(i => new VectorPoint { Id = $"p{i}", Vector = Near(random, centers[i % centers.Count], 0.15f) })
            .ToList();
        var storage = new InMemoryVectorStorage();
        var database = new VectorDatabase(storage, new IVFIndex());

        points.ForEach(storage.AddPoint);
        database.RebuildIndex();

        var found = 0;

        foreach (var center in centers.Take(10))
        {
            var query = Near(random, center, 0.15f);
            var truth = points
                .OrderByDescending(point => VectorMath.CalculateSimilarity(query, point.Vector, SimilarityMetric.Cosine))
                .Take(10)
                .Select(point => point.Id)
                .ToHashSet();

            found += database.HybridSearch(query, 10, _ => true).Count(point => truth.Contains(point.Id));
        }

        Assert.True(found >= 80, $"recall@10 was {found}/100");
    }

    [Fact]
    public void TheStore_FiltersByKind_AndKeepsEverythingAcrossARestart()
    {
        var folder = Directory.CreateTempSubdirectory("caligo-vector-").FullName;
        var random = new Random(3);
        var store = new VectorStore(folder);
        var song = Random(random, VectorStore.Dimensions);

        store.Upsert("title:31", song, new Dictionary<string, string> { ["kind"] = "title", ["hash"] = "a1" });
        store.Upsert("post:12", Near(random, song, 0.1f), new Dictionary<string, string> { ["kind"] = "post", ["hash"] = "b2" });
        store.Upsert("post:13", Random(random, VectorStore.Dimensions), new Dictionary<string, string> { ["kind"] = "post", ["hash"] = "c3" });

        Assert.Equal(new[] { "post:12", "post:13" }, store.Search(song, 5, new[] { "post" }).Select(hit => hit.Id));

        store.SaveIfChanged();

        var restarted = new VectorStore(folder);
        var hits = restarted.Search(song, 2, null);

        Assert.Equal(new[] { "title:31", "post:12" }, hits.Select(hit => hit.Id));
        Assert.Equal("title", hits[0].Payload["kind"]);
        Assert.Equal(new[] { ("post:12", "b2"), ("post:13", "c3"), ("title:31", "a1") },
            restarted.Points().Select(point => (point.Id, point.Hash)).OrderBy(point => point.Id));
        Assert.True(restarted.Remove("post:13"));
        Assert.False(restarted.Remove("post:13"));
        Assert.Equal(2, restarted.Stats().Points);

        Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public void OnlyFullSizedFiniteVectors_AreAccepted()
    {
        var good = Random(new Random(5), VectorStore.Dimensions);

        Assert.True(VectorStore.Valid(good));
        Assert.False(VectorStore.Valid(null));
        Assert.False(VectorStore.Valid(good.Take(10).ToArray()));
        Assert.False(VectorStore.Valid(new float[VectorStore.Dimensions]));
        Assert.False(VectorStore.Valid(good.Select((value, i) => i == 0 ? float.NaN : value).ToArray()));
    }
}
