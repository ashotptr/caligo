import { useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { apiError } from '../api/errors';
import { fileSize, useGetRemovalPreviewQuery, useRemoveReleaseMutation } from '../api/musicApi';
import type { ReleaseKind } from '../api/musicApi';
import { useToast } from '../store/hooks';
import Modal from './Modal';

const plural = (count: number, word: string) => `${count} ${word}${count === 1 ? '' : 's'}`;

const RemoveReleaseDialog = ({ kind, id, onClose }: { kind: ReleaseKind; id: number; onClose: () => void }) => {
  const navigate = useNavigate();
  const toast = useToast();
  const { currentData: preview, error } = useGetRemovalPreviewQuery({ kind, id });
  const [removeRelease, { isLoading: removing }] = useRemoveReleaseMutation();
  const [reason, setReason] = useState('');
  const [notify, setNotify] = useState(true);

  const remove = async () => {
    try {
      const removal = await removeRelease({ kind, id, reason: reason.trim(), notify }).unwrap();

      toast(removal.status === 'removed'
        ? `${removal.title} was removed.`
        : 'It is hidden, but its files could not be deleted. Try again from Curation.');
      navigate('/curation?tab=removed');
    } catch (failure) {
      toast(apiError(failure, 'Could not remove it.'));
    }
  };

  return (
    <Modal title={`Remove this ${kind}?`} onClose={onClose}>
      {error && <p className="form-error">{apiError(error, 'Could not check what would be removed.')}</p>}
      {!preview && !error && <p className="status-line">Checking...</p>}

      {preview && (
        <>
          <p className="modal-note">{preview.title}{preview.artist ? ` · ${preview.artist}` : ''}</p>

          <ul className="removal-facts">
            <li>
              Deleted: {plural(preview.songs.length, 'song')}, {plural(preview.stats.files, 'file')} ({fileSize(preview.stats.bytes)}).
            </li>
            {preview.sharedSongs.length > 0 && <li>Kept, because another release has them: {preview.sharedSongs.join(', ')}.</li>}
            {preview.radioSongs.length > 0 && <li>Taken off the radio: {preview.radioSongs.join(', ')}.</li>}
            <li>
              {plural(preview.stats.plays, 'play')} · {plural(preview.stats.ratings, 'rating')} · {plural(preview.stats.comments, 'comment')} · in {plural(preview.stats.collections, 'collection')}.
            </li>
          </ul>

          <p className="hint">The cover and the details are kept, so it can be restored later.</p>

          <label className="removal-reason">
            Why
            <textarea value={reason} onChange={event => setReason(event.target.value)} rows={3} maxLength={500} required />
          </label>

          <label className="removal-notify">
            <input type="checkbox" checked={notify} onChange={event => setNotify(event.target.checked)} />
            Tell the people who listened to it
          </label>

          <div className="album-actions">
            <button type="button" disabled={removing || !reason.trim()} onClick={remove}>
              {removing ? 'Removing...' : `Remove ${kind}`}
            </button>
            <button type="button" className="btn-secondary" onClick={onClose}>Cancel</button>
          </div>
        </>
      )}

      {!preview && <button type="button" className="btn-secondary modal-wide" onClick={onClose}>Close</button>}
    </Modal>
  );
};

export default RemoveReleaseDialog;
