import type { TrackRow } from './components/TrackList';
import type { CollectionTitle } from './types';

export const SHARED = '/shared';

export const sharedLink = (token: string): string => `${window.location.origin}${SHARED}/${token}`;

export const collectionRows = (titles: CollectionTitle[]): TrackRow[] =>
  titles.map(title => ({
    contentId: title.contentId,
    songId: 0,
    title: title.title,
    duration: title.duration,
    discNumber: null,
    trackNumber: null,
    audioUri: title.audioUri,
    artists: title.artists,
    kind: title.kind,
    coverUri: title.coverUri
  }));
