import { useState } from 'react';
import { apiError } from '../../api/errors';
import { useGetScheduleQuery, useRunAllMutation, useRunNowMutation, useSetPausedMutation } from '../../api/musicApi';
import { useToast } from '../../store/hooks';

const when = (utc: string) => new Date(`${utc}Z`).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' });

const ScheduleTab = () => {
  const toast = useToast();
  const { currentData: schedule, error } = useGetScheduleQuery(undefined, { pollingInterval: 15000 });
  const [setPaused, { isLoading: pausing }] = useSetPausedMutation();
  const [runNow, { isLoading: starting }] = useRunNowMutation();
  const [runAll, { isLoading: startingAll }] = useRunAllMutation();
  const [count, setCount] = useState(20);

  if (error) {
    return <p className="form-error">{apiError(error, 'Could not load the schedule.')}</p>;
  }

  if (!schedule) {
    return <p className="status-line">Loading...</p>;
  }

  const act = async (action: () => Promise<unknown>, done: string) => {
    try {
      await action();
      toast(done);
    } catch (failure) {
      toast(apiError(failure, 'That did not work.'));
    }
  };

  return (
    <section className="stats-section">
      <ul className="removal-facts">
        <li>
          {schedule.paused
            ? 'Paused. Nothing downloads, not even single adds.'
            : `Single adds and restores download at once. Lists run from ${schedule.windowStart} to ${schedule.windowEnd} (${schedule.timeZone}), up to ${schedule.batchPerWindow} albums a night.`}
        </li>
        <li>
          {schedule.inWindow
            ? `The night window is open: ${schedule.usedThisWindow} of ${schedule.batchPerWindow} used.`
            : `Next night window: ${when(schedule.nextWindowUtc)}.`}
        </li>
        {schedule.lowDisk && (
          <li>Downloads wait: less than {schedule.minFreeGigabytes} GB of disk space is free.</li>
        )}
        {schedule.runNowLeft > 0 && schedule.runNowUntil && (
          <li>{schedule.runNowLeft} list albums may run now, until {when(schedule.runNowUntil)}.</li>
        )}
        <li>
          Waiting: {schedule.waitingNow} single adds and restores, {schedule.waitingLists} list albums, {schedule.waitingNewReleases} new releases.
        </li>
        <li>
          {schedule.spotifyReady || schedule.deezerReady
            ? '"Artist - Album" lines can be looked up.'
            : 'Only Spotify links in lists can be downloaded right now.'}
        </li>
        {schedule.newReleasesEnabled && schedule.lastScanAt && <li>Last new-release check: {when(schedule.lastScanAt)}.</li>}
      </ul>

      <div className="album-actions">
        <button type="button" className="btn-secondary" disabled={pausing}
          onClick={() => act(() => setPaused(!schedule.paused).unwrap(), schedule.paused ? 'Downloads run again.' : 'Downloads are paused.')}>
          {schedule.paused ? 'Resume' : 'Pause'}
        </button>
      </div>

      <div className="people-search">
        <input type="number" min={0} max={200} value={count} onChange={event => setCount(Number(event.target.value))} aria-label="How many list albums" />
        <button type="button" disabled={starting} onClick={() => act(() => runNow(count).unwrap(), `${count} list albums may run now.`)}>
          Run now
        </button>
        <button type="button" disabled={startingAll || schedule.waitingLists + schedule.waitingNewReleases === 0}
          onClick={() => act(() => runAll().unwrap(), 'Every waiting list album may run now.')}>
          Run all
        </button>
      </div>
      <p className="hint">Run now downloads that many albums from the lists soon. Run all downloads every waiting one. 0 cancels it.</p>
    </section>
  );
};

export default ScheduleTab;
