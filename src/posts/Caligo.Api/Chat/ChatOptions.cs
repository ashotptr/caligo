namespace Caligo.Api.Chat;

public class ChatOptions
{
    public const string SectionName = "Chat";

    public const int MostSessions = 12;

    public string? Host { get; set; }

    public int Port { get; set; } = 5222;

    public int PoolSize { get; set; } = 10;

    public string Domain { get; set; } = "angelic.local";

    public string RoomService { get; set; } = "conference.angelic.local";

    public TimeSpan PingEvery { get; set; } = TimeSpan.FromSeconds(60);

    public TimeSpan ReplyTimeout { get; set; } = TimeSpan.FromSeconds(20);

    public TimeSpan IdleRelease { get; set; } = TimeSpan.FromMinutes(30);

    public TimeSpan RetryMax { get; set; } = TimeSpan.FromMinutes(1);

    public TimeSpan ResetPause { get; set; } = TimeSpan.FromSeconds(2);

    public bool Enabled => !string.IsNullOrWhiteSpace(Host) && PoolSize > 0;

    public int Sessions => Math.Clamp(PoolSize, 1, MostSessions);
}
