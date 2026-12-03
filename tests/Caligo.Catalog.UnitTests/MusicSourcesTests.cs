using System.Net;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Music;
using Xunit;

namespace Caligo.Catalog.UnitTests;

public class MusicSourcesTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));
    private readonly Mock<ISpotifyCatalog> _spotify = new();
    private readonly Mock<IJamendoCatalog> _jamendo = new();
    private readonly Mock<IDeezerCatalog> _deezer = new();
    private readonly MusicSourceChecks _checks = new();

    private MusicSources Sources() => new(_spotify.Object, _jamendo.Object, _checks, _time, _deezer.Object);

    private void SpotifyAnswers(Exception? failure)
    {
        _spotify.SetupGet(spotify => spotify.IsConfigured).Returns(true);

        var setup = _spotify.Setup(spotify => spotify.FindArtistAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()));

        if (failure is null)
        {
            setup.ReturnsAsync(new SpotifyArtist("1", "Radiohead"));
        }
        else
        {
            setup.ThrowsAsync(failure);
        }
    }

    private void AskedSpotify(int times) =>
        _spotify.Verify(spotify => spotify.FindArtistAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(times));

    [Fact]
    public async Task ASpotifyThatRefuses_CountsAsNotWorking_UntilItIsAskedAgainLater()
    {
        SpotifyAnswers(new HttpRequestException("Forbidden", null, HttpStatusCode.Forbidden));

        Assert.False(await Sources().SpotifyWorksAsync());
        Assert.False(await Sources().SpotifyWorksAsync());
        AskedSpotify(1);

        SpotifyAnswers(null);
        _time.Advance(MusicSources.Fresh - TimeSpan.FromSeconds(1));

        Assert.False(await Sources().SpotifyWorksAsync());

        _time.Advance(TimeSpan.FromSeconds(1));

        Assert.True(await Sources().SpotifyWorksAsync());
        AskedSpotify(2);
    }

    [Fact]
    public async Task ABusySpotify_StillWorks_AndJamendoNeedsItsKey()
    {
        SpotifyAnswers(new MusicSourceBusyException("Spotify", TimeSpan.FromSeconds(30)));
        _jamendo.SetupGet(jamendo => jamendo.IsConfigured).Returns(true);

        Assert.Equal(new MusicSourcesDto(true, true, true), await Sources().CheckAsync());

        _jamendo.SetupGet(jamendo => jamendo.IsConfigured).Returns(false);

        Assert.Equal(new MusicSourcesDto(true, false, true), await Sources().CheckAsync());
    }

    [Fact]
    public async Task WithoutKeys_SpotifyIsNeverAsked()
    {
        Assert.False(await Sources().SpotifyWorksAsync());
        AskedSpotify(0);
    }

    [Fact]
    public async Task ADeezerThatFails_CountsAsNotWorking_UntilItIsAskedAgainLater()
    {
        _deezer.Setup(deezer => deezer.FindArtistAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
               .ThrowsAsync(new HttpRequestException("down"));

        Assert.False(await Sources().DeezerWorksAsync());
        Assert.False(await Sources().DeezerWorksAsync());

        _deezer.Setup(deezer => deezer.FindArtistAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
               .ReturnsAsync(new SpotifyArtist("1", "Radiohead"));
        _time.Advance(MusicSources.Fresh);

        Assert.True(await Sources().DeezerWorksAsync());
        _deezer.Verify(deezer => deezer.FindArtistAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }
}
