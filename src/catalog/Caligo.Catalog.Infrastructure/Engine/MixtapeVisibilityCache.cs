using System.Collections.Concurrent;
using Caligo.Catalog.Application.Abstractions;

namespace Caligo.Catalog.Infrastructure.Engine
{
    public class MixtapeVisibilityCache
    {
        private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(5);
        private static readonly IReadOnlySet<string> Nothing = new HashSet<string>();

        private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Task<IReadOnlySet<string>?>> _running = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _published = new(StringComparer.Ordinal);
        private readonly TimeProvider _time;
        private int _version;

        public MixtapeVisibilityCache(TimeProvider time)
        {
            _time = time;
        }

        public bool Known => _entries.ContainsKey(string.Empty);

        public async Task<IReadOnlySet<string>> VisibleAsync(
            string? user, ICaligoEngine engine, CancellationToken cancellationToken = default)
        {
            if (_entries.TryGetValue(user ?? string.Empty, out var entry))
            {
                if (entry.Version != Volatile.Read(ref _version) || _time.GetUtcNow() - entry.At >= Fresh)
                {
                    _ = RefreshAsync(user, engine);
                }

                return entry.Folders;
            }

            var refresh = RefreshAsync(user, engine);

            if (_entries.TryGetValue(string.Empty, out var everyone))
            {
                return everyone.Folders;
            }

            return await refresh.WaitAsync(cancellationToken) ?? Nothing;
        }

        public Task<IReadOnlySet<string>?> RefreshAsync(string? user, ICaligoEngine engine)
        {
            var key = user ?? string.Empty;

            lock (_running)
            {
                if (_running.TryGetValue(key, out var running))
                {
                    return running;
                }

                var started = Task.Run(() => FetchAsync(key, user, engine));
                _running[key] = started;

                return started;
            }
        }

        public void Forget() => Interlocked.Increment(ref _version);

        public void Publish(string folder)
        {
            lock (_published)
            {
                _published[folder] = Interlocked.Increment(ref _version);

                foreach (var (key, entry) in _entries)
                {
                    _entries[key] = entry with { Folders = entry.Folders.Append(folder).ToHashSet(StringComparer.Ordinal) };
                }
            }
        }

        private async Task<IReadOnlySet<string>?> FetchAsync(string key, string? user, ICaligoEngine engine)
        {
            try
            {
                var version = Volatile.Read(ref _version);
                var fetched = await engine.VisibleMixtapeFoldersAsync(user);

                if (fetched is null)
                {
                    return null;
                }

                lock (_published)
                {
                    var since = _published.Where(published => published.Value > version).Select(published => published.Key);
                    var folders = fetched.Concat(since).ToHashSet(StringComparer.Ordinal);

                    _entries[key] = new Entry(folders, _time.GetUtcNow(), version);

                    return folders;
                }
            }
            finally
            {
                lock (_running)
                {
                    _running.Remove(key);
                }
            }
        }

        private sealed record Entry(IReadOnlySet<string> Folders, DateTimeOffset At, int Version);
    }
}
