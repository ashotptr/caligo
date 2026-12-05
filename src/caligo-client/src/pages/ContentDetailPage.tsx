import { Link, useParams } from 'react-router-dom';
import { useGetContentQuery, useGetMediaQuery, useGetSimilarQuery } from '../api/catalogApi';
import { useGetSongAnalysisQuery } from '../api/mlApi';
import { SHOW_VIDEO, catalogError, formatCount, formatDay, formatDuration, formatRating, isVideo, kindLabel, statusOf } from '../catalog';
import AboutSong from '../components/AboutSong';
import CastPayAdmin from '../components/CastPayAdmin';
import CommentsSection from '../components/CommentsSection';
import DetailHeader from '../components/DetailHeader';
import GenreFix from '../components/GenreFix';
import MediaAdmin from '../components/MediaAdmin';
import MoreLikeThis from '../components/MoreLikeThis';
import RadioQueueButton from '../components/RadioQueueButton';
import ReviewsSection from '../components/ReviewsSection';
import RotationButton from '../components/RotationButton';
import SongLyrics from '../components/SongLyrics';
import SongNoteBox from '../components/SongNoteBox';
import SongSound from '../components/SongSound';
import { DownloadIcon } from '../components/TrackList';
import VideoPlayer from '../components/VideoPlayer';
import YourActivity from '../components/YourActivity';
import { useAuth, useCollections } from '../store/hooks';
import { usePlayer } from '../contexts/PlayerContext';
import { downloadTrack } from '../downloads';
import Attribution from '../components/Attribution';
import { mixtapeFolder } from '../ml';
import { TITLES, actorPath, albumPath, artistPath, seriesPath, singlePath, titlePath } from '../thesaurarium';

const plural = (count: number, word: string) => `${count.toLocaleString()} ${word}${count === 1 ? '' : 's'}`;

