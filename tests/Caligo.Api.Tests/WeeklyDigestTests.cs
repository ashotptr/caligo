using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Caligo.Api.Digest;
using Caligo.Api.MachineLearning;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Posts.Application.Posts;
using Caligo.Posts.Infrastructure.Identity;
using Xunit;

namespace Caligo.Api.Tests;

public class WeeklyDigestTests : IClassFixture<SqliteApiFactory>
{
    private static readonly TimeZoneInfo Yerevan = TimeZoneInfo.CreateCustomTimeZone("Yerevan", TimeSpan.FromHours(4), "Yerevan", "Yerevan");

    private readonly SqliteApiFactory _factory;

    public WeeklyDigestTests(SqliteApiFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [InlineData("2026-12-07T05:00:00Z", "2026-11-30", "New on Caligo, 30 November to 6 December")]
    [InlineData("2026-12-07T04:59:00Z", "2026-11-23", "New on Caligo, 23 to 29 November")]
    [InlineData("2026-12-03T12:00:00Z", "2026-11-23", "New on Caligo, 23 to 29 November")]
    public void TheWeek_IsTheLastFullWeekBeforeMondayMorning(string now, string start, string title)
    {
        var week = DigestWeek.Latest(DateTimeOffset.Parse(now, CultureInfo.InvariantCulture), Yerevan, DayOfWeek.Monday, 9);

        Assert.Equal(start, week.Key);
        Assert.Equal(title, week.Title);
        Assert.Equal(DateOnly.Parse(start, CultureInfo.InvariantCulture).ToDateTime(TimeOnly.MinValue).AddHours(-4), week.FromUtc);
        Assert.Equal(week.FromUtc.AddDays(7), week.ToUtc);
    }

    [Fact]
    public void TheText_ListsTheMusicAndTheNews_WithSafeLinksOnly()
    {
        var text = DigestText.Write(
            new[]
            {
                new RecentRelease("album", 12, "AM", new[] { "Arctic Monkeys" }),
                new RecentRelease("single", 4, "Track_1 [Live]", new[] { "A", "B", "C" })
            },
            new[]
            {
                new ArtistNews(3, "Tour", "https://news.example.test/a(b)", "news.example.test", null),
                new ArtistNews(3, "Bad", "javascript:alert(1)", "x", null)
            });

        Assert.Equal(
            "These albums and singles came to Caligo this week.\n\n" +
            "- [AM](/thesaurarium/albums/12) by Arctic Monkeys\n" +
            "- [Track\\_1 \\[Live\\]](/thesaurarium/singles/4) by A, B and C\n\n" +
            "Also some news about artists you can find here.\n\n" +
            "- [Tour](https://news.example.test/a%28b%29) from news.example.test\n",
            text);
    }

    [Fact]
    public void AQuietWeek_GetsNoPost()
    {
        Assert.Null(DigestText.Write(Array.Empty<RecentRelease>(), new[] { new ArtistNews(1, "x", "ftp://x.test/a", "x", null) }));
        Assert.StartsWith("This album came", DigestText.Write(new[] { new RecentRelease("album", 1, "A", Array.Empty<string>()) }, Array.Empty<ArtistNews>()));
    }

    [Fact]
    public async Task TheWeeklyPost_WaitsAsADraftByCaligo_AndComesOnlyOnceAWeek()
    {
        using var factory = WithNews(out var news);
        var digest = factory.Services.GetRequiredService<WeeklyDigest>();

        var first = await digest.RunOnceAsync(CancellationToken.None);
        var again = await digest.RunOnceAsync(CancellationToken.None);

        Assert.NotNull(first?.PostId);
        Assert.Null(again);
        Assert.Contains("until=", news.Asked.Single());

        var (admin, _) = await Authenticated.ClientAsync(factory, "Admin");
        var post = await admin.GetFromJsonAsync<PostDetailDto>($"/api/BlogPosts/{first!.PostId}");
        var drafts = await admin.GetFromJsonAsync<JsonObject>("/api/BlogPosts?drafts=true");
        var everyone = await factory.CreateClient().GetFromJsonAsync<JsonObject>("/api/BlogPosts");

        Assert.Equal(PostStatuses.Draft, post!.Status);
        Assert.Equal("Caligo", post.AuthorName);
        Assert.StartsWith("New on Caligo, ", post.Title);
        Assert.Contains("- [Band announces a new tour](https://news.example.test/1) from news.example.test", post.Content);
        Assert.DoesNotContain("javascript", post.Content);
        Assert.Contains(drafts!["items"]!.AsArray(), item => (int)item!["id"]! == first.PostId);
        Assert.DoesNotContain(everyone!["items"]!.AsArray(), item => (int)item!["id"]! == first.PostId);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/BlogPosts/{first.PostId}")).StatusCode);
        Assert.Null(await digest.RunOnceAsync(CancellationToken.None));
    }

    [Fact]
    public async Task APersonAlreadyNamedLikeTheSiteAccount_NeverGetsTheWeeklyPost()
    {
        var name = $"site-{Guid.NewGuid():N}";
        using var factory = WithNews(out _, name);

        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

            Assert.True((await users.CreateAsync(new ApplicationUser { UserName = name, Email = $"{name}@example.test" }, "Str0ng!Passw0rd")).Succeeded);
        }

        Assert.Null(await factory.Services.GetRequiredService<WeeklyDigest>().RunOnceAsync(CancellationToken.None));

        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var person = await users.FindByNameAsync(name);

            Assert.Empty(await users.GetClaimsAsync(person!));
        }
    }

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> WithNews(out FakeNews news, string? author = null)
    {
        var handler = new FakeNews();

        news = handler;

        return _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MachineLearning:BaseUrl"] = "http://ml.test",
                ["Digest:Author"] = author ?? "Caligo"
            }));
            builder.ConfigureTestServices(services =>
                services.AddHttpClient<MachineLearningClient>().ConfigurePrimaryHttpMessageHandler(() => handler));
        });
    }

    private sealed class FakeNews : HttpMessageHandler
    {
        private const string Body = """
            [
              { "artistId": 3, "title": "Band announces a new tour", "link": "https://news.example.test/1", "source": "news.example.test", "publishedAt": null },
              { "artistId": 3, "title": "Bad link", "link": "javascript:alert(1)", "source": "x", "publishedAt": null }
            ]
            """;

        public List<string> Asked { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var news = request.RequestUri!.AbsolutePath.EndsWith("/news/recent", StringComparison.Ordinal);

            if (news)
            {
                Asked.Add(request.RequestUri.Query);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(news ? Body : "[]", Encoding.UTF8, "application/json")
            });
        }
    }
}
