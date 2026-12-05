using System.Threading.Channels;
using System.Xml.Linq;
using Microsoft.Extensions.Options;

namespace Caligo.Api.Chat;

public sealed class AngelicPool : BackgroundService
{
    private readonly ChatOptions _options;
    private readonly ILogger<AngelicPool> _logger;
    private readonly List<AngelicSession> _sessions = new();
    private readonly HashSet<AngelicSession> _borrowed = new();
    private readonly Stack<AngelicSession> _free = new();
    private readonly Channel<bool> _resets = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite
    });
    private readonly object _lock = new();

    public AngelicPool(IOptions<ChatOptions> options, ILoggerFactory loggers)
    {
        _options = options.Value;
        _logger = loggers.CreateLogger<AngelicPool>();

        if (!_options.Enabled)
        {
            return;
        }

        var sessionLogger = loggers.CreateLogger<AngelicSession>();

        for (var number = 1; number <= _options.Sessions; number++)
        {
            var session = new AngelicSession($"c{number:00}", _options, sessionLogger);

            session.Stanza += (source, stanza) => Stanza?.Invoke(source, stanza) ?? Task.CompletedTask;
            session.Dropped += _ => _resets.Writer.TryWrite(true);

            _sessions.Add(session);
        }
    }

    public event Func<AngelicSession, XElement, Task>? Stanza;

    public event Func<AngelicSession, Task>? Restored;

    public event Func<Task>? Lost;

    public bool Enabled => _options.Enabled;

    public bool Open
    {
        get
        {
            lock (_lock)
            {
                return _sessions.Any(session => session.Connected);
            }
        }
    }

    public AngelicSession? Borrow()
    {
        lock (_lock)
        {
            while (_free.Count > 0)
            {
                var session = _free.Pop();

                if (session.Connected)
                {
                    _borrowed.Add(session);

                    return session;
                }
            }

            return null;
        }
    }

    public void Return(AngelicSession session, bool clean)
    {
        lock (_lock)
        {
            if (_borrowed.Remove(session) && clean && session.Connected && !_free.Contains(session))
            {
                _free.Push(session);
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            return;
        }

        var pause = TimeSpan.FromSeconds(2);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await OpenAsync(stoppingToken);

                if (Open)
                {
                    pause = TimeSpan.FromSeconds(2);
                    await _resets.Reader.ReadAsync(stoppingToken);
                    _logger.LogWarning("A chat session dropped, so every chat session starts again.");
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogWarning("The chat sessions could not open: {Reason}", exception.Message);
            }

            await CloseAllAsync();

            if (Lost is { } lost)
            {
                await lost();
            }

            while (_resets.Reader.TryRead(out _))
            {
            }

            try
            {
                await Task.Delay(pause > _options.ResetPause ? pause : _options.ResetPause, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            pause = pause * 2 > _options.RetryMax ? _options.RetryMax : pause * 2;
        }

        await CloseAllAsync();
    }

    private async Task OpenAsync(CancellationToken cancellationToken)
    {
        List<AngelicSession> order;

        lock (_lock)
        {
            order = _sessions.Where(_borrowed.Contains).Concat(_sessions.Where(session => !_borrowed.Contains(session))).ToList();
        }

        var opened = 0;

        foreach (var session in order)
        {
            await session.ConnectAsync(cancellationToken);
            opened++;

            bool borrowed;

            lock (_lock)
            {
                borrowed = _borrowed.Contains(session);

                if (!borrowed)
                {
                    _free.Push(session);
                }
            }

            if (borrowed && Restored is { } restored)
            {
                await restored(session);
            }

            if (_resets.Reader.Count > 0)
            {
                return;
            }
        }

        _logger.LogInformation("The chat has {Count} sessions open.", opened);
    }

    private async Task CloseAllAsync()
    {
        lock (_lock)
        {
            _free.Clear();
        }

        foreach (var session in _sessions)
        {
            await session.CloseAsync();
        }
    }
}
