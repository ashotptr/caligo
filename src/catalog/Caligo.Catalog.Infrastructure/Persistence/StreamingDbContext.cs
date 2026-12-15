using System.Collections;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Caligo.Catalog.Domain.Activity;
using Caligo.Catalog.Domain.Collections;
using Caligo.Catalog.Domain.Contents;
using Caligo.Catalog.Domain.Media;
using Caligo.Catalog.Domain.Music;
using Caligo.Catalog.Domain.Users;
using Caligo.Catalog.Infrastructure.Schema;

namespace Caligo.Catalog.Infrastructure.Persistence
{
    public class StreamingDbContext : DbContext
    {
        private const string Timestamp = "timestamp without time zone";

        public StreamingDbContext(DbContextOptions<StreamingDbContext> options)
            : base(options)
        {
        }

        public DbSet<Content> Contents => Set<Content>();
        public DbSet<Movie> Movies => Set<Movie>();
        public DbSet<Series> Series => Set<Series>();
        public DbSet<Season> Seasons => Set<Season>();
        public DbSet<Episode> Episodes => Set<Episode>();
        public DbSet<Subtitle> Subtitles => Set<Subtitle>();
        public DbSet<Genre> Genres => Set<Genre>();
        public DbSet<Language> Languages => Set<Language>();
        public DbSet<ProductionCompany> ProductionCompanies => Set<ProductionCompany>();
        public DbSet<DistributingCompany> DistributingCompanies => Set<DistributingCompany>();
        public DbSet<ContentGenre> ContentGenres => Set<ContentGenre>();
        public DbSet<ContentLanguage> ContentLanguages => Set<ContentLanguage>();
        public DbSet<ContentDistributingCompany> ContentDistributingCompanies => Set<ContentDistributingCompany>();
        public DbSet<Actor> Actors => Set<Actor>();
        public DbSet<ContentActor> ContentActors => Set<ContentActor>();

        public DbSet<StreamingUser> Users => Set<StreamingUser>();
        public DbSet<SubscriptionPlan> SubscriptionPlans => Set<SubscriptionPlan>();
        public DbSet<Payment> Payments => Set<Payment>();
        public DbSet<BlogUser> BlogUsers => Set<BlogUser>();

        public DbSet<UserContentInteraction> Interactions => Set<UserContentInteraction>();
        public DbSet<WatchHistory> WatchHistory => Set<WatchHistory>();
        public DbSet<Comment> Comments => Set<Comment>();
        public DbSet<CommentMoment> CommentMoments => Set<CommentMoment>();
        public DbSet<SongNote> SongNotes => Set<SongNote>();
        public DbSet<NotificationReason> NotificationReasons => Set<NotificationReason>();
        public DbSet<Notification> Notifications => Set<Notification>();
        public DbSet<CurrentContentRecommendation> Recommendations => Set<CurrentContentRecommendation>();

        public DbSet<Artist> Artists => Set<Artist>();
        public DbSet<Album> Albums => Set<Album>();
        public DbSet<SingleRelease> Singles => Set<SingleRelease>();
        public DbSet<Song> Songs => Set<Song>();
        public DbSet<SongArtist> SongArtists => Set<SongArtist>();
        public DbSet<AlbumArtist> AlbumArtists => Set<AlbumArtist>();
        public DbSet<AlbumSong> AlbumSongs => Set<AlbumSong>();
        public DbSet<SingleArtist> SingleArtists => Set<SingleArtist>();
        public DbSet<SingleSong> SingleSongs => Set<SingleSong>();

        public DbSet<ContentMedia> ContentMedia => Set<ContentMedia>();
        public DbSet<Rendition> Renditions => Set<Rendition>();
        public DbSet<SubtitleFile> SubtitleFiles => Set<SubtitleFile>();
        public DbSet<PlaybackSession> PlaybackSessions => Set<PlaybackSession>();
        public DbSet<PlaybackPosition> PlaybackPositions => Set<PlaybackPosition>();

