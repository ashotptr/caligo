import { caligoApi } from '../store/api';

export type Role = 'Admin' | 'Writer' | 'Reader';

export const ROLES: Role[] = ['Admin', 'Writer', 'Reader'];

export interface Person {
  id: string;
  userName: string;
  email: string | null;
  role: Role;
}

export interface PeoplePage {
  items: Person[];
  total: number;
  page: number;
  pageSize: number;
}

export const usersApi = caligoApi.injectEndpoints({
  endpoints: build => ({
    getPeople: build.query<PeoplePage, { search: string; page: number }>({
      query: ({ search, page }) => ({ url: '/api/admin/users', params: { search: search || undefined, page } }),
      providesTags: ['People']
    }),

    setRole: build.mutation<Person, { id: string; role: Role }>({
      query: ({ id, role }) => ({ url: `/api/admin/users/${encodeURIComponent(id)}/role`, method: 'PUT', data: { role } }),
      invalidatesTags: ['People']
    })
  })
});

export const { useGetPeopleQuery, useSetRoleMutation } = usersApi;
