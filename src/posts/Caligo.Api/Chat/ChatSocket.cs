using System.IdentityModel.Tokens.Jwt;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Caligo.Posts.Application.Abstractions;
using Caligo.Posts.Application.Posts;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Caligo.Api.Chat;

public static class ChatSocket
{
    public const string Path = "/api/chat/socket";
    public const int MaxMessageBytes = 4096;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly byte[] Ping = Encoding.UTF8.GetBytes("{\"type\":\"ping\"}");

    public static IEndpointRouteBuilder MapChatSocket(this IEndpointRouteBuilder app)
    {
        app.Map(Path, HandleAsync);

        return app;
    }

    private sealed record Incoming(string? Type, string? Token, string? Room, string? Text, string? Avatar);

    private sealed record Identity(string? UserId, string Name);

    private static async Task HandleAsync(HttpContext context)
    {
        var hub = context.RequestServices.GetRequiredService<ChatHub>();

        if (!hub.Enabled)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (!OriginAllowed(context))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var aborted = context.RequestAborted;

        Incoming? hello;

        using (var wait = CancellationTokenSource.CreateLinkedTokenSource(aborted))
        {
            wait.CancelAfter(TimeSpan.FromSeconds(15));

            try
            {
                hello = await ReceiveAsync(socket, wait.Token);
            }
            catch (Exception exception) when (exception is OperationCanceledException or WebSocketException or InvalidDataException)
            {
                hello = null;
            }
        }

        if (hello?.Type != "hello")
        {
            await CloseAsync(socket, WebSocketCloseStatus.PolicyViolation);
            return;
        }

        var identity = await IdentifyAsync(context, hello.Token);

        if (identity is null)
        {
            await SendAsync(socket, Encoding.UTF8.GetBytes("{\"type\":\"error\",\"code\":\"token\"}"), aborted);
            await CloseAsync(socket, WebSocketCloseStatus.NormalClosure);
            return;
        }

        var avatar = ChatAvatars.Clean(hello.Avatar);

        if (identity.UserId is not null)
        {
            var profiles = context.RequestServices.GetRequiredService<ChatProfiles>();
            var stored = await profiles.AvatarAsync(identity.UserId, aborted);

            if (!string.IsNullOrEmpty(stored))
            {
                avatar = ChatAvatars.Clean(stored);
            }
        }

        var time = context.RequestServices.GetRequiredService<TimeProvider>();
        var address = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var visitor = new ChatVisitor(identity.UserId, identity.Name, address, avatar, time.GetUtcNow());

        if (!hub.Add(visitor))
        {
            await SendAsync(socket, Encoding.UTF8.GetBytes("{\"type\":\"error\",\"code\":\"too_many\"}"), aborted);
            await CloseAsync(socket, WebSocketCloseStatus.PolicyViolation);
            return;
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(aborted);
        var sending = SendLoopAsync(socket, visitor, stop.Token);

        try
        {
            await ReceiveLoopAsync(socket, hub, visitor, stop.Token);
        }
        catch (Exception exception) when (exception is OperationCanceledException or WebSocketException or InvalidDataException)
        {
        }
        finally
        {
            await hub.RemoveAsync(visitor);
            visitor.Close();
            await stop.CancelAsync();
            await sending;
            await CloseAsync(socket, WebSocketCloseStatus.NormalClosure);
        }
    }

    private static async Task ReceiveLoopAsync(WebSocket socket, ChatHub hub, ChatVisitor visitor, CancellationToken cancellationToken)
    {
        while (socket.State == WebSocketState.Open && !visitor.Outbox.Completion.IsCompleted)
        {
            var message = await ReceiveAsync(socket, cancellationToken);

            if (message is null)
            {
                return;
            }

            switch (message.Type)
            {
                case "join":
                    await hub.JoinAsync(visitor, message.Room, cancellationToken);
                    break;
                case "say":
                    await hub.SayAsync(visitor, message.Text, cancellationToken);
                    break;
                case "leave":
                    await hub.LeaveAsync(visitor, "asked", cancellationToken);
                    break;
                case "avatar":
                    hub.ChangeAvatar(visitor, message.Avatar);
                    break;
                case "active":
                    hub.Touch(visitor);
                    break;
            }
        }
    }

    private static async Task SendLoopAsync(WebSocket socket, ChatVisitor visitor, CancellationToken cancellationToken)
    {
        var reader = visitor.Outbox;
        Task<bool>? waiting = null;

        try
        {
            while (!cancellationToken.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                waiting ??= reader.WaitToReadAsync(cancellationToken).AsTask();

                bool more;

                try
                {
                    more = await waiting.WaitAsync(TimeSpan.FromSeconds(25), cancellationToken);
                }
                catch (TimeoutException)
                {
                    await SendAsync(socket, Ping, cancellationToken);
                    continue;
                }

                waiting = null;

                if (!more)
                {
                    break;
                }

                while (reader.TryRead(out var json))
                {
                    await SendAsync(socket, Encoding.UTF8.GetBytes(json), cancellationToken);
                }
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or WebSocketException or ChannelClosedException)
        {
        }

        if (!cancellationToken.IsCancellationRequested)
        {
            await CloseAsync(socket, WebSocketCloseStatus.NormalClosure);
        }
    }

    private static async Task<Incoming?> ReceiveAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[MaxMessageBytes];
        var count = 0;

        while (true)
        {
            if (count == buffer.Length)
            {
                throw new InvalidDataException("A chat message is too large.");
            }

            var result = await socket.ReceiveAsync(buffer.AsMemory(count), cancellationToken);

            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            count += result.Count;

            if (!result.EndOfMessage)
            {
                continue;
            }

            if (result.MessageType != WebSocketMessageType.Text)
            {
                return new Incoming(null, null, null, null, null);
            }

            try
            {
                return JsonSerializer.Deserialize<Incoming>(buffer.AsSpan(0, count), Json) ?? new Incoming(null, null, null, null, null);
            }
            catch (JsonException)
            {
                return new Incoming(null, null, null, null, null);
            }
        }
    }

    private static async Task<Identity?> IdentifyAsync(HttpContext context, string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return new Identity(null, string.Empty);
        }

        var bearer = context.RequestServices.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme);

