using System.Net;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Infrastructure.Music;
using Xunit;

namespace Caligo.Api.Tests;

public class DeezerCatalogTests
{
    private const string AlbumSearch = """
        {"data":[
          {"id":401340,"title":"Whatever People Say I Am","nb_tracks":13,"record_type":"album","artist":{"id":1182,"name":"Arctic Monkeys"}},
          {"id":6899610,"title":"AM","nb_tracks":12,"record_type":"album","artist":{"id":1182,"name":"Arctic Monkeys"}}]}
        """;

    private const string ArtistSearch = """
        {"data":[{"id":569,"name":"The Strokes"},{"id":1182,"name":"Arctic Monkeys"}]}
        """;

    private const string ArtistAlbums = """
        {"data":[
          {"id":1,"title":"The Car","release_date":"2022-10-21","record_type":"album"},
          {"id":2,"title":"Live Song","release_date":"2023-01-02","record_type":"ep"},
          {"id":"bad","title":"Broken"}]}
        """;

    [Fact]
    public async Task ASong_GivesItsAlbum_OnlyWhenTheArtistMatches()
    {
        const string trackSearch = """
            {"data":[
              {"id":1,"title":"Weird Fishes (Cover)","artist":{"id":9,"name":"Some Band"},"album":{"id":5,"title":"Covers"}},
              {"id":2,"title":"Weird Fishes/Arpeggi","artist":{"id":399,"name":"Radiohead"},"album":{"id":14880561,"title":"In Rainbows"}}]}
            """;
        var deezer = new FakeDeezer(path => path == "/search" ? trackSearch : null);
        var catalog = new DeezerCatalog(new HttpClient(deezer));

        var album = await catalog.FindSongAlbumAsync("radiohead", "Weird Fishes/Arpeggi");

        Assert.Equal(new SpotifyAlbum("14880561", "In Rainbows", "Radiohead", "https://www.deezer.com/album/14880561", null, 0, "album"), album);
        Assert.Contains("artist:\"radiohead\" track:\"Weird Fishes/Arpeggi\"", Uri.UnescapeDataString(deezer.Requests[0]));
        Assert.Null(await catalog.FindSongAlbumAsync("Thom Yorke", "Weird Fishes/Arpeggi"));
    }

    [Fact]
    public async Task AnAlbum_IsMatchedByTitleAndArtist_AndPointsToItsDeezerPage()
    {
        var deezer = new FakeDeezer(path => path.StartsWith("/search/album", StringComparison.Ordinal) ? AlbumSearch : null);

        var album = await new DeezerCatalog(new HttpClient(deezer)).FindAlbumAsync("arctic monkeys", "am");

        Assert.Equal(new SpotifyAlbum("6899610", "AM", "Arctic Monkeys", "https://www.deezer.com/album/6899610", null, 12, "album"), album);
        Assert.Contains("artist:\"arctic monkeys\" album:\"am\"", Uri.UnescapeDataString(deezer.Requests.Single()));
    }

    [Fact]
    public async Task AnArtist_MustMatchExactly_AndItsAlbumsKeepTheirDates()
    {
        var deezer = new FakeDeezer(path => path switch
        {
            _ when path.StartsWith("/search/artist", StringComparison.Ordinal) => ArtistSearch,
            "/artist/1182/albums" => ArtistAlbums,
            _ => null
        });
        var catalog = new DeezerCatalog(new HttpClient(deezer));

        var artist = await catalog.FindArtistAsync("Arctic Monkeys");
        var albums = await catalog.ArtistAlbumsAsync(artist!);

        Assert.Equal(new SpotifyArtist("1182", "Arctic Monkeys"), artist);
        Assert.Null(await catalog.FindArtistAsync("Arctic"));
        Assert.Equal(
            new[] { ("The Car", "2022-10-21", "album"), ("Live Song", "2023-01-02", "single") },
            albums.Select(album => (album.Name, album.ReleaseDate!, album.AlbumType)));
        Assert.Empty(await catalog.ArtistAlbumsAsync(new SpotifyArtist("../x", "Nope")));
    }

    [Fact]
    public async Task DeezerErrors_MeanWaitNothingOrRefused()
    {
        Assert.Null(await new DeezerCatalog(new HttpClient(new FakeDeezer(_ => """{"error":{"code":800}}"""))).FindAlbumAsync("a", "b"));

        await Assert.ThrowsAsync<MusicSourceBusyException>(() =>
            new DeezerCatalog(new HttpClient(new FakeDeezer(_ => """{"error":{"code":4}}"""))).FindArtistAsync("a"));
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            new DeezerCatalog(new HttpClient(new FakeDeezer(_ => """{"error":{"code":100}}"""))).FindArtistAsync("a"));
    }

    [Fact]
    public async Task AnAlbum_GivesItsDateAndGenres_InEnglish()
    {
        const string album = """
            {"id":302127,"title":"Discovery","release_date":"2001-03-07",
             "genres":{"data":[{"id":113,"name":"Dance"},{"id":106,"name":" Electro "},{"id":113,"name":"dance"},{"name":" "}]}}
            """;
        var deezer = new FakeDeezer(path => path switch
        {
            "/album/302127" => album,
            "/album/404" => """{"error":{"type":"DataException","message":"no data","code":800}}""",
            _ => null
        });
        var catalog = new DeezerCatalog(new HttpClient(deezer));

        var facts = await catalog.AlbumFactsAsync("302127");

        Assert.Equal(new DateOnly(2001, 3, 7), facts!.Released);
        Assert.Equal(new[] { "Dance", "Electro" }, facts.Genres);
        Assert.Equal("en", deezer.Languages.Single());
        Assert.Null(await catalog.AlbumFactsAsync("../302127"));
        Assert.Null(await catalog.AlbumFactsAsync("404"));
        Assert.Equal(2, deezer.Requests.Count);
    }

    [Fact]
    public async Task AnAlbumWithoutAUsableDate_StillGivesItsGenres()
    {
        var deezer = new FakeDeezer(_ => """{"id":1,"release_date":"0000-00-00","genres":{"data":[{"name":"Rock"}]}}""");

        var facts = await new DeezerCatalog(new HttpClient(deezer)).AlbumFactsAsync("1");

        Assert.Null(facts!.Released);
        Assert.Equal(new[] { "Rock" }, facts.Genres);
    }

    private sealed class FakeDeezer : HttpMessageHandler
    {
        private readonly Func<string, string?> _answer;

        public FakeDeezer(Func<string, string?> answer)
        {
            _answer = answer;
        }

        public List<string> Requests { get; } = [];

        public List<string> Languages { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add(request.RequestUri.PathAndQuery);
            Languages.Add(request.Headers.AcceptLanguage.ToString());

            var body = _answer(path);

            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
}
