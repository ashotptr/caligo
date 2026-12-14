import { useState } from 'react';
import { Link } from 'react-router-dom';
import { apiError } from '../api/errors';
import { useAddToStationMutation, useGetStationsQuery } from '../api/radioStationsApi';
import type { StationTarget } from '../api/radioStationsApi';
import { useToast } from '../store/hooks';

const AddToStation = (target: StationTarget) => {
  const toast = useToast();
  const { currentData: radio } = useGetStationsQuery();
  const [add, { isLoading }] = useAddToStationMutation();
  const [chosen, setChosen] = useState<number | null>(null);

  if (!radio) {
    return null;
  }

  if (radio.stations.length === 0) {
    return (
      <div className="station-control">
        <Link to="/curation?tab=radio">Make a radio station</Link>
      </div>
    );
  }

  const station = radio.stations.find(option => option.id === chosen) ?? radio.stations[0];

  const save = async () => {
    try {
      const added = await add({ id: station.id, ...target }).unwrap();
      toast(added === 0
        ? `Already on ${station.name}.`
        : `Added ${added === 1 ? '1 song' : `${added} songs`} to ${station.name}.`);
    } catch (failure) {
      toast(apiError(failure, "This can't go on the radio."));
    }
  };

  return (
    <div className="station-control">
      <select aria-label="Station" value={station.id} onChange={event => setChosen(Number(event.target.value))}>
        {radio.stations.map(option => (
          <option key={option.id} value={option.id}>{option.name}</option>
        ))}
      </select>
      <button type="button" className="btn-secondary" disabled={isLoading} onClick={save}>
        {isLoading ? 'Adding...' : 'Add to a station'}
      </button>
    </div>
  );
};

export default AddToStation;
