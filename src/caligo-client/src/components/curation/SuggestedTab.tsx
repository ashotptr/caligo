import { apiError } from '../../api/errors';
import { useDismissSuggestionMutation, useGetSuggestionsQuery, useQueueSuggestionMutation } from '../../api/musicApi';
import type { MusicSuggestion } from '../../api/musicApi';
import { useToast } from '../../store/hooks';

const SuggestedTab = () => {
  const toast = useToast();
  const { data: suggestions = [], error } = useGetSuggestionsQuery();
  const [queue, { isLoading: queueing }] = useQueueSuggestionMutation();
  const [dismiss, { isLoading: dismissing }] = useDismissSuggestionMutation();
  const busy = queueing || dismissing;

  const add = async (suggestion: MusicSuggestion) => {
    try {
      await queue(suggestion.id).unwrap();
      toast(`${suggestion.title} is in line.`);
    } catch (failure) {
      toast(apiError(failure, 'Could not add it.'));
    }
  };

  const skip = async (suggestion: MusicSuggestion) => {
    try {
      await dismiss(suggestion.id).unwrap();
      toast(`${suggestion.title} won't be suggested again.`);
    } catch (failure) {
      toast(apiError(failure, 'Could not dismiss it.'));
    }
  };

  return (
    <section className="stats-section">
      <h2>Suggested</h2>
      <p className="hint">Albums by artists close to the ones people love here. New ones arrive every week.</p>

      {error && <p className="form-error">{apiError(error, 'Could not load the suggestions.')}</p>}
      {!error && suggestions.length === 0 && <p className="status-line">Nothing to suggest right now.</p>}

      <ul className="removal-list">
        {suggestions.map(suggestion => (
          <li key={suggestion.id}>
            {suggestion.cover ? <img className="removal-cover" src={suggestion.cover} alt="" /> : <div className="removal-cover" />}
            <div className="removal-body">
              <p className="removal-title">{suggestion.title} · {suggestion.artist}</p>
              <p className="post-meta">
                {suggestion.reason}
                {suggestion.releaseDate ? ` · ${suggestion.releaseDate.slice(0, 4)}` : ''}
              </p>
              <div className="album-actions">
                <button type="button" disabled={busy} onClick={() => add(suggestion)}>Add</button>
                <button type="button" className="btn-secondary" disabled={busy} onClick={() => skip(suggestion)}>Dismiss</button>
              </div>
            </div>
          </li>
        ))}
      </ul>
    </section>
  );
};

export default SuggestedTab;
