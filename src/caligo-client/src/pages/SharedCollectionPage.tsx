import { useParams } from 'react-router-dom';
import { useGetSharedCollectionQuery } from '../api/collectionsApi';
import { catalogError, statusOf } from '../catalog';
import { collectionRows } from '../collections';
import DetailHeader from '../components/DetailHeader';
import TrackList from '../components/TrackList';

const SharedCollectionPage = () => {
  const { token = '' } = useParams<{ token: string }>();
  const { currentData: shared, error } = useGetSharedCollectionQuery(token);

  if (error) {
    return (
      <p className="form-error">
        {statusOf(error) === 404 ? 'This link no longer works.' : catalogError(error, 'Could not load this collection.')}
      </p>
    );
  }

  if (!shared) {
    return <p className="status-line">Loading...</p>;
  }

  const count = shared.titles.length;

  return (
    <article className="post-detail">
      <DetailHeader cover={shared.titles.find(title => title.coverUri)?.coverUri} title={shared.name} kind="Collection">
        <p className="post-meta">
          Shared collection · {count} title{count === 1 ? '' : 's'}
          {shared.owner && ` · by ${shared.owner}`}
        </p>
      </DetailHeader>

      <section className="catalog-section">
        <TrackList tracks={collectionRows(shared.titles)} album={shared.name} download={shared.name} />
      </section>
    </article>
  );
};

export default SharedCollectionPage;
