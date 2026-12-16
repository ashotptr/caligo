using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Contents;
using Caligo.Catalog.Domain.Contents;
using Caligo.Catalog.Domain.Music;
using Caligo.Catalog.Domain.Users;
using Caligo.SharedKernel;

namespace Caligo.Catalog.Infrastructure.Persistence
{
    public class CatalogReader : ICatalogReader
    {
        private const string UnknownArtist = "Unknown";
        private const int MomentTextLength = 200;

        private readonly StreamingDbContext _db;
        private readonly ICatalogViewer _viewer;

        public CatalogReader(StreamingDbContext db, ICatalogViewer viewer)
        {
            _db = db;
            _viewer = viewer;
        }

        public async Task<PagedResult<ContentSummaryDto>> GetContentPageAsync(
            string? kind, int? genreId, string? search, ContentCursor? cursor, int limit,
            CancellationToken cancellationToken = default)
        {
            var query = _db.Rows();
            var hidden = (await _viewer.HiddenAsync(cancellationToken)).ContentIds;

            if (hidden.Count > 0)
            {
                query = query.Where(r => !hidden.Contains(r.ContentId));
            }

            query = OfKind(query, kind);

            if (genreId is { } genre)
            {
                query = query.Where(r => _db.ContentGenres.Any(g => g.ContentId == r.ContentId && g.GenreId == genre));
            }

            if (search is not null)
            {
                var pattern = "%" + ContentRows.EscapeLike(search) + "%";

                query = query.Where(r => EF.Functions.ILike(r.Title, pattern, "\\"));
            }

            if (cursor is { } from)
            {
                query = query.Where(r =>
                    r.ReleaseDate < from.ReleaseDate ||
                    (r.ReleaseDate == from.ReleaseDate && r.ContentId < from.ContentId));
            }

            var rows = await query
                .OrderByDescending(r => r.ReleaseDate)
                .ThenByDescending(r => r.ContentId)
                .Take(limit + 1)
                .ToListAsync(cancellationToken);

            var hasMore = rows.Count > limit;

            if (hasMore)
            {
                rows.RemoveAt(rows.Count - 1);
            }

            var ids = rows.Select(r => r.ContentId).ToList();
            var genres = await GenresOfAsync(ids, cancellationToken);
            var covers = await CoversOfAsync(ids, cancellationToken);

            return new PagedResult<ContentSummaryDto>
            {
                Items = rows.Select(r => ToSummary(r, genres, covers)).ToList(),
                NextCursor = hasMore && rows.Count > 0
                    ? new ContentCursor(rows[^1].ReleaseDate, rows[^1].ContentId).Encode()
                    : null
            };
        }

        public async Task<ContentDetailDto?> GetContentAsync(int contentId, CancellationToken cancellationToken = default)
        {
            if ((await _viewer.HiddenAsync(cancellationToken)).ContentIds.Contains(contentId))
            {
                return null;
            }

            var row = await _db.Rows().FirstOrDefaultAsync(r => r.ContentId == contentId, cancellationToken);

            if (row is null)
            {
                return null;
            }

            var description = await _db.Contents.AsNoTracking()
                .Where(c => c.ContentId == contentId)
                .Select(c => new { c.Description, c.ProductionCompanyId })
                .FirstAsync(cancellationToken);

            var company = await _db.ProductionCompanies.AsNoTracking()
                .Where(p => p.ProductionCompanyId == description.ProductionCompanyId)
                .Select(p => new NamedDto(p.ProductionCompanyId, p.Name))
                .FirstAsync(cancellationToken);

            var distributors = await (
                from link in _db.ContentDistributingCompanies.AsNoTracking()
                join d in _db.DistributingCompanies on link.DistributingCompanyId equals d.DistributingCompanyId
                where link.ContentId == contentId
                orderby d.Name
                select new NamedDto(d.DistributingCompanyId, d.Name)).ToListAsync(cancellationToken);

            var genres = await (
                from link in _db.ContentGenres.AsNoTracking()
                join g in _db.Genres on link.GenreId equals g.GenreId
                where link.ContentId == contentId
                orderby g.Name
                select new NamedDto(g.GenreId, g.Name)).ToListAsync(cancellationToken);

            var languages = await (
                from link in _db.ContentLanguages.AsNoTracking()
                join l in _db.Languages on link.LanguageId equals l.LanguageId
                where link.ContentId == contentId
                orderby l.Name
                select new NamedDto(l.LanguageId, l.Name)).ToListAsync(cancellationToken);

            var subtitles = await (
                from s in _db.Subtitles.AsNoTracking()
                join l in _db.Languages on s.LanguageId equals l.LanguageId
                where s.ContentId == contentId
                orderby l.Name
                select new NamedDto(l.LanguageId, l.Name)).ToListAsync(cancellationToken);

            var actors = await (
                from link in _db.ContentActors.AsNoTracking()
                join a in _db.Actors on link.ActorId equals a.ActorId
                where link.ContentId == contentId
                orderby a.LastName, a.FirstName
                select new { a.ActorId, a.FirstName, a.LastName, link.Payment }).ToListAsync(cancellationToken);

            var movie = await _db.Movies.AsNoTracking()
                .Where(m => m.ContentId == contentId)
                .OrderBy(m => m.MovieId)
                .Select(m => new MovieDto(m.MovieId, m.Budget, m.BoxOffice))
                .FirstOrDefaultAsync(cancellationToken);

            var episode = await (
                from e in _db.Episodes.AsNoTracking()
                join series in _db.Series on e.SeriesId equals series.SeriesId
                join season in _db.Seasons
                    on new { e.SeriesId, e.SeasonNumber } equals new { season.SeriesId, season.SeasonNumber }
                where e.ContentId == contentId
                select new EpisodeDto(e.SeriesId, series.Title, e.SeasonNumber, season.Name, e.EpisodeNumber))
                .FirstOrDefaultAsync(cancellationToken);

            return new ContentDetailDto
            {
                ContentId = row.ContentId,
                Title = row.Title,
                Description = description.Description,
                Kind = row.Kind,
                Duration = row.Duration,
                ReleaseDate = row.ReleaseDate,
                AverageRating = row.AverageRating,
                ProductionCompany = company,
                DistributingCompanies = distributors,
                Genres = genres,
                Languages = languages,
                Subtitles = subtitles,
                Actors = actors.Select(a => new ContentActorDto(a.ActorId, ContentRows.FullName(a.FirstName, a.LastName), a.Payment)).ToList(),
                Movie = movie,
                Episode = episode,
                Song = await SongOfAsync(contentId, cancellationToken),
                Views = await _db.WatchHistory.CountAsync(w => w.ContentId == contentId, cancellationToken),
                Interactions = await _db.Interactions.CountAsync(i => i.ContentId == contentId, cancellationToken),
                Comments = await _db.Comments.CountAsync(c => c.ContentId == contentId, cancellationToken),
                CoverUri = (await CoversOfAsync(new List<int> { contentId }, cancellationToken)).GetValueOrDefault(contentId)
            };
        }

