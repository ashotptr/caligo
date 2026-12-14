using Caligo.Catalog.Infrastructure.Engine;
using Xunit;

namespace Caligo.Api.Tests;

public class EngineLimitsTests
{
    [Theory]
    [InlineData(">> Queueing 100 tracks...", 100)]
    [InlineData("[3/64] Downloading: Song", 64)]
    public void BigAlbums_GetAMinutePerTrack(string line, int minutes) =>
        Assert.Equal(TimeSpan.FromMinutes(minutes), CaligoEngineClient.DownloadTime(line));

    [Theory]
    [InlineData("SUCCESS. Album ready at: band-record")]
    [InlineData(">> Queueing 0 tracks...")]
    public void OtherLines_KeepTheLimit(string line) =>
        Assert.Null(CaligoEngineClient.DownloadTime(line));
}
