using Caligo.Api.Catalog;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Caligo.Api.Tests;

public class SetArtistsCommandTests : IClassFixture<SqliteApiFactory>
{
    private readonly SqliteApiFactory _factory;

    public SetArtistsCommandTests(SqliteApiFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [InlineData("album")]
    [InlineData("album", "eight")]
    [InlineData("album", "8", "extra")]
    public async Task WrongArguments_GetTheUsage(params string[] rest)
    {
        using var scope = _factory.Services.CreateScope();

        var result = await MusicCommands.RunAsync(
            scope.ServiceProvider, new[] { MusicCommands.SetArtists }.Concat(rest).ToArray(), new StringReader("Lady Gaga"));

        Assert.False(result.Ok);
        Assert.Equal(MusicCommands.ArtistsUsage, result.Message);
    }
}
