import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { useAddCommentMutation, useGetCommentsInfiniteQuery } from '../api/socialApi';
import { PROFILE, catalogError, formatDuration, statusOf } from '../catalog';
import { useAuth } from '../store/hooks';

const MAX_LENGTH = 4000;

interface CommentsSectionProps {
  contentId: number;
  playing?: boolean;
  position?: () => number | null;
  onMoment?: (seconds: number) => void;
}

const momentText = (seconds: number) => formatDuration(seconds / 60, 'song');

const CommentsSection = ({ contentId, playing = false, position, onMoment }: CommentsSectionProps) => {
  const { isAuthenticated } = useAuth();
  const { data, hasNextPage, fetchNextPage, isFetchNextPageError, error: loadError } = useGetCommentsInfiniteQuery(contentId);
  const [addComment, { isLoading: busy }] = useAddCommentMutation();

  const [text, setText] = useState('');
  const [moment, setMoment] = useState<number | null>(null);
  const [needsProfile, setNeedsProfile] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    setNeedsProfile(false);
    setError(null);
    setMoment(null);
  }, [contentId]);

  const tick = (on: boolean) => {
    const seconds = on ? position?.() ?? null : null;

    setMoment(seconds === null ? null : Math.floor(seconds));
  };

  const comments = data?.pages.flat() ?? [];

  const post = async (e: React.FormEvent) => {
    e.preventDefault();
    setError(null);
    try {
      await addComment({ contentId, comment: text, at: moment }).unwrap();
      setText('');
      setMoment(null);
    } catch (err) {
      if (statusOf(err) === 409) {
        setNeedsProfile(true);
      } else {
        setError(catalogError(err, 'Could not post the comment.'));
      }
    }
  };

  const shownError = error ?? (isFetchNextPageError ? catalogError(loadError, 'Could not load older comments.') : null);

  return (
    <section className="catalog-section">
      <h2>Comments</h2>

      {isAuthenticated && !needsProfile && (
        <form onSubmit={post} className="comment-form">
          <textarea
            value={text}
            onChange={e => setText(e.target.value)}
            rows={3}
            maxLength={MAX_LENGTH}
            placeholder="Say something about it…"
            required
          />
          {(playing || moment !== null) && (
            <label className="moment-tick">
              <input type="checkbox" checked={moment !== null} onChange={e => tick(e.target.checked)} />
              {moment === null ? 'At this moment of the song' : `At ${momentText(moment)}`}
            </label>
          )}
          <button type="submit" disabled={busy || text.trim().length === 0}>
            {busy ? 'Posting…' : 'Post'}
          </button>
        </form>
      )}

      {needsProfile && (
        <p className="notice">
          Comments need a profile. <Link to={PROFILE}>Set yours up</Link> and come back.
        </p>
      )}

      {shownError && <p className="form-error">{shownError}</p>}

      {comments.length === 0 && <p className="status-line">No comments yet.</p>}

      <ul className="comment-list">
        {comments.map(comment => (
          <li key={comment.commentId}>
            <p className="post-meta">
              {comment.at != null && (
                onMoment
                  ? (
                    <button
                      type="button"
                      className="moment-chip"
                      aria-label={`Play from ${momentText(comment.at)}`}
                      onClick={() => onMoment(comment.at!)}
                    >
                      {momentText(comment.at)}
                    </button>
                  )
                  : <span className="moment-chip">{momentText(comment.at)}</span>
              )}
              {comment.author}
            </p>
            <p>{comment.comment}</p>
          </li>
        ))}
      </ul>

      {hasNextPage && (
        <div className="load-more">
          <button type="button" onClick={() => void fetchNextPage()}>Older comments</button>
        </div>
      )}
    </section>
  );
};

export default CommentsSection;