        ClaimsPrincipal principal;

        try
        {
            principal = new JwtSecurityTokenHandler().ValidateToken(token, bearer.TokenValidationParameters, out _);
        }
        catch (Exception exception) when (exception is SecurityTokenException or ArgumentException)
        {
            return null;
        }

        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);

        if (string.IsNullOrEmpty(userId))
        {
            return null;
        }

        var names = await context.RequestServices.GetRequiredService<IAuthorNames>()
            .GetAsync(new[] { userId }, context.RequestAborted);
        var shown = PostService.Shown(userId, principal.FindFirstValue(ClaimTypes.Name) ?? string.Empty, names);

        return new Identity(userId, ChatNames.Clean(shown) ?? "Listener");
    }

    private static bool OriginAllowed(HttpContext context)
    {
        var origin = context.Request.Headers.Origin.ToString();

        if (string.IsNullOrEmpty(origin))
        {
            return true;
        }

        var allowed = context.RequestServices.GetRequiredService<IConfiguration>().GetValue<string>("Cors:AllowedOrigins")
            ?? "http://localhost:5173";

        return allowed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(item => string.Equals(item, origin, StringComparison.OrdinalIgnoreCase));
    }

    private static Task SendAsync(WebSocket socket, byte[] bytes, CancellationToken cancellationToken) =>
        socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, cancellationToken);

    private static async Task CloseAsync(WebSocket socket, WebSocketCloseStatus status)
    {
        if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived))
        {
            return;
        }

        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await socket.CloseOutputAsync(status, null, limit.Token);
        }
        catch (Exception exception) when (exception is OperationCanceledException or WebSocketException)
        {
        }
    }
}