        public DbSet<Collection> Collections => Set<Collection>();
        public DbSet<CollectionTitle> CollectionTitles => Set<CollectionTitle>();
        public DbSet<CollectionShare> CollectionShares => Set<CollectionShare>();
        public DbSet<MusicRemoval> MusicRemovals => Set<MusicRemoval>();
        public DbSet<MusicRemovalItem> MusicRemovalItems => Set<MusicRemovalItem>();
        public DbSet<MusicRequest> MusicRequests => Set<MusicRequest>();
        public DbSet<RadioStation> RadioStations => Set<RadioStation>();
        public DbSet<SongPlays> SongPlays => Set<SongPlays>();
        public DbSet<ReleaseFacts> ReleaseFacts => Set<ReleaseFacts>();
        public DbSet<RadioStationSong> RadioStationSongs => Set<RadioStationSong>();
        public DbSet<MusicLicence> MusicLicences => Set<MusicLicence>();
        public DbSet<MusicArtistWatch> MusicArtistWatches => Set<MusicArtistWatch>();
        public DbSet<Music.MusicWorkerRow> MusicWorker => Set<Music.MusicWorkerRow>();
        public DbSet<Chat.ChatProfileRow> ChatProfiles => Set<Chat.ChatProfileRow>();
        public DbSet<Screenshots.ScreenshotReadRow> ScreenshotReads => Set<Screenshots.ScreenshotReadRow>();
        public DbSet<Screenshots.ScreenshotItemRow> ScreenshotItems => Set<Screenshots.ScreenshotItemRow>();
        public DbSet<Screenshots.ScreenshotUseRow> ScreenshotUses => Set<Screenshots.ScreenshotUseRow>();
        public DbSet<global::Caligo.Catalog.Infrastructure.PdfImports.PdfImportRow> PdfImports => Set<global::Caligo.Catalog.Infrastructure.PdfImports.PdfImportRow>();

        public DbSet<PopularContentRow> PopularContent => Set<PopularContentRow>();
        public DbSet<ActiveUserRow> ActiveUsers => Set<ActiveUserRow>();
        public DbSet<EngagingContentRow> EngagingContent => Set<EngagingContentRow>();

        public static float CalculateSimilarity(int content1Id, int content2Id) =>
            throw new NotSupportedException("calculatesimilarity runs in the database.");

