import { Link, useSearchParams } from 'react-router-dom';
import { useSearchByMeaningQuery } from '../api/meaningApi';

const KIND: Record<string, string> = { post: 'Post', title: 'Title', artist: 'Artist' };

const MeaningSearchPage = () => {
  const [params] = useSearchParams();
  const q = (params.get('q') ?? '').trim();
  const { currentData: results, isFetching, error } = useSearchByMeaningQuery(q, { skip: q.length === 0 });

  return (
    <div>
      <h1>Search by meaning</h1>
      <p className="lede">Finds posts, songs and films that are about what you typed, even when the words are different.</p>

      {q.length === 0 && <p className="status-line">Type what you are looking for in the search box.</p>}
      {q.length > 0 && isFetching && <p className="status-line">Searching...</p>}
      {error && !isFetching && <p className="form-error">Could not search right now.</p>}
      {results && !results.enabled && !isFetching && <p className="status-line">Search by meaning isn't available right now.</p>}
      {results?.enabled && !isFetching && results.hits.length === 0 && <p className="status-line">Nothing close to that yet.</p>}

      {results?.enabled && !isFetching && results.hits.length > 0 && (
        <ul className="dashboard-list meaning-results">
          {results.hits.map(hit => (
            <li key={`${hit.kind}-${hit.id}`}>
              <Link to={hit.url}>{hit.title}</Link>
              <span className="post-meta"> · {[KIND[hit.kind] ?? hit.kind, hit.subtitle].filter(Boolean).join(' · ')}</span>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
};

export default MeaningSearchPage;
