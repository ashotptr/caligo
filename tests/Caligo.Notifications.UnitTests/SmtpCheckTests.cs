using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Caligo.Notifications.Host.Email;
using Xunit;

namespace Caligo.Notifications.UnitTests;

public class SmtpCheckTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));

    private SmtpCheck Check(SmtpOptions smtp) => new(Options.Create(smtp), _time, NullLogger<SmtpCheck>.Instance);

    [Fact]
    public async Task WithoutAMailServer_NoEmailCanGoOut()
    {
        Assert.False(await Check(new SmtpOptions()).WorksAsync());
    }

    [Fact]
    public async Task AServerThatLetsUsIn_Works_AndIsAskedAgainOnlyLater()
    {
        await using var server = new FakeSmtp(answers: true);
        var check = Check(new SmtpOptions { Host = "127.0.0.1", Port = server.Port });

        Assert.True(await check.WorksAsync());
        Assert.True(await check.WorksAsync());
        Assert.Equal(1, server.Visits);

        _time.Advance(SmtpCheck.Fresh);

        Assert.True(await check.WorksAsync());
        Assert.Equal(2, server.Visits);
    }

    [Fact]
    public async Task AServerThatHangsUp_DoesNotWork()
    {
        await using var server = new FakeSmtp(answers: false);

        Assert.False(await Check(new SmtpOptions { Host = "127.0.0.1", Port = server.Port }).WorksAsync());
        Assert.Equal(1, server.Visits);
    }

    private sealed class FakeSmtp : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _serving;
        private int _visits;

        public FakeSmtp(bool answers)
        {
            _listener.Start();
            _serving = ServeAsync(answers);
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public int Visits => Volatile.Read(ref _visits);

        private async Task ServeAsync(bool answers)
        {
            while (!_stop.IsCancellationRequested)
            {
                using var client = await _listener.AcceptTcpClientAsync(_stop.Token);

                Interlocked.Increment(ref _visits);

                if (!answers)
                {
                    continue;
                }

                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream);
                await using var writer = new StreamWriter(stream) { NewLine = "\r\n", AutoFlush = true };

                await writer.WriteLineAsync("220 test ready");

                while (await reader.ReadLineAsync(_stop.Token) is { } line)
                {
                    if (line.StartsWith("QUIT", StringComparison.OrdinalIgnoreCase))
                    {
                        await writer.WriteLineAsync("221 bye");

                        break;
                    }

                    await writer.WriteLineAsync("250 test");
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Stop();

            try
            {
                await _serving;
            }
            catch (OperationCanceledException)
            {
            }
            catch (SocketException)
            {
            }

            _stop.Dispose();
        }
    }
}
