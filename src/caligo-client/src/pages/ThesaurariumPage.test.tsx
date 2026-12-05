import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { catalogApi } from '../api/catalogApi';
import { renderWithStore } from '../test/render';
import { server } from '../test/server';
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

const open = (anime: ReleaseSummary[]) => {
  const all = [album(1, 'Record'), ...anime];

  server.use(
    http.get('/api/releases', ({ request }) => {
      const genre = new URL(request.url).searchParams.get('genre');

      return HttpResponse.json({ items: genre === 'anime' ? anime : all, nextCursor: null, hasMore: false });
    })
  );

  return renderWithStore(<ThesaurariumPage />);
};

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
  });
});
