using System.Net;
using System.Net.Http.Json;
using Caligo.Api.Catalog;
using Caligo.Api.Dtos;
using Caligo.Api.MachineLearning;
using Caligo.Catalog.Domain.Music;
using Caligo.Posts.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Caligo.Api.Tests;

public class PeopleApiTests : IClassFixture<SqliteApiFactory>
{
    private static readonly string[] Admin = { "Admin" };
    private static readonly string[] Writer = { "Writer" };
    private static readonly string[] Reader = { "Reader" };

    private readonly SqliteApiFactory _factory;

    public PeopleApiTests(SqliteApiFactory factory)
    {
        _factory = factory;
    }

    private static Task<HttpResponseMessage> Ingest(HttpClient client) =>
        client.PostAsJsonAsync("/api/music/requests", new { Query = "OK Computer" });

    [Fact]
    public async Task AReader_CannotAddMusic()
    {
        var (reader, _) = await Authenticated.StoredAsync(_factory, Reader, Reader);

        Assert.Equal(HttpStatusCode.Forbidden, (await Ingest(reader)).StatusCode);
    }

    [Theory]
    [InlineData("Writer")]
    [InlineData("Admin")]
    public async Task WritersAndAdmins_GetPastTheMusicCheck(string role)
    {
        var (client, _) = await Authenticated.StoredAsync(_factory, new[] { role }, new[] { role });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Ingest(client)).StatusCode);
    }

    [Fact]
    public async Task ATokenThatStillSaysWriter_StopsWorkingOnceTheRoleIsGone()
    {
        var (demoted, _) = await Authenticated.StoredAsync(_factory, Reader, Writer);

        Assert.Equal(HttpStatusCode.Forbidden, (await Ingest(demoted)).StatusCode);
    }

    [Fact]
    public async Task OnlyAdmins_ReachTheRemovals()
    {
        var (writer, _) = await Authenticated.StoredAsync(_factory, Writer, Writer);
        var (admin, _) = await Authenticated.StoredAsync(_factory, Admin, Admin);

        foreach (var path in new[] { "/api/music/removals", "/api/music/pending", "/api/music/schedule", "/api/music/artists" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await writer.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await admin.GetAsync(path)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await writer.GetAsync("/api/music/requests")).StatusCode);
    }

    [Fact]
    public async Task OnlyWritersAndAdmins_MarkAnimeScores()
    {
        const string path = "/api/music/albums/10/anime";

        var (reader, _) = await Authenticated.StoredAsync(_factory, Reader, Reader);
        var (writer, _) = await Authenticated.StoredAsync(_factory, Writer, Writer);
        var (admin, _) = await Authenticated.StoredAsync(_factory, Admin, Admin);

        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().PutAsync(path, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsync(path, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await writer.PutAsync(path, null)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await admin.DeleteAsync(path)).StatusCode);
    }

    [Fact]
    public async Task OnlyWritersAndAdmins_WriteWhatASongIsAbout()
    {
        const string path = "/api/content/3/description";

        var (reader, _) = await Authenticated.StoredAsync(_factory, Reader, Reader);
        var (writer, _) = await Authenticated.StoredAsync(_factory, Writer, Writer);

        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().PutAsJsonAsync(path, new { description = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync(path, new { description = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await writer.PutAsJsonAsync(path, new { description = "x" })).StatusCode);
    }

    [Fact]
    public async Task SongNotes_AskGuestsToSignIn()
    {
        const string path = "/api/content/3/note";
        var guest = _factory.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.PutAsJsonAsync(path, new { note = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.DeleteAsync(path)).StatusCode);
    }

    [Fact]
    public async Task SuggestedMusic_IsForCurators()
    {
        var guest = _factory.CreateClient();
        var (reader, _) = await Authenticated.StoredAsync(_factory, Reader, Reader);
        var (writer, _) = await Authenticated.StoredAsync(_factory, Writer, Writer);

        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync("/api/music/suggestions")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.PostAsync("/api/music/suggestions/1/queue", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/music/suggestions")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync("/api/music/suggestions/1/queue", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync("/api/music/suggestions/1/dismiss", null)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await writer.GetAsync("/api/music/suggestions")).StatusCode);
    }

    [Fact]
    public async Task SongsToLove_AskGuestsToSignIn() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().GetAsync("/api/me/love")).StatusCode);

    [Fact]
    public void ASuggestion_IsQueuedByArtistAndTitle_WithinTheSearchLimit()
    {
        var shortOne = new MusicSuggestion(1, " Reze Arc ", "Kensuke Ushio", null, null, "Fans of Basalt");
        var longOne = new MusicSuggestion(2, new string('a', 600), "Kensuke Ushio", null, null, "Fans of Basalt");

        Assert.Equal("Kensuke Ushio - Reze Arc", MusicSuggestions.QueryFor(shortOne));
        Assert.Equal(MusicRequest.MaxQueryLength, MusicSuggestions.QueryFor(longOne).Length);
    }

    [Fact]
    public async Task AStaleAdminToken_CannotManageRoles()
    {
        var (demoted, _) = await Authenticated.StoredAsync(_factory, Reader, Admin);

        Assert.Equal(HttpStatusCode.Forbidden, (await demoted.GetAsync("/api/admin/users")).StatusCode);
    }

    [Fact]
    public async Task Guests_AreAskedToSignIn()
    {
        var response = await _factory.CreateClient().GetAsync("/api/admin/users");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AnAdmin_FindsSomeoneAndMakesThemAWriter()
    {
        var (admin, _) = await Authenticated.StoredAsync(_factory, Admin, Admin);
        var (_, person) = await Authenticated.StoredAsync(_factory, Reader, Reader);

        var page = await admin.GetFromJsonAsync<PeoplePageDto>($"/api/admin/users?search={person.UserName}");

        Assert.Equal("Reader", Assert.Single(page!.Items).Role);

        var response = await admin.PutAsJsonAsync($"/api/admin/users/{person.Id}/role", new { Role = "writer" });

        response.EnsureSuccessStatusCode();
        Assert.Equal("Writer", (await response.Content.ReadFromJsonAsync<PersonDto>())!.Role);

        using var scope = _factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        Assert.Equal(Writer, await users.GetRolesAsync((await users.FindByIdAsync(person.Id))!));
    }

    [Fact]
    public async Task NobodyChangesTheirOwnRole()
    {
        var (admin, me) = await Authenticated.StoredAsync(_factory, Admin, Admin);

        var response = await admin.PutAsJsonAsync($"/api/admin/users/{me.Id}/role", new { Role = "Reader" });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task AnUnknownRole_IsRejected()
    {
        var (admin, _) = await Authenticated.StoredAsync(_factory, Admin, Admin);
        var (_, person) = await Authenticated.StoredAsync(_factory, Reader, Reader);

        var response = await admin.PutAsJsonAsync($"/api/admin/users/{person.Id}/role", new { Role = "Owner" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task TheSetRoleCommand_NeverRemovesTheLastAdmin()
    {
        using var factory = new SqliteApiFactory();

        var (_, only) = await Authenticated.StoredAsync(factory, Admin, Admin);
        var (_, second) = await Authenticated.StoredAsync(factory, Reader, Reader);

        using var scope = factory.Services.CreateScope();

        var refused = await MusicCommands.RunAsync(scope.ServiceProvider, new[] { "set-role", only.UserName!, "Reader" });

        Assert.False(refused.Ok);
        Assert.Equal("There must be at least one admin.", refused.Message);

        var promoted = await MusicCommands.RunAsync(scope.ServiceProvider, new[] { "set-role", second.Email!, "Admin" });

        Assert.True(promoted.Ok, promoted.Message);

        var demoted = await MusicCommands.RunAsync(scope.ServiceProvider, new[] { "set-role", only.UserName!, "Reader" });

        Assert.True(demoted.Ok, demoted.Message);
        Assert.Equal($"{only.UserName} is now Reader.", demoted.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("someone")]
    public async Task TheSetRoleCommand_ExplainsItsArguments(string? name)
    {
        using var scope = _factory.Services.CreateScope();

        var args = name is null ? new[] { "set-role" } : new[] { "set-role", name };

        var result = await MusicCommands.RunAsync(scope.ServiceProvider, args);

        Assert.False(result.Ok);
        Assert.Equal(MusicCommands.Usage, result.Message);
    }
}
