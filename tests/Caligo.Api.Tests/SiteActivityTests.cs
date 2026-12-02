using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Caligo.Api.Usage;
using Caligo.Contracts;
using Caligo.Posts.Infrastructure.Messaging;
using Xunit;

namespace Caligo.Api.Tests;

public class SiteActivityTests : IClassFixture<SqliteApiFactory>
{
    private readonly SqliteApiFactory _factory;

    public SiteActivityTests(SqliteApiFactory factory)
    {
        _factory = factory;
    }

    private sealed class Recorder : IActivityRecorder
    {
        public List<(string Kind, string? User, string? Subject)> Seen { get; } = new();

        public void Record(string kind, string? userId, string? subject = null) => Seen.Add((kind, userId, subject));
    }

    private sealed class Producer : IKafkaProducer
    {
        public bool Broken { get; init; }

        public List<KafkaMessage> Sent { get; } = new();

        public Task ProduceAsync(KafkaMessage message, CancellationToken cancellationToken = default)
        {
            Produce(message);

            return Task.CompletedTask;
        }

        public void Produce(KafkaMessage message)
        {
            if (Broken)
            {
                throw new InvalidOperationException("Local queue full.");
            }

            Sent.Add(message);
        }
    }

    private static async Task<List<(string Kind, string? User, string? Subject)>> Run(
        RecordActivityAttribute filter, IActionResult? result, Exception? failure = null, string query = "")
    {
        var recorder = new Recorder();
        var http = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddSingleton<IActivityRecorder>(recorder).BuildServiceProvider(),
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "user-1") }, "test"))
        };

        http.Request.QueryString = new QueryString(query);

        var routes = new RouteData();
        routes.Values["id"] = 7;

        var action = new ActionContext(http, routes, new ActionDescriptor());
        var executing = new ActionExecutingContext(action, new List<IFilterMetadata>(), new Dictionary<string, object?>(), new object());

        await filter.OnActionExecutionAsync(executing, () => Task.FromResult(
            new ActionExecutedContext(action, new List<IFilterMetadata>(), new object()) { Result = result, Exception = failure }));

        return recorder.Seen;
    }

    [Fact]
    public async Task ASuccessfulAction_IsRecordedWithItsUserAndSubject()
    {
        var seen = await Run(new RecordActivityAttribute(ActivityKinds.Comment) { Subject = "id" }, new OkObjectResult(new { }));

        Assert.Equal(new[] { (ActivityKinds.Comment, (string?)"user-1", (string?)"7") }, seen);
    }

    [Fact]
    public async Task FailedActions_AreNotRecorded()
    {
        var filter = new RecordActivityAttribute(ActivityKinds.Comment) { Subject = "id" };

        Assert.Empty(await Run(filter, new NotFoundObjectResult("missing")));
        Assert.Empty(await Run(filter, new BadRequestResult()));
        Assert.Empty(await Run(filter, null, new InvalidOperationException("boom")));
    }

    [Fact]
    public async Task ASearch_CountsOnlyWhenSomethingWasTyped_AndKeepsNoText()
    {
        var filter = new RecordActivityAttribute(ActivityKinds.Search) { OnlyWithQuery = "query" };

        Assert.Empty(await Run(filter, new OkObjectResult(new { }), query: "?kind=song"));
        Assert.Equal(
            new[] { (ActivityKinds.Search, (string?)"user-1", (string?)null) },
            await Run(filter, new OkObjectResult(new { }), query: "?query=low+tide"));
    }

    [Fact]
    public void TheEvent_CarriesOnlyTheKindTheUserAndTheSubject()
    {
        var producer = new Producer();

        new KafkaActivityRecorder(producer, NullLogger<KafkaActivityRecorder>.Instance).Record(ActivityKinds.Share, "user-1", "7");

        var message = Assert.Single(producer.Sent);
        var body = JsonDocument.Parse(message.Payload).RootElement;
        var allowed = new[] { "eventId", "occurredAt", "schemaVersion", "eventType", "partitionKey", "kind", "userId", "subject" };

        Assert.Equal(Topics.SiteActivity, message.Topic);
        Assert.Equal("user-1", message.Key);
        Assert.Equal("share", body.GetProperty("kind").GetString());
        Assert.Equal("7", body.GetProperty("subject").GetString());
        Assert.All(body.EnumerateObject(), property => Assert.Contains(property.Name, allowed));
    }

    [Fact]
    public void ABrokenKafka_NeverBreaksTheAction()
    {
        var recorder = new KafkaActivityRecorder(new Producer { Broken = true }, NullLogger<KafkaActivityRecorder>.Instance);

        recorder.Record(ActivityKinds.SignIn, "user-1");
    }

    [Fact]
    public async Task SigningUpAndIn_AreRecordedForThatAccount()
    {
        var recorder = new Recorder();

        using var factory = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<IActivityRecorder>(recorder)));
        var client = factory.CreateClient();
        var name = $"listener{Guid.NewGuid():N}"[..20];

        (await client.PostAsJsonAsync("/api/account/register", new { username = name, email = $"{name}@example.test", password = "Str0ng!Passw0rd" }))
            .EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("/api/account/login", new { username = name, password = "Str0ng!Passw0rd" }))
            .EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("/api/account/login", new { username = name, password = "wrong" })).Dispose();

        Assert.Equal(new[] { ActivityKinds.SignUp, ActivityKinds.SignIn }, recorder.Seen.Select(seen => seen.Kind));
        Assert.Single(recorder.Seen.Select(seen => seen.User).Distinct());
        Assert.All(recorder.Seen, seen => Assert.False(string.IsNullOrEmpty(seen.User)));
    }

    [Fact]
    public async Task TheActivityPage_IsForAdministratorsOnly_AndSaysWhenAnalyticsIsOff()
    {
        var anonymous = await _factory.CreateClient().GetAsync("/api/admin/activity");
        var (reader, _) = await Authenticated.ClientAsync(_factory);
        var (admin, _) = await Authenticated.ClientAsync(_factory, "Admin");

        Assert.True(
            anonymous.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden,
            $"expected 401 or 403, got {(int)anonymous.StatusCode}");
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/admin/activity")).StatusCode);

        var report = await admin.GetFromJsonAsync<JsonElement>("/api/admin/activity?days=500");

        Assert.False(report.GetProperty("enabled").GetBoolean());
        Assert.Equal(SiteActivityReport.MaxDays, report.GetProperty("days").GetInt32());
        Assert.Empty(report.GetProperty("latest").EnumerateArray());
    }
}
