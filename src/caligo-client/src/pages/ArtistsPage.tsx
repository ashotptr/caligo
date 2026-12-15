import { useSearchParams } from 'react-router-dom';
import { useGetArtistsInfiniteQuery, useGetReleaseFiltersQuery } from '../api/catalogApi';
import type { ArtistSort } from '../api/catalogApi';
import { catalogError } from '../catalog';
import CoverCard from '../components/CoverCard';
import ThesaurariumNav from '../components/ThesaurariumNav';
import { artistPath } from '../thesaurarium';

const artistSort = (value: string | null): ArtistSort | '' => (value === 'songs' || value === 'plays' ? value : '');

const ArtistsPage = () => {
  const [params, setParams] = useSearchParams();
  const activeQuery = params.get('query') ?? '';
  const sort = artistSort(params.get('sort'));
  const { currentData: choices } = useGetReleaseFiltersQuery();

  const list = useGetArtistsInfiniteQuery({ query: activeQuery || undefined, sort: sort || undefined });
  const { currentData: found, error: loadError, isFetching } = list;
  const artists = found?.pages.flatMap(page => page.items) ?? [];
  const loading = isFetching && !found;
  const error = loadError ? catalogError(loadError, 'Could not load the artists.') : null;

  const order = (value: string) => {
    const next = new URLSearchParams(params);

    if (value) {
      next.set('sort', value);
    } else {
      next.delete('sort');
    }

    setParams(next);
  };

  return (
    <div>
      <ThesaurariumNav />

      <div className="catalog-filters filter-picks">
        <select aria-label="Order" value={sort} onChange={event => order(event.target.value)}>
          <option value="">A to Z</option>
          <option value="songs">Most songs</option>
          <option value="plays" disabled={!choices?.played && sort !== 'plays'}>Most played</option>
        </select>
      </div>

      {loading && <p className="status-line">Loading artists…</p>}
      {error && <p className="form-error">{error}</p>}

      {!loading && !error && artists.length === 0 && (
        <p className="status-line">
          {activeQuery ? `No artist matches “${activeQuery}”.` : 'No artists yet.'}
        </p>
      )}

      {artists.length > 0 && (
        <ul className="album-grid">
          {artists.map(artist => (
            <li key={artist.artistId}>
              <CoverCard
                to={artistPath(artist.artistId)}
                cover={artist.coverUri}
                kind="Artist"
                title={artist.name}
                sub="Artist"
                meta={`${artist.songs} song${artist.songs === 1 ? '' : 's'}`}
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

export default ArtistsPage;
