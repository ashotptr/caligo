import { useEffect, useState } from 'react';
import type { FormEvent } from 'react';
import { useGetNoteQuery, useRemoveNoteMutation, useSaveNoteMutation } from '../api/socialApi';
import { catalogError, statusOf } from '../catalog';
import { useAuth } from '../store/hooks';

const NOTE_MAX_LENGTH = 2000;

const SongNoteBox = ({ contentId }: { contentId: number }) => {
  const { isAuthenticated } = useAuth();
  const { currentData: saved, error: loadError, isFetching } = useGetNoteQuery(contentId, { skip: !isAuthenticated });
  const [saveNote, { isLoading: saving }] = useSaveNoteMutation();
  const [removeNote, { isLoading: removing }] = useRemoveNoteMutation();

  const [text, setText] = useState('');
  const [message, setMessage] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    setText(saved?.note ?? '');
  }, [saved]);

  useEffect(() => {
    setMessage(null);
    setError(null);
  }, [contentId]);

  const status = statusOf(loadError);

  if (!isAuthenticated || status === 409) {
    return null;
  }

  const busy = saving || removing || isFetching;
  const has = saved !== undefined && status !== 404;
  const shownError = error ?? (loadError && status !== 404 ? catalogError(loadError, 'Could not load your note.') : null);

  const save = async (event: FormEvent) => {
    event.preventDefault();
    setMessage(null);
    setError(null);

    try {
      await saveNote({ contentId, note: text }).unwrap();
      setMessage('Note saved.');
    } catch (failure) {
      setError(catalogError(failure, 'Could not save your note.'));
    }
  };

  const remove = async () => {
    setMessage(null);
    setError(null);

    try {
      await removeNote(contentId).unwrap();
      setText('');
      setMessage('Note deleted.');
    } catch (failure) {
      setError(catalogError(failure, 'Could not delete your note.'));
    }
  };

  return (
    <form onSubmit={save} className="song-note">
      <label>
        Your note <span className="post-meta">· only you can see it</span>
        <textarea
          value={text}
          onChange={event => setText(event.target.value)}
          rows={3}
          maxLength={NOTE_MAX_LENGTH}
          placeholder="What this song means to you"
        />
      </label>
      <div className="album-actions">
        <button type="submit" disabled={busy || text.trim().length === 0}>Save note</button>
        {has && <button type="button" className="btn-secondary" disabled={busy} onClick={remove}>Delete note</button>}
      </div>
      {message && <p className="status-line">{message}</p>}
      {shownError && <p className="form-error">{shownError}</p>}
    </form>
  );
};

export default SongNoteBox;
