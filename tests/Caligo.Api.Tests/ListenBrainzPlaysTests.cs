using System.Collections.Concurrent;
using System.Net;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Infrastructure.Music;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Caligo.Api.Tests;

public class ListenBrainzPlaysTests : IClassFixture<SqliteApiFactory>
{
    private const string Recording = "70595637-9310-45f2-a266-58f8de4874a7";
    private const string Matched = $$"""[{"index":0,"artist_credit_name":"Panchiko","recording_name":"Glazing","recording_mbid":"{{Recording}}"}]""";
    private const string Counted = $$"""[{"recording_mbid":"{{Recording}}","total_listen_count":2885491,"total_user_count":231364}]""";

    private readonly SqliteApiFactory _factory;

    public ListenBrainzPlaysTests(SqliteApiFactory factory)
    {
        _factory = factory;
    }

    private static ListenBrainzPlays Plays(FakeListenBrainz listenBrainz) => new(new HttpClient(listenBrainz));

    [Fact]
    public async Task ASong_GivesItsListensAndListeners()
    {
        var listenBrainz = new FakeListenBrainz((HttpStatusCode.OK, Matched), (HttpStatusCode.OK, Counted));

        Assert.Equal(new SongPlaysFound(2885491, 231364, "ListenBrainz"), await Plays(listenBrainz).PlaysAsync("Panchiko", "Glazing & Co"));

        var asked = listenBrainz.Requests.ToArray();
        Assert.Equal(
            "GET https://labs.api.listenbrainz.org/acr-lookup/json?artist_credit_name=Panchiko&recording_name=Glazing%20%26%20Co ",
            asked[0]);
        Assert.Equal($$"""POST https://api.listenbrainz.org/1/popularity/recording {"recording_mbids":["{{Recording}}"]}""", asked[1]);
        Assert.NotNull(Assert.Single(listenBrainz.Lengths));
    }

    [Fact]
    public async Task ASongListenBrainzDoesNotKnow_HasNoNumbers_AndIsNotCounted()
    {
        var listenBrainz = new FakeListenBrainz((HttpStatusCode.OK, "[]"));

        Assert.Null(await Plays(listenBrainz).PlaysAsync("Panchiko", "Zinc Spark"));
        Assert.Single(listenBrainz.Requests);
    }

    [Fact]
    public async Task ARecordingNobodyPlayed_CountsAsZero()
    {
        var listenBrainz = new FakeListenBrainz(
            (HttpStatusCode.OK, Matched),
            (HttpStatusCode.OK, $$"""[{"recording_mbid":"{{Recording}}","total_listen_count":null,"total_user_count":null}]"""));

        Assert.Equal(new SongPlaysFound(0, 0, "ListenBrainz"), await Plays(listenBrainz).PlaysAsync("a", "b"));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.OK, HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.OK, HttpStatusCode.BadGateway)]
    public async Task ABusyListenBrainz_MeansWait(HttpStatusCode lookup, HttpStatusCode count)
    {
        var listenBrainz = new FakeListenBrainz((lookup, Matched), (count, Counted));

        await Assert.ThrowsAsync<MusicSourceBusyException>(() => Plays(listenBrainz).PlaysAsync("a", "b"));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "<html>gone</html>")]
    [InlineData(HttpStatusCode.OK, "not json")]
    public async Task ABrokenAnswer_IsAnError(HttpStatusCode status, string body)
    {
        await Assert.ThrowsAsync<HttpRequestException>(() => Plays(new FakeListenBrainz((status, body))).PlaysAsync("a", "b"));
    }

    [Fact]
    public async Task WithoutALastFmKey_ListenBrainzCounts_AndStaysOutOfTheLogs()
    {
        var logged = new ConcurrentQueue<string>();
        var listenBrainz = new FakeListenBrainz((HttpStatusCode.OK, Matched), (HttpStatusCode.OK, Counted));

        using var app = _factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddLogging(logging => logging.AddProvider(new Collected(logged)));
            services.Configure<LastFmOptions>(options => options.ApiKey = null);
            services.AddHttpClient<ListenBrainzPlays>().ConfigurePrimaryHttpMessageHandler(() => listenBrainz);
        }));
        using var scope = app.Services.CreateScope();
        var source = scope.ServiceProvider.GetRequiredService<ISongPlaysSource>();

        var plays = await source.PlaysAsync("Panchiko", "Glazing");

        Assert.IsType<ListenBrainzPlays>(source);
        Assert.Equal(new SongPlaysFound(2885491, 231364, "ListenBrainz"), plays);
        Assert.DoesNotContain(logged, line => line.Contains("listenbrainz.org", StringComparison.Ordinal));
    }

    private sealed class FakeListenBrainz : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode Status, string Body)> _answers;

        public FakeListenBrainz(params (HttpStatusCode Status, string Body)[] answers)
        {
            _answers = new Queue<(HttpStatusCode, string)>(answers);
        }

        public ConcurrentQueue<string> Requests { get; } = new();

        public ConcurrentQueue<long?> Lengths { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var length = request.Content?.Headers.ContentLength;
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Enqueue($"{request.Method} {request.RequestUri!.AbsoluteUri} {body}");

            if (request.Content is not null)
            {
                Lengths.Enqueue(length);
            }

            var (status, answer) = _answers.Dequeue();

            return new HttpResponseMessage(status) { Content = new StringContent(answer) };
        }
    }

    private sealed class Collected : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<string> _lines;

        public Collected(ConcurrentQueue<string> lines)
        {
            _lines = lines;
        }

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            _lines.Enqueue(state.ToString() ?? "");

            return null;
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            _lines.Enqueue(formatter(state, exception));
        }

        public void Dispose()
        {
        }
    }
}
