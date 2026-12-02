using System.Diagnostics;
using System.Text.Json;
using Caligo.Contracts;
using Caligo.Contracts.Events;
using Caligo.Posts.Infrastructure.Messaging;

namespace Caligo.Api.Usage;

public static class ActivityKinds
{
    public const string SignIn = "sign-in";
    public const string SignUp = "sign-up";
    public const string Post = "post";
    public const string Comment = "comment";
    public const string Rating = "rating";
    public const string CollectionAdd = "collection-add";
    public const string Share = "share";
    public const string MusicRequest = "music-request";
    public const string MusicPublish = "music-publish";
    public const string MusicRemove = "music-remove";
    public const string Search = "search";
    public const string AiQuestion = "ai-question";
}

public interface IActivityRecorder
{
    void Record(string kind, string? userId, string? subject = null);
}

public class KafkaActivityRecorder : IActivityRecorder
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IKafkaProducer _producer;
    private readonly ILogger<KafkaActivityRecorder> _logger;

    public KafkaActivityRecorder(IKafkaProducer producer, ILogger<KafkaActivityRecorder> logger)
    {
        _producer = producer;
        _logger = logger;
    }

    public void Record(string kind, string? userId, string? subject = null)
    {
        var happened = new SiteActivityEvent { Kind = kind, UserId = userId, Subject = subject };

        try
        {
            _producer.Produce(new KafkaMessage(
                Topics.SiteActivity,
                happened.PartitionKey,
                JsonSerializer.Serialize(happened, Json),
                happened.EventType,
                happened.SchemaVersion,
                Activity.Current?.Id));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not record {Kind} activity.", kind);
        }
    }
}

public class NullActivityRecorder : IActivityRecorder
{
    public void Record(string kind, string? userId, string? subject = null)
    {
    }
}
