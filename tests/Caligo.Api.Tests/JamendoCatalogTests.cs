using System.Net;
using Microsoft.Extensions.Options;
using Caligo.Catalog.Infrastructure.Music;
using Xunit;

namespace Caligo.Api.Tests;

public class JamendoCatalogTests
{
    private const string Albums = """
        {"headers":{"status":"success"},"results":[
          {"id":"96","name":"Rock My Reality","artist_name":"P.O.BOX","image":"http://usercontent.jamendo.com/96.jpg","releasedate":"2005-03-24","shareurl":"https://www.jamendo.com/album/96"},
          {"id":"983","name":"Rockin'","artist_name":"Eldorado","releasedate":"2006-02-06"}]}
        """;

    private const string AlbumTracks = """
        {"headers":{"status":"success"},"results":[
          {"id":"96","artist_name":"P.O.BOX","tracks":[
            {"id":"702","name":"Second","position":"2","audiodownload":"http://prod-1.storage.jamendo.com/download/track/702/mp32/","audiodownload_allowed":true,"license_ccurl":"http://creativecommons.org/licenses/by-sa/3.0/"},
            {"id":"701","name":"First","position":"1","audiodownload":"https://prod-1.storage.jamendo.com/download/track/701/mp32/","audiodownload_allowed":true,"license_ccurl":"http://creativecommons.org/licenses/by/3.0/"},
            {"id":"703","name":"Locked","position":"3","audiodownload":"https://prod-1.storage.jamendo.com/download/track/703/mp32/","audiodownload_allowed":false}]},
          {"id":"983","artist_name":"Eldorado","tracks":[]}]}
        """;

    [Fact]
    public async Task Search_ReadsEachAlbumsDownloadableSongs_FromAlbumsTracks()
    {
        var jamendo = new FakeJamendo();
        var catalog = new JamendoCatalog(new HttpClient(jamendo), Options.Create(new JamendoOptions { ClientId = "test" }));

        var albums = await catalog.SearchAsync("rock");

        Assert.Equal(new[] { "96", "983" }, albums.Select(album => album.Id));

        var songs = albums[0].Tracks;

        Assert.Equal(new[] { "First", "Second" }, songs.Select(song => song.Title));
        Assert.All(songs, song => Assert.Equal("P.O.BOX", song.Artist));
        Assert.Equal("https://prod-1.storage.jamendo.com/download/track/702/mp32/", songs[1].DownloadUrl);
        Assert.Equal("https://www.jamendo.com/track/701", songs[0].PageUrl);
        Assert.Equal("http://creativecommons.org/licenses/by/3.0/", songs[0].LicenceUrl);
        Assert.Empty(albums[1].Tracks);
        Assert.Contains(jamendo.Requests, request => request.StartsWith("/v3.0/albums/tracks/?id=96+983&"));
    }

    private sealed class FakeJamendo : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add(path + request.RequestUri.Query);

            var body = path.EndsWith("/albums/tracks/") ? AlbumTracks
                : path.EndsWith("/albums/") ? Albums
                : """{"results":[]}""";

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
}
