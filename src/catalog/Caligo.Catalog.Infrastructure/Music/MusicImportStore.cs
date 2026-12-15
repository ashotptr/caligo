using Microsoft.EntityFrameworkCore;
using Caligo.Catalog.Application.Music;
using Caligo.Catalog.Domain.Contents;
using Caligo.Catalog.Domain.Music;
using Caligo.Catalog.Infrastructure.Persistence;

namespace Caligo.Catalog.Infrastructure.Music
{
    public class MusicImportStore : IMusicImportStore
    {
        public const string UnknownLabel = "Unknown label";

        private const float OneSecond = 1f / 60;

        private readonly StreamingDbContext _db;
        private readonly MusicImportMemory _memory;

        public MusicImportStore(StreamingDbContext db, MusicImportMemory? memory = null)
        {
            _db = db;
            _memory = memory ?? new MusicImportMemory();
        }

        public async Task<MusicImportResult> ImportAsync(MusicLibrary library, CancellationToken cancellationToken = default)
        {
            var counts = new Counts();

            var present = library.Releases
                .SelectMany(release => release.Tracks.Select(track => track.AudioUri))
                .Concat(library.Releases.Select(release => release.CoverUri).OfType<string>())
                .ToHashSet(StringComparer.Ordinal);

            var everything = _memory.Lost(present);

            foreach (var release in library.Releases)
            {
                if (!everything && _memory.Knows(release))
                {
                    counts.Existing += release.Tracks.Count;

                    continue;
                }

                await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);

                await ImportReleaseAsync(release, present, counts, cancellationToken);

                await transaction.CommitAsync(cancellationToken);

                _db.ChangeTracker.Clear();
                _memory.Imported(release);
            }

            _memory.Finished(library.Releases, present);

            return new MusicImportResult(
                library.Releases.Count,
                library.Releases.Sum(r => r.Tracks.Count),
                counts.Artists,
                counts.Albums,
                counts.Singles,
                counts.Songs,
                counts.Existing,
                library.Problems,
                counts.Lengths);
        }

        private async Task ImportReleaseAsync(
            LibraryRelease release, IReadOnlySet<string> present, Counts counts, CancellationToken cancellationToken)
        {
            var artists = await ArtistsAsync(release.Artist, counts, cancellationToken);
            var artist = artists[0];

            var releaseDate = release.Tracks.Min(t => t.ReleaseDate);
            var numbers = TrackNumbers(release.Tracks);

            Album? album = null;
            SingleRelease? single = null;

            if (release.IsSingle)
            {
                single = await SingleAsync(release, artists, releaseDate, present, counts, cancellationToken);
            }
            else
            {
                album = await AlbumAsync(release, artists, releaseDate, present, counts, cancellationToken);
            }

            for (var index = 0; index < release.Tracks.Count; index++)
            {
                var track = release.Tracks[index];
                var title = Content.FitTitle(track.Title);

                var existing = await ExistingSongAsync(track.AudioUri, title, artist.ArtistId, cancellationToken);

                if (existing is { } found)
                {
                    counts.Existing++;

                    var moved = Gone(found.AudioUri, track.AudioUri, present);

                    if (moved)
                    {
                        await _db.Songs
                            .Where(s => s.SongId == found.SongId)
                            .ExecuteUpdateAsync(set => set.SetProperty(s => s.AudioUri, track.AudioUri), cancellationToken);
                    }

                    if ((moved || found.AudioUri == track.AudioUri) &&
                        Math.Abs(found.Duration - track.DurationMinutes) >= OneSecond)
                    {
                        await _db.Contents
                            .Where(c => c.ContentId == found.ContentId)
                            .ExecuteUpdateAsync(set => set.SetProperty(c => c.Duration, track.DurationMinutes), cancellationToken);

                        counts.Lengths++;
                    }

                    if (WasCut(found.Title, title))
                    {
                        await _db.Contents
                            .Where(c => c.ContentId == found.ContentId)
                            .ExecuteUpdateAsync(set => set.SetProperty(c => c.Title, title), cancellationToken);
                    }

                    await LinkAsync(found.SongId, album, single, numbers[index], cancellationToken);

                    if (track.Licence is { } licence)
                    {
                        await SaveLicenceAsync(found.ContentId, licence, cancellationToken);
                    }

                    continue;
                }

                var content = new Content
                {
                    Title = title,
                    Duration = track.DurationMinutes,
                    ReleaseDate = track.ReleaseDate ?? releaseDate ?? track.AddedOn,
                    ProductionCompanyId = await LabelAsync(track.Label, cancellationToken),
                    AverageRating = 0
                };

                _db.Contents.Add(content);

                await _db.SaveChangesAsync(cancellationToken);

                var song = new Song { ContentId = content.ContentId, AudioUri = track.AudioUri };

                _db.Songs.Add(song);

                await _db.SaveChangesAsync(cancellationToken);

                foreach (var credited in artists)
                {
                    _db.SongArtists.Add(new SongArtist
                    {
                        SongId = song.SongId,
                        ArtistId = credited.ArtistId,
                        Role = SongArtist.PrimaryRole
                    });
                }

                foreach (var featuredId in await FeaturedAsync(title, artists, cancellationToken))
                {
                    _db.SongArtists.Add(new SongArtist
                    {
                        SongId = song.SongId,
                        ArtistId = featuredId,
                        Role = SongArtist.FeaturedRole
                    });
                }

                foreach (var genreId in await GenresAsync(track.Genres, cancellationToken))
                {
                    _db.ContentGenres.Add(new ContentGenre { ContentId = content.ContentId, GenreId = genreId });
                }

                await _db.SaveChangesAsync(cancellationToken);
                await LinkAsync(song.SongId, album, single, numbers[index], cancellationToken);

                if (track.Licence is { } trackLicence)
                {
                    await SaveLicenceAsync(content.ContentId, trackLicence, cancellationToken);
                }

                counts.Songs++;
            }
        }