        protected override void OnModelCreating(ModelBuilder model)
        {
            model.HasDefaultSchema(StreamingSchema.Name);

            model.HasDbFunction(
                    typeof(StreamingDbContext).GetMethod(nameof(CalculateSimilarity), new[] { typeof(int), typeof(int) })!)
                .HasName("calculatesimilarity")
                .HasSchema(StreamingSchema.Name);

            model.Entity<Content>().ToTable("content").HasKey(e => e.ContentId);
            model.Entity<Movie>().ToTable("movie").HasKey(e => e.MovieId);
            model.Entity<Series>().ToTable("series").HasKey(e => e.SeriesId);
            model.Entity<Season>().ToTable("season").HasKey(e => new { e.SeriesId, e.SeasonNumber });
            model.Entity<Episode>().ToTable("episode")
                .HasKey(e => new { e.SeriesId, e.SeasonNumber, e.EpisodeNumber, e.ContentId });
            model.Entity<Subtitle>().ToTable("subtitle").HasKey(e => e.SubtitleId);
            model.Entity<Genre>().ToTable("genres").HasKey(e => e.GenreId);
            model.Entity<Language>().ToTable("languages").HasKey(e => e.LanguageId);
            model.Entity<ProductionCompany>().ToTable("productioncompanies").HasKey(e => e.ProductionCompanyId);
            model.Entity<DistributingCompany>().ToTable("distributingcompanies").HasKey(e => e.DistributingCompanyId);
            model.Entity<ContentGenre>().ToTable("contentgenres").HasKey(e => new { e.ContentId, e.GenreId });
            model.Entity<ContentLanguage>().ToTable("contentlanguages").HasKey(e => new { e.ContentId, e.LanguageId });
            model.Entity<ContentDistributingCompany>().ToTable("contentdistributingcompanies")
                .HasKey(e => new { e.ContentId, e.DistributingCompanyId });
            model.Entity<Actor>().ToTable("actor").HasKey(e => e.ActorId);
            model.Entity<ContentActor>().ToTable("contentactor").HasKey(e => new { e.ContentId, e.ActorId });

            model.Entity<StreamingUser>().ToTable("user").HasKey(e => e.UserId);
            model.Entity<SubscriptionPlan>().ToTable("subscriptionplan").HasKey(e => e.SubscriptionPlanId);
            model.Entity<Payment>(payment =>
            {
                payment.ToTable("payments").HasKey(e => e.PaymentId);
                payment.Property(e => e.Date).HasColumnType(Timestamp);
            });
            model.Entity<BlogUser>(link =>
            {
                link.ToTable("bloguser").HasKey(e => e.UserId);
                link.Property(e => e.UserId).ValueGeneratedNever();
            });

            model.Entity<UserContentInteraction>(interaction =>
            {
                interaction.ToTable("usercontentinteraction").HasKey(e => new { e.ContentId, e.UserId });
                interaction.Property(e => e.Liked)
                    .HasColumnType("bit(1)")
                    .HasConversion(new ValueConverter<bool, BitArray>(
                        liked => new BitArray(1, liked),
                        bits => bits.Length > 0 && bits[0]));
            });
            model.Entity<WatchHistory>(watch =>
            {
                watch.ToTable("watchhistory").HasKey(e => e.WatchedContentId);
                watch.Property(e => e.WatchedContentId).HasColumnName("watched-content_id");
                watch.Property(e => e.Date).HasColumnType(Timestamp);
            });
            model.Entity<Comment>(comment =>
            {
                comment.ToTable("comment").HasKey(e => e.CommentId);
                comment.Property(e => e.Text).HasColumnName("comment");
            });
            model.Entity<CommentMoment>(moment =>
            {
                moment.ToTable("commentmoment").HasKey(e => e.CommentId);
                moment.Property(e => e.CommentId).ValueGeneratedNever();
            });
            model.Entity<SongNote>(note =>
            {
                note.ToTable("songnote").HasKey(e => new { e.UserId, e.ContentId });
                note.Property(e => e.UpdatedAt).HasColumnType(Timestamp);
            });
            model.Entity<NotificationReason>().ToTable("notification_reasons").HasKey(e => e.ReasonId);
            model.Entity<Notification>(notification =>
            {
                notification.ToTable("notifications").HasKey(e => e.NotificationId);
                notification.Property(e => e.NotificationDate).HasColumnType(Timestamp);
            });
            model.Entity<CurrentContentRecommendation>(recommendation =>
            {
                recommendation.ToTable("currentcontentrecommendations").HasKey(e => e.RecommendationId);
                recommendation.Property(e => e.RecommendationDate).HasColumnType(Timestamp);
            });

            model.Entity<Artist>().ToTable("artist").HasKey(e => e.ArtistId);
            model.Entity<Album>().ToTable("album").HasKey(e => e.AlbumId);
            model.Entity<SingleRelease>().ToTable("single").HasKey(e => e.SingleId);
            model.Entity<Song>().ToTable("song").HasKey(e => e.SongId);
            model.Entity<SongArtist>().ToTable("songartist").HasKey(e => new { e.SongId, e.ArtistId });
            model.Entity<AlbumArtist>().ToTable("albumartist").HasKey(e => new { e.AlbumId, e.ArtistId });
            model.Entity<AlbumSong>().ToTable("albumsong").HasKey(e => new { e.AlbumId, e.SongId });
            model.Entity<SingleArtist>().ToTable("singleartist").HasKey(e => new { e.SingleId, e.ArtistId });
            model.Entity<SingleSong>().ToTable("singlesong").HasKey(e => new { e.SingleId, e.SongId });

            model.Entity<ContentMedia>(media =>
            {
                media.ToTable("contentmedia").HasKey(e => e.ContentId);
                media.Property(e => e.ContentId).ValueGeneratedNever();
                media.Property(e => e.RequestedAt).HasColumnType(Timestamp);
                media.Property(e => e.ClaimedUntil).HasColumnType(Timestamp);
                media.Property(e => e.PackagedAt).HasColumnType(Timestamp);
                media.Ignore(e => e.IsPlayable);
                media.Ignore(e => e.IsBusy);
            });
            model.Entity<Rendition>().ToTable("rendition").HasKey(e => e.RenditionId);
            model.Entity<SubtitleFile>(file =>
            {
                file.ToTable("subtitlefile").HasKey(e => e.SubtitleId);
                file.Property(e => e.SubtitleId).ValueGeneratedNever();
            });
            model.Entity<PlaybackSession>(session =>
            {
                session.ToTable("playbacksession").HasKey(e => e.SessionId);
                session.Property(e => e.SessionId).ValueGeneratedNever();
                session.Property(e => e.StartedAt).HasColumnType(Timestamp);
                session.Property(e => e.ExpiresAt).HasColumnType(Timestamp);
                session.Property(e => e.EndedAt).HasColumnType(Timestamp);
                session.Property(e => e.CompletedAt).HasColumnType(Timestamp);
                session.Ignore(e => e.IsCompleted);
            });
            model.Entity<PlaybackPosition>(position =>
            {
                position.ToTable("playbackposition").HasKey(e => new { e.UserId, e.ContentId });
                position.Property(e => e.UpdatedAt).HasColumnType(Timestamp);
            });

            model.Entity<Collection>(collection =>
            {
                collection.ToTable("collection").HasKey(e => e.CollectionId);
                collection.Property(e => e.CreatedAt).HasColumnType(Timestamp);
            });
            model.Entity<CollectionTitle>(title =>
            {
                title.ToTable("collectiontitle").HasKey(e => new { e.CollectionId, e.ContentId });
                title.Property(e => e.AddedAt).HasColumnType(Timestamp);
            });
            model.Entity<CollectionShare>(share =>
            {
                share.ToTable("collectionshare").HasKey(e => e.CollectionId);
                share.Property(e => e.SharedAt).HasColumnType(Timestamp);
            });

            model.Entity<MusicRemoval>(removal =>
            {
                removal.ToTable("musicremoval").HasKey(e => e.RemovalId);
                removal.Property(e => e.RestorePayload).HasColumnType("jsonb");
                removal.Property(e => e.Snapshot).HasColumnType("jsonb");
                removal.Property(e => e.Stats).HasColumnType("jsonb");
                removal.Property(e => e.RemovedAt).HasColumnType(Timestamp);
                removal.Property(e => e.RestoredAt).HasColumnType(Timestamp);
            });
            model.Entity<MusicRemovalItem>(item =>
            {
                item.ToTable("musicremovalitem").HasKey(e => new { e.RemovalId, e.SongId });
            });
            model.Entity<RadioStation>(station =>
            {
                station.ToTable("radiostation").HasKey(e => e.StationId);
                station.Property(e => e.CreatedAt).HasColumnType(Timestamp);
                station.Property(e => e.UpdatedAt).HasColumnType(Timestamp);
            });

            model.Entity<RadioStationSong>(song =>
            {
                song.ToTable("radiostationsong").HasKey(e => new { e.StationId, e.SongId });
                song.Property(e => e.AddedAt).HasColumnType(Timestamp);
            });

            model.Entity<SongPlays>(plays =>
            {
                plays.ToTable("songplays").HasKey(e => e.SongId);
                plays.Property(e => e.CheckedAt).HasColumnType(Timestamp);
            });

            model.Entity<ReleaseFacts>(facts =>
            {
                facts.ToTable("releasefacts").HasKey(e => new { e.Kind, e.ReleaseId });
                facts.Property(e => e.CheckedAt).HasColumnType(Timestamp);
            });

            model.Entity<MusicRequest>(request =>
            {
                request.ToTable("musicrequest").HasKey(e => e.RequestId);
                request.Property(e => e.Payload).HasColumnType("jsonb");
                request.Property(e => e.NextAttemptAt).HasColumnType(Timestamp);
                request.Property(e => e.ClaimedUntil).HasColumnType(Timestamp);
                request.Property(e => e.CreatedAt).HasColumnType(Timestamp);
                request.Property(e => e.UpdatedAt).HasColumnType(Timestamp);
                request.Property(e => e.DecidedAt).HasColumnType(Timestamp);
            });

            model.Entity<MusicLicence>(licence =>
            {
                licence.ToTable("musiclicence").HasKey(e => e.ContentId);
                licence.Property(e => e.UpdatedAt).HasColumnType(Timestamp);
            });
            model.Entity<MusicArtistWatch>(watch =>
            {
                watch.ToTable("musicartistwatch").HasKey(e => e.ArtistId);
                watch.Property(e => e.ArtistId).ValueGeneratedNever();
                watch.Property(e => e.LastCheckedAt).HasColumnType(Timestamp);
            });
            model.Entity<Music.MusicWorkerRow>(worker =>
            {
                worker.ToTable("musicworker").HasKey(e => e.WorkerId);
                worker.Property(e => e.LastScan).HasColumnType("jsonb");
                worker.Property(e => e.RunNowUntil).HasColumnType(Timestamp);
                worker.Property(e => e.WindowStartedAt).HasColumnType(Timestamp);
                worker.Property(e => e.LastScanAt).HasColumnType(Timestamp);
                worker.Property(e => e.UpdatedAt).HasColumnType(Timestamp);
            });

            model.Entity<Chat.ChatProfileRow>(profile =>
            {
                profile.ToTable("chatprofile").HasKey(e => e.UserId);
                profile.Property(e => e.UserId).ValueGeneratedNever();
                profile.Property(e => e.UpdatedAt).HasColumnType(Timestamp);
            });

            model.Entity<Screenshots.ScreenshotReadRow>(read =>
            {
                read.ToTable("screenshotread").HasKey(e => e.ReadId);
                read.Property(e => e.Kind).HasConversion<string>();
                read.Property(e => e.CreatedAt).HasColumnType(Timestamp);
                read.HasMany(e => e.Items).WithOne().HasForeignKey(e => e.ReadId).OnDelete(DeleteBehavior.Cascade);
            });
            model.Entity<Screenshots.ScreenshotItemRow>(item =>
            {
                item.ToTable("screenshotitem").HasKey(e => e.ItemId);
                item.Property(e => e.Kind).HasConversion<string>();
            });
            model.Entity<Screenshots.ScreenshotUseRow>(use =>
            {
                use.ToTable("screenshotuse").HasKey(e => new { e.UserId, e.Day });
                use.Property(e => e.UserId).ValueGeneratedNever();
            });

            model.Entity<global::Caligo.Catalog.Infrastructure.PdfImports.PdfImportRow>(row =>
            {
                row.ToTable("pdfimport").HasKey(e => e.ImportId);
                row.Property(e => e.CreatedAt).HasColumnType(Timestamp);
                row.Property(e => e.FinishedAt).HasColumnType(Timestamp);
            });

            model.Entity<PopularContentRow>().HasNoKey().ToView("popularcontent");
            model.Entity<ActiveUserRow>().HasNoKey().ToView("activeusers");
            model.Entity<EngagingContentRow>().HasNoKey().ToView("engagingcontent");

            foreach (var entity in model.Model.GetEntityTypes())
            {
                foreach (var property in entity.GetProperties())
                {
                    if (property.GetColumnName() == property.Name)
                    {
                        property.SetColumnName(SnakeCase(property.Name));
                    }
                }
            }

            model.Entity<PopularContentRow>().Property(e => e.TotalViews).HasColumnName("totalviews");
        }

        internal static string SnakeCase(string name)
        {
            var builder = new StringBuilder(name.Length + 4);

            for (var i = 0; i < name.Length; i++)
            {
                var c = name[i];

                if (char.IsUpper(c) && i > 0)
                {
                    builder.Append('_');
                }

                builder.Append(char.ToLowerInvariant(c));
            }

            return builder.ToString();
        }
    }

    public class PopularContentRow
    {
        public int ContentId { get; set; }

        public string Title { get; set; } = string.Empty;

        public long TotalViews { get; set; }
    }

    public class ActiveUserRow
    {
        public int UserId { get; set; }

        public string? FullName { get; set; }

        public long TotalViews { get; set; }

        public long TotalInteractions { get; set; }

        public long CommentsLeft { get; set; }
    }

    public class EngagingContentRow
    {
        public int ContentId { get; set; }

        public string Title { get; set; } = string.Empty;

        public long TotalViews { get; set; }

        public long TotalInteractions { get; set; }

        public long CommentsLeft { get; set; }

        public decimal? EngagementRatio { get; set; }
    }
}
