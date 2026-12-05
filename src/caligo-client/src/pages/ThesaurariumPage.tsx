import { useSearchParams } from 'react-router-dom';
import { ANIME_GENRE, useGetReleasesInfiniteQuery } from '../api/catalogApi';
import { catalogError, yearOf } from '../catalog';
import CoverCard from '../components/CoverCard';
import ThesaurariumNav from '../components/ThesaurariumNav';
import { releasePath } from '../thesaurarium';

const ThesaurariumPage = () => {
  const [params, setParams] = useSearchParams();
  const query = params.get('query') ?? '';
  const artistId = params.get('artistId') ?? '';
  const genre = params.get('genre') === ANIME_GENRE ? ANIME_GENRE : '';

  const list = useGetReleasesInfiniteQuery({
    query: query || undefined,
    artistId: artistId || undefined,
    genre: genre || undefined
  });
  const anime = useGetReleasesInfiniteQuery({ genre: ANIME_GENRE });
  const hasAnime = (anime.currentData?.pages[0]?.items.length ?? 0) > 0;

  const show = (value: string) => {
    const next = new URLSearchParams(params);

    if (value) {
      next.set('genre', value);
    } else {
      next.delete('genre');
    }

    setParams(next);
  };

  const releases = list.currentData?.pages.flatMap(page => page.items) ?? [];
  const loading = list.isFetching && !list.currentData;
  const error = list.isFetchNextPageError
    ? catalogError(list.error, 'Could not load more albums.')
    : list.isError
      ? catalogError(list.error, 'Could not load the Thesaurarium.')
      : null;

  const filtered = query !== '' || artistId !== '' || genre !== '';

  return (
    <div>
      <ThesaurariumNav />

      {(hasAnime || genre !== '') && (
        <div className="catalog-filters">
          <div className="tabs" role="group" aria-label="Show">
            <button type="button" aria-pressed={genre === ''} onClick={() => show('')}>All</button>
            <button type="button" aria-pressed={genre === ANIME_GENRE} onClick={() => show(ANIME_GENRE)}>Anime scores</button>
          </div>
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
                  `${release.songs} song${release.songs === 1 ? '' : 's'}`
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
