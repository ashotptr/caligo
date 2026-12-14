using Caligo.Catalog.Application.Music;
using Xunit;

namespace Caligo.Catalog.UnitTests;

public class MusicArtistsTests
{
    private static readonly string Joined = MusicArtists.Separator;

    [Fact]
    public void JoinedNames_AreSplitIntoRealArtists()
    {
        Assert.Equal(
            new[] { "Elton John", "Dua Lipa", "PNAU" },
            MusicArtists.Split($"Elton John{Joined}Dua Lipa{Joined}PNAU"));
    }

    [Theory]
    [InlineData("Earth, Wind & Fire")]
    [InlineData("Crosby, Stills, Nash & Young")]
    [InlineData("Black Country, New Road")]
    public void NamesThatReallyHaveAComma_StayWhole(string name)
    {
        Assert.Equal(new[] { name }, MusicArtists.Split(name));
    }

    [Fact]
    public void RepeatedAndEmptyParts_AreDropped()
    {
        Assert.Equal(new[] { "Sia" }, MusicArtists.Split($" Sia {Joined}sia{Joined} "));
    }

    [Theory]
    [InlineData("Cast")]
    [InlineData("Various Artists")]
    [InlineData("Original Broadway Cast")]
    [InlineData("Original Broadway Cast of Hamilton")]
    [InlineData("The Cast of Glee")]
    [InlineData("Soundtrack")]
    public void GenericCredits_AreFlagged(string name)
    {
        Assert.True(MusicArtists.IsGeneric(name));
    }

    [Theory]
    [InlineData("Lady Gaga")]
    [InlineData("Castle Rat")]
    [InlineData("Johnny Cash")]
    public void RealNames_AreNotFlagged(string name)
    {
        Assert.False(MusicArtists.IsGeneric(name));
    }

    [Fact]
    public void FeaturedNames_ComeWholeAndInParts()
    {
        Assert.Equal(
            new[] { "Earth, Wind & Fire", "Earth", "Wind", "Fire" },
            MusicArtists.Featured("September (feat. Earth, Wind & Fire)"));
        Assert.Equal(new[] { "David Bowie" }, MusicArtists.Featured("Under Pressure [ft. David Bowie]"));
        Assert.Empty(MusicArtists.Featured("Featuring Nobody"));
    }
}
