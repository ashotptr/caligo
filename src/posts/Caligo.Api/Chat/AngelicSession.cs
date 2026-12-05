using System.Collections.Concurrent;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Xml.Linq;

namespace Caligo.Api.Chat;

public enum JoinOutcome
{
    Joined,
    NickTaken,
    Failed
}

public sealed class AngelicSession : IAsyncDisposable
{
    private readonly ChatOptions _options;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly XmppFramer _framer = new();
    private readonly Queue<XmppFrame> _frames = new();
    private readonly byte[] _readBuffer = new byte[8192];
    private readonly ConcurrentDictionary<string, TaskCompletionSource<XElement>> _replies = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<XElement>> _presenceWaits = new(StringComparer.Ordinal);

    private TcpClient? _tcp;
    private Stream? _stream;
    private CancellationTokenSource? _life;
    private Task? _reader;
    private Task? _pinger;
    private int _counter;
    private int _dropped;

    public AngelicSession(string user, ChatOptions options, ILogger logger)
    {
        User = user;
        _options = options;
        _logger = logger;
    }

    public string User { get; }

    public string? Jid { get; private set; }

    public bool Connected { get; private set; }

    public event Func<AngelicSession, XElement, Task>? Stanza;

    public event Action<AngelicSession>? Dropped;

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        await CloseAsync();

