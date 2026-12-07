import { skipToken } from '@reduxjs/toolkit/query';
import { useState } from 'react';
import { Link } from 'react-router-dom';
import { apiError } from '../api/errors';
import { useAddMusicListMutation } from '../api/musicApi';
import {
  type Screenshot,
  type ScreenshotItem,
  type ScreenshotStatus,
  useCompareScreenshotsQuery,
  useDeleteScreenshotMutation,
  useGetScreenshotQuery,
  useGetScreenshotStatusQuery,
  useGetScreenshotsQuery,
  useReadScreenshotsMutation
} from '../api/screenshotsApi';
import { formatDate } from '../dates';
import { useAuth } from '../store/hooks';
import { artistPath, titlePath } from '../thesaurarium';

const MAX_PICTURES = 6;
const MAX_BYTES = 10 * 1024 * 1024;

const plural = (count: number, one: string, many: string) => `${count} ${count === 1 ? one : many}`;

const ScreenshotsPage = () => {
  const { isAuthenticated } = useAuth();
  const { data: status, isLoading } = useGetScreenshotStatusQuery();

  if (isLoading) {
    return <p className="status-line">Loading...</p>;
  }

  return (
    <div>
      <h1>Screenshots</h1>
      {!status?.open && <p className="status-line">Reading screenshots is closed right now.</p>}
      {status?.open && !isAuthenticated && (
        <p className="status-line"><Link to="/login">Sign in</Link> to read your screenshots.</p>
      )}
      {status?.open && isAuthenticated && <Reader status={status} />}
    </div>
  );
};

const Reader = ({ status }: { status: ScreenshotStatus }) => {
  const [files, setFiles] = useState<File[]>([]);
  const [problem, setProblem] = useState<string | null>(null);
  const [openId, setOpenId] = useState<number | null>(null);
  const [read, { isLoading: reading }] = useReadScreenshotsMutation();
  const { data: opened } = useGetScreenshotQuery(openId ?? skipToken);

  const pick = (list: FileList | null) => {
    const chosen = Array.from(list ?? []);

    if (chosen.length > MAX_PICTURES) {
      setProblem(`Pick up to ${MAX_PICTURES} pictures.`);
    } else if (chosen.some(file => file.size > MAX_BYTES)) {
      setProblem('Each picture must be under 10 MB.');
    } else {
      setProblem(null);
      setFiles(chosen);
      return;
    }

    setFiles([]);
  };

  const submit = async () => {
    setProblem(null);

    try {
      const result = await read(files).unwrap();
      setFiles([]);
      setOpenId(result.id);
    } catch (failure) {
      setProblem(apiError(failure, "The screenshots couldn't be read. Try again."));
    }
  };

  return (
    <>
      <p className="lede">
        Add screenshots of your Wrapped or of a playlist. You get the artists and songs in them, a short note about them,
        and links to what's already here.
      </p>
      {status.readsLeft !== null && (
        <p className="status-line">{status.readsLeft} of {status.dailyReads} reads left today.</p>
      )}

      <div className="album-actions">
        <input
          type="file"
          aria-label="Pictures"
          accept="image/png,image/jpeg,image/webp"
          multiple
          disabled={reading}
          onChange={event => pick(event.target.files)}
        />
        <button type="button" disabled={reading || files.length === 0 || status.readsLeft === 0} onClick={submit}>
          {reading ? 'Reading...' : 'Read'}
        </button>
      </div>
      {reading && <p className="status-line">This takes up to a minute.</p>}
      {problem && <p className="form-error">{problem}</p>}

      {opened && <ReadView screenshot={opened} />}
      <YourReads onOpen={setOpenId} />
    </>
  );
};

const ItemLine = ({ item }: { item: ScreenshotItem }) => {
  const link = item.contentId !== null ? titlePath(item.contentId) : item.artistId !== null ? artistPath(item.artistId) : null;

  return (
    <li>
      {item.position}. {link ? <Link to={link}>{item.name}</Link> : item.name}
      {item.artist && <span className="post-meta"> · {item.artist}</span>}
      {item.kind !== 'Genre' && !link && <span className="post-meta"> · not here yet</span>}
    </li>
  );
};

