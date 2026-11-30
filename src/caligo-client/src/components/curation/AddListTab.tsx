import { useState } from 'react';
import type { ChangeEvent } from 'react';
import { apiError } from '../../api/errors';
import { useAddMusicListMutation } from '../../api/musicApi';
import type { ListResult } from '../../api/musicApi';

const OUTCOME: Record<'queued' | 'waiting' | 'refused', string> = {
  queued: 'In line',
  waiting: 'Already in line',
  refused: 'Not added'
};

const AddListTab = () => {
  const [text, setText] = useState('');
  const [result, setResult] = useState<ListResult | null>(null);
  const [failure, setFailure] = useState<string | null>(null);
  const [addList, { isLoading: sending }] = useAddMusicListMutation();

  const upload = async (event: ChangeEvent<HTMLInputElement>) => {
    const file = event.target.files?.[0];

    if (file) {
      setText(await file.text());
    }

    event.target.value = '';
  };

  const send = async () => {
    setFailure(null);
    setResult(null);

    try {
      setResult(await addList(text).unwrap());
      setText('');
    } catch (err) {
      setFailure(apiError(err, 'Could not add the list.'));
    }
  };

  return (
    <section className="stats-section">
      <p className="hint">
        One album per line: a Spotify link, or "Artist - Album". Lines starting with # are skipped, up to 200 lines.
        Lists download during the night window, or right away when an admin says so on the Schedule tab.
      </p>

      <textarea
        className="music-list"
        value={text}
        onChange={event => setText(event.target.value)}
        rows={10}
        placeholder={'https://open.spotify.com/album/...\nArctic Monkeys - AM'}
        aria-label="Albums to add"
      />

      <div className="album-actions">
        <button type="button" disabled={sending || !text.trim()} onClick={send}>{sending ? 'Adding...' : 'Add to the line'}</button>
        <label className="btn-secondary file-button">
          Upload a .txt file
          <input type="file" accept=".txt,text/plain" onChange={upload} hidden />
        </label>
      </div>

      {failure && <p className="form-error">{failure}</p>}

      {result && (
        <>
          <p className="status-line">
            {result.queued} in line · {result.alreadyWaiting} already in line · {result.refused} not added
          </p>
          <div className="data-table-wrap">
            <table className="data-table">
              <thead>
                <tr>
                  <th>Line</th>
                  <th>Text</th>
                  <th>Result</th>
                </tr>
              </thead>
              <tbody>
                {result.lines.map(line => (
                  <tr key={line.line}>
                    <td className="numeric">{line.line}</td>
                    <td>{line.text}</td>
                    <td>{OUTCOME[line.outcome]}{line.message ? `: ${line.message}` : ''}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </>
      )}
    </section>
  );
};

export default AddListTab;
