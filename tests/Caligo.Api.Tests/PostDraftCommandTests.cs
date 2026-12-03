using System.Net.Http.Json;
using Caligo.Api.Catalog;
using Caligo.Posts.Application.Posts;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Caligo.Api.Tests;

public class PostDraftCommandTests : IClassFixture<SqliteApiFactory>
{
    private static readonly string[] Writer = { "Writer" };

    private readonly SqliteApiFactory _factory;

    public PostDraftCommandTests(SqliteApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AWriter_GetsADraftFromTheText()
    {
        var (client, writer) = await Authenticated.StoredAsync(_factory, Writer, Writer);

        using var scope = _factory.Services.CreateScope();

        var result = await MusicCommands.RunAsync(
            scope.ServiceProvider,
            new[] { MusicCommands.PostDraft, writer.Email!, " Sharing a playlist " },
            new StringReader("\nYou can share a playlist now.\n\n"));

        Assert.True(result.Ok, result.Message);
        Assert.Matches(@"^Draft \d+ saved: Sharing a playlist$", result.Message);

        var id = int.Parse(result.Message.Split(' ')[1]);
        var post = await client.GetFromJsonAsync<PostDetailDto>($"/api/BlogPosts/{id}");
        var everyone = await _factory.CreateClient().GetAsync($"/api/BlogPosts/{id}");

        Assert.Equal(PostStatuses.Draft, post!.Status);
        Assert.Equal("You can share a playlist now.", post.Content);
        Assert.False(everyone.IsSuccessStatusCode);
    }

    [Fact]
    public async Task AnUnknownAccount_GetsNoDraft()
    {
        using var scope = _factory.Services.CreateScope();

        var result = await MusicCommands.RunAsync(
            scope.ServiceProvider,
            new[] { MusicCommands.PostDraft, $"nobody-{Guid.NewGuid():N}", "Title" },
            new StringReader("Text"));

        Assert.False(result.Ok);
        Assert.Equal("There's no such account.", result.Message);
    }

    [Theory]
    [InlineData(null, "Text")]
    [InlineData(" ", "Text")]
    [InlineData("Title", " \n ")]
    public async Task AMissingTitleOrText_ExplainsTheArguments(string? title, string text)
    {
        var (_, writer) = await Authenticated.StoredAsync(_factory, Writer, Writer);

        using var scope = _factory.Services.CreateScope();

        var args = title is null
            ? new[] { MusicCommands.PostDraft, writer.UserName! }
            : new[] { MusicCommands.PostDraft, writer.UserName!, title };

        var result = await MusicCommands.RunAsync(scope.ServiceProvider, args, new StringReader(text));

        Assert.False(result.Ok);
        Assert.Equal(MusicCommands.DraftUsage, result.Message);
    }
}
