import { caligoApi } from '../store/api';
import api from './axios';

export type ReleaseKind = 'album' | 'single';

export interface RemovalStats {
  plays: number;
  ratings: number;
  comments: number;
  collections: number;
  files: number;
  bytes: number;
}

export interface RemovalPreview {
  kind: ReleaseKind;
  id: number;
  title: string;
  artist: string | null;
  folder: string;
  songs: string[];
  sharedSongs: string[];
  radioSongs: string[];
  stats: RemovalStats;
}

export interface MusicSuggestion {
  id: number;
  title: string;
  artist: string;
  cover: string | null;
  releaseDate: string | null;
  reason: string;
}

export type RemovalStatus = 'removing' | 'removed' | 'failed' | 'restoring' | 'restored';

export interface Removal {
  removalId: number;
  kind: ReleaseKind;
  albumId: number | null;
  singleId: number | null;
  title: string;
  artist: string | null;
  folder: string;
  reason: string;
  removedByName: string | null;
  removedAt: string;
  status: RemovalStatus;
  message: string | null;
  stats: RemovalStats;
  hasCover: boolean;
  restoredAt: string | null;
}

export type RequestStatus =
  | 'queued'
  | 'fetching'
  | 'awaiting_approval'
  | 'duplicate'
  | 'published'
  | 'rejected'
  | 'failed'
  | 'cancelled'
  | 'unresolved'
  | 'removed';

export interface MusicRequest {
  requestId: number;
  source: string;
  query: string;
  title: string | null;
  artist: string | null;
  ownerName: string;
  status: RequestStatus;
  statusText: string;
  progress: string | null;
  tracksExpected: number | null;
  tracksFetched: number | null;
  message: string | null;
  folder: string | null;
  attempts: number;
  nextAttemptAt: string;
  createdAt: string;
  updatedAt: string;
}

export interface Adder {
  id: string;
  name: string;
  releases: number;
}

export interface PendingMusic {
  folder: string;
  title: string;
  artist: string;
  owners: string[];
  tracks: number;
  albumId: number | null;
  singleId: number | null;
  coverUri: string | null;
  requestId: number | null;
  requestedAt: string | null;
  genericArtist?: boolean;
}

export interface ListLine {
  line: number;
  text: string;
  outcome: 'queued' | 'waiting' | 'refused';
  message: string | null;
  requestId: number | null;
}

export interface ListResult {
  queued: number;
  alreadyWaiting: number;
  refused: number;
  lines: ListLine[];
}

export interface Schedule {
  paused: boolean;
  runNowLeft: number;
  runNowUntil: string | null;
  timeZone: string;
  windowStart: string;
  windowEnd: string;
  batchPerWindow: number;
  usedThisWindow: number;
  inWindow: boolean;
  nextWindowUtc: string;
  waitingNow: number;
  waitingLists: number;
  waitingNewReleases: number;
  spotifyReady: boolean;
  deezerReady: boolean;
  newReleasesEnabled: boolean;
  lastScanAt: string | null;
  lastScan: string | null;
  lowDisk?: boolean;
  minFreeGigabytes?: number;
}

export interface MusicSources {
  spotify: boolean;
  jamendo: boolean;
  deezer: boolean;
}

export interface JamendoAlbum {
  id: string;
  name: string;
  artist: string;
  image: string | null;
  releaseDate: string | null;
  url: string;
  tracks: number;
  licences: string[];
}

export interface LicensedLinks {
  title: string;
  artist: string;
  sourceName: string;
  sourceUrl: string;
  licenceName: string;
  licenceUrl: string;
  attribution: string;
  coverUrl: string;
  tracks: string;
}

export interface WatchedArtist {
  artistId: number;
  name: string;
  enabled: boolean;
  matched: boolean;
  watchingSince: string | null;
  lastCheckedAt: string | null;
  lastFound: string | null;
  message: string | null;
}

export interface ScanResult {
  ran: boolean;
  summary: string;
  checked: number;
  queued: number;
  found: string[];
}

export interface MusicRequestCount {
  status: string;
  count: number;
}

