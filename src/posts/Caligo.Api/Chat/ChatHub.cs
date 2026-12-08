using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.Options;

namespace Caligo.Api.Chat;

public sealed class ChatHub : BackgroundService
{
    public const int RoomLimit = 8;
    public const int HistoryLimit = 50;
    public const int MaxTextLength = 400;
    public const int MaxTextBytes = 1800;
    public const int GuestsPerAddress = 2;
    public const int NickTries = 5;

    public static readonly IReadOnlyList<string> RoomNames = ["hearth", "nobody", "symposium", "room101"];

    private readonly AngelicPool _pool;
    private readonly ChatOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<ChatHub> _logger;
    private readonly object _lock = new();
    private readonly Dictionary<string, Room> _rooms;
    private readonly Dictionary<Guid, ChatVisitor> _visitors = new();
    private readonly Dictionary<AngelicSession, ChatMember> _members = new();

    public ChatHub(AngelicPool pool, IOptions<ChatOptions> options, TimeProvider time, ILogger<ChatHub> logger)
    {
        _pool = pool;
        _options = options.Value;
        _time = time;
        _logger = logger;
        _rooms = RoomNames.ToDictionary(name => name, name => new Room(name), StringComparer.Ordinal);

        _pool.Stanza += OnStanzaAsync;
        _pool.Restored += OnRestoredAsync;
        _pool.Lost += OnLostAsync;
    }

    public bool Enabled => _pool.Enabled;

    public ChatStatus Status()
    {
        lock (_lock)
        {
            return StatusLocked();
        }
    }

    public bool Add(ChatVisitor visitor)
    {
        ChatStatus status;

        lock (_lock)
        {
            if (visitor.Guest)
            {
                var sameAddress = _visitors.Values.Count(other => other.Guest && other.Address == visitor.Address);

                if (sameAddress >= GuestsPerAddress)
                {
                    return false;
                }

                visitor.Name = ChatNames.Guest(_visitors.Values.Select(other => other.Name));
            }

            _visitors[visitor.Id] = visitor;
            status = StatusLocked();
        }

        visitor.Send(new { type = "welcome", name = visitor.Name, guest = visitor.Guest, avatar = visitor.Avatar });
        visitor.Send(new { type = "rooms", open = status.Open, rooms = status.Rooms });

        return true;
    }

    public async Task RemoveAsync(ChatVisitor visitor)
    {
        await LeaveAsync(visitor, "gone", CancellationToken.None);

        lock (_lock)
        {
            _visitors.Remove(visitor.Id);
        }
    }

    public void Touch(ChatVisitor visitor) => visitor.LastActive = _time.GetUtcNow();

    public async Task JoinAsync(ChatVisitor visitor, string? roomName, CancellationToken cancellationToken)
    {
        visitor.LastActive = _time.GetUtcNow();

        if (roomName is null || !_rooms.ContainsKey(roomName))
        {
            visitor.Send(new { type = "error", code = "bad" });
            return;
        }

        var current = visitor.Member;

        if (current is not null && current.Room == roomName && current.Ready)
        {
            SendJoined(current);
            return;
        }

        if (current is not null)
        {
            await LeaveAsync(visitor, "asked", cancellationToken);
        }

        ChatVisitor? elsewhere = null;

        lock (_lock)
        {
            if (visitor.UserId is not null)
            {
                elsewhere = _visitors.Values.FirstOrDefault(other =>
                    other.Id != visitor.Id && other.UserId == visitor.UserId && other.Member is not null);
            }
        }

        if (elsewhere is not null)
        {
            await LeaveAsync(elsewhere, "elsewhere", cancellationToken);
        }

        ChatMember member;

        lock (_lock)
        {
            var room = _rooms[roomName];

            if (!_pool.Open)
            {
                visitor.Send(new { type = "error", code = "closed" });
                return;
            }

            if (room.Members.Count >= RoomLimit)
            {
                visitor.Send(new { type = "error", code = "room_full" });
                return;
            }

            var session = _pool.Borrow();

            if (session is null)
            {
                visitor.Send(new { type = "error", code = "full" });
                return;
            }

            member = new ChatMember
            {
                Visitor = visitor,
                Room = roomName,
                Nick = ChatNames.Unique(visitor.Name, room.Members.Values.Select(other => other.Nick)),
                Session = session
            };

            room.Members[visitor.Id] = member;
            _members[session] = member;
            visitor.Member = member;
        }

        var outcome = await EnterAsync(member, cancellationToken);

        if (outcome != JoinOutcome.Joined)
        {
            lock (_lock)
            {
                _rooms[roomName].Members.Remove(visitor.Id);
                _members.Remove(member.Session);

                if (visitor.Member == member)
                {
                    visitor.Member = null;
                }
            }

            _pool.Return(member.Session, clean: false);
            visitor.Send(new { type = "error", code = "closed" });
            BroadcastRooms();

            return;
        }

        Arrived(member);
    }