const ContentDetailPage = () => {
  const { id } = useParams<{ id: string }>();
  const { hasRole, isAuthenticated } = useAuth();
  const { addToCollection } = useCollections();
  const { mode, current, playTracks, position, seek } = usePlayer();
  const isAdmin = hasRole('Admin');

  const contentId = Number(id);
  const { currentData: content, error: loadError } = useGetContentQuery(contentId);
  const { currentData: similarTitles } = useGetSimilarQuery(contentId);
  const { currentData: media } = useGetMediaQuery(contentId);
  const audioUri = content?.song?.audioUri ?? null;
  const { currentData: sound } = useGetSongAnalysisQuery(audioUri ?? '', { skip: !audioUri });

  const similar = (similarTitles ?? []).filter(item => item.similarity > 0 && (SHOW_VIDEO || !isVideo(item.kind)));
  const error = loadError
    ? statusOf(loadError) === 404
      ? 'This title is not in the Thesaurarium.'
      : catalogError(loadError, 'Could not load the title.')
    : null;

  if (error) {
    return (
      <div>
        <p className="form-error">{error}</p>
        <Link to={TITLES}>← Back to the Thesaurarium</Link>
      </div>
    );
  }

  if (!content) {
    return <p className="status-line">Loading…</p>;
  }

  const { movie, episode, song } = content;
  const playingThis = mode === 'track' && current?.contentId === content.contentId;
  const primaryArtist = song?.artists.find(artist => artist.role === 'primary') ?? song?.artists[0];

  const play = () => {
    if (!song?.audioUri) {
      return;
    }

    playTracks([{
      contentId: content.contentId,
      title: content.title,
      artist: primaryArtist?.name ?? '',
      album: song.albums[0]?.title ?? song.singles[0]?.title ?? '',
      audioUri: song.audioUri,
      coverUri: content.coverUri
    }], 0);
  };

  const playFrom = (seconds: number) => {
    if (!playingThis) {
      play();
    }

    seek(seconds);
  };

  return (
    <article className="post-detail">
      <Link to={TITLES} className="back-link">← Thesaurarium</Link>

      <DetailHeader cover={content.coverUri} title={content.title} kind={kindLabel(content.kind)}>
        <p className="post-meta">
          {kindLabel(content.kind)} · {formatDay(content.releaseDate)} · {formatDuration(content.duration, content.kind)} · {formatRating(content.averageRating)}
        </p>
        <p className="post-meta">
          {plural(content.views, content.kind === 'song' ? 'listen' : 'view')} · {plural(content.interactions, 'reaction')} · {plural(content.comments, 'comment')}
        </p>
      </DetailHeader>

      {content.genres.length > 0 && (
        <p className="post-tags">
          {content.genres.map(genre => (
            <Link key={genre.id} to={`${TITLES}?genreId=${genre.id}`} className="tag">{genre.name}</Link>
          ))}
        </p>
      )}

      {content.kind !== 'song' && content.description && <p className="content-description">{content.description}</p>}

      {media?.playable && (
        <section className="catalog-section">
          <VideoPlayer key={`${content.contentId}-${media.packagedAt ?? ''}`} contentId={content.contentId} />
        </section>
      )}

      {(song?.audioUri || isAuthenticated) && (
        <div className="album-actions title-actions">
          {song?.audioUri && (
            <button type="button" onClick={play}>▶ Play</button>
          )}
          {isAuthenticated && (
            <button type="button" className="btn-secondary" onClick={() => addToCollection([content.contentId], content.title)}>
              ＋ Add to Collection
            </button>
          )}
          {song?.audioUri && <RadioQueueButton contentId={content.contentId} audioUri={song.audioUri} />}
          {song?.audioUri && (
            <button
              type="button"
              className="download-btn visible"
              title="Download Track"
              onClick={() => downloadTrack(song.audioUri!, content.title)}
            >
              <DownloadIcon />
            </button>
          )}
        </div>
      )}

      {isAdmin && song?.audioUri && <RotationButton contentId={content.contentId} />}

      {content.kind === 'song' && (
        <AboutSong
          key={content.contentId}
          contentId={content.contentId}
          description={content.description}
          canEdit={hasRole('Admin', 'Writer')}
        />
      )}

      {sound && (
        <section className="catalog-section">
          <h2>Sound</h2>
          <SongSound song={sound} />
          {isAdmin && <GenreFix song={sound} folder={mixtapeFolder(sound.uri)} />}
          {sound.similar && sound.similar.length > 0 && (
            <>
              <h3>More like this</h3>
              <MoreLikeThis songs={sound.similar} />
            </>
          )}
        </section>
      )}

      <dl className="facts">
        {episode && (
          <>
            <dt>Series</dt>
            <dd>
              <Link to={seriesPath(episode.seriesId)}>{episode.seriesTitle}</Link>
              {' · '}season {episode.seasonNumber}{episode.seasonName ? ` (${episode.seasonName})` : ''}, episode {episode.episodeNumber}
            </dd>
          </>
        )}

        {song && song.artists.length > 0 && (
          <>
            <dt>{song.artists.length === 1 ? 'Artist' : 'Artists'}</dt>
            <dd>
              {song.artists.map((artist, index) => (
                <span key={`${artist.artistId}-${artist.role ?? ''}`}>
                  {index > 0 && ', '}
                  <Link to={artistPath(artist.artistId)}>{artist.name}</Link>
                  {artist.role && artist.role !== 'primary' ? ` (${artist.role})` : ''}
                </span>
              ))}
            </dd>
          </>
        )}

        {song?.licence && (
          <>
            <dt>Licence</dt>
            <dd><Attribution licence={song.licence} /></dd>
          </>
        )}

        {song && song.albums.length > 0 && (
          <>
            <dt>{song.albums.length === 1 ? 'Album' : 'Albums'}</dt>
            <dd>
              {song.albums.map((album, index) => (
                <span key={album.id}>
                  {index > 0 && ', '}
                  <Link to={albumPath(album.id)}>{album.title}</Link>
                  {album.trackNumber != null ? ` (track ${album.trackNumber})` : ''}
                </span>
              ))}
            </dd>
          </>
        )}

        {song && song.singles.length > 0 && (
          <>
            <dt>{song.singles.length === 1 ? 'Single' : 'Singles'}</dt>
            <dd>
              {song.singles.map((single, index) => (
                <span key={single.id}>
                  {index > 0 && ', '}
                  <Link to={singlePath(single.id)}>{single.title}</Link>
                </span>
              ))}
            </dd>
          </>
        )}

        {content.actors.length > 0 && (
          <>
            <dt>Cast</dt>
            <dd>
              {content.actors.map((actor, index) => (
                <span key={actor.actorId}>
                  {index > 0 && ', '}
                  <Link to={actorPath(actor.actorId)}>{actor.name}</Link>
                  {actor.payment != null && ` (paid ${formatCount(actor.payment)})`}
                </span>
              ))}
            </dd>
          </>
        )}

        <dt>{content.kind === 'song' ? 'Label' : 'Production'}</dt>
        <dd>{content.productionCompany.name}</dd>

        {content.distributingCompanies.length > 0 && (
          <>
            <dt>Distribution</dt>
            <dd>{content.distributingCompanies.map(company => company.name).join(', ')}</dd>
          </>
        )}

        {content.languages.length > 0 && (
          <>
            <dt>{content.languages.length === 1 ? 'Language' : 'Languages'}</dt>
            <dd>{content.languages.map(language => language.name).join(', ')}</dd>
          </>
        )}

        {content.subtitles.length > 0 && (
          <>
            <dt>Subtitles</dt>
            <dd>{content.subtitles.map(subtitle => subtitle.name).join(', ')}</dd>
          </>
        )}

        {movie?.budget != null && (
          <>
            <dt>Budget</dt>
            <dd>{formatCount(movie.budget)}</dd>
          </>
        )}

        {movie?.boxOffice != null && (
          <>
            <dt>Box office</dt>
            <dd>{formatCount(movie.boxOffice)}</dd>
          </>
        )}
      </dl>

      {song && (
        <SongLyrics
          key={content.contentId}
          contentId={content.contentId}
          written={song.lyrics}
          playing={playingThis}
          onSeek={song.audioUri ? playFrom : undefined}
        />
      )}

      {song && (
        <p className="post-meta lyrics-link">
          <a
            href={`https://genius.com/search?q=${encodeURIComponent([song.artists[0]?.name, content.title].filter(Boolean).join(' '))}`}
            target="_blank"
            rel="noopener noreferrer"
          >
            Lyrics on Genius ↗
          </a>
        </p>
      )}

      <section className="catalog-section">
        <h2>Yours</h2>
        <YourActivity content={content} position={() => (playingThis ? position() : null)} />
        {content.kind === 'song' && <SongNoteBox key={content.contentId} contentId={content.contentId} />}
      </section>

      {similar.length > 0 && (
        <section className="catalog-section">
          <h2>Similar titles</h2>
          <ol className="trending-list">
            {similar.map(item => (
              <li key={item.contentId}>
                <Link to={titlePath(item.contentId)}>{item.title}</Link>
                <span className="trending-score" title="Share of genres in common">
                  {Math.round(item.similarity * 100)}%
                </span>
              </li>
            ))}
          </ol>
        </section>
      )}

      {isAdmin && content.kind !== 'song' && <MediaAdmin contentId={content.contentId} />}

      {isAdmin && content.actors.length > 0 && (
        <CastPayAdmin key={content.contentId} contentId={content.contentId} cast={content.actors} />
      )}

      <ReviewsSection contentId={content.contentId} />
      <CommentsSection
        contentId={content.contentId}
        playing={playingThis}
        position={() => (playingThis ? position() : null)}
        onMoment={song?.audioUri ? playFrom : undefined}
      />
    </article>
  );
};

export default ContentDetailPage;
