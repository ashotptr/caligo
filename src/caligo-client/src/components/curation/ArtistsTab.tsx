import { apiError } from '../../api/errors';
import { useGetScheduleQuery, useGetWatchedArtistsQuery, useScanNewReleasesMutation, useSetArtistWatchedMutation } from '../../api/musicApi';
import { formatDay } from '../../catalog';
import { useToast } from '../../store/hooks';

const ArtistsTab = () => {
  const toast = useToast();
  const { currentData: artists, error } = useGetWatchedArtistsQuery();
  const { currentData: schedule } = useGetScheduleQuery();
  const [setWatched] = useSetArtistWatchedMutation();
  const [scan, { isLoading: scanning }] = useScanNewReleasesMutation();

  const scanNow = async () => {
    try {
      const result = await scan().unwrap();
      toast(result.summary);
    } catch (failure) {
      toast(apiError(failure, 'The check did not run.'));
    }
  };

  if (error) {
    return <p className="form-error">{apiError(error, 'Could not load the artists.')}</p>;
  }

  if (!artists) {
    return <p className="status-line">Loading...</p>;
  }

  return (
    <section className="stats-section">
      <p className="hint">
        New albums by these artists are added each night and stay private until published.
      </p>

      {schedule && !schedule.newReleasesEnabled && <p className="status-line">Not available right now.</p>}
      {schedule && schedule.newReleasesEnabled && !schedule.spotifyReady && !schedule.deezerReady && <p className="status-line">Not available right now.</p>}

      <div className="album-actions">
        <button type="button" className="btn-secondary" disabled={scanning} onClick={scanNow}>{scanning ? 'Checking...' : 'Check now'}</button>
      </div>

      <div className="data-table-wrap">
        <table className="data-table">
          <thead>
            <tr>
              <th>Watch</th>
              <th>Artist</th>
              <th>Since</th>
              <th>Last check</th>
              <th>Last found</th>
            </tr>
          </thead>
          <tbody>
            {artists.map(artist => (
              <tr key={artist.artistId}>
                <td>
                  <input
                    type="checkbox"
                    checked={artist.enabled}
                    aria-label={`Watch ${artist.name}`}
                    onChange={event => setWatched({ artistId: artist.artistId, enabled: event.target.checked }).unwrap()
                      .catch(failure => toast(apiError(failure, 'Could not change it.')))}
                  />
                </td>
                <td>{artist.name}{artist.message && <span className="hint"> {artist.message}</span>}</td>
                <td>{artist.watchingSince ? formatDay(artist.watchingSince) : '—'}</td>
                <td>{artist.lastCheckedAt ? formatDay(artist.lastCheckedAt) : '—'}</td>
                <td>{artist.lastFound ?? '—'}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </section>
  );
};

export default ArtistsTab;
