using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Caligo.Api.Tests.Chat;

public sealed class ChatSocketTests : IAsyncLifetime
{
    private readonly FakeAngelic _server = new();
    private ChatFactory _factory = null!;

    public async Task InitializeAsync()
    {
        _factory = new ChatFactory(_server.Port);
        _ = _factory.Server;

        var deadline = DateTime.UtcNow.AddSeconds(15);

        while (_server.Bound < 2)
        {
            Assert.True(DateTime.UtcNow < deadline, "The chat sessions never opened.");
            await Task.Delay(50);
        }
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _server.DisposeAsync();
    }

    [Fact]
    public async Task ASignedInVisitor_ChatsUnderTheirSiteName()
    {
        var (client, _) = await Authenticated.ClientAsync(_factory);
        var token = client.DefaultRequestHeaders.Authorization!.Parameter;
        using var socket = await ConnectAsync();

        await SendAsync(socket, new { type = "hello", token, avatar = "set/03" });

        var welcome = await NextAsync(socket, "welcome");

        Assert.StartsWith("user-", welcome.GetProperty("name").GetString());
        Assert.False(welcome.GetProperty("guest").GetBoolean());
        Assert.Equal("set/03", welcome.GetProperty("avatar").GetString());

        await SendAsync(socket, new { type = "join", room = "hearth" });
        await NextAsync(socket, "joined");
        await SendAsync(socket, new { type = "say", text = "hello there" });

        var message = await NextAsync(socket, "message");

        Assert.Equal("hello there", message.GetProperty("text").GetString());
        Assert.Equal("set/03", message.GetProperty("avatar").GetString());
    }

    [Fact]
    public async Task AGuest_GetsAGuestName()
    {
        using var socket = await ConnectAsync();

        await SendAsync(socket, new { type = "hello" });

        var welcome = await NextAsync(socket, "welcome");

        Assert.Equal("Guest-1", welcome.GetProperty("name").GetString());
        Assert.True(welcome.GetProperty("guest").GetBoolean());
    }

    [Fact]
    public async Task ABadToken_IsToldToSignInAgain()
    {
        using var socket = await ConnectAsync();

        await SendAsync(socket, new { type = "hello", token = "not-a-token" });

        Assert.Equal("token", (await NextAsync(socket, "error")).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Status_ListsTheFourRooms()
    {
        var status = await _factory.CreateClient().GetFromJsonAsync<JsonElement>("/api/chat/status");

        Assert.True(status.GetProperty("open").GetBoolean());
        Assert.Equal(
            new[] { "hearth", "nobody", "symposium", "room101" },
            status.GetProperty("rooms").EnumerateArray().Select(room => room.GetProperty("name").GetString()));
    }

    [Fact]
    public async Task SavingAPicture_NeedsAKnownPicture()
    {
        var (client, _) = await Authenticated.ClientAsync(_factory);

        var bad = await client.PutAsJsonAsync("/api/chat/profile", new { avatar = "https://example.test/a.png" });
        var anonymous = await _factory.CreateClient().PutAsJsonAsync("/api/chat/profile", new { avatar = "set/02" });

        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    private async Task<WebSocket> ConnectAsync() =>
        await _factory.Server.CreateWebSocketClient().ConnectAsync(new Uri("ws://localhost/api/chat/socket"), CancellationToken.None);

    private static Task SendAsync(WebSocket socket, object payload) =>
        socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(payload), WebSocketMessageType.Text, true, CancellationToken.None);

    private static async Task<JsonElement> NextAsync(WebSocket socket, string type)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var buffer = new byte[16384];

        while (true)
        {
            var count = 0;
            WebSocketReceiveResult result;

            do
            {
                result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, count, buffer.Length - count), timeout.Token);
                count += result.Count;
            }
            while (!result.EndOfMessage);

            Assert.NotEqual(WebSocketMessageType.Close, result.MessageType);

            var element = JsonDocument.Parse(Encoding.UTF8.GetString(buffer, 0, count)).RootElement;

            if (element.GetProperty("type").GetString() == type)
            {
                return element;
            }
        }
    }

    private sealed class ChatFactory : SqliteApiFactory
    {
        private readonly int _port;

        public ChatFactory(int port)
        {
            _port = port;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Chat:Host"] = "127.0.0.1",
                    ["Chat:Port"] = _port.ToString(),
                    ["Chat:PoolSize"] = "2",
                    ["Chat:ResetPause"] = "00:00:00.200"
                });
            });
        }
    }
}
