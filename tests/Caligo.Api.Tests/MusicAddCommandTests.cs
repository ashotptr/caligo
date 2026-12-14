using Caligo.Api.Catalog;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Caligo.Api.Tests;

public class MusicAddCommandTests : IClassFixture<SqliteApiFactory>
{
    private readonly SqliteApiFactory _factory;

    public MusicAddCommandTests(SqliteApiFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [InlineData(MusicCommands.AddUsage, "ann", "levon")]
    [InlineData("There's no such account.", "nobody-here")]
    public async Task AList_NeedsOneKnownPerson(string expected, params string[] rest)
    {
        using var scope = _factory.Services.CreateScope();

        var result = await MusicCommands.RunAsync(
            scope.ServiceProvider, new[] { MusicCommands.Add }.Concat(rest).ToArray(), new StringReader("Radiohead - OK Computer"));

        Assert.False(result.Ok);
        Assert.Equal(expected, result.Message);
    }
}
