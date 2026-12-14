import { useState } from 'react';
import type { FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { apiError } from '../../api/errors';
import {
  useCreateStationMutation,
  useDeleteStationMutation,
  useGetStationSongsQuery,
  useGetStationsQuery,
  useRemoveFromStationMutation,
  useRenameStationMutation
} from '../../api/radioStationsApi';
import type { RadioStation } from '../../api/radioStationsApi';
import { streamFailure, streamLines, toneOf } from '../../caligoStream';
import type { StreamTone } from '../../caligoStream';
import { caligoApi } from '../../store/api';
import { useAppDispatch, useToast } from '../../store/hooks';
import { titlePath } from '../../thesaurarium';

const StationSongs = ({ station }: { station: RadioStation }) => {
  const toast = useToast();
  const { currentData: songs, error } = useGetStationSongsQuery(station.id);
  const [remove] = useRemoveFromStationMutation();

  if (error) {
    return <p className="form-error">{apiError(error, 'Could not load the songs.')}</p>;
  }

  if (!songs) {
    return <p className="status-line">Loading...</p>;
  }

  if (songs.length === 0) {
    return <p className="hint">No songs yet. Open an album, a single or a song and use Add to a station.</p>;
  }

  const drop = async (songId: number) => {
    try {
      await remove({ id: station.id, songId }).unwrap();
    } catch (failure) {
      toast(apiError(failure, 'The song was not removed.'));
    }
  };

  return (
    <ol className="station-songs">
      {songs.map(song => (
        <li key={song.songId}>
          <Link to={titlePath(song.contentId)}>{song.title}</Link>
          <span className="post-meta"> {song.artist}{song.album ? ` · ${song.album}` : ''}</span>
          <button type="button" className="link-button danger" onClick={() => drop(song.songId)} aria-label={`Remove ${song.title}`}>
            Remove
          </button>
        </li>
      ))}
    </ol>
  );
};

const RadioTab = () => {
  const toast = useToast();
  const dispatch = useAppDispatch();
  const { currentData: radio, error } = useGetStationsQuery();
  const [create, { isLoading: creating }] = useCreateStationMutation();
  const [rename] = useRenameStationMutation();
  const [remove] = useDeleteStationMutation();
  const [name, setName] = useState('');
  const [open, setOpen] = useState<number | null>(null);
  const [renaming, setRenaming] = useState<{ id: number; name: string } | null>(null);
  const [confirming, setConfirming] = useState<number | null>(null);
  const [busy, setBusy] = useState(false);
  const [status, setStatus] = useState<{ text: string; tone: StreamTone } | null>(null);

  if (error) {
    return <p className="form-error">{apiError(error, 'Could not load the stations.')}</p>;
  }

  if (!radio) {
    return <p className="status-line">Loading...</p>;
  }

  const onAir = radio.stations.find(station => station.id === radio.onAir.stationId) ?? null;

  const add = async (event: FormEvent) => {
    event.preventDefault();

    try {
      const station = await create(name).unwrap();
      setName('');
      setOpen(station.id);
    } catch (failure) {
      toast(apiError(failure, 'The station was not made.'));
    }
  };

  const saveName = async (event: FormEvent) => {
    event.preventDefault();

    if (!renaming) {
      return;
    }

    try {
      await rename(renaming).unwrap();
      setRenaming(null);
    } catch (failure) {
      toast(apiError(failure, 'The name was not changed.'));
    }
  };

  const drop = async (station: RadioStation) => {
    try {
      await remove(station.id).unwrap();
      setConfirming(null);
      setOpen(current => (current === station.id ? null : current));
    } catch (failure) {
      toast(apiError(failure, 'The station was not deleted.'));
    }
  };

  const putOnAir = async (url: string) => {
    setBusy(true);
    setStatus({ text: '> Starting...', tone: 'muted' });

    let tone: StreamTone = 'muted';

    try {
      const ended = await streamLines(url, {}, line => {
        tone = toneOf(line, tone);
        setStatus({ text: `> ${line}`, tone });
      });

      if (!ended) {
        setStatus({ text: '> The connection was lost. Look again in a few minutes.', tone: 'error' });
      }
    } catch (failure) {
      setStatus({ text: `> ${streamFailure(failure)}`, tone: 'error' });
    } finally {
      setBusy(false);
      dispatch(caligoApi.util.invalidateTags(['Stations', 'OnAir']));
    }
  };

  return (
    <section className="stats-section">
      <p className="hint">
        Make a station, add songs to it from their pages, then put it on air. Only the station on air takes space on the disk.
      </p>

      <p className="status-line">
        On air: <strong>{onAir ? onAir.name : 'The original radio'}</strong>
      </p>
      {radio.changed && onAir && (
        <p className="hint">{onAir.name} changed after it went on air. Put it on air again to play the changes.</p>
      )}
      {onAir && (
        <div className="album-actions">
          <button
            type="button"
            className="btn-secondary"
            disabled={busy}
            onClick={() => putOnAir('/api/radio/stations/original/on-air')}
          >
            Put the original radio back on air
          </button>
        </div>
      )}
      {status && <p className={`status-line ingest-status ${status.tone}`}>{status.text}</p>}

      <form className="inline-form" onSubmit={add}>
        <input
          type="text"
          value={name}
          maxLength={100}
          placeholder="Station name"
          aria-label="Station name"
          onChange={event => setName(event.target.value)}
        />
        <button type="submit" className="btn-secondary" disabled={creating || name.trim().length === 0}>
          {creating ? 'Making...' : 'New station'}
        </button>
      </form>

      {radio.stations.length === 0 ? (
        <p className="hint">No stations yet.</p>
      ) : (
        <ul className="station-list">
          {radio.stations.map(station => (
            <li key={station.id}>
              {renaming?.id === station.id ? (
                <form className="inline-form" onSubmit={saveName}>
                  <input
                    type="text"
                    value={renaming.name}
                    maxLength={100}
                    aria-label="New name"
                    onChange={event => setRenaming({ id: station.id, name: event.target.value })}
                  />
                  <button type="submit" className="btn-secondary">Save</button>
                  <button type="button" className="link-button" onClick={() => setRenaming(null)}>Cancel</button>
                </form>
              ) : (
                <div className="station-row">
                  <button
                    type="button"
                    className="link-button"
                    aria-expanded={open === station.id}
                    onClick={() => setOpen(current => (current === station.id ? null : station.id))}
                  >
                    {station.name}
                  </button>
                  <span className="post-meta">
                    {' '}{station.songs === 1 ? '1 song' : `${station.songs} songs`}
                    {station.id === radio.onAir.stationId && <span className="badge">on air</span>}
                  </span>
                  <span className="album-actions">
                    <button
                      type="button"
                      className="btn-secondary"
                      disabled={busy || station.songs === 0}
                      onClick={() => putOnAir(`/api/radio/stations/${station.id}/on-air`)}
                    >
                      {station.id === radio.onAir.stationId ? 'Put on air again' : 'Put on air'}
                    </button>
                    <button type="button" className="link-button" onClick={() => setRenaming({ id: station.id, name: station.name })}>
                      Rename
                    </button>
                    {station.id !== radio.onAir.stationId && (confirming === station.id ? (
                      <>
                        <button type="button" className="link-button danger" onClick={() => drop(station)}>
                          Delete {station.name}
                        </button>
                        <button type="button" className="link-button" onClick={() => setConfirming(null)}>Keep it</button>
                      </>
                    ) : (
                      <button type="button" className="link-button danger" onClick={() => setConfirming(station.id)}>
                        Delete
                      </button>
                    ))}
                  </span>
                </div>
              )}
              {open === station.id && <StationSongs station={station} />}
            </li>
          ))}
        </ul>
      )}
    </section>
  );
};

export default RadioTab;
