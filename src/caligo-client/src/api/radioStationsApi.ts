import { caligoApi } from '../store/api';

export interface RadioStation {
  id: number;
  name: string;
  songs: number;
  updatedAt: string;
}

export interface RadioOnAir {
  stationId: number | null;
  name: string | null;
  since: string | null;
}

export interface RadioStations {
  stations: RadioStation[];
  onAir: RadioOnAir;
  changed: boolean;
}

export interface StationSong {
  songId: number;
  contentId: number;
  title: string;
  artist: string;
  album: string | null;
}

export interface StationTarget {
  albumId?: number;
  singleId?: number;
  contentId?: number;
}

export const radioStationsApi = caligoApi.injectEndpoints({
  endpoints: build => ({
    getStations: build.query<RadioStations, void>({
      query: () => '/api/radio/stations',
      providesTags: ['Stations']
    }),

    getStationSongs: build.query<StationSong[], number>({
      query: id => `/api/radio/stations/${id}/songs`,
      providesTags: ['Stations']
    }),

    createStation: build.mutation<RadioStation, string>({
      query: name => ({ url: '/api/radio/stations', method: 'POST', data: { name } }),
      invalidatesTags: ['Stations']
    }),

    renameStation: build.mutation<void, { id: number; name: string }>({
      query: ({ id, name }) => ({ url: `/api/radio/stations/${id}`, method: 'PUT', data: { name } }),
      invalidatesTags: ['Stations', 'OnAir']
    }),

    deleteStation: build.mutation<void, number>({
      query: id => ({ url: `/api/radio/stations/${id}`, method: 'DELETE' }),
      invalidatesTags: ['Stations']
    }),

    addToStation: build.mutation<number, { id: number } & StationTarget>({
      query: ({ id, ...target }) => ({ url: `/api/radio/stations/${id}/songs`, method: 'POST', data: target }),
      invalidatesTags: ['Stations']
    }),

    removeFromStation: build.mutation<void, { id: number; songId: number }>({
      query: ({ id, songId }) => ({ url: `/api/radio/stations/${id}/songs/${songId}`, method: 'DELETE' }),
      invalidatesTags: ['Stations']
    }),

    getOnAir: build.query<{ name: string | null }, void>({
      query: () => '/api/radio/on-air',
      providesTags: ['OnAir']
    })
  })
});

export const {
  useGetStationsQuery,
  useGetStationSongsQuery,
  useCreateStationMutation,
  useRenameStationMutation,
  useDeleteStationMutation,
  useAddToStationMutation,
  useRemoveFromStationMutation,
  useGetOnAirQuery
} = radioStationsApi;
