using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Caligo.Api.Chat;

namespace Caligo.Api.Tests.Chat;

internal sealed class FakeAngelic : IAsyncDisposable
{
    private const string Domain = "angelic.local";
    private const string Rooms = "conference.angelic.local";
    private const string Header =
        "<?xml version='1.0'?><stream:stream from='angelic.local' id='1' version='1.0' xml:lang='en' xmlns='jabber:client' xmlns:stream='http://etherx.jabber.org/streams'>";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly X509Certificate2 _certificate = MakeCertificate();
    private readonly List<Connection> _connections = new();
    private readonly Dictionary<string, Dictionary<string, Connection>> _rooms = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _lock = new();
    private readonly Task _accepting;
    private int _resource;

    public FakeAngelic()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _accepting = AcceptLoopAsync();
    }

    public int Port { get; }

    public List<string> Payloads { get; } = new();

    public HashSet<string> StaleNicks { get; } = new(StringComparer.Ordinal);

    public int Kicks { get; private set; }

    public int Bound
    {
        get
        {
            lock (_lock)
            {
                return _connections.Count(connection => connection.User is not null);
            }
        }
    }

    public IReadOnlyList<string> Users
    {
        get
        {
            lock (_lock)
            {
                return _connections.Where(connection => connection.User is not null).Select(connection => connection.User!).ToList();
            }
        }
    }

    public IReadOnlyList<string> Nicks(string room)
    {
        lock (_lock)
        {
            return _rooms.TryGetValue(room, out var occupants) ? occupants.Keys.ToList() : [];
        }
    }

    public void DropOne()
    {
        Connection? victim;

        lock (_lock)
        {
            victim = _connections.FirstOrDefault(connection => connection.User is not null);
        }

        victim?.Client.Client.Close();
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();

        List<Connection> open;

        lock (_lock)
        {
            open = _connections.ToList();
        }

        foreach (var connection in open)
        {
            connection.Client.Dispose();
        }

        try
        {
            await _accepting;
        }
        catch (Exception exception) when (exception is ObjectDisposedException or SocketException or OperationCanceledException)
        {
        }

        _certificate.Dispose();
    }

    private static X509Certificate2 MakeCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=angelic.local", key, HashAlgorithmName.SHA256);
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

        return new X509Certificate2(made.Export(X509ContentType.Pfx));
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;

            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }

            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        var connection = new Connection(client);

        lock (_lock)
        {
            _connections.Add(connection);
        }

        var framer = new XmppFramer();
        var buffer = new byte[8192];
        var stage = 0;

        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var read = await connection.Stream.ReadAsync(buffer, _stop.Token);

                if (read == 0)
                {
                    break;
                }

                foreach (var frame in framer.Push(buffer.AsSpan(0, read)))
                {
                    if (frame.Kind == XmppFrameKind.StreamStart)
                    {
                        var features = stage switch
                        {
                            0 => "<stream:features><starttls xmlns='urn:ietf:params:xml:ns:xmpp-tls'><required/></starttls></stream:features>",
                            1 => "<stream:features><mechanisms xmlns='urn:ietf:params:xml:ns:xmpp-sasl'><mechanism>PLAIN</mechanism></mechanisms></stream:features>",
                            _ => "<stream:features><bind xmlns='urn:ietf:params:xml:ns:xmpp-bind'/><session xmlns='urn:ietf:params:xml:ns:xmpp-session'/></stream:features>"
                        };

                        await connection.WriteAsync(Header + features);
                        continue;
                    }

                    if (frame.Kind == XmppFrameKind.StreamEnd)
                    {
                        return;
                    }

                    var stanza = XmppText.Parse(frame.Text);
                    var name = stanza.Name.LocalName;

                    if (name == "starttls")
                    {
                        await connection.WriteAsync("<proceed xmlns='urn:ietf:params:xml:ns:xmpp-tls'/>");

                        var tls = new SslStream(connection.Stream);
                        await tls.AuthenticateAsServerAsync(_certificate, false, SslProtocols.Tls12 | SslProtocols.Tls13, false);

                        connection.Stream = tls;
                        framer.Reset();
                        stage = 1;
                        break;
                    }

                    if (name == "auth")
                    {
                        var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(stanza.Value));
                        var parts = decoded.Split('\0');

                        connection.Name = parts.Length > 1 && parts[1].Length > 0 ? parts[1] : "user";
                        await connection.WriteAsync("<success xmlns='urn:ietf:params:xml:ns:xmpp-sasl'/>");
                        framer.Reset();
                        stage = 2;
                        break;
                    }

                    await HandleAsync(connection, stanza.Name.LocalName, stanza, frame.Text);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or OperationCanceledException or SocketException or AuthenticationException)
        {
        }
        finally
        {
            await GoneAsync(connection);
            client.Dispose();
        }
    }

    private async Task HandleAsync(Connection connection, string name, System.Xml.Linq.XElement stanza, string raw)
    {
        var id = stanza.Attribute("id")?.Value ?? string.Empty;

        if (name == "iq")
        {
            if (stanza.Descendants().Any(element => element.Name.LocalName == "bind"))
            {
                await BindAsync(connection, id);
                return;
            }

            if (stanza.Descendants().Any(element => element.Name.LocalName == "ping"))
            {
                await connection.WriteAsync($"<iq type='error' from='{Domain}' to='{connection.Jid}' id='{id}'><error type='cancel' code='503'><service-unavailable xmlns='urn:ietf:params:xml:ns:xmpp-stanzas'/></error></iq>");
                return;
            }

            await connection.WriteAsync($"<iq type='result' id='{id}' to='{connection.Jid}'/>");
            return;
        }

        if (name == "presence")
        {
            var to = stanza.Attribute("to")?.Value;

            if (to is null)
            {
                return;
            }

            var (bare, nick) = XmppText.Split(to);
            var room = bare.Split('@')[0];

            if (stanza.Attribute("type")?.Value == "unavailable")
            {
                await LeaveAsync(connection, room, nick!);
            }
            else
            {
                await JoinAsync(connection, room, nick!);
            }

            return;
        }

        if (name == "message")
        {
            var (bare, _) = XmppText.Split(stanza.Attribute("to")?.Value);
            var room = bare.Split('@')[0];
            var start = raw.IndexOf('>') + 1;
            var payload = raw[start..raw.LastIndexOf("</message>", StringComparison.Ordinal)];

            List<(Connection Target, string Nick)> targets;
            string? sender;

            lock (_lock)
            {
                Payloads.Add(payload);

                if (!_rooms.TryGetValue(room, out var occupants))
                {
                    return;
                }

                sender = occupants.FirstOrDefault(pair => pair.Value == connection).Key;
                targets = occupants.Select(pair => (pair.Value, pair.Key)).ToList();
            }

            if (sender is null)
            {
                return;
            }

            foreach (var (target, _) in targets)
            {
                await target.WriteAsync($"<message from='{room}@{Rooms}/{sender}' to='{target.Bare}' type='groupchat' id='{id}'>{payload}</message>");
            }
        }
    }

    private async Task BindAsync(Connection connection, string id)
    {
        List<Connection> clashing;

        lock (_lock)
        {
            clashing = _connections.Where(other => other != connection && other.User == connection.Name).ToList();
            connection.User = connection.Name;
            connection.Jid = $"{connection.Name}@{Domain}/unikernel-{Interlocked.Increment(ref _resource)}";
        }

        foreach (var other in clashing)
        {
            Kicks++;
            await other.WriteAsync("<stream:error><conflict xmlns='urn:ietf:params:xml:ns:xmpp-stanzas'/></stream:error></stream:stream>");
            other.Client.Dispose();
        }

        await connection.WriteAsync($"<iq type='result' id='{id}'><bind xmlns='urn:ietf:params:xml:ns:xmpp-bind'><jid>{connection.Jid}</jid></bind></iq>");
    }

    private async Task JoinAsync(Connection connection, string room, string nick)
    {
        List<(Connection Target, string Nick)> others;
        bool created;
        bool refused;

        lock (_lock)
        {
            created = !_rooms.ContainsKey(room);

            var occupants = created ? _rooms[room] = new Dictionary<string, Connection>(StringComparer.Ordinal) : _rooms[room];

            refused = StaleNicks.Contains(nick) || occupants.ContainsKey(nick) || occupants.Count >= ChatHub.RoomLimit;

            others = occupants.Select(pair => (pair.Value, pair.Key)).ToList();

            if (!refused)
            {
                occupants[nick] = connection;
            }
        }

        if (refused)
        {
            await connection.WriteAsync($"<presence type='error' from='{room}@{Rooms}/{nick}' to='{connection.Jid}'><error type='cancel' code='409'><conflict xmlns='urn:ietf:params:xml:ns:xmpp-stanzas'/></error></presence>");
            return;
        }

        foreach (var (_, otherNick) in others)
        {
            await connection.WriteAsync($"<presence from='{room}@{Rooms}/{otherNick}' to='{connection.Jid}'><x xmlns='http://jabber.org/protocol/muc#user'><item affiliation='member' role='participant'/></x></presence>");
        }

        var status = created ? "<status code='110'/><status code='201'/>" : "<status code='110'/>";

        await connection.WriteAsync($"<presence from='{room}@{Rooms}/{nick}' to='{connection.Jid}'><x xmlns='http://jabber.org/protocol/muc#user'><item affiliation='member' role='participant'/>{status}</x></presence>");
        await connection.WriteAsync($"<message from='{room}@{Rooms}' to='{connection.Jid}' type='groupchat'><subject>unikernel {room}</subject></message>");

        foreach (var (other, _) in others)
        {
            await other.WriteAsync($"<presence from='{room}@{Rooms}/{nick}' to='{other.Bare}'><x xmlns='http://jabber.org/protocol/muc#user'><item affiliation='member' role='participant'/></x></presence>");
        }
    }

    private async Task LeaveAsync(Connection connection, string room, string nick)
    {
        List<Connection> others;

        lock (_lock)
        {
            if (!_rooms.TryGetValue(room, out var occupants) || !occupants.TryGetValue(nick, out var holder) || holder != connection)
            {
                return;
            }

            occupants.Remove(nick);
            others = occupants.Values.ToList();
        }

        await connection.WriteAsync($"<presence type='unavailable' from='{room}@{Rooms}/{nick}' to='{connection.Jid}'><x xmlns='http://jabber.org/protocol/muc#user'><item affiliation='member' role='none'/><status code='110'/></x></presence>");

        foreach (var other in others)
        {
            await other.WriteAsync($"<presence type='unavailable' from='{room}@{Rooms}/{nick}' to='{other.Bare}'><x xmlns='http://jabber.org/protocol/muc#user'><item affiliation='member' role='none'/></x></presence>");
        }
    }

    private async Task GoneAsync(Connection connection)
    {
        List<(string Room, string Nick)> held;

        lock (_lock)
        {
            _connections.Remove(connection);
            held = _rooms.SelectMany(room => room.Value.Where(pair => pair.Value == connection).Select(pair => (room.Key, pair.Key))).ToList();
        }

        foreach (var (room, nick) in held)
        {
            List<Connection> others;

            lock (_lock)
            {
                _rooms[room].Remove(nick);
                others = _rooms[room].Values.ToList();
            }

            foreach (var other in others)
            {
                await other.WriteAsync($"<presence type='unavailable' from='{room}@{Rooms}/{nick}' to='{other.Bare}'/>");
            }
        }
    }

    private sealed class Connection
    {
        private readonly SemaphoreSlim _write = new(1, 1);

        public Connection(TcpClient client)
        {
            Client = client;
            Stream = client.GetStream();
        }

        public TcpClient Client { get; }

        public Stream Stream { get; set; }

        public string Name { get; set; } = "user";

        public string? User { get; set; }

        public string Jid { get; set; } = string.Empty;

        public string Bare => XmppText.Split(Jid).Bare;

        public async Task WriteAsync(string xml)
        {
            await _write.WaitAsync();

            try
            {
                await Stream.WriteAsync(Encoding.UTF8.GetBytes(xml));
                await Stream.FlushAsync();
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException)
            {
            }
            finally
            {
                _write.Release();
            }
        }
    }
}
