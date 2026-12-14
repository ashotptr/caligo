import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { catalogApi } from '../api/catalogApi';
import { renderWithStore } from '../test/render';
import { server } from '../test/server';
import type { AuthUser } from '../store/authSlice';
import type { ReleaseSummary } from '../types';
import ThesaurariumPage from './ThesaurariumPage';

const album = (id: number, title: string): ReleaseSummary => ({
  kind: 'album',
  id,
  title,
  releaseDate: null,
  coverUri: null,
  artists: ['Band'],
  songs: 3
});

const open = (anime: ReleaseSummary[], others: ReleaseSummary[] = [], user?: AuthUser) => {
  const all = [album(1, 'Record'), ...anime, ...others];
  const asked: string[] = [];

  server.use(
    http.get('/api/releases', ({ request }) => {
      const params = new URL(request.url).searchParams;
      const genre = params.get('genre');
      const added = params.get('added');

      asked.push(params.toString());

      const items = genre === 'anime'
        ? anime
        : added === 'others'
          ? others
          : added === 'mine'
            ? all.filter(release => !others.includes(release))
            : all;

      return HttpResponse.json({ items, nextCursor: null, hasMore: false });
    }),
    http.get('/api/music/adders', () => HttpResponse.json([{ id: 'user-2', name: 'ann', releases: 1 }]))
  );

  return { ...renderWithStore(<ThesaurariumPage />, user), asked };
};

const fromAnn = (id: number, title: string, addedBy: string | null): ReleaseSummary => ({
  ...album(id, title),
  curated: false,
  addedBy
});

describe('ThesaurariumPage', () => {
  it('shows only anime scores once that chip is picked', async () => {
    open([album(2, 'Reze Arc')]);

    expect(await screen.findByText('Record')).toBeInTheDocument();

    await userEvent.click(await screen.findByRole('button', { name: 'Anime scores' }));

    expect(await screen.findByRole('button', { name: 'Anime scores', pressed: true })).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByText('Record')).not.toBeInTheDocument());
    expect(screen.getByText('Reze Arc')).toBeInTheDocument();
  });

  it('shows no chip while no album is an anime score', async () => {
    const { store } = open([]);

    expect(await screen.findByText('Record')).toBeInTheDocument();
    await waitFor(() => expect(catalogApi.endpoints.getReleases.select({ genre: 'anime' })(store.getState()).isSuccess).toBe(true));

    expect(screen.queryByRole('button', { name: 'Anime scores' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'From listeners' })).not.toBeInTheDocument();
  });

  it('lets anyone see what listeners added, without names', async () => {
    const { asked } = open([], [fromAnn(3, 'Their Pick', null)]);

    await userEvent.click(await screen.findByRole('button', { name: 'From listeners' }));

    await waitFor(() => expect(screen.queryByText('Record')).not.toBeInTheDocument());
    expect(screen.getByText('Their Pick')).toBeInTheDocument();
    expect(screen.getByText(/From a listener/)).toBeInTheDocument();
    expect(screen.queryByRole('combobox', { name: 'Added by' })).not.toBeInTheDocument();
    expect(asked).toContain('added=others');
  });

  it('shows the admin who added what and filters by person', async () => {
    const admin: AuthUser = { id: 'admin-1', name: 'admin', roles: ['Admin'] };
    const { asked } = open([], [fromAnn(3, 'Their Pick', 'ann')], admin);

    expect(await screen.findByText(/Added by ann/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Mine' })).toBeInTheDocument();

    await userEvent.selectOptions(await screen.findByRole('combobox', { name: 'Added by' }), 'user-2');

    await waitFor(() => expect(asked).toContain('addedBy=user-2'));
  });
});
