using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Caligo.Analytics.Core.Usage;
using Caligo.Contracts;
using Caligo.Contracts.Events;

namespace Caligo.Analytics.Infrastructure.Messaging
{
    public class ActivityConsumer : BatchConsumer<ActivityRow>
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        private readonly IActivityStore _store;
        private readonly ILogger<ActivityConsumer> _logger;

        public ActivityConsumer(
            IServiceScopeFactory scopes,
            IOptions<AnalyticsOptions> options,
            IActivityStore store,
            ILogger<ActivityConsumer> logger)
            : base(scopes, options, logger)
        {
            _store = store;
            _logger = logger;
        }

        protected override string Topic => Topics.SiteActivity;

        protected override string GroupId => Options.ActivityGroup;

        protected override bool IsEnabled => base.IsEnabled && _store.IsConfigured;

        public static ActivityRow? Read(byte[] value)
        {
            var happened = JsonSerializer.Deserialize<SiteActivityEvent>(Encoding.UTF8.GetString(value), Json);

            if (happened is null || string.IsNullOrWhiteSpace(happened.Kind))
            {
                return null;
            }

            return new ActivityRow
            {
                EventId = happened.EventId.ToString(),
                Kind = happened.Kind,
                UserId = happened.UserId ?? string.Empty,
                Subject = happened.Subject ?? string.Empty,
                OccurredAt = happened.OccurredAt
            };
        }

        protected override ActivityRow? Parse(ConsumeResult<string, byte[]> result)
        {
            try
            {
                return Read(result.Message.Value);
            }
            catch (JsonException ex)
            {
                _logger.LogError(ex, "{Group} discarding unreadable message at {Offset}.", GroupId, result.TopicPartitionOffset);

                return null;
            }
        }

        protected override async Task<bool> HandleAsync(
            IServiceProvider services, ConsumedBatch<ActivityRow> batch, CancellationToken cancellationToken)
        {
            await _store.WriteAsync(batch.Items, batch.Id, cancellationToken);

            return true;
        }
    }
}