        public async Task<bool> ContentExistsAsync(int contentId, CancellationToken cancellationToken = default) =>
            !(await _viewer.HiddenAsync(cancellationToken)).ContentIds.Contains(contentId)
            && await _db.Contents.AnyAsync(c => c.ContentId == contentId, cancellationToken);

        public async Task<float?> DurationOfAsync(int contentId, CancellationToken cancellationToken = default) =>
            await _db.Contents.AsNoTracking()
                .Where(c => c.ContentId == contentId)
                .Select(c => (float?)c.Duration)
                .FirstOrDefaultAsync(cancellationToken);

        public async Task<IReadOnlyDictionary<int, string>> GetTitlesAsync(
            IReadOnlyCollection<int> contentIds, CancellationToken cancellationToken = default)
        {
            if (contentIds.Count == 0)
            {
                return new Dictionary<int, string>();
            }

            var hidden = (await _viewer.PublicHiddenAsync(cancellationToken)).ContentIds;

            return await _db.Contents.AsNoTracking()
                .Where(c => contentIds.Contains(c.ContentId) && !hidden.Contains(c.ContentId))
                .ToDictionaryAsync(c => c.ContentId, c => c.Title, cancellationToken);
        }

        public async Task<IReadOnlyList<SimilarContentDto>> GetSimilarAsync(
            int contentId, int limit, CancellationToken cancellationToken = default)
        {
            var hidden = (await _viewer.HiddenAsync(cancellationToken)).ContentIds;

            if (hidden.Contains(contentId))
            {
                return Array.Empty<SimilarContentDto>();
            }

            var rows = await _db.Rows()
                .Where(r => r.ContentId != contentId && !hidden.Contains(r.ContentId))
                .Select(r => new
                {
                    Row = r,
                    Similarity = StreamingDbContext.CalculateSimilarity(contentId, r.ContentId)
                })
                .OrderByDescending(x => x.Similarity)
                .ThenBy(x => x.Row.ContentId)
                .Take(limit)
                .ToListAsync(cancellationToken);

            return rows
                .Select(x => new SimilarContentDto(x.Row.ContentId, x.Row.Title, x.Row.Kind, x.Similarity))
                .ToList();
        }

        public async Task<IReadOnlyList<CommentDto>> GetCommentsAsync(
            int contentId, int? beforeCommentId, int limit, CancellationToken cancellationToken = default)
        {
            if ((await _viewer.HiddenAsync(cancellationToken)).ContentIds.Contains(contentId))
            {
                return Array.Empty<CommentDto>();
            }

            var query = from c in _db.Comments.AsNoTracking()
                        join u in _db.Users on c.UserId equals u.UserId
                        where c.ContentId == contentId
                        select new
                        {
                            c.CommentId,
                            c.ContentId,
                            c.Text,
                            u.FirstName,
                            u.LastName,
                            At = _db.CommentMoments.Where(m => m.CommentId == c.CommentId).Select(m => (float?)m.AtSeconds).FirstOrDefault()
                        };

            if (beforeCommentId is { } before)
            {
                query = query.Where(c => c.CommentId < before);
            }

            var rows = await query.OrderByDescending(c => c.CommentId).Take(limit).ToListAsync(cancellationToken);

            return rows
                .Select(c => new CommentDto(c.CommentId, c.ContentId, ContentRows.FullName(c.FirstName, c.LastName), c.Text, c.At))
                .ToList();
        }

        public async Task<IReadOnlyList<MomentDto>> GetMomentsAsync(
            int contentId, int limit, CancellationToken cancellationToken = default)
        {
            if ((await _viewer.HiddenAsync(cancellationToken)).ContentIds.Contains(contentId))
            {
                return Array.Empty<MomentDto>();
            }

            var rows = await (
                from m in _db.CommentMoments.AsNoTracking()
                join c in _db.Comments on m.CommentId equals c.CommentId
                join u in _db.Users on c.UserId equals u.UserId
                where c.ContentId == contentId
                orderby c.CommentId descending
                select new { m.CommentId, m.AtSeconds, Text = c.Text.Substring(0, MomentTextLength + 1), u.FirstName, u.LastName })
                .Take(limit)
                .ToListAsync(cancellationToken);

            return rows
                .OrderBy(r => r.AtSeconds)
                .ThenBy(r => r.CommentId)
                .Select(r => new MomentDto(
                    r.CommentId,
                    r.AtSeconds,
                    ContentRows.FullName(r.FirstName, r.LastName),
                    r.Text.Length > MomentTextLength ? r.Text[..MomentTextLength].TrimEnd() + "…" : r.Text))
                .ToList();
        }

        public async Task<IReadOnlyList<SeriesSummaryDto>> GetSeriesListAsync(CancellationToken cancellationToken = default) =>
            await _db.Series.AsNoTracking()
                .OrderBy(s => s.Title)
                .Select(s => new SeriesSummaryDto(
                    s.SeriesId,
                    s.Title,
                    s.ReleaseDate,
                    _db.Seasons.Count(season => season.SeriesId == s.SeriesId)))
                .ToListAsync(cancellationToken);

        public async Task<SeriesDetailDto?> GetSeriesAsync(int seriesId, CancellationToken cancellationToken = default)
        {
            var series = await _db.Series.AsNoTracking()
                .FirstOrDefaultAsync(s => s.SeriesId == seriesId, cancellationToken);

            if (series is null)
            {
                return null;
            }

            var seasons = await _db.Seasons.AsNoTracking()
                .Where(s => s.SeriesId == seriesId)
                .OrderBy(s => s.SeasonNumber)
                .ToListAsync(cancellationToken);

            var episodes = await (
                from e in _db.Episodes.AsNoTracking()
                join c in _db.Contents on e.ContentId equals c.ContentId
                where e.SeriesId == seriesId
                orderby e.SeasonNumber, e.EpisodeNumber
                select new
                {
                    e.SeasonNumber,
                    Episode = new SeriesEpisodeDto(e.EpisodeNumber, c.ContentId, c.Title, c.Duration, c.ReleaseDate)
                }).ToListAsync(cancellationToken);

            return new SeriesDetailDto(
                series.SeriesId,
                series.Title,
                series.Description,
                series.ReleaseDate,
                seasons.Select(s => new SeasonDto(
                    s.SeasonNumber,
                    s.Name,
                    episodes.Where(e => e.SeasonNumber == s.SeasonNumber).Select(e => e.Episode).ToList())).ToList());
        }