    public async Task SayAsync(ChatVisitor visitor, string? text, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        var member = visitor.Member;

        visitor.LastActive = now;

        if (member is null || !member.Ready)
        {
            visitor.Send(new { type = "error", code = "not_in_room" });
            return;
        }

        var clean = Normalize(text);

        if (clean.Length == 0)
        {
            return;
        }

        if (new StringInfo(clean).LengthInTextElements > MaxTextLength ||
            Encoding.UTF8.GetByteCount(XmppText.Escape(clean)) > MaxTextBytes)
        {
            visitor.Send(new { type = "error", code = "too_long" });
            return;
        }

        if (!visitor.MaySay(now))
        {
            visitor.Send(new { type = "error", code = "slow_down" });
            return;
        }

        try
        {
            await member.Session.SayAsync(member.Room, "m" + Guid.NewGuid().ToString("N")[..16], clean, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            visitor.Send(new { type = "error", code = "closed" });
        }
    }

    public void ChangeAvatar(ChatVisitor visitor, string? avatar)
    {
        visitor.Avatar = ChatAvatars.Clean(avatar);
        visitor.LastActive = _time.GetUtcNow();

        var member = visitor.Member;

        if (member is { Ready: true })
        {
            Tell(member.Room, null, new { type = "presence", room = member.Room, nick = member.Nick, avatar = visitor.Avatar, here = true });
        }
    }

    public async Task LeaveAsync(ChatVisitor visitor, string reason, CancellationToken cancellationToken)
    {
        ChatMember? member;

        lock (_lock)
        {
            member = visitor.Member;

            if (member is null)
            {
                return;
            }

            visitor.Member = null;
            _rooms[member.Room].Members.Remove(visitor.Id);
            _members.Remove(member.Session);
        }

        visitor.Send(new { type = "left", room = member.Room, reason });

        if (member.Ready)
        {
            Tell(member.Room, null, new { type = "presence", room = member.Room, nick = member.Nick, avatar = visitor.Avatar, here = false });
        }

        BroadcastRooms();

        var clean = false;

        if (member.Ready && member.Session.Connected)
        {
            clean = await member.Session.LeaveAsync(member.Room, member.Nick, cancellationToken);
        }

        _pool.Return(member.Session, clean);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_pool.Enabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await SweepAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async Task SweepAsync(CancellationToken cancellationToken)
    {
        var cutoff = _time.GetUtcNow() - _options.IdleRelease;
        List<ChatVisitor> idle;

        lock (_lock)
        {
            idle = _visitors.Values.Where(visitor => visitor.Member is not null && visitor.LastActive < cutoff).ToList();
        }

        foreach (var visitor in idle)
        {
            await LeaveAsync(visitor, "idle", cancellationToken);
        }
    }

    private static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);

        foreach (var character in XmppText.Clean(text))
        {
            builder.Append(char.IsControl(character) ? ' ' : character);
        }

        return builder.ToString().Trim();
    }

    private async Task<JoinOutcome> EnterAsync(ChatMember member, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < NickTries; attempt++)
        {
            var outcome = await member.Session.JoinAsync(member.Room, member.Nick, cancellationToken);

            if (outcome != JoinOutcome.NickTaken)
            {
                return outcome;
            }

            lock (_lock)
            {
                var taken = _rooms[member.Room].Members.Values
                    .Where(other => other != member)
                    .Select(other => other.Nick)
                    .Append(member.Nick);

                member.Nick = ChatNames.Unique(member.Nick, taken);
            }
        }

