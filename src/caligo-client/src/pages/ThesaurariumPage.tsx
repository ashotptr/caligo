import { useSearchParams } from 'react-router-dom';
import { ANIME_GENRE, useGetReleasesInfiniteQuery } from '../api/catalogApi';
import type { AddedFilter } from '../api/catalogApi';
import { useGetAddersQuery } from '../api/musicApi';
import { catalogError, yearOf } from '../catalog';
import CoverCard from '../components/CoverCard';
import ThesaurariumNav from '../components/ThesaurariumNav';
import { useAuth } from '../store/hooks';
import { releasePath } from '../thesaurarium';
import type { ReleaseSummary } from '../types';

const addedFilter = (value: string | null): AddedFilter | '' => (value === 'mine' || value === 'others' ? value : '');

const addedNote = (release: ReleaseSummary) =>
  release.curated === false ? (release.addedBy ? `Added by ${release.addedBy}` : 'From a listener') : '';

const ThesaurariumPage = () => {
  const [params, setParams] = useSearchParams();
  const query = params.get('query') ?? '';
  const artistId = params.get('artistId') ?? '';
  const genre = params.get('genre') === ANIME_GENRE ? ANIME_GENRE : '';
  const { hasRole } = useAuth();
  const isAdmin = hasRole('Admin');
  const added = addedFilter(params.get('added'));
  const addedBy = isAdmin ? params.get('addedBy') ?? '' : '';

  const list = useGetReleasesInfiniteQuery({
    query: query || undefined,
    artistId: artistId || undefined,
    genre: genre || undefined,
    added: added || undefined,
    addedBy: addedBy || undefined
  });
  const anime = useGetReleasesInfiniteQuery({ genre: ANIME_GENRE });
  const hasAnime = (anime.currentData?.pages[0]?.items.length ?? 0) > 0;
  const listeners = useGetReleasesInfiniteQuery({ added: 'others' }, { skip: isAdmin });
  const hasListeners = isAdmin || (listeners.currentData?.pages[0]?.items.length ?? 0) > 0;
  const { currentData: adders } = useGetAddersQuery(undefined, { skip: !isAdmin });

  const change = (key: string, value: string, clear?: string) => {
    const next = new URLSearchParams(params);

    if (value) {
      next.set(key, value);
    } else {
      next.delete(key);
    }

    if (clear) {
      next.delete(clear);
    }

    setParams(next);
  };

  const show = (value: string) => change('genre', value);
  const pick = (value: AddedFilter) => change('added', added === value ? '' : value, 'addedBy');

  const releases = list.currentData?.pages.flatMap(page => page.items) ?? [];
  const loading = list.isFetching && !list.currentData;
  const error = list.isFetchNextPageError
    ? catalogError(list.error, 'Could not load more albums.')
    : list.isError
      ? catalogError(list.error, 'Could not load the Thesaurarium.')
      : null;

  const filtered = query !== '' || artistId !== '' || genre !== '' || added !== '' || addedBy !== '';

  return (
    <div>
      <ThesaurariumNav />

      {(hasAnime || genre !== '' || hasListeners || added !== '') && (
        <div className="catalog-filters">
          {(hasAnime || genre !== '') && (
            <div className="tabs" role="group" aria-label="Show">
              <button type="button" aria-pressed={genre === ''} onClick={() => show('')}>All</button>
              <button type="button" aria-pressed={genre === ANIME_GENRE} onClick={() => show(ANIME_GENRE)}>Anime scores</button>
            </div>
          )}
          {(hasListeners || added !== '') && (
            <div className="tabs" role="group" aria-label="Added">
              <button type="button" aria-pressed={added === 'mine'} onClick={() => pick('mine')}>{isAdmin ? 'Mine' : 'Curated'}</button>
              <button type="button" aria-pressed={added === 'others'} onClick={() => pick('others')}>
                {isAdmin ? 'Others' : 'From listeners'}
              </button>
            </div>
          )}
          {isAdmin && adders && adders.length > 0 && (
            <select aria-label="Added by" value={addedBy} onChange={event => change('addedBy', event.target.value, 'added')}>
              <option value="">Anyone</option>
              {adders.map(adder => (
                <option key={adder.id} value={adder.id}>{`${adder.name} (${adder.releases})`}</option>
              ))}
            </select>
          )}
        </div>
      )}

      {loading && <p className="status-line">Loading...</p>}
      {error && <p className="form-error">{error}</p>}

      {!loading && !error && releases.length === 0 && (
        <p className="status-line">
          {filtered ? 'Nothing found.' : 'No albums yet.'}
        </p>
      )}

      {!loading && releases.length > 0 && (
        <ul className="album-grid">
          {releases.map(release => (
            <li key={`${release.kind}-${release.id}`}>
              <CoverCard
                to={releasePath(release.kind, release.id)}
                cover={release.coverUri}
                kind={release.kind === 'album' ? 'Album' : 'Single'}
                title={release.title}
                sub={release.artists.join(', ') || 'Unknown'}
                meta={[
                  release.kind === 'album' ? 'Album' : 'Single',
                  yearOf(release.releaseDate),
                  `${release.songs} song${release.songs === 1 ? '' : 's'}`,
                  addedNote(release)
                ].filter(part => part.length > 0).join(' · ')}
              />
            </li>
          ))}
        </ul>
      )}

      {!loading && list.hasNextPage && (
        <div className="load-more">
          <button type="button" onClick={() => void list.fetchNextPage()} disabled={list.isFetchingNextPage}>
            {list.isFetchingNextPage ? 'Loading…' : 'Load more'}
          </button>
        </div>
      )}
    </div>
  );
};

export default ThesaurariumPage;