        public async Task<ActorDetailDto?> GetActorAsync(int actorId, CancellationToken cancellationToken = default)
        {
            var actor = await _db.Actors.AsNoTracking()
                .FirstOrDefaultAsync(a => a.ActorId == actorId, cancellationToken);

            if (actor is null)
            {
                return null;
            }

            var rows = await _db.Rows()
                .Where(r => _db.ContentActors.Any(link => link.ActorId == actorId && link.ContentId == r.ContentId))
                .OrderByDescending(r => r.ReleaseDate)
                .ThenByDescending(r => r.ContentId)
                .ToListAsync(cancellationToken);

            var ids = rows.Select(r => r.ContentId).ToList();
            var genres = await GenresOfAsync(ids, cancellationToken);
            var covers = await CoversOfAsync(ids, cancellationToken);

            return new ActorDetailDto(
                actor.ActorId,
                ContentRows.FullName(actor.FirstName, actor.LastName),
                actor.Dob,
                actor.Nationality,
                actor.Biography,
                actor.Gender.ToString(),
                actor.ProfilePictureUri,
                rows.Select(r => ToSummary(r, genres, covers)).ToList());
        }

        public const string NameOrder = "und-x-icu";

        public async Task<PagedResult<ArtistSummaryDto>> GetArtistsAsync(
            string? search, int offset, int limit, string? sort = null, CancellationToken cancellationToken = default)
        {
            var start = Math.Max(offset, 0);
            var hidden = await _viewer.HiddenAsync(cancellationToken);
            var hiddenSongs = hidden.SongIds;
            var hiddenAlbums = hidden.AlbumIds;
            var hiddenSingles = hidden.SingleIds;
            var hiddenArtists = hidden.ArtistIds;
            var query = _db.Artists.AsNoTracking().Where(a => !hiddenArtists.Contains(a.ArtistId));

            if (search is not null)
            {
                var pattern = "%" + ContentRows.EscapeLike(search) + "%";

                query = query.Where(a => EF.Functions.ILike(a.Name, pattern, "\\"));
            }

            var ordered = sort switch
            {
                ArtistSorts.Songs => query
                    .OrderByDescending(a => _db.SongArtists.Count(link => link.ArtistId == a.ArtistId && !hiddenSongs.Contains(link.SongId)))
                    .ThenBy(a => EF.Functions.Collate(a.Name, NameOrder)),
                ArtistSorts.Plays => query
                    .OrderByDescending(a => (
                        from link in _db.SongArtists
                        join p in _db.SongPlays on link.SongId equals p.SongId
                        where link.ArtistId == a.ArtistId && !hiddenSongs.Contains(link.SongId)
                        select p.Plays).Sum() ?? -1)
                    .ThenBy(a => EF.Functions.Collate(a.Name, NameOrder)),
                _ => query.OrderBy(a => EF.Functions.Collate(a.Name, NameOrder))
            };

            var rows = await ordered
                .ThenBy(a => a.ArtistId)
                .Skip(start)
                .Take(limit + 1)
                .Select(a => new ArtistSummaryDto(
                    a.ArtistId,
                    a.Name,
                    _db.SongArtists.Count(link => link.ArtistId == a.ArtistId && !hiddenSongs.Contains(link.SongId)),
                    a.PictureUri != null && a.PictureUri != ""
                        ? a.PictureUri
                        : (from link in _db.AlbumArtists
                           join album in _db.Albums on link.AlbumId equals album.AlbumId
                           where link.ArtistId == a.ArtistId && !hiddenAlbums.Contains(album.AlbumId)
                                 && album.CoverUri != null && album.CoverUri != ""
                           orderby album.ReleaseDate descending, album.AlbumId descending
                           select album.CoverUri).FirstOrDefault()
                          ?? (from link in _db.SingleArtists
                              join single in _db.Singles on link.SingleId equals single.SingleId
                              where link.ArtistId == a.ArtistId && !hiddenSingles.Contains(single.SingleId)
                                    && single.CoverUri != null && single.CoverUri != ""
                              orderby single.ReleaseDate descending, single.SingleId descending
                              select single.CoverUri).FirstOrDefault()))
                .ToListAsync(cancellationToken);

            return new PagedResult<ArtistSummaryDto>
            {
                Items = rows.Take(limit).ToList(),
                NextCursor = rows.Count > limit ? (start + limit).ToString(CultureInfo.InvariantCulture) : null
            };
        }

        public async Task<ArtistDetailDto?> GetArtistAsync(int artistId, CancellationToken cancellationToken = default)
        {
            var artist = await _db.Artists.AsNoTracking()
                .FirstOrDefaultAsync(a => a.ArtistId == artistId, cancellationToken);

            if (artist is null)
            {
                return null;
            }

            var hidden = await _viewer.HiddenAsync(cancellationToken);
            var hiddenAlbums = hidden.AlbumIds;
            var hiddenSingles = hidden.SingleIds;
            var hiddenSongs = hidden.SongIds;

            if (hidden.ArtistIds.Contains(artistId))
            {
                return null;
            }

            var albumIds = await _db.AlbumArtists.AsNoTracking()
                .Where(link => link.ArtistId == artistId && !hiddenAlbums.Contains(link.AlbumId))
                .Select(link => link.AlbumId)
                .ToListAsync(cancellationToken);

            var singles = await (
                from link in _db.SingleArtists.AsNoTracking()
                join s in _db.Singles on link.SingleId equals s.SingleId
                where link.ArtistId == artistId && !hiddenSingles.Contains(s.SingleId)
                orderby s.ReleaseDate descending, s.SingleId descending
                select new NamedDto(s.SingleId, s.Title)).ToListAsync(cancellationToken);

            var songIds = await _db.SongArtists.AsNoTracking()
                .Where(link => link.ArtistId == artistId && !hiddenSongs.Contains(link.SongId))
                .Select(link => link.SongId)
                .ToListAsync(cancellationToken);

            var tracks = await TracksAsync(songIds, cancellationToken);

            return new ArtistDetailDto(
                artist.ArtistId,
                artist.Name,
                artist.Country,
                artist.FormedDate,
                artist.Biography,
                artist.PictureUri,
                await AlbumSummariesAsync(albumIds, cancellationToken),
                singles,
                tracks.OrderBy(t => t.Title, StringComparer.OrdinalIgnoreCase).ToList());
        }

