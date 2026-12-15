using Caligo.Catalog.Application.Music;

namespace Caligo.Catalog.Infrastructure.Music
{
    public sealed class MusicImportMemory
    {
        private readonly object _gate = new();
        private readonly HashSet<LibraryRelease> _imported = new(ReferenceEqualityComparer.Instance);
        private HashSet<string> _present = new(StringComparer.Ordinal);

        public bool Lost(IReadOnlySet<string> present)
        {
            lock (_gate)
            {
                return !_present.All(present.Contains);
            }
        }

        public bool Knows(LibraryRelease release)
        {
            lock (_gate)
            {
                return _imported.Contains(release);
            }
        }

        public void Imported(LibraryRelease release)
        {
            lock (_gate)
            {
                _imported.Add(release);
            }
        }

        public void Finished(IReadOnlyList<LibraryRelease> releases, IReadOnlySet<string> present)
        {
            lock (_gate)
            {
                _imported.IntersectWith(releases);
                _present = new HashSet<string>(present, StringComparer.Ordinal);
            }
        }
    }
}