        private static IReadOnlyList<int> TrackNumbers(IReadOnlyList<LibraryTrack> tracks)
        {
            var tagged = tracks.Select(t => t.TrackNumber).ToList();

            return tagged.All(number => number is not null) && tagged.Distinct().Count() == tagged.Count
                ? tagged.Select(number => number!.Value).ToList()
                : Enumerable.Range(1, tracks.Count).ToList();
        }

        private async Task<IReadOnlyList<Artist>> ArtistsAsync(string name, Counts counts, CancellationToken cancellationToken)
        {
            var artists = new List<Artist>();

            foreach (var part in MusicArtists.Split(name))
            {
                var artist = await ArtistAsync(part, counts, cancellationToken);

                if (artists.All(a => a.ArtistId != artist.ArtistId))
                {
                    artists.Add(artist);
                }
            }

            return artists;
        }

        private async Task<IReadOnlyList<int>> FeaturedAsync(
            string title, IReadOnlyList<Artist> credited, CancellationToken cancellationToken)
        {
            var found = new List<int>();

            foreach (var name in MusicArtists.Featured(title))
            {
                if (await FindArtistAsync(Fit(name, Artist.MaxNameLength), cancellationToken) is { } artist &&
                    credited.All(a => a.ArtistId != artist.ArtistId) && !found.Contains(artist.ArtistId))
                {
                    found.Add(artist.ArtistId);
                }
            }

            return found;
        }

        private Task<Artist?> FindArtistAsync(string name, CancellationToken cancellationToken)
        {
            var pattern = ContentRows.EscapeLike(name);

            return _db.Artists
                .Where(a => EF.Functions.ILike(a.Name, pattern, "\\"))
                .OrderBy(a => a.ArtistId)
                .FirstOrDefaultAsync(cancellationToken);
        }

        private async Task<Artist> ArtistAsync(string name, Counts counts, CancellationToken cancellationToken)
        {
            var fitted = Fit(name, Artist.MaxNameLength);

            var artist = await FindArtistAsync(fitted, cancellationToken);

            if (artist is not null)
            {
                return artist;
            }

            artist = new Artist { Name = fitted };

            _db.Artists.Add(artist);

            await _db.SaveChangesAsync(cancellationToken);

            counts.Artists++;

            return artist;
        }

        private async Task SaveLicenceAsync(int contentId, TrackLicence licence, CancellationToken cancellationToken)
        {
            var row = await _db.MusicLicences.FirstOrDefaultAsync(l => l.ContentId == contentId, cancellationToken);

            if (row is null)
            {
                row = new MusicLicence { ContentId = contentId };
                _db.MusicLicences.Add(row);
            }
            else if (row.LicenceName == licence.Name && row.LicenceUrl == licence.Url && row.Attribution == licence.Attribution &&
                     row.SourceName == licence.SourceName && row.SourceUrl == licence.SourceUrl)
            {
                return;
            }

            row.LicenceName = licence.Name;
            row.LicenceUrl = licence.Url;
            row.Attribution = licence.Attribution;
            row.SourceName = licence.SourceName;
            row.SourceUrl = licence.SourceUrl;
            row.UpdatedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified);

