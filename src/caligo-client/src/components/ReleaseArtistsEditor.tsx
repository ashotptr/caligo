import { useState } from 'react';
import type { FormEvent } from 'react';
import { apiError } from '../api/errors';
import { useSetReleaseArtistsMutation } from '../api/musicApi';
import type { ReleaseKind } from '../api/musicApi';
import { useToast } from '../store/hooks';

const ReleaseArtistsEditor = ({ kind, id, artists }: { kind: ReleaseKind; id: number; artists: string[] }) => {
  const toast = useToast();
  const [open, setOpen] = useState(false);
  const [text, setText] = useState('');
  const [save, { isLoading }] = useSetReleaseArtistsMutation();
  const names = text.split('\n').map(name => name.trim()).filter(Boolean);

  const start = () => {
    setText(artists.join('\n'));
    setOpen(true);
  };

  const submit = async (event: FormEvent) => {
    event.preventDefault();

    try {
      await save({ kind, id, artists: names }).unwrap();
      toast('The artists are saved.');
      setOpen(false);
    } catch (failure) {
      toast(apiError(failure, 'Could not save the artists.'));
    }
  };

  if (!open) {
    return (
      <div className="album-actions">
        <button type="button" className="link-button" onClick={start}>Edit artists</button>
      </div>
    );
  }

  return (
    <form className="removal-reason" onSubmit={submit}>
      <label htmlFor="release-artists">Artists, one per line</label>
      <textarea
        id="release-artists"
        rows={Math.min(Math.max(names.length + 1, 2), 10)}
        maxLength={1100}
        value={text}
        onChange={event => setText(event.target.value)}
      />
      <div className="album-actions">
        <button type="submit" disabled={isLoading || names.length === 0}>{isLoading ? 'Saving...' : 'Save'}</button>
        <button type="button" className="btn-secondary" disabled={isLoading} onClick={() => setOpen(false)}>Cancel</button>
      </div>
    </form>
  );
};

export default ReleaseArtistsEditor;
