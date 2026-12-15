import { useSearchParams } from 'react-router-dom';
import { ANIME_GENRE, useGetReleaseFiltersQuery, useGetReleasesInfiniteQuery } from '../api/catalogApi';
import type { AddedFilter, ReleaseKind, ReleaseSort } from '../api/catalogApi';
import { useGetAddersQuery } from '../api/musicApi';
import { catalogError, yearOf } from '../catalog';
import CoverCard from '../components/CoverCard';
import ThesaurariumNav from '../components/ThesaurariumNav';
import { useAuth } from '../store/hooks';
import { releasePath } from '../thesaurarium';
import type { ReleaseSummary } from '../types';

const addedFilter = (value: string | null): AddedFilter | '' =>
  value === 'mine' || value === 'others' || value === 'new' ? value : '';

const kindFilter = (value: string | null): ReleaseKind | '' => (value === 'album' || value === 'single' ? value : '');

const SORTS: ReleaseSort[] = ['added', 'newest', 'oldest', 'plays'];

const sortFilter = (value: string | null): ReleaseSort | '' => SORTS.find(sort => sort === value) ?? '';

const decadeFilter = (value: string | null) => {
  const decade = Number(value);

  return Number.isInteger(decade) && decade >= 1900 && decade <= 2090 && decade % 10 === 0 ? decade : 0;
};

const addedNote = (release: ReleaseSummary) =>
  release.newRelease
    ? 'New release'
    : release.curated === false
      ? (release.addedBy ? `Added by ${release.addedBy}` : 'From a listener')
      : '';

const ThesaurariumPage = () => {
  const [params, setParams] = useSearchParams();
  const query = params.get('query') ?? '';
  const artistId = params.get('artistId') ?? '';
  const genre = (params.get('genre') ?? '').trim();
  const animeOnly = genre === ANIME_GENRE;
  const kind = kindFilter(params.get('kind'));
  const decade = decadeFilter(params.get('decade'));
  const sort = sortFilter(params.get('sort'));
  const { hasRole } = useAuth();
  const isAdmin = hasRole('Admin');
  const added = addedFilter(params.get('added'));
  const addedBy = isAdmin ? params.get('addedBy') ?? '' : '';

  const list = useGetReleasesInfiniteQuery({
    query: query || undefined,
    artistId: artistId || undefined,
    genre: genre || undefined,
    added: added || undefined,
    addedBy: addedBy || undefined,
    kind: kind || undefined,
    decade: decade || undefined,
    sort: sort || undefined
  });
  const { currentData: choices } = useGetReleaseFiltersQuery();
  const hasListeners = isAdmin || (choices?.listeners ?? 0) > 0 || added === 'others';
  const hasNew = (choices?.newReleases ?? 0) > 0 || added === 'new';
  const anime = useGetReleasesInfiniteQuery({ genre: ANIME_GENRE });
  const hasAnime = (anime.currentData?.pages[0]?.items.length ?? 0) > 0;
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
  const clear = () => setParams(new URLSearchParams());

  const genres = (choices?.genres ?? []).filter(choice => choice.name.toLowerCase() !== ANIME_GENRE);
  const pickedGenre = animeOnly ? '' : genres.find(choice => choice.name.toLowerCase() === genre.toLowerCase())?.name ?? genre;
  const genreOptions = pickedGenre && !genres.some(choice => choice.name === pickedGenre)
    ? [{ name: pickedGenre, releases: 0 }, ...genres]
    : genres;
  const decades = choices?.decades ?? [];
  const decadeOptions = decade && !decades.some(choice => choice.decade === decade) ? [{ decade, releases: 0 }, ...decades] : decades;
  const dated = decades.length > 0;
  const played = choices?.played ?? false;
  const mixed = ((choices?.albums ?? 0) > 0 && (choices?.singles ?? 0) > 0) || kind !== '';
  const counted = (label: string, releases: number) => (releases > 0 ? `${label} (${releases})` : label);
  const pick = (value: AddedFilter) => change('added', added === value ? '' : value, 'addedBy');

  const releases = list.currentData?.pages.flatMap(page => page.items) ?? [];
  const loading = list.isFetching && !list.currentData;
  const error = list.isFetchNextPageError
    ? catalogError(list.error, 'Could not load more albums.')
    : list.isError
      ? catalogError(list.error, 'Could not load the Thesaurarium.')
      : null;

  const filtered = query !== '' || artistId !== '' || genre !== '' || added !== '' || addedBy !== '';
  const changed = filtered || kind !== '' || decade !== 0 || sort !== '';

  return (
    <div>
      <ThesaurariumNav />

      {(hasAnime || animeOnly || hasListeners || hasNew) && (
        <div className="catalog-filters">
          {(hasAnime || animeOnly) && (
            <div className="tabs" role="group" aria-label="Show">
              <button type="button" aria-pressed={!animeOnly} onClick={() => animeOnly && show('')}>All</button>
              <button type="button" aria-pressed={animeOnly} onClick={() => show(ANIME_GENRE)}>Anime scores</button>
            </div>
          )}
          {(hasListeners || hasNew) && (
            <div className="tabs" role="group" aria-label="Added">
              <button type="button" aria-pressed={added === 'mine'} onClick={() => pick('mine')}>{isAdmin ? 'Mine' : 'Curated'}</button>
              {hasNew && (
                <button type="button" aria-pressed={added === 'new'} onClick={() => pick('new')}>New releases</button>
              )}
              {hasListeners && (
                <button type="button" aria-pressed={added === 'others'} onClick={() => pick('others')}>
                  {isAdmin ? 'Others' : 'From listeners'}
                </button>
              )}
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

      <div className="catalog-filters filter-picks">
        {mixed && (
          <select aria-label="Type" value={kind} onChange={event => change('kind', event.target.value)}>
            <option value="">Albums and singles</option>
            <option value="album">{counted('Albums', choices?.albums ?? 0)}</option>
            <option value="single">{counted('Singles', choices?.singles ?? 0)}</option>
          </select>
        )}
        {!animeOnly && genreOptions.length > 0 && (
          <select aria-label="Genre" value={pickedGenre} onChange={event => change('genre', event.target.value)}>
            <option value="">Any genre</option>
            {genreOptions.map(choice => (
              <option key={choice.name} value={choice.name}>{counted(choice.name, choice.releases)}</option>
            ))}
          </select>
        )}
        {decadeOptions.length > 0 && (
          <select aria-label="Decade" value={decade || ''} onChange={event => change('decade', event.target.value)}>
            <option value="">Any year</option>
            {decadeOptions.map(choice => (
              <option key={choice.decade} value={choice.decade}>{counted(`${choice.decade}s`, choice.releases)}</option>
            ))}
          </select>
        )}
        <select aria-label="Order" value={sort} onChange={event => change('sort', event.target.value)}>
          <option value="">A to Z</option>
          <option value="added">Recently added</option>
          <option value="newest" disabled={!dated && sort !== 'newest'}>Newest first</option>
          <option value="oldest" disabled={!dated && sort !== 'oldest'}>Oldest first</option>
          <option value="plays" disabled={!played && sort !== 'plays'}>Most played</option>
        </select>
        {changed && (
          <button type="button" className="link-button" onClick={clear}>Clear</button>
        )}
      </div>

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