        public async Task<IReadOnlyList<AlbumSummaryDto>> GetAlbumsAsync(
            string? search, int limit, CancellationToken cancellationToken = default)
        {
            var query = _db.Albums.AsNoTracking();
            var hiddenAlbums = (await _viewer.HiddenAsync(cancellationToken)).AlbumIds;

            if (hiddenAlbums.Count > 0)
            {
                query = query.Where(a => !hiddenAlbums.Contains(a.AlbumId));
            }

            if (search is not null)
            {
                var pattern = "%" + ContentRows.EscapeLike(search) + "%";

                query = query.Where(a => EF.Functions.ILike(a.Title, pattern, "\\"));
            }

            var ids = await query
                .OrderBy(a => a.Title)
                .ThenBy(a => a.AlbumId)
                .Take(limit)
                .Select(a => a.AlbumId)
                .ToListAsync(cancellationToken);

            return await AlbumSummariesAsync(ids, cancellationToken);
        }

        public async Task<PagedResult<ReleaseSummaryDto>> GetReleasesAsync(
            string? search, int? artistId, string? genre, int offset, int limit, string? added, string? addedBy,
            ReleaseFilters? filters = null, CancellationToken cancellationToken = default)
        {
            var hidden = await _viewer.HiddenAsync(cancellationToken);
            var hiddenAlbums = hidden.AlbumIds;
            var hiddenSingles = hidden.SingleIds;
            var start = Math.Max(offset, 0);
            var choice = filters ?? new ReleaseFilters();

            var albums = _db.Albums.AsNoTracking().Where(a => !hiddenAlbums.Contains(a.AlbumId));
            var singles = _db.Singles.AsNoTracking().Where(s => !hiddenSingles.Contains(s.SingleId));

            if (search is not null)
            {
                var pattern = "%" + ContentRows.EscapeLike(search) + "%";
                var named = _db.Artists.Where(a => EF.Functions.ILike(a.Name, pattern, "\\")).Select(a => a.ArtistId);

                albums = albums.Where(a => EF.Functions.ILike(a.Title, pattern, "\\")
                                           || _db.AlbumArtists.Any(link => link.AlbumId == a.AlbumId && named.Contains(link.ArtistId)));
                singles = singles.Where(s => EF.Functions.ILike(s.Title, pattern, "\\")
                                             || _db.SingleArtists.Any(link => link.SingleId == s.SingleId && named.Contains(link.ArtistId)));
            }

            if (artistId is not null)
            {
                albums = albums.Where(a => _db.AlbumArtists.Any(link => link.AlbumId == a.AlbumId && link.ArtistId == artistId));
                singles = singles.Where(s => _db.SingleArtists.Any(link => link.SingleId == s.SingleId && link.ArtistId == artistId));
            }

            if (genre is not null)
            {
                var pattern = ContentRows.EscapeLike(genre);
                var genreIds = _db.Genres.Where(g => EF.Functions.ILike(g.Name, pattern, "\\")).Select(g => g.GenreId);
                var tagged = _db.Songs
                    .Where(s => _db.ContentGenres.Any(link => link.ContentId == s.ContentId && genreIds.Contains(link.GenreId)))
                    .Select(s => s.SongId);

                albums = albums.Where(a => _db.AlbumSongs.Any(link => link.AlbumId == a.AlbumId && tagged.Contains(link.SongId)));
                singles = singles.Where(s => _db.SingleSongs.Any(link => link.SingleId == s.SingleId && tagged.Contains(link.SongId)));
            }

            var published = _db.MusicRequests.Where(r => r.Status == MusicRequest.Published);

            if (addedBy is not null && _viewer.IsAdministrator)
            {
                albums = albums.Where(a => published.Any(r => r.AlbumId == a.AlbumId && r.RequestedBy == addedBy));
                singles = singles.Where(s => published.Any(r => r.SingleId == s.SingleId && r.RequestedBy == addedBy));
            }
            else if (added is ReleaseAdded.Mine or ReleaseAdded.Others or ReleaseAdded.NewReleases)
            {
                var admins = (await AdminAddersAsync(cancellationToken)).ToList();
                var listened = published.Where(r => r.RequestedBy != MusicRequest.Curator && !admins.Contains(r.RequestedBy));
                var scanned = published.Where(r => r.RequestedBy == MusicRequest.Curator);

                if (added == ReleaseAdded.Others)
                {
                    albums = albums.Where(a => listened.Any(r => r.AlbumId == a.AlbumId));
                    singles = singles.Where(s => listened.Any(r => r.SingleId == s.SingleId));
                }
                else if (added == ReleaseAdded.NewReleases)
                {
                    albums = albums.Where(a => !listened.Any(r => r.AlbumId == a.AlbumId) && scanned.Any(r => r.AlbumId == a.AlbumId));
                    singles = singles.Where(s => !listened.Any(r => r.SingleId == s.SingleId) && scanned.Any(r => r.SingleId == s.SingleId));
                }
                else
                {
                    albums = albums.Where(a => !listened.Any(r => r.AlbumId == a.AlbumId) && !scanned.Any(r => r.AlbumId == a.AlbumId));
                    singles = singles.Where(s => !listened.Any(r => r.SingleId == s.SingleId) && !scanned.Any(r => r.SingleId == s.SingleId));
                }
            }

            if (choice.Kind == ReleaseKinds.Album)
            {
                singles = singles.Where(s => false);
            }
            else if (choice.Kind == ReleaseKinds.Single)
            {
                albums = albums.Where(a => false);
            }

            if (choice.Decade is { } decade)
            {
                var from = new DateOnly(decade, 1, 1);
                var to = from.AddYears(10);

                albums = albums.Where(a => a.ReleaseDate >= from && a.ReleaseDate < to);
                singles = singles.Where(s => s.ReleaseDate >= from && s.ReleaseDate < to);
            }

            var releases = albums
                .Select(a => new
                {
                    Kind = ReleaseKinds.Album,
                    Id = a.AlbumId,
                    a.Title,
                    Released = a.ReleaseDate,
                    Added = _db.AlbumSongs.Where(link => link.AlbumId == a.AlbumId).Max(link => (int?)link.SongId),
                    Plays = (
                        from link in _db.AlbumSongs
                        join p in _db.SongPlays on link.SongId equals p.SongId
                        where link.AlbumId == a.AlbumId
                        select p.Plays).Sum()
                })
                .Concat(singles.Select(s => new
                {
                    Kind = ReleaseKinds.Single,
                    Id = s.SingleId,
                    s.Title,
                    Released = s.ReleaseDate,
                    Added = _db.SingleSongs.Where(link => link.SingleId == s.SingleId).Max(link => (int?)link.SongId),
                    Plays = (
                        from link in _db.SingleSongs
                        join p in _db.SongPlays on link.SongId equals p.SongId
                        where link.SingleId == s.SingleId
                        select p.Plays).Sum()
                }));

            var ordered = choice.Sort switch
            {
                ReleaseSorts.Added => releases.OrderByDescending(r => r.Added ?? 0),
                ReleaseSorts.Newest => releases.OrderBy(r => r.Released == null).ThenByDescending(r => r.Released),
                ReleaseSorts.Oldest => releases.OrderBy(r => r.Released == null).ThenBy(r => r.Released),
                ReleaseSorts.Plays => releases.OrderByDescending(r => r.Plays ?? -1),
                _ => releases.OrderBy(r => EF.Functions.Collate(r.Title, NameOrder))
            };

            var rows = await ordered
                .ThenBy(r => EF.Functions.Collate(r.Title, NameOrder))
                .ThenBy(r => r.Kind)
                .ThenBy(r => r.Id)
                .Skip(start)
                .Take(limit + 1)
                .Select(r => new { r.Kind, r.Id })
                .ToListAsync(cancellationToken);

            var page = rows.Take(limit).ToList();

            var albumSummaries = (await AlbumSummariesAsync(
                    page.Where(r => r.Kind == ReleaseKinds.Album).Select(r => r.Id).ToList(), cancellationToken))
                .ToDictionary(a => a.AlbumId);

            var singleSummaries = (await SingleSummariesAsync(
                    page.Where(r => r.Kind == ReleaseKinds.Single).Select(r => r.Id).ToList(), cancellationToken))
                .ToDictionary(s => s.Id);

            var items = page
                .Select(r => r.Kind == ReleaseKinds.Album ? AlbumRelease(albumSummaries[r.Id]) : singleSummaries[r.Id])
                .ToList();

            return new PagedResult<ReleaseSummaryDto>
            {
                Items = await MarkAddedAsync(items, cancellationToken),
                NextCursor = rows.Count > limit ? (start + limit).ToString(CultureInfo.InvariantCulture) : null
            };
        }

