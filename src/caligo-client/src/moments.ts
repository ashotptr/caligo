import type { SongMoment } from './types';

export const MOMENT_SHOWN_S = 6;

export const passingMoment = (moments: SongMoment[] | undefined, time: number): SongMoment | null =>
  (moments ?? [])
    .filter(moment => moment.at <= time && time < moment.at + MOMENT_SHOWN_S)
    .reduce<SongMoment | null>((latest, moment) => (latest === null || moment.at >= latest.at ? moment : latest), null);