            await _db.SaveChangesAsync(cancellationToken);
        }

        private static bool WasCut(string stored, string full) =>
            full.Length > stored.Length && full.StartsWith(stored, StringComparison.Ordinal);

        private static bool Gone(string? current, string? replacement, IReadOnlySet<string> present) =>
            replacement is not null && current != replacement &&
            (current is null || (current.StartsWith('/') && !present.Contains(current)));

        private async Task<Album> AlbumAsync(
            LibraryRelease release,
            IReadOnlyList<Artist> artists,
            DateOnly? releaseDate,
            IReadOnlySet<string> present,
            Counts counts,
            CancellationToken cancellationToken)
        {
            var title = Fit(release.Title, Album.MaxTitleLength);
            var pattern = ContentRows.EscapeLike(title);
            var primaryId = artists[0].ArtistId;

            var album = release.CoverUri is { } coverUri
                ? await _db.Albums.Where(a => a.CoverUri == coverUri).OrderBy(a => a.AlbumId).FirstOrDefaultAsync(cancellationToken)
                : null;

            album ??= await (
                from a in _db.Albums
                join link in _db.AlbumArtists on a.AlbumId equals link.AlbumId
                where link.ArtistId == primaryId && EF.Functions.ILike(a.Title, pattern, "\\")
                orderby a.AlbumId
                select a).FirstOrDefaultAsync(cancellationToken);

            if (album is not null)
            {
                if (Gone(album.CoverUri, release.CoverUri, present))
                {
                    album.CoverUri = release.CoverUri;

                    await _db.SaveChangesAsync(cancellationToken);
                }

                return album;
            }

            album = new Album { Title = title, ReleaseDate = releaseDate, CoverUri = release.CoverUri };

            _db.Albums.Add(album);

            await _db.SaveChangesAsync(cancellationToken);

            foreach (var credited in artists)
            {
                _db.AlbumArtists.Add(new AlbumArtist { AlbumId = album.AlbumId, ArtistId = credited.ArtistId });
            }

            await _db.SaveChangesAsync(cancellationToken);

            counts.Albums++;

            return album;
        }

        private async Task<SingleRelease> SingleAsync(
            LibraryRelease release,
            IReadOnlyList<Artist> artists,
            DateOnly? releaseDate,
            IReadOnlySet<string> present,
            Counts counts,
            CancellationToken cancellationToken)
        {
            var title = Fit(release.Title, SingleRelease.MaxTitleLength);
            var pattern = ContentRows.EscapeLike(title);
            var primaryId = artists[0].ArtistId;

            var single = release.CoverUri is { } coverUri
                ? await _db.Singles.Where(s => s.CoverUri == coverUri).OrderBy(s => s.SingleId).FirstOrDefaultAsync(cancellationToken)
                : null;

            single ??= await (
                from s in _db.Singles
                join link in _db.SingleArtists on s.SingleId equals link.SingleId
                where link.ArtistId == primaryId && EF.Functions.ILike(s.Title, pattern, "\\")
                orderby s.SingleId
                select s).FirstOrDefaultAsync(cancellationToken);

            if (single is not null)
            {
                if (Gone(single.CoverUri, release.CoverUri, present))
                {
                    single.CoverUri = release.CoverUri;

                    await _db.SaveChangesAsync(cancellationToken);
                }

                return single;
            }

            single = new SingleRelease { Title = title, ReleaseDate = releaseDate, CoverUri = release.CoverUri };

            _db.Singles.Add(single);

            await _db.SaveChangesAsync(cancellationToken);

            foreach (var credited in artists)
            {
                _db.SingleArtists.Add(new SingleArtist { SingleId = single.SingleId, ArtistId = credited.ArtistId });
            }

            await _db.SaveChangesAsync(cancellationToken);

            counts.Singles++;

            return single;
        }

        private async Task<(int SongId, int ContentId, string Title, string? AudioUri, float Duration)?> ExistingSongAsync(
            string audioUri, string title, int artistId, CancellationToken cancellationToken)
        {
            var byFile = await (
                from s in _db.Songs.AsNoTracking()
                join c in _db.Contents on s.ContentId equals c.ContentId
                where s.AudioUri == audioUri
                orderby s.SongId
                select new { s.SongId, s.ContentId, c.Title, c.Duration }).FirstOrDefaultAsync(cancellationToken);

            if (byFile is not null)
            {
                return (byFile.SongId, byFile.ContentId, byFile.Title, audioUri, byFile.Duration);
            }

            var pattern = ContentRows.EscapeLike(title);

            var byTitle = await (
                from s in _db.Songs.AsNoTracking()
                join c in _db.Contents on s.ContentId equals c.ContentId
                join link in _db.SongArtists on s.SongId equals link.SongId
                where link.ArtistId == artistId && EF.Functions.ILike(c.Title, pattern, "\\")
                orderby s.SongId
                select new { s.SongId, s.ContentId, c.Title, s.AudioUri, c.Duration }).FirstOrDefaultAsync(cancellationToken);

            return byTitle is null ? null : (byTitle.SongId, byTitle.ContentId, byTitle.Title, byTitle.AudioUri, byTitle.Duration);
        }

        private async Task LinkAsync(int songId, Album? album, SingleRelease? single, int trackNumber, CancellationToken cancellationToken)
        {
            if (album is not null &&
                !await _db.AlbumSongs.AnyAsync(l => l.AlbumId == album.AlbumId && l.SongId == songId, cancellationToken))
            {
                var taken = _db.AlbumSongs.Where(l => l.AlbumId == album.AlbumId).Select(l => l.TrackNumber);

                _db.AlbumSongs.Add(new AlbumSong
                {
                    AlbumId = album.AlbumId,
                    SongId = songId,
                    TrackNumber = await FreeNumberAsync(taken, trackNumber, cancellationToken)
                });
            }

            if (single is not null &&
                !await _db.SingleSongs.AnyAsync(l => l.SingleId == single.SingleId && l.SongId == songId, cancellationToken))
            {
                var taken = _db.SingleSongs.Where(l => l.SingleId == single.SingleId).Select(l => l.TrackNumber);

                _db.SingleSongs.Add(new SingleSong
                {
                    SingleId = single.SingleId,
                    SongId = songId,
                    TrackNumber = await FreeNumberAsync(taken, trackNumber, cancellationToken)
                });
            }

            await _db.SaveChangesAsync(cancellationToken);
        }

        private static async Task<int> FreeNumberAsync(IQueryable<int?> taken, int wanted, CancellationToken cancellationToken)
        {
            var numbers = await taken.Where(number => number != null).Select(number => number!.Value).ToListAsync(cancellationToken);

            return numbers.Contains(wanted) ? numbers.Max() + 1 : wanted;
        }

        private async Task<int> LabelAsync(string? label, CancellationToken cancellationToken)
        {
            var name = Fit(string.IsNullOrWhiteSpace(label) ? UnknownLabel : label, ProductionCompany.MaxNameLength);
            var pattern = ContentRows.EscapeLike(name);

            var existing = await _db.ProductionCompanies
                .Where(p => EF.Functions.ILike(p.Name, pattern, "\\"))
                .OrderBy(p => p.ProductionCompanyId)
                .Select(p => (int?)p.ProductionCompanyId)
                .FirstOrDefaultAsync(cancellationToken);

            if (existing is not null)
            {
                return existing.Value;
            }

            var company = new ProductionCompany { Name = name };

            _db.ProductionCompanies.Add(company);

            await _db.SaveChangesAsync(cancellationToken);

            return company.ProductionCompanyId;
        }

        private async Task<List<int>> GenresAsync(IReadOnlyList<string> names, CancellationToken cancellationToken)
        {
            var ids = new List<int>();

            foreach (var name in names)
            {
                var pattern = ContentRows.EscapeLike(name);

                var existing = await _db.Genres
                    .Where(g => EF.Functions.ILike(g.Name, pattern, "\\"))
                    .OrderBy(g => g.GenreId)
                    .Select(g => (int?)g.GenreId)
                    .FirstOrDefaultAsync(cancellationToken);

                if (existing is null)
                {
                    var genre = new Genre { Name = name };

                    _db.Genres.Add(genre);

                    await _db.SaveChangesAsync(cancellationToken);

                    existing = genre.GenreId;
                }

                if (!ids.Contains(existing.Value))
                {
                    ids.Add(existing.Value);
                }
            }

            return ids;
        }

        private static string Fit(string value, int maxLength)
        {
            var trimmed = value.Trim();

            return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
        }

        private sealed class Counts
        {
            public int Artists;
            public int Albums;
            public int Singles;
            public int Songs;
            public int Existing;
            public int Lengths;
        }
    }
}
