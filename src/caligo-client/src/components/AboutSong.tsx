import { useState } from 'react';
import type { FormEvent } from 'react';
import { useSetDescriptionMutation } from '../api/catalogApi';
import { apiError } from '../api/errors';
import { useToast } from '../store/hooks';

const ABOUT_MAX_LENGTH = 2000;

interface AboutSongProps {
  contentId: number;
  description: string | null;
  canEdit: boolean;
}

const AboutSong = ({ contentId, description, canEdit }: AboutSongProps) => {
  const toast = useToast();
  const [draft, setDraft] = useState<string | null>(null);
  const [save, { isLoading: saving }] = useSetDescriptionMutation();

  if (!description && !canEdit) {
    return null;
  }

  const submit = async (event: FormEvent) => {
    event.preventDefault();

    try {
      await save({ contentId, description: draft ?? '' }).unwrap();
      setDraft(null);
      toast('Saved.');
    } catch (failure) {
      toast(apiError(failure, 'Could not save it.'));
    }
  };

  return (
    <section className="catalog-section">
      <h2>About this song</h2>

      {draft === null ? (
        <>
          {description
            ? <p className="content-description">{description}</p>
            : <p className="status-line">Nothing written yet.</p>}
          {canEdit && (
            <button type="button" className="link-button" onClick={() => setDraft(description ?? '')}>
              {description ? 'Edit' : 'Write it'}
            </button>
          )}
        </>
      ) : (
        <form onSubmit={submit} className="comment-form">
          <textarea
            value={draft}
            onChange={event => setDraft(event.target.value)}
            rows={6}
            maxLength={ABOUT_MAX_LENGTH}
            aria-label="About this song"
            placeholder="What the song is about"
          />
          <div className="album-actions">
            <button type="submit" disabled={saving}>{saving ? 'Saving…' : 'Save'}</button>
            <button type="button" className="btn-secondary" onClick={() => setDraft(null)}>Cancel</button>
          </div>
        </form>
      )}
    </section>
  );
};

export default AboutSong;
