import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { catalogApi } from '../api/catalogApi';
import { renderWithStore } from '../test/render';
import { server } from '../test/server';
import type { AuthUser } from '../store/authSlice';
import type { ReleaseFilterChoices, ReleaseSummary } from '../types';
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

interface Extra {
  fresh?: ReleaseSummary[];
  choices?: Partial<ReleaseFilterChoices>;
}

const open = (anime: ReleaseSummary[], others: ReleaseSummary[] = [], user?: AuthUser, { fresh = [], choices = {} }: Extra = {}) => {
  const all = [album(1, 'Record'), ...anime, ...others, ...fresh];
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
          : added === 'new'
            ? fresh
            : added === 'mine'
              ? all.filter(release => !others.includes(release) && !fresh.includes(release))
              : all;

      return HttpResponse.json({ items, nextCursor: null, hasMore: false });
    }),
    http.get('/api/releases/filters', () => HttpResponse.json({
      genres: [],
      decades: [],
      albums: all.length,
      singles: 0,
      played: false,
      newReleases: fresh.length,
      listeners: others.length,
      ...choices
    })),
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

  it('keeps new releases apart from what was curated and from listeners', async () => {
    const { asked } = open([], [], undefined, { fresh: [{ ...album(4, 'Fresh Out'), curated: false, newRelease: true }] });

    await userEvent.click(await screen.findByRole('button', { name: 'New releases' }));

    await waitFor(() => expect(screen.queryByText('Record')).not.toBeInTheDocument());
    expect(screen.getByText('Fresh Out')).toBeInTheDocument();
    expect(screen.getByText(/3 songs · New release$/)).toBeInTheDocument();
    expect(asked).toContain('added=new');
    expect(screen.getByRole('button', { name: 'Curated' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'From listeners' })).not.toBeInTheDocument();
  });

  it('narrows the list by type, genre, decade and order, and clears it all', async () => {
    const { asked } = open([], [], undefined, {
      choices: { genres: [{ name: 'Rock', releases: 2 }], decades: [{ decade: 1990, releases: 2 }], albums: 2, singles: 1, played: true }
    });
    const user = userEvent.setup();

    await user.selectOptions(await screen.findByRole('combobox', { name: 'Type' }), 'single');
    await user.selectOptions(screen.getByRole('combobox', { name: 'Genre' }), 'Rock');
    await user.selectOptions(screen.getByRole('combobox', { name: 'Decade' }), '1990');
    await user.selectOptions(screen.getByRole('combobox', { name: 'Order' }), 'plays');

    await waitFor(() => expect(asked.some(query => {
      const params = new URLSearchParams(query);

      return params.get('kind') === 'single' && params.get('genre') === 'Rock' && params.get('decade') === '1990' && params.get('sort') === 'plays';
    })).toBe(true));

    await user.click(screen.getByRole('button', { name: 'Clear' }));

    await waitFor(() => expect(screen.getByRole('combobox', { name: 'Type' })).toHaveValue(''));
    expect(screen.getByRole('combobox', { name: 'Order' })).toHaveValue('');
    expect(screen.queryByRole('button', { name: 'Clear' })).not.toBeInTheDocument();
  });

  it('dims the orders by plays and dates while there is nothing to order by', async () => {
    open([]);

    const order = await screen.findByRole('combobox', { name: 'Order' });

    expect(within(order).getByRole('option', { name: 'Most played' })).toBeDisabled();
    expect(within(order).getByRole('option', { name: 'Newest first' })).toBeDisabled();
    expect(within(order).getByRole('option', { name: 'Recently added' })).toBeEnabled();
    expect(screen.queryByRole('combobox', { name: 'Decade' })).not.toBeInTheDocument();
  });
});