        public async Task<ReleaseFiltersDto> GetReleaseFiltersAsync(CancellationToken cancellationToken = default)
        {
            var hidden = await _viewer.HiddenAsync(cancellationToken);
            var hiddenAlbums = hidden.AlbumIds;
            var hiddenSingles = hidden.SingleIds;

            var albumGenres = await (
                from link in _db.AlbumSongs.AsNoTracking()
                join s in _db.Songs on link.SongId equals s.SongId
                join tag in _db.ContentGenres on s.ContentId equals tag.ContentId
                join g in _db.Genres on tag.GenreId equals g.GenreId
                where !hiddenAlbums.Contains(link.AlbumId)
                select new { Release = link.AlbumId, g.Name }).Distinct().ToListAsync(cancellationToken);

            var singleGenres = await (
                from link in _db.SingleSongs.AsNoTracking()
                join s in _db.Songs on link.SongId equals s.SongId
                join tag in _db.ContentGenres on s.ContentId equals tag.ContentId
                join g in _db.Genres on tag.GenreId equals g.GenreId
                where !hiddenSingles.Contains(link.SingleId)
                select new { Release = link.SingleId, g.Name }).Distinct().ToListAsync(cancellationToken);

            var genres = albumGenres.Select(x => (Release: ReleaseKinds.Album + x.Release, x.Name))
                .Concat(singleGenres.Select(x => (Release: ReleaseKinds.Single + x.Release, x.Name)))
                .GroupBy(x => x.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(group => new CountedName(group.Key, group.Select(x => x.Release).Distinct().Count()))
                .OrderByDescending(genre => genre.Releases)
                .ThenBy(genre => genre.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var albumRows = await _db.Albums.AsNoTracking()
                .Where(a => !hiddenAlbums.Contains(a.AlbumId))
                .Select(a => new { a.AlbumId, a.ReleaseDate })
                .ToListAsync(cancellationToken);

            var singleRows = await _db.Singles.AsNoTracking()
                .Where(s => !hiddenSingles.Contains(s.SingleId))
                .Select(s => new { s.SingleId, s.ReleaseDate })
                .ToListAsync(cancellationToken);

            var decades = albumRows.Select(a => a.ReleaseDate).Concat(singleRows.Select(s => s.ReleaseDate))
                .OfType<DateOnly>()
                .GroupBy(date => date.Year / 10 * 10)
                .Select(group => new CountedDecade(group.Key, group.Count()))
                .OrderByDescending(decade => decade.Decade)
                .ToList();

            var played = await _db.SongPlays.AsNoTracking().AnyAsync(p => p.Plays > 0, cancellationToken);

            var admins = await AdminAddersAsync(cancellationToken);
            var requests = await _db.MusicRequests.AsNoTracking()
                .Where(r => r.Status == MusicRequest.Published && (r.AlbumId != null || r.SingleId != null))
                .Select(r => new { r.AlbumId, r.SingleId, r.RequestedBy })
                .ToListAsync(cancellationToken);

            var listened = requests
                .Where(r => r.RequestedBy != MusicRequest.Curator && !admins.Contains(r.RequestedBy))
                .Select(r => r.AlbumId is { } album ? ReleaseKinds.Album + album : ReleaseKinds.Single + r.SingleId)
                .ToHashSet(StringComparer.Ordinal);

            var scanned = requests
                .Where(r => r.RequestedBy == MusicRequest.Curator)
                .Select(r => r.AlbumId is { } album ? ReleaseKinds.Album + album : ReleaseKinds.Single + r.SingleId)
                .ToHashSet(StringComparer.Ordinal);

            var visible = albumRows.Select(a => ReleaseKinds.Album + a.AlbumId)
                .Concat(singleRows.Select(s => ReleaseKinds.Single + s.SingleId))
                .ToList();

            return new ReleaseFiltersDto(
                genres, decades, albumRows.Count, singleRows.Count, played,
                visible.Count(key => !listened.Contains(key) && scanned.Contains(key)),
                visible.Count(listened.Contains));
        }

        private async Task<List<ReleaseSummaryDto>> MarkAddedAsync(List<ReleaseSummaryDto> releases, CancellationToken cancellationToken)
        {
            var albumIds = releases.Where(r => r.Kind == ReleaseKinds.Album).Select(r => r.Id).ToList();
            var singleIds = releases.Where(r => r.Kind == ReleaseKinds.Single).Select(r => r.Id).ToList();

            var requests = await AddersOfAsync(albumIds, singleIds, cancellationToken);

            if (requests.Count == 0)
            {
                return releases;
            }

            var admins = await AdminAddersAsync(cancellationToken);

            return releases
                .Select(release =>
                {
                    var made = requests
                        .Where(r => release.Kind == ReleaseKinds.Album ? r.AlbumId == release.Id : r.SingleId == release.Id)
                        .ToList();

                    if (made.Count == 0)
                    {
                        return release;
                    }

                    var other = made.FirstOrDefault(r => r.RequestedBy != MusicRequest.Curator && !admins.Contains(r.RequestedBy));
                    var scan = other is null ? made.FirstOrDefault(r => r.RequestedBy == MusicRequest.Curator) : null;

                    return release with
                    {
                        Curated = other is null && scan is null,
                        NewRelease = scan is not null,
                        AddedBy = AdderName(other ?? scan ?? made[0])
                    };
                })
                .ToList();
        }

        private async Task<string?> AddedByAsync(int? albumId, int? singleId, CancellationToken cancellationToken)
        {
            if (!_viewer.IsAdministrator)
            {
                return null;
            }

            var requests = await AddersOfAsync(
                albumId is { } album ? new List<int> { album } : new List<int>(),
                singleId is { } single ? new List<int> { single } : new List<int>(),
                cancellationToken);

            if (requests.Count == 0)
            {
                return null;
            }

            var admins = await AdminAddersAsync(cancellationToken);

            return AdderName(requests.FirstOrDefault(r => !admins.Contains(r.RequestedBy)) ?? requests[0]);
        }

        private async Task<IReadOnlySet<string>> AdminAddersAsync(CancellationToken cancellationToken)
        {
            var curators = await _viewer.CuratorIdsAsync(cancellationToken);

            return curators.Where(id => id != MusicRequest.Curator).ToHashSet(StringComparer.Ordinal);
        }

        private async Task<List<MusicRequest>> AddersOfAsync(List<int> albumIds, List<int> singleIds, CancellationToken cancellationToken)
        {
            if (albumIds.Count == 0 && singleIds.Count == 0)
            {
                return new List<MusicRequest>();
            }

            return await _db.MusicRequests.AsNoTracking()
                .Where(r => r.Status == MusicRequest.Published &&
                            ((r.AlbumId != null && albumIds.Contains(r.AlbumId.Value)) ||
                             (r.SingleId != null && singleIds.Contains(r.SingleId.Value))))
                .OrderBy(r => r.CreatedAt)
                .ThenBy(r => r.RequestId)
                .ToListAsync(cancellationToken);
        }

        private string? AdderName(MusicRequest request) =>
            !_viewer.IsAdministrator ? null
            : request.RequestedBy == MusicRequest.Curator ? ReleaseAdded.CurationName
            : request.OwnerName;

        public async Task<IReadOnlyList<NamedDto>> GetReleaseArtistsAsync(CancellationToken cancellationToken = default)
        {
            var hidden = await _viewer.HiddenAsync(cancellationToken);
            var hiddenAlbums = hidden.AlbumIds;
            var hiddenSingles = hidden.SingleIds;

            var albumArtists = _db.AlbumArtists.Where(link => !hiddenAlbums.Contains(link.AlbumId)).Select(link => link.ArtistId);
            var singleArtists = _db.SingleArtists.Where(link => !hiddenSingles.Contains(link.SingleId)).Select(link => link.ArtistId);

            return await _db.Artists.AsNoTracking()
                .Where(a => a.Name != UnknownArtist && (albumArtists.Contains(a.ArtistId) || singleArtists.Contains(a.ArtistId)))
                .OrderBy(a => a.Name)
                .ThenBy(a => a.ArtistId)
                .Select(a => new NamedDto(a.ArtistId, a.Name))
                .ToListAsync(cancellationToken);
        }

        public async Task<AlbumDetailDto?> GetAlbumAsync(int albumId, CancellationToken cancellationToken = default)
        {
            var hidden = await _viewer.HiddenAsync(cancellationToken);

            if (hidden.AlbumIds.Contains(albumId))
            {
                return null;
            }

            var album = await _db.Albums.AsNoTracking()
                .FirstOrDefaultAsync(a => a.AlbumId == albumId, cancellationToken);

            if (album is null)
            {
                return null;
            }

            var artists = await (
                from link in _db.AlbumArtists.AsNoTracking()
                join a in _db.Artists on link.ArtistId equals a.ArtistId
                where link.AlbumId == albumId
                orderby a.Name
                select new NamedDto(a.ArtistId, a.Name)).ToListAsync(cancellationToken);

            var hiddenSongs = hidden.SongIds;

            var listing = await _db.AlbumSongs.AsNoTracking()
                .Where(link => link.AlbumId == albumId && !hiddenSongs.Contains(link.SongId))
                .ToListAsync(cancellationToken);

            var tracks = await TracksAsync(listing.Select(l => l.SongId).ToList(), cancellationToken);
            var positions = listing.ToDictionary(l => l.SongId);
            var genres = (await GenresOfAsync(tracks.Select(t => t.ContentId).Distinct().ToList(), cancellationToken))
                .SelectMany(names => names)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return new AlbumDetailDto(
                album.AlbumId,
                album.Title,
                album.Description,
                album.ReleaseDate,
                album.CoverUri,
                artists,
                tracks
                    .Select(t => t with
                    {
                        DiscNumber = positions[t.SongId].DiscNumber,
                        TrackNumber = positions[t.SongId].TrackNumber
                    })
                    .OrderBy(t => t.DiscNumber)
                    .ThenBy(t => t.TrackNumber ?? int.MaxValue)
                    .ThenBy(t => t.SongId)
                    .ToList(),
                genres,
                await AddedByAsync(albumId, null, cancellationToken));
        }

        public async Task<SongMatchDto?> FindSongAsync(
            string artist, string title, CancellationToken cancellationToken = default)
        {
            var name = artist.Length <= Artist.MaxNameLength ? artist : artist[..Artist.MaxNameLength];
            var artistPattern = ContentRows.EscapeLike(name);
            var titlePattern = ContentRows.EscapeLike(Content.FitTitle(title));
            var hiddenSongs = (await _viewer.HiddenAsync(cancellationToken)).SongIds;

            return await (
                from s in _db.Songs.AsNoTracking()
                join c in _db.Contents on s.ContentId equals c.ContentId
                join link in _db.SongArtists on s.SongId equals link.SongId
                join a in _db.Artists on link.ArtistId equals a.ArtistId
                where EF.Functions.ILike(c.Title, titlePattern, "\\") && EF.Functions.ILike(a.Name, artistPattern, "\\")
                      && !hiddenSongs.Contains(s.SongId)
                orderby s.SongId
                select new SongMatchDto(c.ContentId, s.SongId, c.Title, a.Name)).FirstOrDefaultAsync(cancellationToken);
        }

        public async Task<SingleDetailDto?> GetSingleAsync(int singleId, CancellationToken cancellationToken = default)
        {
            var hidden = await _viewer.HiddenAsync(cancellationToken);

            if (hidden.SingleIds.Contains(singleId))
            {
                return null;
            }

            var single = await _db.Singles.AsNoTracking()
                .FirstOrDefaultAsync(s => s.SingleId == singleId, cancellationToken);

            if (single is null)
            {
                return null;
            }

            var artists = await (
                from link in _db.SingleArtists.AsNoTracking()
                join a in _db.Artists on link.ArtistId equals a.ArtistId
                where link.SingleId == singleId
                orderby a.Name
                select new NamedDto(a.ArtistId, a.Name)).ToListAsync(cancellationToken);

            var hiddenSongs = hidden.SongIds;

            var listing = await _db.SingleSongs.AsNoTracking()
                .Where(link => link.SingleId == singleId && !hiddenSongs.Contains(link.SongId))
                .ToListAsync(cancellationToken);

            var tracks = await TracksAsync(listing.Select(l => l.SongId).ToList(), cancellationToken);
            var positions = listing.ToDictionary(l => l.SongId, l => l.TrackNumber);

            return new SingleDetailDto(
                single.SingleId,
                single.Title,
                single.ReleaseDate,
                single.CoverUri,
                artists,
                tracks
                    .Select(t => t with { TrackNumber = positions[t.SongId] })
                    .OrderBy(t => t.TrackNumber ?? int.MaxValue)
                    .ThenBy(t => t.SongId)
                    .ToList(),
                await AddedByAsync(null, singleId, cancellationToken));
        }

        public async Task<IReadOnlyList<NamedDto>> GetGenresAsync(string? kind = null, CancellationToken cancellationToken = default)
        {
            var rows = OfKind(_db.Rows(), kind);
            var hidden = (await _viewer.HiddenAsync(cancellationToken)).ContentIds;

            if (hidden.Count > 0)
            {
                rows = rows.Where(r => !hidden.Contains(r.ContentId));
            }

            var used = rows.Select(r => r.ContentId);

            return await _db.Genres.AsNoTracking()
                .Where(g => _db.ContentGenres.Any(cg => cg.GenreId == g.GenreId && used.Contains(cg.ContentId)))
                .OrderBy(g => g.Name)
                .ThenBy(g => g.GenreId)
                .Select(g => new NamedDto(g.GenreId, g.Name))
                .ToListAsync(cancellationToken);
        }

        private static IQueryable<ContentRow> OfKind(IQueryable<ContentRow> query, string? kind) => kind switch
        {
            ContentKinds.Movie => query.Where(r => r.IsMovie),
            ContentKinds.Episode => query.Where(r => r.IsEpisode),
            ContentKinds.Song => query.Where(r => r.IsSong),
            ContentKinds.Other => query.Where(r => !r.IsMovie && !r.IsEpisode && !r.IsSong),
            _ => query
        };

        public async Task<IReadOnlyList<NamedDto>> GetLanguagesAsync(CancellationToken cancellationToken = default) =>
            await _db.Languages.AsNoTracking()
                .OrderBy(l => l.Name)
                .Select(l => new NamedDto(l.LanguageId, l.Name))
                .ToListAsync(cancellationToken);

        private static ContentSummaryDto ToSummary(
            ContentRow row, ILookup<int, string> genres, IReadOnlyDictionary<int, string> covers) => new()
        {
            ContentId = row.ContentId,
            Title = row.Title,
            Kind = row.Kind,
            Duration = row.Duration,
            ReleaseDate = row.ReleaseDate,
            AverageRating = row.AverageRating,
            Genres = genres[row.ContentId].ToList(),
            CoverUri = covers.GetValueOrDefault(row.ContentId)
        };

        private async Task<Dictionary<int, string>> CoversOfAsync(List<int> contentIds, CancellationToken cancellationToken)
        {
            var covers = new Dictionary<int, string>();

            if (contentIds.Count == 0)
            {
                return covers;
            }

            var hidden = await _viewer.HiddenAsync(cancellationToken);
            var hiddenAlbums = hidden.AlbumIds;
            var hiddenSingles = hidden.SingleIds;

            var albumCovers = await (
                from s in _db.Songs.AsNoTracking()
                join link in _db.AlbumSongs on s.SongId equals link.SongId
                join album in _db.Albums on link.AlbumId equals album.AlbumId
                where contentIds.Contains(s.ContentId) && !hiddenAlbums.Contains(album.AlbumId)
                      && album.CoverUri != null && album.CoverUri != ""
                orderby album.AlbumId
                select new { s.ContentId, Cover = album.CoverUri! }).ToListAsync(cancellationToken);

            var singleCovers = await (
                from s in _db.Songs.AsNoTracking()
                join link in _db.SingleSongs on s.SongId equals link.SongId
                join single in _db.Singles on link.SingleId equals single.SingleId
                where contentIds.Contains(s.ContentId) && !hiddenSingles.Contains(single.SingleId)
                      && single.CoverUri != null && single.CoverUri != ""
                orderby single.SingleId
                select new { s.ContentId, Cover = single.CoverUri! }).ToListAsync(cancellationToken);

            foreach (var row in albumCovers.Concat(singleCovers))
            {
                covers.TryAdd(row.ContentId, row.Cover);
            }

            return covers;
        }

        private async Task<ILookup<int, string>> GenresOfAsync(List<int> contentIds, CancellationToken cancellationToken)
        {
            if (contentIds.Count == 0)
            {
                return Array.Empty<(int, string)>().ToLookup(x => x.Item1, x => x.Item2);
            }

            var rows = await (
                from link in _db.ContentGenres.AsNoTracking()
                join g in _db.Genres on link.GenreId equals g.GenreId
                where contentIds.Contains(link.ContentId)
                orderby g.Name
                select new { link.ContentId, g.Name }).ToListAsync(cancellationToken);

            return rows.ToLookup(r => r.ContentId, r => r.Name);
        }

        private async Task<SongDto?> SongOfAsync(int contentId, CancellationToken cancellationToken)
        {
            var song = await _db.Songs.AsNoTracking()
                .Where(s => s.ContentId == contentId)
                .OrderBy(s => s.SongId)
                .FirstOrDefaultAsync(cancellationToken);

            if (song is null)
            {
                return null;
            }

            var artists = await (
                from link in _db.SongArtists.AsNoTracking()
                join a in _db.Artists on link.ArtistId equals a.ArtistId
                where link.SongId == song.SongId
                orderby a.Name
                select new SongArtistDto(a.ArtistId, a.Name, link.Role)).ToListAsync(cancellationToken);

            var hidden = await _viewer.HiddenAsync(cancellationToken);
            var hiddenAlbums = hidden.AlbumIds;
            var hiddenSingles = hidden.SingleIds;

            var albums = await (
                from link in _db.AlbumSongs.AsNoTracking()
                join a in _db.Albums on link.AlbumId equals a.AlbumId
                where link.SongId == song.SongId && !hiddenAlbums.Contains(a.AlbumId)
                orderby a.Title
                select new SongReleaseDto(a.AlbumId, a.Title, link.TrackNumber)).ToListAsync(cancellationToken);

            var singles = await (
                from link in _db.SingleSongs.AsNoTracking()
                join s in _db.Singles on link.SingleId equals s.SingleId
                where link.SongId == song.SongId && !hiddenSingles.Contains(s.SingleId)
                orderby s.Title
                select new SongReleaseDto(s.SingleId, s.Title, link.TrackNumber)).ToListAsync(cancellationToken);

            return new SongDto(
                song.SongId,
                song.AudioUri,
                song.Lyrics,
                artists.OrderByDescending(a => a.Role == SongArtist.PrimaryRole).ToList(),
                albums,
                singles,
                (await LicencesAsync(new List<int> { contentId }, cancellationToken)).GetValueOrDefault(contentId));
        }

        private async Task<Dictionary<int, LicenceDto>> LicencesAsync(List<int> contentIds, CancellationToken cancellationToken) =>
            await _db.MusicLicences.AsNoTracking()
                .Where(l => contentIds.Contains(l.ContentId))
                .ToDictionaryAsync(
                    l => l.ContentId,
                    l => new LicenceDto(l.LicenceName, l.LicenceUrl, l.Attribution, l.SourceName, l.SourceUrl),
                    cancellationToken);

        private async Task<List<TrackDto>> TracksAsync(List<int> songIds, CancellationToken cancellationToken)
        {
            if (songIds.Count == 0)
            {
                return new List<TrackDto>();
            }

            var songs = await (
                from s in _db.Songs.AsNoTracking()
                join c in _db.Contents on s.ContentId equals c.ContentId
                where songIds.Contains(s.SongId)
                select new { s.SongId, s.AudioUri, c.ContentId, c.Title, c.Duration }).ToListAsync(cancellationToken);

            var artists = (await (
                from link in _db.SongArtists.AsNoTracking()
                join a in _db.Artists on link.ArtistId equals a.ArtistId
                where songIds.Contains(link.SongId)
                orderby a.Name
                select new { link.SongId, a.Name }).ToListAsync(cancellationToken))
                .ToLookup(x => x.SongId, x => x.Name);

            var licences = await LicencesAsync(songs.Select(s => s.ContentId).ToList(), cancellationToken);

            var plays = await _db.SongPlays.AsNoTracking()
                .Where(p => songIds.Contains(p.SongId))
                .ToDictionaryAsync(p => p.SongId, cancellationToken);

            var here = await PlaysHereAsync(songs.Select(s => s.ContentId).Distinct().ToList(), cancellationToken);

            return songs
                .Select(s => new TrackDto(
                    s.ContentId, s.SongId, s.Title, s.Duration, null, null, s.AudioUri, artists[s.SongId].ToList(),
                    licences.GetValueOrDefault(s.ContentId),
                    plays.GetValueOrDefault(s.SongId)?.Plays,
                    plays.GetValueOrDefault(s.SongId)?.Listeners,
                    here.GetValueOrDefault(s.ContentId),
                    plays.GetValueOrDefault(s.SongId)?.Source))
                .ToList();
        }

        private async Task<Dictionary<int, int>> PlaysHereAsync(List<int> contentIds, CancellationToken cancellationToken)
        {
            if (contentIds.Count == 0)
            {
                return new Dictionary<int, int>();
            }

            var people = await _db.Users.AsNoTracking()
                .Select(u => new { u.UserId, u.Email })
                .ToListAsync(cancellationToken);

            var demo = people.Where(u => StreamingUser.IsDemo(u.Email)).Select(u => u.UserId).ToList();

            return await _db.WatchHistory.AsNoTracking()
                .Where(w => contentIds.Contains(w.ContentId) && !demo.Contains(w.UserId))
                .GroupBy(w => w.ContentId)
                .Select(group => new { group.Key, Count = group.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);
        }

        private static ReleaseSummaryDto AlbumRelease(AlbumSummaryDto album) =>
            new(ReleaseKinds.Album, album.AlbumId, album.Title, album.ReleaseDate, album.CoverUri, album.Artists, album.Songs);

        private async Task<List<ReleaseSummaryDto>> SingleSummariesAsync(List<int> singleIds, CancellationToken cancellationToken)
        {
            if (singleIds.Count == 0)
            {
                return new List<ReleaseSummaryDto>();
            }

            var singles = await _db.Singles.AsNoTracking()
                .Where(s => singleIds.Contains(s.SingleId))
                .Select(s => new
                {
                    Single = s,
                    Songs = _db.SingleSongs.Count(link => link.SingleId == s.SingleId)
                })
                .ToListAsync(cancellationToken);

            var artists = (await (
                from link in _db.SingleArtists.AsNoTracking()
                join a in _db.Artists on link.ArtistId equals a.ArtistId
                where singleIds.Contains(link.SingleId)
                orderby a.Name
                select new { link.SingleId, a.Name }).ToListAsync(cancellationToken))
                .ToLookup(x => x.SingleId, x => x.Name);

            return singles
                .Select(s => new ReleaseSummaryDto(
                    ReleaseKinds.Single,
                    s.Single.SingleId,
                    s.Single.Title,
                    s.Single.ReleaseDate,
                    s.Single.CoverUri,
                    artists[s.Single.SingleId].ToList(),
                    s.Songs))
                .ToList();
        }

        private async Task<List<AlbumSummaryDto>> AlbumSummariesAsync(List<int> albumIds, CancellationToken cancellationToken)
        {
            if (albumIds.Count == 0)
            {
                return new List<AlbumSummaryDto>();
            }

            var albums = await _db.Albums.AsNoTracking()
                .Where(a => albumIds.Contains(a.AlbumId))
                .Select(a => new
                {
                    Album = a,
                    Songs = _db.AlbumSongs.Count(link => link.AlbumId == a.AlbumId)
                })
                .ToListAsync(cancellationToken);

            var artists = (await (
                from link in _db.AlbumArtists.AsNoTracking()
                join a in _db.Artists on link.ArtistId equals a.ArtistId
                where albumIds.Contains(link.AlbumId)
                orderby a.Name
                select new { link.AlbumId, a.Name }).ToListAsync(cancellationToken))
                .ToLookup(x => x.AlbumId, x => x.Name);

            return albums
                .OrderBy(a => a.Album.Title, StringComparer.OrdinalIgnoreCase)
                .ThenBy(a => a.Album.AlbumId)
                .Select(a => new AlbumSummaryDto(
                    a.Album.AlbumId,
                    a.Album.Title,
                    a.Album.ReleaseDate,
                    a.Album.CoverUri,
                    artists[a.Album.AlbumId].ToList(),
                    a.Songs))
                .ToList();
        }
    }
}
