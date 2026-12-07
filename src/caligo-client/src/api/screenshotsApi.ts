import { caligoApi } from '../store/api';

export interface ScreenshotStatus {
  open: boolean;
  dailyReads: number;
  readsLeft: number | null;
}

export interface ScreenshotSummary {
  id: number;
  kind: 'Wrapped' | 'Playlist';
  title: string;
  createdAt: string;
}

export interface ScreenshotItem {
  kind: 'Artist' | 'Song' | 'Genre';
  position: number;
  name: string;
  artist: string | null;
  album: string | null;
  contentId: number | null;
  artistId: number | null;
  curationLine: string | null;
}

export interface Screenshot extends ScreenshotSummary {
  service: string | null;
  year: number | null;
  minutesListened: number | null;
  summary: string;
  pictures: number;
  dropped: number;
  screenText: string;
  items: ScreenshotItem[];
}

export interface TasteMatch {
  score: number;
  sharedArtists: string[];
  sharedSongs: string[];
  sharedGenres: string[];
}

export const screenshotsApi = caligoApi.injectEndpoints({
  endpoints: build => ({
    getScreenshotStatus: build.query<ScreenshotStatus, void>({
      query: () => '/api/screenshots/status',
      providesTags: ['Screenshots']
    }),

    getScreenshots: build.query<ScreenshotSummary[], void>({
      query: () => '/api/screenshots',
      providesTags: ['Screenshots']
    }),

    getScreenshot: build.query<Screenshot, number>({
      query: id => `/api/screenshots/${id}`
    }),

    readScreenshots: build.mutation<Screenshot, File[]>({
      query: files => {
        const form = new FormData();
        files.forEach(file => form.append('files', file));

        return { url: '/api/screenshots', method: 'POST', data: form };
      },
      invalidatesTags: ['Screenshots']
    }),

    deleteScreenshot: build.mutation<void, number>({
      query: id => ({ url: `/api/screenshots/${id}`, method: 'DELETE' }),
      invalidatesTags: ['Screenshots']
    }),

    compareScreenshots: build.query<TasteMatch, { a: number; b: number }>({
      query: ({ a, b }) => ({ url: '/api/screenshots/compare', params: { a, b } })
    })
  })
});

export const {
  useGetScreenshotStatusQuery,
  useGetScreenshotsQuery,
  useGetScreenshotQuery,
  useReadScreenshotsMutation,
  useDeleteScreenshotMutation,
  useCompareScreenshotsQuery
} = screenshotsApi;
