import { useRef, useState } from 'react';
import { apiError } from '../api/errors';
import { isWaiting, useAddMusicMutation, useGetMusicRequestQuery } from '../api/musicApi';
import type { MusicRequest } from '../api/musicApi';
import type { StreamTone } from '../caligoStream';

const DownloadIcon = () => (
  <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4" />
    <polyline points="7 10 12 15 17 10" />
    <line x1="12" y1="15" x2="12" y2="3" />
  </svg>
);

const LoadingIcon = () => (
  <svg className="spinner" width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <line x1="12" y1="2" x2="12" y2="6" />
    <line x1="12" y1="18" x2="12" y2="22" />
    <line x1="4.93" y1="4.93" x2="7.76" y2="7.76" />
    <line x1="16.24" y1="16.24" x2="19.07" y2="19.07" />
    <line x1="2" y1="12" x2="6" y2="12" />
    <line x1="18" y1="12" x2="22" y2="12" />
    <line x1="4.93" y1="19.07" x2="7.76" y2="16.24" />
    <line x1="16.24" y1="7.76" x2="19.07" y2="4.93" />
  </svg>
);

const TONES: Record<MusicRequest['status'], StreamTone> = {
  queued: 'muted',
  fetching: 'main',
  awaiting_approval: 'done',
  published: 'done',
  duplicate: 'success',
  rejected: 'error',
  failed: 'error',
  cancelled: 'error',
  unresolved: 'error',
  removed: 'error'
};

const describe = (request: MusicRequest) =>
  request.status === 'failed' && request.message ? `${request.statusText} ${request.message}` : request.statusText;

const IngestPanel = () => {
  const [query, setQuery] = useState('');
  const [requestId, setRequestId] = useState<number | null>(null);
  const [failure, setFailure] = useState<string | null>(null);
  const [addMusic, { isLoading: sending }] = useAddMusicMutation();
  const input = useRef<HTMLInputElement>(null);

  const { currentData: request } = useGetMusicRequestQuery(requestId ?? 0, { skip: requestId === null });
  const waiting = requestId !== null && (request === undefined || isWaiting(request));

  useGetMusicRequestQuery(requestId ?? 0, { skip: !waiting, pollingInterval: 2000 });

  const ingest = async () => {
    const cleaned = query.trim();

    if (!cleaned || sending) {
      return;
    }

    setFailure(null);

    try {
      const queued = await addMusic(cleaned).unwrap();

      setQuery('');
      setRequestId(queued.requestId);
    } catch (err) {
      setFailure(apiError(err, 'CONNECTION ERROR'));
    } finally {
      window.setTimeout(() => input.current?.focus(), 0);
    }
  };

  const status = failure
    ? { text: failure, tone: 'error' as StreamTone }
    : request
      ? { text: describe(request), tone: TONES[request.status] }
      : sending ? { text: 'Sending...', tone: 'muted' as StreamTone } : null;

  return (
    <div className="acquisition-panel">
      <div className="input-container">
        <input
          ref={input}
          type="text"
          className="caligo-input"
          placeholder={sending ? 'Processing...' : 'Use Spotify Link or Search...'}
          autoComplete="off"
          maxLength={500}
          disabled={sending}
          value={query}
          aria-label="Spotify link or search"
          onChange={event => setQuery(event.target.value)}
          onKeyDown={event => {
            if (event.key === 'Enter') ingest();
          }}
        />
        <button type="button" className="acquire-btn" title="Ingest" aria-label="Ingest" onClick={ingest} disabled={sending}>
          {sending || waiting ? <LoadingIcon /> : <DownloadIcon />}
        </button>
      </div>
      {status && <div className={`status-line ingest-status ${status.tone}`}>{`> ${status.text}`}</div>}
    </div>
  );
};

export default IngestPanel;
