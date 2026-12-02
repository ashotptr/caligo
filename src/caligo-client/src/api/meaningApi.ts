import { caligoApi } from '../store/api';
import type { MeaningResults } from '../types';

export const meaningApi = caligoApi.injectEndpoints({
  endpoints: build => ({
    searchByMeaning: build.query<MeaningResults, string>({
      query: q => ({ url: '/api/search/meaning', params: { q } })
    })
  })
});

export const { useSearchByMeaningQuery } = meaningApi;