        return JoinOutcome.NickTaken;
    }

    private void Arrived(ChatMember member)
    {
        lock (_lock)
        {
            if (member.Visitor.Member != member)
            {
                return;
            }

            member.Ready = true;
        }

        SendJoined(member);
        Tell(member.Room, member.Visitor.Id, new { type = "presence", room = member.Room, nick = member.Nick, avatar = member.Visitor.Avatar, here = true });
        BroadcastRooms();
    }

    private void SendJoined(ChatMember member)
    {
        List<ChatPerson> people;
        List<ChatLine> history;

        lock (_lock)
        {
            var room = _rooms[member.Room];

            people = room.Members.Values.Where(other => other.Ready)
                .Select(other => new ChatPerson(other.Nick, other.Visitor.Avatar))
                .ToList();
            history = room.History.ToList();
        }

        member.Visitor.Send(new { type = "joined", room = member.Room, nick = member.Nick, people, history });
    }

    private Task OnStanzaAsync(AngelicSession session, XElement stanza)
    {
        if (stanza.Name != XmppText.Client + "message" || stanza.Attribute("type")?.Value != "groupchat")
        {
            return Task.CompletedTask;
        }

        var body = stanza.Element(XmppText.Client + "body")?.Value;
        var (bare, nick) = XmppText.Split(stanza.Attribute("from")?.Value);

        if (body is null || nick is null)
        {
            return Task.CompletedTask;
        }

        ChatVisitor visitor;
        ChatLine line;
        string roomName;

        lock (_lock)
        {
            if (!_members.TryGetValue(session, out var member) || bare != session.RoomJid(member.Room))
            {
                return Task.CompletedTask;
            }

            var room = _rooms[member.Room];
            var id = stanza.Attribute("id")?.Value ?? Guid.NewGuid().ToString("N");

            if (!room.Lines.TryGetValue(id, out var known))
            {
                var avatar = room.Members.Values.FirstOrDefault(other => other.Nick == nick)?.Visitor.Avatar ?? string.Empty;

                known = new ChatLine(id, nick, avatar, body, _time.GetUtcNow());
                room.Lines[id] = known;
                room.History.AddLast(known);

                while (room.History.Count > HistoryLimit)
                {
                    room.Lines.Remove(room.History.First!.Value.Id);
                    room.History.RemoveFirst();
                }
            }

            visitor = member.Visitor;
            line = known;
            roomName = member.Room;
        }

        visitor.Send(new { type = "message", room = roomName, line.Id, line.Nick, line.Avatar, line.Text, line.At });

        return Task.CompletedTask;
    }

    private async Task OnRestoredAsync(AngelicSession session)
    {
        ChatMember? member;

        lock (_lock)
        {
            _members.TryGetValue(session, out member);
        }

        if (member is null)
        {
            _pool.Return(session, clean: true);
            return;
        }

        var outcome = await EnterAsync(member, CancellationToken.None);

        if (outcome == JoinOutcome.Joined)
        {
            Arrived(member);
            return;
        }

        _logger.LogInformation("A chat visitor could not get back into {Room}.", member.Room);
        await LeaveAsync(member.Visitor, "closed", CancellationToken.None);
    }

    private Task OnLostAsync()
    {
        List<ChatVisitor> waiting;
        ChatStatus status;

        lock (_lock)
        {
            foreach (var member in _members.Values)
            {
                member.Ready = false;
            }

            waiting = _members.Values.Select(member => member.Visitor).ToList();
            status = StatusLocked();
        }

        foreach (var visitor in waiting)
        {
            visitor.Send(new { type = "reconnecting" });
        }

        Broadcast(new { type = "rooms", open = status.Open, rooms = status.Rooms });

        return Task.CompletedTask;
    }

    private void BroadcastRooms()
    {
        ChatStatus status;

        lock (_lock)
        {
            status = StatusLocked();
        }

        Broadcast(new { type = "rooms", open = status.Open, rooms = status.Rooms });
    }

    private void Broadcast(object payload)
    {
        List<ChatVisitor> everyone;

        lock (_lock)
        {
            everyone = _visitors.Values.ToList();
        }

        foreach (var visitor in everyone)
        {
            visitor.Send(payload);
        }
    }

    private void Tell(string roomName, Guid? except, object payload)
    {
        List<ChatVisitor> listeners;

        lock (_lock)
        {
            listeners = _rooms[roomName].Members.Values
                .Where(member => member.Ready && member.Visitor.Id != except)
                .Select(member => member.Visitor)
                .ToList();
        }

        foreach (var visitor in listeners)
        {
            visitor.Send(payload);
        }
    }

    private ChatStatus StatusLocked() => new(
        _pool.Open,
        RoomNames.Select(name => new ChatRoomInfo(name, _rooms[name].Members.Count, RoomLimit)).ToList());

    private sealed class Room
    {
        public Room(string name)
        {
            Name = name;
        }

        public string Name { get; }

        public Dictionary<Guid, ChatMember> Members { get; } = new();

        public LinkedList<ChatLine> History { get; } = new();

        public Dictionary<string, ChatLine> Lines { get; } = new(StringComparer.Ordinal);
    }
}