        _framer.Reset();
        _frames.Clear();
        _replies.Clear();
        _presenceWaits.Clear();
        Interlocked.Exchange(ref _dropped, 0);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.ReplyTimeout * 3);

        var token = timeout.Token;

        try
        {
            _tcp = new TcpClient { NoDelay = true };
            await _tcp.ConnectAsync(_options.Host!, _options.Port, token);

            var network = _tcp.GetStream();
            _stream = network;

            await StartStreamAsync(token);
            var features = await ReadStanzaAsync(token);

            if (features.Element(XmppText.Tls + "starttls") is null)
            {
                throw new IOException("The chat server did not offer TLS.");
            }

            await WriteAsync("<starttls xmlns='urn:ietf:params:xml:ns:xmpp-tls'/>", token);

            var proceed = await ReadStanzaAsync(token);

            if (proceed.Name != XmppText.Tls + "proceed")
            {
                throw new IOException("The chat server refused TLS.");
            }

            var tls = new SslStream(network, leaveInnerStreamOpen: false);

            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = _options.Domain,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                RemoteCertificateValidationCallback = (_, _, _, _) => true
            }, token);

            _stream = tls;
            _framer.Reset();
            _frames.Clear();

            await StartStreamAsync(token);
            await ReadStanzaAsync(token);

            var name = Convert.ToBase64String(Encoding.UTF8.GetBytes("\0" + User));

            await WriteAsync($"<auth xmlns='urn:ietf:params:xml:ns:xmpp-sasl' mechanism='ANONYMOUS'>{name}</auth>", token);

            var auth = await ReadStanzaAsync(token);

            if (auth.Name != XmppText.Sasl + "success")
            {
                throw new IOException("The chat server refused the login.");
            }

            _framer.Reset();
            _frames.Clear();

            await StartStreamAsync(token);
            var bound = await ReadStanzaAsync(token);

            await WriteAsync("<iq type='set' id='bind'><bind xmlns='urn:ietf:params:xml:ns:xmpp-bind'/></iq>", token);

            var bind = await ReadReplyAsync("bind", token);

            Jid = bind.Descendants(XmppText.Bind + "jid").FirstOrDefault()?.Value
                ?? throw new IOException("The chat server gave no address.");

            if (bound.Element(XmppText.Session + "session") is not null)
            {
                await WriteAsync("<iq type='set' id='session'><session xmlns='urn:ietf:params:xml:ns:xmpp-session'/></iq>", token);
                await ReadReplyAsync("session", token);
            }

            await WriteAsync("<presence/>", token);
        }
        catch
        {
            await CloseAsync();
            throw;
        }

        Connected = true;
        _life = new CancellationTokenSource();
        _reader = Task.Run(() => ReadLoopAsync(_life.Token));
        _pinger = Task.Run(() => PingLoopAsync(_life.Token));
    }

    public async Task<JoinOutcome> JoinAsync(string room, string nick, CancellationToken cancellationToken)
    {
        var roomJid = RoomJid(room);
        var occupant = roomJid + "/" + nick;
        var wait = new TaskCompletionSource<XElement>(TaskCreationOptions.RunContinuationsAsynchronously);

        _presenceWaits[occupant] = wait;

        try
        {
            await WriteAsync(
                $"<presence to='{XmppText.Escape(occupant)}'><x xmlns='http://jabber.org/protocol/muc'/></presence>",
                cancellationToken);

            var reply = await wait.Task.WaitAsync(_options.ReplyTimeout, cancellationToken);

            if (reply.Attribute("type")?.Value == "error")
            {
                return reply.Descendants(XmppText.Stanzas + "conflict").Any() ? JoinOutcome.NickTaken : JoinOutcome.Failed;
            }

            if (HasStatus(reply, "201"))
            {
                await QueryAsync(
                    id => $"<iq type='set' to='{XmppText.Escape(roomJid)}' id='{id}'><query xmlns='http://jabber.org/protocol/muc#owner'><x xmlns='jabber:x:data' type='submit'/></query></iq>",
                    cancellationToken);
            }

            return JoinOutcome.Joined;
        }
        catch (Exception exception) when (exception is TimeoutException or IOException or ObjectDisposedException)
        {
            return JoinOutcome.Failed;
        }
        finally
        {
            _presenceWaits.TryRemove(occupant, out _);
        }
    }

    public async Task<bool> LeaveAsync(string room, string nick, CancellationToken cancellationToken)
    {
        var occupant = RoomJid(room) + "/" + nick;
        var wait = new TaskCompletionSource<XElement>(TaskCreationOptions.RunContinuationsAsynchronously);

        _presenceWaits[occupant] = wait;

        try
        {
            await WriteAsync($"<presence to='{XmppText.Escape(occupant)}' type='unavailable'/>", cancellationToken);
            var reply = await wait.Task.WaitAsync(_options.ReplyTimeout, cancellationToken);

            return reply.Attribute("type")?.Value == "unavailable";
        }
        catch (Exception exception) when (exception is TimeoutException or IOException or ObjectDisposedException)
        {
            _logger.LogInformation("Chat session {User} left {Room} without a reply.", User, room);

            return false;
        }
        finally
        {
            _presenceWaits.TryRemove(occupant, out _);
        }
    }

    public Task SayAsync(string room, string id, string text, CancellationToken cancellationToken) =>
        WriteAsync(
            $"<message to='{XmppText.Escape(RoomJid(room))}' type='groupchat' id='{XmppText.Escape(id)}'><body>{XmppText.Escape(text)}</body></message>",
            cancellationToken);

    public string RoomJid(string room) => room + "@" + _options.RoomService;

    public async Task CloseAsync()
    {
        Connected = false;
        Interlocked.Exchange(ref _dropped, 1);

        var life = _life;
        _life = null;

        if (life is not null)
        {
            await life.CancelAsync();
        }

        try
        {
            _stream?.Dispose();
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
        }

        _tcp?.Dispose();
        _stream = null;
        _tcp = null;

        foreach (var task in new[] { _reader, _pinger })
        {
            if (task is not null)
            {
                await task.ContinueWith(_ => { }, TaskScheduler.Default);
            }
        }

        _reader = null;
        _pinger = null;
        life?.Dispose();

        foreach (var reply in _replies.Values)
        {
            reply.TrySetException(new IOException("The chat session closed."));
        }

        foreach (var wait in _presenceWaits.Values)
        {
            wait.TrySetException(new IOException("The chat session closed."));
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync();
        _write.Dispose();
    }

    private static bool HasStatus(XElement presence, string code) =>
        presence.Descendants(XmppText.MucUser + "status").Any(status => status.Attribute("code")?.Value == code);

    private Task StartStreamAsync(CancellationToken cancellationToken) =>
        WriteAsync(
            $"<?xml version='1.0'?><stream:stream to='{XmppText.Escape(_options.Domain)}' xmlns='jabber:client' xmlns:stream='http://etherx.jabber.org/streams' version='1.0'>",
            cancellationToken);

    private async Task WriteAsync(string xml, CancellationToken cancellationToken)
    {
        var stream = _stream ?? throw new IOException("The chat session is closed.");
        var bytes = Encoding.UTF8.GetBytes(xml);

        await _write.WaitAsync(cancellationToken);

        try
        {
            await stream.WriteAsync(bytes, cancellationToken);
            await stream.FlushAsync(cancellationToken);
        }
        finally
        {
            _write.Release();
        }
    }

    private async Task<XElement> QueryAsync(Func<string, string> build, CancellationToken cancellationToken)
    {
        var id = "q" + Interlocked.Increment(ref _counter);
        var reply = new TaskCompletionSource<XElement>(TaskCreationOptions.RunContinuationsAsynchronously);

        _replies[id] = reply;

        try
        {
            await WriteAsync(build(id), cancellationToken);

            return await reply.Task.WaitAsync(_options.ReplyTimeout, cancellationToken);
        }
        finally
        {
            _replies.TryRemove(id, out _);
        }
    }

    private async Task<XElement> ReadReplyAsync(string id, CancellationToken cancellationToken)
    {
        while (true)
        {
            var stanza = await ReadStanzaAsync(cancellationToken);

            if (stanza.Name == XmppText.Client + "iq" && stanza.Attribute("id")?.Value == id)
            {
                if (stanza.Attribute("type")?.Value != "result")
                {
                    throw new IOException($"The chat server refused {id}.");
                }

                return stanza;
            }
        }
    }

    private async Task<XElement> ReadStanzaAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            while (_frames.Count == 0)
            {
                var stream = _stream ?? throw new IOException("The chat session is closed.");
                var read = await stream.ReadAsync(_readBuffer, cancellationToken);

                if (read == 0)
                {
                    throw new IOException("The chat server closed the connection.");
                }

                foreach (var frame in _framer.Push(_readBuffer.AsSpan(0, read)))
                {
                    _frames.Enqueue(frame);
                }
            }

            var next = _frames.Dequeue();

            if (next.Kind == XmppFrameKind.StreamStart)
            {
                continue;
            }

            if (next.Kind == XmppFrameKind.StreamEnd)
            {
                throw new IOException("The chat server ended the stream.");
            }

            XElement stanza;

            try
            {
                stanza = XmppText.Parse(next.Text);
            }
            catch (System.Xml.XmlException exception)
            {
                _logger.LogWarning(exception, "Chat session {User} skipped a stanza it could not read.", User);
                continue;
            }

            if (stanza.Name == XmppText.Streams + "error")
            {
                throw new IOException("The chat server ended the stream with an error.");
            }

            return stanza;
        }
    }

    private async Task ReadLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var stanza = await ReadStanzaAsync(cancellationToken);

                if (stanza.Name == XmppText.Client + "iq")
                {
                    var id = stanza.Attribute("id")?.Value;

                    if (id is not null && _replies.TryRemove(id, out var reply))
                    {
                        reply.TrySetResult(stanza);
                    }

                    continue;
                }

                if (stanza.Name == XmppText.Client + "presence")
                {
                    var from = stanza.Attribute("from")?.Value;

                    if (from is not null && _presenceWaits.TryGetValue(from, out var wait) &&
                        (stanza.Attribute("type")?.Value == "error" || HasStatus(stanza, "110")))
                    {
                        wait.TrySetResult(stanza);
                        continue;
                    }
                }

                var handler = Stanza;

                if (handler is null)
                {
                    continue;
                }

                try
                {
                    await handler(this, stanza);
                }
                catch (Exception exception)
                {
                    _logger.LogWarning(exception, "Chat session {User} could not hand on a stanza.", User);
                }
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Chat session {User} dropped: {Reason}", User, exception.Message);
            Drop();
        }
        catch
        {
        }
    }

    private async Task PingLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timer = new PeriodicTimer(_options.PingEvery);

            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                await QueryAsync(
                    id => $"<iq type='get' id='{id}' to='{XmppText.Escape(_options.Domain)}'><ping xmlns='urn:xmpp:ping'/></iq>",
                    cancellationToken);
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Chat session {User} stopped answering: {Reason}", User, exception.Message);
            Drop();
        }
        catch
        {
        }
    }

    private void Drop()
    {
        Connected = false;

        if (Interlocked.Exchange(ref _dropped, 1) == 0)
        {
            Dropped?.Invoke(this);
        }
    }
}
