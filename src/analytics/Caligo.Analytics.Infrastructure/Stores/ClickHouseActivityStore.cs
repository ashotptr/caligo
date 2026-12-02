using ClickHouse.Client.ADO;
using ClickHouse.Client.Copy;
using ClickHouse.Client.Utility;
using Microsoft.Extensions.Options;
using Caligo.Analytics.Core.Usage;

namespace Caligo.Analytics.Infrastructure.Stores
{
    public class ClickHouseActivityStore : IActivityStore
    {
        private static readonly string[] Columns = { "event_id", "kind", "user_id", "subject", "occurred_at" };

        private readonly ClickHouseOptions _options;

        public ClickHouseActivityStore(IOptions<ClickHouseOptions> options)
        {
            _options = options.Value;
        }

        public bool IsConfigured => _options.Enabled;

        public async Task WriteAsync(IReadOnlyList<ActivityRow> rows, string batchId, CancellationToken cancellationToken = default)
        {
            if (rows.Count == 0)
            {
                return;
            }

            using var connection = Connect();

            connection.CustomSettings["insert_deduplication_token"] = batchId;

            using var bulk = new ClickHouseBulkCopy(connection)
            {
                DestinationTableName = "site_activity",
                ColumnNames = Columns,
                BatchSize = rows.Count,
                MaxDegreeOfParallelism = 1
            };

            await bulk.InitAsync();
            await bulk.WriteToServerAsync(
                rows.Select(row => new object[]
                {
                    Guid.TryParse(row.EventId, out var id) ? id : Guid.Empty,
                    row.Kind,
                    row.UserId,
                    row.Subject,
                    row.OccurredAt.Kind == DateTimeKind.Utc ? row.OccurredAt : DateTime.SpecifyKind(row.OccurredAt.ToUniversalTime(), DateTimeKind.Utc)
                }).ToList(),
                cancellationToken);
        }

        public async Task<ActivityReport> ReportAsync(int days, int latest, int people, CancellationToken cancellationToken = default)
        {
            var since = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(1 - days), DateTimeKind.Utc);

            using var connection = Connect();

            var daily = await ReadAsync(
                connection,
                """
                SELECT toDate(occurred_at) AS day, kind, count()
                FROM site_activity FINAL
                WHERE occurred_at >= {since:DateTime}
                GROUP BY day, kind
                ORDER BY day, kind
                """,
                since,
                null,
                reader => new ActivityCount(DateOnly.FromDateTime(reader.GetDateTime(0)), reader.GetString(1), Convert.ToInt64(reader.GetValue(2))),
                cancellationToken);

            var recent = await ReadAsync(
                connection,
                """
                SELECT occurred_at, kind, user_id, subject
                FROM site_activity FINAL
                WHERE occurred_at >= {since:DateTime}
                ORDER BY occurred_at DESC, event_id
                LIMIT {limit:UInt32}
                """,
                since,
                latest,
                reader => new ActivityItem(
                    DateTime.SpecifyKind(reader.GetDateTime(0), DateTimeKind.Utc), reader.GetString(1), reader.GetString(2), reader.GetString(3)),
                cancellationToken);

            var busiest = await ReadAsync(
                connection,
                """
                SELECT user_id, count() AS actions
                FROM site_activity FINAL
                WHERE occurred_at >= {since:DateTime} AND user_id != ''
                GROUP BY user_id
                ORDER BY actions DESC, user_id
                LIMIT {limit:UInt32}
                """,
                since,
                people,
                reader => new ActiveUser(reader.GetString(0), Convert.ToInt64(reader.GetValue(1))),
                cancellationToken);

            return new ActivityReport(daily, recent, busiest);
        }

        private static async Task<List<T>> ReadAsync<T>(
            ClickHouseConnection connection,
            string sql,
            DateTime since,
            int? limit,
            Func<System.Data.Common.DbDataReader, T> read,
            CancellationToken cancellationToken)
        {
            using var command = connection.CreateCommand();

            command.CommandText = sql;
            command.AddParameter("since", since);

            if (limit is { } count)
            {
                command.AddParameter("limit", (uint)Math.Max(count, 1));
            }

            using var reader = await command.ExecuteReaderAsync(cancellationToken);

            var rows = new List<T>();

            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(read(reader));
            }

            return rows;
        }

        private ClickHouseConnection Connect()
        {
            if (!_options.Enabled)
            {
                throw new InvalidOperationException("ConnectionStrings:ClickHouse is not configured.");
            }

            return new ClickHouseConnection(_options.ConnectionString);
        }
    }
}
