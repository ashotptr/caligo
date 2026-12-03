using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;

namespace Caligo.Notifications.Host.Email;

public static class SmtpLogin
{
    public static async Task<SmtpClient> OpenAsync(SmtpOptions smtp, CancellationToken cancellationToken)
    {
        var client = new SmtpClient();

        try
        {
            await client.ConnectAsync(
                smtp.Host,
                smtp.Port,
                smtp.UseStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.None,
                cancellationToken);

            if (!string.IsNullOrWhiteSpace(smtp.Username))
            {
                await client.AuthenticateAsync(smtp.Username, smtp.Password, cancellationToken);
            }

            return client;
        }
        catch
        {
            client.Dispose();

            throw;
        }
    }
}

public class SmtpCheck
{
    public static readonly TimeSpan Fresh = TimeSpan.FromMinutes(30);

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    private readonly SmtpOptions _smtp;
    private readonly TimeProvider _time;
    private readonly ILogger<SmtpCheck> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Result? _last;

    public SmtpCheck(IOptions<SmtpOptions> smtp, TimeProvider time, ILogger<SmtpCheck> logger)
    {
        _smtp = smtp.Value;
        _time = time;
        _logger = logger;
    }

    public async Task<bool> WorksAsync(CancellationToken cancellationToken = default)
    {
        if (!_smtp.IsConfigured)
        {
            return false;
        }

        if (Known() is { } known)
        {
            return known;
        }

        await _gate.WaitAsync(cancellationToken);

        try
        {
            if (Known() is { } again)
            {
                return again;
            }

            var works = await LoginAsync();

            _last = new Result(works, _time.GetUtcNow());

            return works;
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool? Known() =>
        _last is { } last && _time.GetUtcNow() - last.CheckedAt < Fresh ? last.Works : null;

    private async Task<bool> LoginAsync()
    {
        using var limit = new CancellationTokenSource(Limit);

        try
        {
            using var client = await SmtpLogin.OpenAsync(_smtp, limit.Token);

            await client.DisconnectAsync(quit: true, limit.Token);

            return true;
        }
        catch (Exception exception)
        {
            _logger.LogWarning("Email can't be sent: {Reason}", exception.Message);

            return false;
        }
    }

    private sealed record Result(bool Works, DateTimeOffset CheckedAt);
}