export interface MusicRequestList {
  requests: MusicRequest[];
  counts: MusicRequestCount[];
  total: number;
}

export const isWaiting = (request: MusicRequest | undefined) =>
  request?.status === 'queued' || request?.status === 'fetching';

const CATALOG_TAGS = ['Releases', 'Artists', 'Songs', 'ContentList', 'Content', 'Radio'] as const;

export const musicApi = caligoApi.injectEndpoints({
  endpoints: build => ({
    getMusicSources: build.query<MusicSources, void>({
      query: () => '/api/music/sources'
    }),

    addMusic: build.mutation<MusicRequest, string>({
      query: query => ({ url: '/api/music/requests', method: 'POST', data: { query } }),
      invalidatesTags: ['MusicRequests']
    }),

    getSuggestions: build.query<MusicSuggestion[], void>({
      query: () => '/api/music/suggestions',
      providesTags: ['Suggestions']
    }),

    queueSuggestion: build.mutation<MusicRequest, number>({
      query: id => ({ url: `/api/music/suggestions/${id}/queue`, method: 'POST' }),
      invalidatesTags: ['Suggestions', 'MusicRequests']
    }),

    dismissSuggestion: build.mutation<void, number>({
      query: id => ({ url: `/api/music/suggestions/${id}/dismiss`, method: 'POST' }),
      invalidatesTags: ['Suggestions']
    }),

    addMusicList: build.mutation<ListResult, string>({
      query: text => ({ url: '/api/music/lists', method: 'POST', data: { text } }),
      invalidatesTags: ['MusicRequests', 'Schedule']
    }),

    getWatchedArtists: build.query<WatchedArtist[], void>({
      query: () => '/api/music/artists',
      providesTags: ['WatchedArtists']
    }),

    setArtistWatched: build.mutation<void, { artistId: number; enabled: boolean }>({
      query: ({ artistId, enabled }) => ({ url: `/api/music/artists/${artistId}`, method: 'PUT', data: { enabled } }),
      invalidatesTags: ['WatchedArtists']
    }),

    scanNewReleases: build.mutation<ScanResult, void>({
      query: () => ({ url: '/api/music/artists/scan', method: 'POST' }),
      invalidatesTags: ['WatchedArtists', 'MusicRequests', 'Schedule']
    }),

    searchJamendo: build.query<JamendoAlbum[], string>({
      query: q => ({ url: '/api/music/jamendo/search', params: { q } })
    }),

    addJamendo: build.mutation<MusicRequest, string>({
      query: albumId => ({ url: '/api/music/jamendo', method: 'POST', data: { albumId } }),
      invalidatesTags: ['MusicRequests']
    }),

    addLinks: build.mutation<MusicRequest, LicensedLinks>({
      query: body => ({ url: '/api/music/links', method: 'POST', data: body }),
      invalidatesTags: ['MusicRequests']
    }),

    getSchedule: build.query<Schedule, void>({
      query: () => '/api/music/schedule',
      providesTags: ['Schedule']
    }),

    setPaused: build.mutation<Schedule, boolean>({
      query: paused => ({ url: `/api/music/schedule/${paused ? 'pause' : 'resume'}`, method: 'POST' }),
      invalidatesTags: ['Schedule']
    }),

    runNow: build.mutation<Schedule, number>({
      query: count => ({ url: '/api/music/schedule/run-now', method: 'POST', data: { count } }),
      invalidatesTags: ['Schedule']
    }),

    runAll: build.mutation<Schedule, void>({
      query: () => ({ url: '/api/music/schedule/run-all', method: 'POST' }),
      invalidatesTags: ['Schedule']
    }),

    getMusicRequests: build.query<MusicRequestList, number>({
      query: limit => ({ url: '/api/music/requests', params: { limit } }),
      providesTags: ['MusicRequests']
    }),

    getMusicRequest: build.query<MusicRequest, number>({
      query: id => `/api/music/requests/${id}`
    }),

    cancelMusicRequest: build.mutation<void, number>({
      query: id => ({ url: `/api/music/requests/${id}/cancel`, method: 'POST' }),
      invalidatesTags: ['MusicRequests']
    }),

    getAdders: build.query<Adder[], void>({
      query: () => '/api/music/adders',
      providesTags: ['Releases', 'MusicRequests']
    }),

    getPending: build.query<PendingMusic[], void>({
      query: () => '/api/music/pending',
      providesTags: ['Pending']
    }),

    setReleaseArtists: build.mutation<void, { kind: ReleaseKind; id: number; artists: string[] }>({
      query: ({ kind, id, artists }) => ({ url: `/api/music/${kind}s/${id}/artists`, method: 'PUT', data: { artists } }),
      invalidatesTags: (_result, error) => (error ? [] : ['Pending', ...CATALOG_TAGS])
    }),

    publishMusic: build.mutation<{ folder: string; requests: number }, string>({
      query: folder => ({ url: '/api/music/pending/publish', method: 'POST', data: { folder } }),
      invalidatesTags: ['Pending', 'MusicRequests', ...CATALOG_TAGS]
    }),

    rejectMusic: build.mutation<Removal, { kind: ReleaseKind; id: number; reason: string }>({
      query: body => ({ url: '/api/music/pending/reject', method: 'POST', data: body }),
      invalidatesTags: ['Pending', 'MusicRequests', 'Removals', ...CATALOG_TAGS]
    }),

    restoreRemoval: build.mutation<MusicRequest, number>({
      query: id => ({ url: `/api/music/removals/${id}/restore`, method: 'POST' }),
      invalidatesTags: ['Removals', 'MusicRequests']
    }),

    getRemovalPreview: build.query<RemovalPreview, { kind: ReleaseKind; id: number }>({
      query: ({ kind, id }) => ({ url: '/api/music/removals/preview', params: { kind, id } })
    }),

    removeRelease: build.mutation<Removal, { kind: ReleaseKind; id: number; reason: string; notify: boolean }>({
      query: body => ({ url: '/api/music/removals', method: 'POST', data: body }),
      invalidatesTags: ['Removals', 'Releases', 'Artists', 'Songs', 'ContentList', 'Content', 'Radio']
    }),

    getRemovals: build.query<Removal[], void>({
      query: () => '/api/music/removals',
      providesTags: ['Removals']
    }),

    retryRemoval: build.mutation<Removal, number>({
      query: id => ({ url: `/api/music/removals/${id}/retry`, method: 'POST' }),
      invalidatesTags: ['Removals']
    })
  })
});

