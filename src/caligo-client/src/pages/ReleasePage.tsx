import { useState } from 'react';
import type { CSSProperties } from 'react';
import { Link, useParams } from 'react-router-dom';
import { ANIME_GENRE, useGetReleaseQuery, useSetAnimeScoreMutation } from '../api/catalogApi';
import { useGetAlbumAnalysisQuery, useGetReleaseInfoQuery } from '../api/mlApi';
import { apiError } from '../api/errors';
import { useGetPendingQuery, usePublishMusicMutation } from '../api/musicApi';
import { catalogError, formatDay, formatDuration, statusOf } from '../catalog';
import AboutBlock from '../components/AboutBlock';
import BackLink from '../components/BackLink';
import DetailHeader from '../components/DetailHeader';
import AddToStation from '../components/AddToStation';
import ReleaseArtistsEditor from '../components/ReleaseArtistsEditor';
import RemoveReleaseDialog from '../components/RemoveReleaseDialog';
import TrackList from '../components/TrackList';
import { mixtapeFolder } from '../ml';
import { useAuth, useToast } from '../store/hooks';
import { THESAURARIUM, artistPath } from '../thesaurarium';

const ReleasePage = ({ kind }: { kind: 'album' | 'single' }) => {
  const { id = '' } = useParams<{ id: string }>();
  const { hasRole } = useAuth();
  const toast = useToast();
  const [removing, setRemoving] = useState(false);
  const isAdmin = hasRole('Admin');
  const { currentData: pending } = useGetPendingQuery(undefined, { skip: !isAdmin });
  const [publish, { isLoading: publishing }] = usePublishMusicMutation();
  const [setAnime, { isLoading: tagging }] = useSetAnimeScoreMutation();

  const { currentData: release, error: loadError } = useGetReleaseQuery({ kind, id });
  const folder = mixtapeFolder(release?.coverUri) ?? mixtapeFolder(release?.tracks.find(track => track.audioUri)?.audioUri);
  const { currentData: sound } = useGetAlbumAnalysisQuery(folder ?? '', { skip: !folder });
  const { currentData: info } = useGetReleaseInfoQuery({ kind, id: Number(id) }, { skip: !release });
  const error = loadError
    ? statusOf(loadError) === 404 ? `This ${kind} is not in the Thesaurarium.` : catalogError(loadError, `Could not load the ${kind}.`)
    : null;

  if (error) {
    return (
      <div>
        <p className="form-error">{error}</p>
        <BackLink fallback={THESAURARIUM} />
      </div>
    );
  }

  if (!release) {
    return <p className="status-line">Loading...</p>;
  }

  const minutes = release.tracks.reduce((total, track) => total + track.duration, 0);
  const releaseId = Number(id);
  const waiting = pending?.find(item => (kind === 'album' ? item.albumId : item.singleId) === releaseId);

  const approve = async () => {
    if (!waiting) {
      return;
    }

    try {
      await publish(waiting.folder).unwrap();
      toast(`${release.title} is published.`);
    } catch (failure) {
      toast(apiError(failure, 'Could not publish it.'));
    }
  };

  const isAnime = (release.genres ?? []).some(name => name.toLowerCase() === ANIME_GENRE);

  const toggleAnime = async () => {
    try {
      await setAnime({ albumId: releaseId, on: !isAnime }).unwrap();
      toast(isAnime ? `${release.title} is no longer with the anime scores.` : `${release.title} is now with the anime scores.`);
    } catch (failure) {
      toast(apiError(failure, 'Could not change it.'));
    }
  };

  const sounds = Object.fromEntries((sound?.songs ?? []).map(song => [song.uri, song]));
  const accent = sound?.accent ? ({ '--album-accent': sound.accent } as CSSProperties) : undefined;

  return (
    <article className={accent ? 'post-detail album-accented' : 'post-detail'} style={accent}>
      <BackLink fallback={THESAURARIUM} />

      <DetailHeader cover={release.coverUri} title={release.title} kind={kind === 'album' ? 'Album' : 'Single'}>
        <p className="post-meta">
          {kind === 'album' ? 'Album' : 'Single'}
          {release.artists.map(artist => (
            <span key={artist.id}>
              {' · '}
              <Link to={artistPath(artist.id)}>{artist.name}</Link>
            </span>
          ))}
          {release.releaseDate ? ` · ${formatDay(release.releaseDate)}` : ''}
          {` · ${release.tracks.length} song${release.tracks.length === 1 ? '' : 's'}`}
          {minutes > 0 ? ` · ${formatDuration(minutes, 'other')}` : ''}
        </p>
      </DetailHeader>

      {release.addedBy && <p className="post-meta">{`Added by ${release.addedBy}`}</p>}

      {release.description && <p className="content-description">{release.description}</p>}

      <AboutBlock info={info} showSummary={!release.description} />

      {waiting && (
        <div className="unpublished-note">
          <p>Not published yet. Only admins and {waiting.owners.join(', ')} can see it.</p>
          <div className="album-actions">
            <button type="button" disabled={publishing} onClick={approve}>{publishing ? 'Publishing...' : 'Publish'}</button>
            <button type="button" className="btn-secondary" onClick={() => setRemoving(true)}>Remove</button>
          </div>
        </div>
      )}

      {hasRole('Admin') && (
        <>
          {mixtapeFolder(release.coverUri) && (
            <ReleaseArtistsEditor kind={kind} id={releaseId} artists={release.artists.map(artist => artist.name)} />
          )}
          <AddToStation albumId={kind === 'album' ? releaseId : undefined} singleId={kind === 'single' ? releaseId : undefined} />
          <div className="album-actions">
            <button type="button" className="link-button danger" onClick={() => setRemoving(true)}>Remove this {kind}</button>
          </div>
        </>
      )}

      {kind === 'album' && hasRole('Admin', 'Writer') && (
        <div className="album-actions">
          <label className="anime-switch">
            <input type="checkbox" checked={isAnime} disabled={tagging} onChange={() => void toggleAnime()} />
            Anime score
          </label>
        </div>
      )}

      {removing && <RemoveReleaseDialog kind={kind} id={releaseId} onClose={() => setRemoving(false)} />}

      <section className="catalog-section">
        <TrackList
          tracks={release.tracks}
          album={release.title}
          cover={release.coverUri}
          download={release.title}
          sounds={sounds}
          rankable
        />
      </section>
    </article>
  );
};

export default ReleasePage;