const ReadView = ({ screenshot }: { screenshot: Screenshot }) => {
  const { hasRole } = useAuth();
  const [addList, { isLoading: adding }] = useAddMusicListMutation();
  const [sent, setSent] = useState<string | null>(null);
  const lines = [...new Set(screenshot.items.map(item => item.curationLine).filter((line): line is string => !!line))];
  const sections: [string, ScreenshotItem['kind']][] = screenshot.kind === 'Wrapped'
    ? [['Top artists', 'Artist'], ['Top songs', 'Song'], ['Top genres', 'Genre']]
    : [['Songs', 'Song']];
  const facts = [
    screenshot.service,
    screenshot.minutesListened !== null ? `${screenshot.minutesListened.toLocaleString()} minutes listened` : null,
    `from ${plural(screenshot.pictures, 'picture', 'pictures')}`
  ].filter(Boolean);

  const addToCuration = async () => {
    try {
      const result = await addList(lines.join('\n')).unwrap();
      setSent(`Sent to Curation: ${result.queued} in line, ${result.alreadyWaiting} already waiting, ${result.refused} refused.`);
    } catch (failure) {
      setSent(apiError(failure, "Couldn't send them to Curation."));
    }
  };

  return (
    <section className="catalog-section">
      <h2>{screenshot.title}</h2>
      <p className="post-meta">{facts.join(' · ')}</p>
      <p className="lede">{screenshot.summary}</p>

      {sections.map(([heading, kind]) => {
        const items = screenshot.items.filter(item => item.kind === kind);

        return items.length === 0 ? null : (
          <div key={kind}>
            <h3>{heading}</h3>
            <ul className="dashboard-list">{items.map((item, index) => <ItemLine key={index} item={item} />)}</ul>
          </div>
        );
      })}

      {screenshot.dropped > 0 && (
        <p className="hint">
          {screenshot.dropped === 1
            ? "1 name was left out because it wasn't in the pictures."
            : `${screenshot.dropped} names were left out because they weren't in the pictures.`}
        </p>
      )}

      {hasRole('Admin', 'Writer') && lines.length > 0 && (
        <div className="album-actions">
          <button type="button" className="btn-secondary" disabled={adding || sent !== null} onClick={addToCuration}>
            Add {plural(lines.length, 'album', 'albums')} to Curation
          </button>
        </div>
      )}
      {sent && <p className="status-line">{sent}</p>}

      <details className="removal-log">
        <summary>What was read</summary>
        <pre>{screenshot.screenText}</pre>
      </details>
    </section>
  );
};

const YourReads = ({ onOpen }: { onOpen: (id: number) => void }) => {
  const { data: reads = [] } = useGetScreenshotsQuery();
  const [remove] = useDeleteScreenshotMutation();
  const [picked, setPicked] = useState<number[]>([]);
  const [pair, setPair] = useState<{ a: number; b: number } | null>(null);
  const { data: match, error } = useCompareScreenshotsQuery(pair ?? skipToken);

  if (reads.length === 0) {
    return null;
  }

  const toggle = (id: number) =>
    setPicked(current => current.includes(id) ? current.filter(other => other !== id) : [...current, id].slice(-2));

  return (
    <section className="catalog-section">
      <h2>Your reads</h2>
      <ul className="dashboard-list">
        {reads.map(read => (
          <li key={read.id}>
            <button type="button" className="link-button" onClick={() => onOpen(read.id)}>{read.title}</button>
            <span className="post-meta"> · {formatDate(read.createdAt)} </span>
            {read.kind === 'Wrapped' && (
              <label className="post-meta">
                <input type="checkbox" checked={picked.includes(read.id)} onChange={() => toggle(read.id)} /> compare
              </label>
            )}
            <button type="button" className="link-button danger" onClick={() => remove(read.id)}>Delete</button>
          </li>
        ))}
      </ul>

      {picked.length === 2 && (
        <div className="album-actions">
          <button type="button" onClick={() => setPair({ a: picked[0], b: picked[1] })}>Compare the two</button>
        </div>
      )}
      {error && <p className="form-error">{apiError(error, "Couldn't compare them.")}</p>}
      {match && pair && (
        <div>
          <p className="lede">Taste match: {match.score}%</p>
          {match.sharedArtists.length > 0 && <p>Both like {match.sharedArtists.join(', ')}.</p>}
          {match.sharedSongs.length > 0 && <p>Shared songs: {match.sharedSongs.join(', ')}.</p>}
          {match.sharedGenres.length > 0 && <p>Shared genres: {match.sharedGenres.join(', ')}.</p>}
          {match.score === 0 && <p className="status-line">Nothing in common yet.</p>}
        </div>
      )}
    </section>
  );
};

export default ScreenshotsPage;
