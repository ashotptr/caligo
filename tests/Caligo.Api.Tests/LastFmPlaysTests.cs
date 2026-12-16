using System.Collections.Concurrent;
using System.Net;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Infrastructure.Music;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Caligo.Api.Tests;

public class LastFmPlaysTests : IClassFixture<SqliteApiFactory>
{
    private const string Key = "lastfm-test-key-0451";
    private const string Found = """{"track":{"name":"Glazing","playcount":"1234","listeners":56}}""";

    private readonly SqliteApiFactory _factory;

    public LastFmPlaysTests(SqliteApiFactory factory)
    {
        _factory = factory;
    }

    private static LastFmPlays Plays(FakeLastFm lastFm, string? key = Key) =>
        new(new HttpClient(lastFm), Options.Create(new LastFmOptions { ApiKey = key }));

    [Fact]
    public async Task ASong_GivesItsPlaysAndListeners()
    {
        var lastFm = new FakeLastFm(HttpStatusCode.OK, Found);

        Assert.Equal(new SongPlaysFound(1234, 56, "Last.fm"), await Plays(lastFm).PlaysAsync("Panchiko", "Glazing & Co"));

        var asked = lastFm.Requests.Single();
        Assert.StartsWith("https://ws.audioscrobbler.com/2.0/?method=track.getInfo&format=json&autocorrect=1&", asked);
        Assert.EndsWith("&artist=Panchiko&track=Glazing%20%26%20Co", asked);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task ASongLastFmDoesNotKnow_HasNoNumbers(HttpStatusCode status)
    {
        var lastFm = new FakeLastFm(status, """{"error":6,"message":"Track not found","links":[]}""");

        Assert.Null(await Plays(lastFm).PlaysAsync("Panchiko", "Zinc Spark"));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, """{"error":29,"message":"Rate limit exceeded"}""")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "<html>down</html>")]
    [InlineData(HttpStatusCode.TooManyRequests, "")]
    public async Task ABusyLastFm_MeansWait(HttpStatusCode status, string body)
    {
        await Assert.ThrowsAsync<MusicSourceBusyException>(() => Plays(new FakeLastFm(status, body)).PlaysAsync("a", "b"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, """{"error":10,"message":"Invalid API key"}""")]
    [InlineData(HttpStatusCode.Forbidden, """{"error":26,"message":"Suspended API key"}""")]
    [InlineData(HttpStatusCode.Forbidden, """{"error":33,"message":"Pro Required"}""")]
    public async Task ARefusedKey_WaitsADay_LikeNoKey(HttpStatusCode status, string body)
    {
        var busy = await Assert.ThrowsAsync<MusicSourceBusyException>(() => Plays(new FakeLastFm(status, body)).PlaysAsync("a", "b"));

        Assert.Equal(TimeSpan.FromDays(1), busy.RetryAfter);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, """{"error":13,"message":"Invalid method signature supplied"}""")]
    [InlineData(HttpStatusCode.BadRequest, "not json")]
    public async Task ARefusal_IsAnError(HttpStatusCode status, string body)
    {
        await Assert.ThrowsAsync<HttpRequestException>(() => Plays(new FakeLastFm(status, body)).PlaysAsync("a", "b"));
    }

    [Fact]
    public async Task OddNumbers_CountAsZero()
    {
        var lastFm = new FakeLastFm(HttpStatusCode.OK, """{"track":{"playcount":"-5","listeners":"many"}}""");

        Assert.Equal(new SongPlaysFound(0, 0, "Last.fm"), await Plays(lastFm).PlaysAsync("a", "b"));
    }

    [Fact]
    public async Task WithoutAKey_LastFmIsNeverAsked()
    {
        var lastFm = new FakeLastFm(HttpStatusCode.OK, Found);
        var plays = Plays(lastFm, "  ");

        Assert.False(plays.Ready);
        Assert.Null(await plays.PlaysAsync("a", "b"));
        Assert.Empty(lastFm.Requests);
    }

    [Fact]
    public async Task TheKey_NeverReachesTheLogs()
    {
        var logged = new ConcurrentQueue<string>();
        var lastFm = new FakeLastFm(HttpStatusCode.OK, Found);
        var deezer = new FakeLastFm(HttpStatusCode.OK, """{"data":[]}""");

        using var app = _factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddLogging(logging => logging.AddProvider(new Collected(logged)));
            services.Configure<LastFmOptions>(options => options.ApiKey = Key);
            services.AddHttpClient<LastFmPlays>().ConfigurePrimaryHttpMessageHandler(() => lastFm);
            services.AddHttpClient<IDeezerCatalog, DeezerCatalog>().ConfigurePrimaryHttpMessageHandler(() => deezer);
        }));
        using var scope = app.Services.CreateScope();

        var plays = await scope.ServiceProvider.GetRequiredService<ISongPlaysSource>().PlaysAsync("Panchiko", "Glazing");
        await scope.ServiceProvider.GetRequiredService<IDeezerCatalog>().FindArtistAsync("Panchiko");

        Assert.Equal(new SongPlaysFound(1234, 56, "Last.fm"), plays);
        Assert.Contains(Key, lastFm.Requests.Single());
        Assert.Contains(logged, line => line.Contains("api.deezer.com", StringComparison.Ordinal));
        Assert.DoesNotContain(logged, line => line.Contains(Key, StringComparison.Ordinal));
        Assert.DoesNotContain(logged, line => line.Contains("audioscrobbler", StringComparison.Ordinal));
    }

    private sealed class FakeLastFm : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly string _body;

        public FakeLastFm(HttpStatusCode status, string body)
        {
            _status = status;
            _body = body;
        }

        public ConcurrentQueue<string> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Enqueue(request.RequestUri!.AbsoluteUri);

            return Task.FromResult(new HttpResponseMessage(_status) { Content = new StringContent(_body) });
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
