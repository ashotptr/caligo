import { useEffect, useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { apiError } from '../api/errors';
import {
  archivedCoverUrl,
  fileSize,
  isWaiting,
  useCancelMusicRequestMutation,
  useGetMusicRequestsQuery,
  useGetMusicSourcesQuery,
  useGetSuggestionsQuery,
  useGetPendingQuery,
  useGetRemovalsQuery,
  usePublishMusicMutation,
  useRejectMusicMutation,
  useRestoreRemovalMutation,
  useRetryRemovalMutation
} from '../api/musicApi';
import type { MusicRequestCount, PendingMusic, Removal } from '../api/musicApi';
import { formatDay } from '../catalog';
import AddListTab from '../components/curation/AddListTab';
import ArtistsTab from '../components/curation/ArtistsTab';
import FreeMusicTab from '../components/curation/FreeMusicTab';
import RadioTab from '../components/curation/RadioTab';
import ScheduleTab from '../components/curation/ScheduleTab';
import SuggestedTab from '../components/curation/SuggestedTab';
import IngestPanel from '../components/IngestPanel';
import { useAuth, useToast } from '../store/hooks';
import { THESAURARIUM } from '../thesaurarium';

const REMOVAL_STATUS: Record<Removal['status'], string> = {
  removing: 'Removing',
  removed: 'Removed',
  failed: 'Files not deleted',
  restoring: 'Restoring',
  restored: 'Restored'
};

const ArchivedCover = ({ removal }: { removal: Removal }) => {
  const [url, setUrl] = useState<string | null>(null);

  useEffect(() => {
    if (!removal.hasCover) {
      return;
    }

    let current: string | null = null;
    let cancelled = false;

    archivedCoverUrl(removal.removalId)
      .then(created => {
        if (cancelled) {
          URL.revokeObjectURL(created);
        } else {
          current = created;
          setUrl(created);
        }
      })
      .catch(() => undefined);

    return () => {
      cancelled = true;

      if (current) {
        URL.revokeObjectURL(current);
      }
    };
  }, [removal.removalId, removal.hasCover]);

  return url ? <img className="removal-cover" src={url} alt="" /> : <div className="removal-cover" />;
};

const REQUEST_PAGE = 200;

const COUNT_WORDS: Record<string, string> = {
  fetching: 'downloading',
  queued: 'waiting in line',
  awaiting_approval: 'waiting to be published',
  failed: "couldn't be added",
  unresolved: 'not found',
  duplicate: 'already in the Thesaurarium',
  published: 'published',
  rejected: 'not accepted',
  removed: 'removed earlier',
  cancelled: 'cancelled'
};

const countLine = (counts: MusicRequestCount[]) =>
  Object.keys(COUNT_WORDS)
    .map(status => ({ status, count: counts.find(entry => entry.status === status)?.count ?? 0 }))
    .filter(entry => entry.count > 0)
    .map(entry => `${entry.count} ${COUNT_WORDS[entry.status]}`)
    .join(' · ');

const RequestsList = () => {
  const toast = useToast();
  const { hasRole } = useAuth();
  const [limit, setLimit] = useState(REQUEST_PAGE);
  const { data: list, currentData, error } = useGetMusicRequestsQuery(limit);
  const requests = list?.requests;
  const waiting = requests?.some(request => isWaiting(request)) ?? false;
  const [cancel] = useCancelMusicRequestMutation();

  useGetMusicRequestsQuery(limit, { skip: !waiting, pollingInterval: 5000 });

  if (error) {
    return <p className="form-error">{apiError(error, 'Could not load the requests.')}</p>;
  }

  if (!list || !requests) {
    return <p className="status-line">Loading...</p>;
  }

  if (requests.length === 0) {
    return <p className="status-line">Nothing has been asked for yet.</p>;
  }

  return (
    <>
      <p className="status-line">{list.total} asked for: {countLine(list.counts)}</p>
      <div className="data-table-wrap">
        <table className="data-table">
          <thead>
            <tr>
              <th>Asked for</th>
              {hasRole('Admin') && <th>By</th>}
              <th>When</th>
              <th>Status</th>
              <th />
            </tr>
          </thead>
          <tbody>
            {requests.map(request => (
              <tr key={request.requestId}>
                <td>{request.title ?? request.query}</td>
                {hasRole('Admin') && <td>{request.ownerName}</td>}
                <td>{formatDay(request.createdAt)}</td>
                <td>
                  {request.statusText}
                  {request.message && request.status !== 'awaiting_approval' && request.status !== 'duplicate' && (
                    <span className="hint"> {request.message}</span>
                  )}
                </td>
                <td>
                  {request.status === 'queued' && (
                    <button type="button" className="link-button" onClick={() => cancel(request.requestId).unwrap().catch(failure => toast(apiError(failure, 'Could not cancel it.')))}>
                      Cancel
                    </button>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {list.total > requests.length && (
        <div className="album-actions">
          <span className="status-line">Showing {requests.length} of {list.total}.</span>
          <button type="button" className="btn-secondary" disabled={!currentData} onClick={() => setLimit(limit + REQUEST_PAGE)}>
            {currentData ? 'Show more' : 'Loading...'}
          </button>
        </div>
      )}
    </>
  );
};

const PendingItem = ({ item }: { item: PendingMusic }) => {
  const toast = useToast();
  const [publish, { isLoading: publishing }] = usePublishMusicMutation();
  const [reject, { isLoading: rejecting }] = useRejectMusicMutation();
  const [rejectingOpen, setRejectingOpen] = useState(false);
  const [reason, setReason] = useState('');
  const release = item.albumId ? { kind: 'album' as const, id: item.albumId } : item.singleId ? { kind: 'single' as const, id: item.singleId } : null;

  const approve = async () => {
    try {
      await publish(item.folder).unwrap();
      toast(`${item.title} is published.`);
    } catch (failure) {
      toast(apiError(failure, 'Could not publish it.'));
    }
  };

  const decline = async () => {
    if (!release) {
      return;
    }

    try {
      await reject({ ...release, reason: reason.trim() }).unwrap();
      toast(`${item.title} was not accepted and its files were deleted.`);
    } catch (failure) {
      toast(apiError(failure, 'Could not reject it.'));
    }
  };

  return (
    <li>
      {item.coverUri ? <img className="removal-cover" src={item.coverUri} alt="" /> : <div className="removal-cover" />}
      <div className="removal-body">
        <p className="removal-title">
          {release ? <Link to={`${THESAURARIUM}/${release.kind}s/${release.id}`}>{item.title}</Link> : item.title}
          {` · ${item.artist}`}
        </p>
        <p className="post-meta">
          {item.tracks} song{item.tracks === 1 ? '' : 's'} ·{' '}
          {item.owners.length > 0 ? `asked for by ${item.owners.join(', ')}` : 'new release by an artist you watch'}
          {item.requestedAt ? ` · ${formatDay(item.requestedAt)}` : ''}
        </p>
        {item.genericArtist && (
          <p className="hint">
            {`"${item.artist}" doesn't look like a real artist. Set the real artists on its page before you publish it.`}
          </p>
        )}
        <div className="album-actions">
          <button type="button" disabled={publishing || rejecting} onClick={approve}>Publish</button>
          <button type="button" className="btn-secondary" disabled={!release || publishing || rejecting} onClick={() => setRejectingOpen(open => !open)}>
            Reject
          </button>
          {!release && <span className="hint">It appears here once it is imported, within a minute.</span>}
        </div>
        {rejectingOpen && release && (
          <div className="removal-reason">
            <textarea value={reason} onChange={event => setReason(event.target.value)} rows={2} maxLength={400} placeholder="Why it isn't accepted" />
            <div className="album-actions">
              <button type="button" disabled={rejecting || !reason.trim()} onClick={decline}>
                {rejecting ? 'Deleting...' : 'Reject and delete its files'}
              </button>
            </div>
          </div>
        )}
      </div>
    </li>
  );
};

const PendingList = () => {
  const { currentData: pending, error } = useGetPendingQuery();

  if (error) {
    return <p className="form-error">{apiError(error, 'Could not load what is waiting.')}</p>;
  }

  if (!pending) {
    return <p className="status-line">Loading...</p>;
  }

  if (pending.length === 0) {
    return <p className="status-line">Nothing is waiting to be published.</p>;
  }

  return (
    <ul className="removal-list">
      {pending.map(item => <PendingItem key={item.folder} item={item} />)}
    </ul>
  );
};

const RemovedList = () => {
  const toast = useToast();
  const { currentData: removals, error } = useGetRemovalsQuery();
  const [retry, { isLoading: retrying }] = useRetryRemovalMutation();
  const [restore, { isLoading: restoring }] = useRestoreRemovalMutation();
  const { data: sources } = useGetMusicSourcesQuery();

  const tryAgain = async (removal: Removal) => {
    try {
      const result = await retry(removal.removalId).unwrap();

      toast(result.status === 'removed' ? `${removal.title} was removed.` : 'The files still could not be deleted.');
    } catch (failure) {
      toast(apiError(failure, 'Could not try again.'));
    }
  };

  const bringBack = async (removal: Removal) => {
    try {
      await restore(removal.removalId).unwrap();
      toast(`${removal.title} is being downloaded again. It comes back by itself when it's done.`);
    } catch (failure) {
      toast(apiError(failure, 'Could not restore it.'));
    }
  };

  if (error) {
    return <p className="form-error">{apiError(error, 'Could not load the removed music.')}</p>;
  }

  if (!removals) {
    return <p className="status-line">Loading...</p>;
  }

  if (removals.length === 0) {
    return <p className="status-line">Nothing has been removed.</p>;
  }

  return (
    <ul className="removal-list">
      {removals.map(removal => (
        <li key={removal.removalId}>
          <ArchivedCover removal={removal} />
          <div className="removal-body">
            <p className="removal-title">
              {removal.title}{removal.artist ? ` · ${removal.artist}` : ''}
              <span className={`tag removal-status ${removal.status}`}>{REMOVAL_STATUS[removal.status]}</span>
            </p>
            <p className="post-meta">
              {formatDay(removal.removedAt)}{removal.removedByName ? ` by ${removal.removedByName}` : ''}: {removal.reason}
            </p>
            <p className="post-meta">
              {removal.stats.plays} plays · {removal.stats.ratings} ratings · {removal.stats.comments} comments ·
              {` ${removal.stats.collections} collections · ${removal.stats.files} files (${fileSize(removal.stats.bytes)})`}
            </p>
            <div className="album-actions">
              {removal.status === 'failed' && (
                <button type="button" className="btn-secondary" disabled={retrying} onClick={() => tryAgain(removal)}>Try again</button>
              )}
              {removal.status === 'removed' && (sources?.spotify || sources?.deezer) && (
                <button type="button" className="btn-secondary" disabled={restoring} onClick={() => bringBack(removal)}>Restore</button>
              )}
            </div>
            {removal.message && (
              <details className="removal-log">
                <summary>What happened</summary>
                <pre>{removal.message}</pre>
              </details>
            )}
          </div>
        </li>
      ))}
    </ul>
  );
};

const TABS = [
  { key: 'requests', label: 'Requests', admin: false, needs: null },
  { key: 'add', label: 'Add a list', admin: false, needs: 'lookup' },
  { key: 'free', label: 'Free music', admin: false, needs: 'jamendo' },
  { key: 'suggested', label: 'Suggested', admin: false, needs: 'lookup' },
  { key: 'pending', label: 'Pending', admin: true, needs: null },
  { key: 'removed', label: 'Removed', admin: true, needs: null },
  { key: 'schedule', label: 'Schedule', admin: true, needs: 'lookup' },
  { key: 'artists', label: 'Artists', admin: true, needs: 'lookup' },
  { key: 'radio', label: 'Radio', admin: true, needs: null }
] as const;

type Tab = (typeof TABS)[number]['key'];

const CurationPage = () => {
  const { hasRole } = useAuth();
  const [params, setParams] = useSearchParams();
  const { data: sources } = useGetMusicSourcesQuery();
  const ready = { lookup: Boolean(sources?.spotify || sources?.deezer), jamendo: Boolean(sources?.jamendo) };
  const { data: suggestions = [] } = useGetSuggestionsQuery(undefined, { skip: !ready.lookup });
  const tabs = TABS.filter(option =>
    (!option.admin || hasRole('Admin'))
    && (option.needs === null || ready[option.needs])
    && (option.key !== 'suggested' || suggestions.length > 0));
  const tab: Tab = tabs.find(option => option.key === params.get('tab'))?.key ?? 'requests';

  return (
    <div className="stats-page">
      <h1>Curation</h1>
      {ready.lookup && <IngestPanel />}
      <p className="hint">
        New music stays private until an admin publishes it.
        {hasRole('Admin') && <> To remove an album or a single, open it in the <Link to={THESAURARIUM}>Thesaurarium</Link>.</>}
      </p>

      <div className="tabs" role="group" aria-label="Curation">
        {tabs.map(option => (
          <button key={option.key} type="button" aria-pressed={tab === option.key} onClick={() => setParams({ tab: option.key })}>
            {option.label}
          </button>
        ))}
      </div>

      {tab === 'requests' && <RequestsList />}
      {tab === 'add' && <AddListTab />}
      {tab === 'free' && <FreeMusicTab />}
      {tab === 'suggested' && <SuggestedTab />}
      {tab === 'pending' && <PendingList />}
      {tab === 'removed' && <RemovedList />}
      {tab === 'schedule' && <ScheduleTab />}
      {tab === 'artists' && <ArtistsTab />}
      {tab === 'radio' && <RadioTab />}
    </div>
  );
};

export default CurationPage;
