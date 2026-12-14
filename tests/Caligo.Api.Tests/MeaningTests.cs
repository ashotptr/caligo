using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Caligo.Api.MachineLearning;
using Caligo.Api.Meaning;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Contents;
using Caligo.Catalog.Infrastructure;
using Caligo.Posts.Application.Posts;
using Xunit;

namespace Caligo.Api.Tests;

public class MeaningTests : IClassFixture<SqliteApiFactory>
{
    private const int Dimensions = 384;

    private readonly SqliteApiFactory _factory;

    public MeaningTests(SqliteApiFactory factory)
    {
        _factory = factory;
    }

    private static float[] Unit(float[] vector)
    {
        var length = MathF.Sqrt(vector.Sum(value => value * value));

        return vector.Select(value => value / length).ToArray();
    }

    private static float[] VectorOf(string text)
    {
        var random = new Random(text.Aggregate(17, (hash, letter) => unchecked(hash * 31 + letter)));

        return Unit(Enumerable.Range(0, Dimensions).Select(_ => (float)(random.NextDouble() * 2 - 1)).ToArray());
    }

    private static float Cosine(float[] a, float[] b) => a.Zip(b, (x, y) => x * y).Sum();

    private static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = JsonContent.Create(body) };

    private sealed class FakeEmbedder : HttpMessageHandler
    {
        public int Texts { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath != "/embed/text")
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            var texts = body["texts"]!.AsArray().Select(text => text!.GetValue<string>()).ToList();

            Texts += texts.Count;

            return Json(new { model = "fake", dimensions = Dimensions, vectors = texts.Select(VectorOf).ToList() });
        }
    }

    private sealed class FakeVectors : HttpMessageHandler
    {
        public Dictionary<string, (float[] Vector, Dictionary<string, string> Payload)> Points { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;

            if (request.Method == HttpMethod.Get && path == "/points")
            {
                return Json(Points.Select(point => new { id = point.Key, hash = point.Value.Payload["hash"] }).ToList());
            }

            if (request.Method == HttpMethod.Put && path.StartsWith("/points/"))
            {
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;

                Points[path["/points/".Length..]] = (
                    body["vector"]!.AsArray().Select(value => value!.GetValue<float>()).ToArray(),
                    body["payload"]!.AsObject().ToDictionary(entry => entry.Key, entry => entry.Value!.GetValue<string>()));

                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            if (request.Method == HttpMethod.Delete && path.StartsWith("/points/"))
            {
                return new HttpResponseMessage(Points.Remove(path["/points/".Length..]) ? HttpStatusCode.NoContent : HttpStatusCode.NotFound);
            }

            if (request.Method == HttpMethod.Post && path == "/search")
            {
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
                var query = body["vector"]!.AsArray().Select(value => value!.GetValue<float>()).ToArray();
                var kinds = body["kinds"]!.AsArray().Select(kind => kind!.GetValue<string>()).ToHashSet();

                return Json(Points
                    .Where(point => kinds.Contains(point.Value.Payload["kind"]))
                    .Select(point => new { id = point.Key, score = Cosine(query, point.Value.Vector), payload = point.Value.Payload })
                    .OrderByDescending(hit => hit.score)
                    .Take(body["k"]!.GetValue<int>())
                    .ToList());
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private sealed class Viewer(params int[] hidden) : ICatalogViewer
    {
        public string? UserName => null;

        public bool IsAdministrator => false;

        public Task<IReadOnlySet<string>> CuratorIdsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());

        public Task<HiddenMusic> HiddenAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new HiddenMusic(hidden, Array.Empty<int>(), Array.Empty<int>(), Array.Empty<int>()));

        public Task<HiddenMusic> PublicHiddenAsync(CancellationToken cancellationToken = default) => HiddenAsync(cancellationToken);
    }

    private static Dictionary<string, string> Payload(string kind, string title, string subtitle = "") =>
        new() { ["kind"] = kind, ["title"] = title, ["subtitle"] = subtitle, ["hash"] = "h" };

    [Fact]
    public async Task ASearch_LinksTheClosestPagesInOrder_AndLeavesOutHiddenAndFarOnes()
    {
        const string question = "songs about the sea";
        var query = VectorOf(question);
        var vectors = new FakeVectors();

        vectors.Points["title:31"] = (query, Payload("title", "Hidden Tide", "Song"));
        vectors.Points["title:32"] = (query, Payload("title", "Low Tide", "Song · Folk"));
        vectors.Points["post:12"] = (Unit(query.Zip(VectorOf("harbour"), (a, b) => a + b).ToArray()), Payload("post", "Notes on the harbour"));
        vectors.Points["post:13"] = (VectorOf("tax forms"), Payload("post", "Tax forms"));
        vectors.Points["artist:5"] = (Unit(query.Zip(VectorOf("fishermen"), (a, b) => a + b * 1.4f).ToArray()), Payload("artist", "The Fishermen", "Artist"));

        var search = new MeaningSearch(
            new MachineLearningClient(new HttpClient(new FakeEmbedder()) { BaseAddress = new Uri("http://ml.test/") }, NullLogger<MachineLearningClient>.Instance),
            new VectorClient(new HttpClient(vectors) { BaseAddress = new Uri("http://vector.test/") }, NullLogger<VectorClient>.Instance),
            new Viewer(31),
            Options.Create(new CatalogOptions { Enabled = true }));

        var results = await search.SearchAsync(question, 10);

        Assert.True(results.Enabled);
        Assert.Equal(
            new[] { ("Low Tide", "/thesaurarium/titles/32"), ("Notes on the harbour", "/posts/12"), ("The Fishermen", "/thesaurarium/artists/5") },
            results.Hits.Select(hit => (hit.Title, hit.Url)));
        Assert.Equal(
            "From this site:\n- Low Tide (/thesaurarium/titles/32)\n- Notes on the harbour (/posts/12)\n- The Fishermen (/thesaurarium/artists/5)",
            await search.ForQuestionAsync(question));
        Assert.Null(await search.ForQuestionAsync("something unrelated entirely"));
    }

    [Fact]
    public async Task WithoutItsServices_SearchByMeaningSaysItIsOff()
    {
        var client = _factory.CreateClient();
        var off = await client.GetFromJsonAsync<MeaningResultsDto>("/api/search/meaning?q=fog");

        Assert.False(off!.Enabled);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/search/meaning?q=")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/search/meaning?q={new string('a', 201)}")).StatusCode);
    }

    [Fact]
    public async Task TheIndexer_EmbedsANewPostOnce_AndForgetsWhatIsGone()
    {
        var embedder = new FakeEmbedder();
        var vectors = new FakeVectors();

        vectors.Points["post:999999"] = (VectorOf("old"), Payload("post", "Deleted long ago"));

        using var factory = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MachineLearning:BaseUrl"] = "http://ml.test",
                ["Meaning:VectorUrl"] = "http://vector.test"
            }));
            builder.ConfigureTestServices(services =>
            {
                services.AddHttpClient<MachineLearningClient>().ConfigurePrimaryHttpMessageHandler(() => embedder);
                services.AddHttpClient<VectorClient>().ConfigurePrimaryHttpMessageHandler(() => vectors);
            });
        });

        var (writer, _) = await Authenticated.ClientAsync(factory, "Writer");
        var title = $"fog-{Guid.NewGuid():N}";
        var response = await writer.PostAsJsonAsync("/api/BlogPosts", new { Title = title, Content = "Notes on fog over the harbour." });
        var created = (await response.Content.ReadFromJsonAsync<PostDetailDto>())!;
        var indexer = factory.Services.GetServices<IHostedService>().OfType<SiteIndexer>().Single();

        var first = await indexer.RunOnceAsync(CancellationToken.None);
        var embedded = embedder.Texts;
        var second = await indexer.RunOnceAsync(CancellationToken.None);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.True(first.Embedded >= 1);
        Assert.Equal(1, first.Removed);
        Assert.Equal(title, vectors.Points[$"post:{created.Id}"].Payload["title"]);
        Assert.False(vectors.Points.ContainsKey("post:999999"));
        Assert.Equal(0, second.Embedded);
        Assert.Equal(embedded, embedder.Texts);
    }
}