export const {
  useGetMusicSourcesQuery,
  useGetSuggestionsQuery,
  useQueueSuggestionMutation,
  useDismissSuggestionMutation,
  useGetWatchedArtistsQuery,
  useSetArtistWatchedMutation,
  useScanNewReleasesMutation,
  useLazySearchJamendoQuery,
  useAddJamendoMutation,
  useAddLinksMutation,
  useAddMusicListMutation,
  useGetScheduleQuery,
  useSetPausedMutation,
  useRunNowMutation,
  useRunAllMutation,
  useAddMusicMutation,
  useGetMusicRequestsQuery,
  useGetMusicRequestQuery,
  useCancelMusicRequestMutation,
  useGetPendingQuery,
  usePublishMusicMutation,
  useGetAddersQuery,
  useSetReleaseArtistsMutation,
  useRejectMusicMutation,
  useRestoreRemovalMutation,
  useGetRemovalPreviewQuery,
  useRemoveReleaseMutation,
  useGetRemovalsQuery,
  useRetryRemovalMutation
} = musicApi;

export const archivedCoverUrl = async (removalId: number): Promise<string> => {
  const response = await api.get<Blob>(`/api/music/removals/${removalId}/cover`, { responseType: 'blob' });

  return URL.createObjectURL(response.data);
};

export const fileSize = (bytes: number): string => {
  if (bytes >= 1024 * 1024 * 1024) {
    return `${(bytes / 1024 / 1024 / 1024).toFixed(1)} GB`;
  }

  return bytes >= 1024 * 1024 ? `${(bytes / 1024 / 1024).toFixed(1)} MB` : `${Math.ceil(bytes / 1024)} KB`;
};
