using System.Text.Json;
using System.Threading.Channels;

namespace Caligo.Api.Chat;

public sealed record ChatLine(string Id, string Nick, string Avatar, string Text, DateTimeOffset At);

public sealed record ChatPerson(string Nick, string Avatar);

public sealed record ChatRoomInfo(string Name, int People, int Limit);

public sealed record ChatStatus(bool Open, IReadOnlyList<ChatRoomInfo> Rooms);

public sealed class ChatMember
{
    public required ChatVisitor Visitor { get; init; }

    public required string Room { get; init; }

    public required string Nick { get; set; }

    public required AngelicSession Session { get; init; }

    public bool Ready { get; set; }
}

public sealed class ChatVisitor
{
    public const int MessagesPerMinute = 20;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Channel<string> _outbox = Channel.CreateBounded<string>(new BoundedChannelOptions(256)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait
    });
    private readonly Queue<DateTimeOffset> _said = new();
    private DateTimeOffset _lastSaid = DateTimeOffset.MinValue;

    public ChatVisitor(string? userId, string name, string address, string avatar, DateTimeOffset now)
    {
        UserId = userId;
        Name = name;
        Address = address;
        Avatar = avatar;
        LastActive = now;
    }

    public Guid Id { get; } = Guid.NewGuid();

    public string? UserId { get; }

    public bool Guest => UserId is null;

    public string Name { get; set; }

    public string Address { get; }

    public string Avatar { get; set; }

    public DateTimeOffset LastActive { get; set; }

    public ChatMember? Member { get; set; }

    public ChannelReader<string> Outbox => _outbox.Reader;

    public void Send(object payload)
    {
        if (!_outbox.Writer.TryWrite(JsonSerializer.Serialize(payload, Json)))
        {
            _outbox.Writer.TryComplete();
        }
    }

    public void Close() => _outbox.Writer.TryComplete();

    public bool MaySay(DateTimeOffset now)
    {
        while (_said.Count > 0 && now - _said.Peek() >= TimeSpan.FromMinutes(1))
        {
            _said.Dequeue();
        }

        if (_said.Count >= MessagesPerMinute || now - _lastSaid < TimeSpan.FromSeconds(1))
        {
            return false;
        }

        _said.Enqueue(now);
        _lastSaid = now;

        return true;
    }
}
