import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { Provider } from 'react-redux';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { describe, expect, it } from 'vitest';
import { PlayerProvider } from '../contexts/PlayerContext';
import type { AuthUser } from '../store/authSlice';
import { makeStore } from '../store/store';
import { reader } from '../test/render';
import { server } from '../test/server';
import ReleasePage from './ReleasePage';

const writer: AuthUser = { id: 'writer-1', name: 'writer', roles: ['Writer'] };

const open = (user: AuthUser) => {
  let genres = ['Soundtrack'];
  const asked: string[] = [];

  server.use(
    http.get('/api/albums/7', () => HttpResponse.json({
      title: 'Reze Arc',
      releaseDate: null,
      coverUri: null,
      artists: [{ id: 3, name: 'Composer' }],
      tracks: [],
      genres
    })),
    http.get('/api/ml/releases/album/7/info', () => HttpResponse.json({ summary: null, sourceName: null, sourceUrl: null })),
    http.put('/api/music/albums/7/anime', () => {
      asked.push('put');
      genres = [...genres, 'Anime'];
      return new HttpResponse(null, { status: 204 });
    }),
    http.delete('/api/music/albums/7/anime', () => {
      asked.push('delete');
      genres = genres.filter(name => name !== 'Anime');
      return new HttpResponse(null, { status: 204 });
    })
  );

  render(
    <Provider store={makeStore({ auth: { user } })}>
      <MemoryRouter initialEntries={['/albums/7']}>
        <PlayerProvider>
          <Routes>
            <Route path="/albums/:id" element={<ReleasePage kind="album" />} />
          </Routes>
        </PlayerProvider>
      </MemoryRouter>
    </Provider>
  );

  return asked;
};

describe('ReleasePage', () => {
  it('lets a writer mark and unmark an anime score', async () => {
    const asked = open(writer);
    const user = userEvent.setup();
    const box = () => screen.getByRole('checkbox', { name: 'Anime score' });

    expect(await screen.findByRole('checkbox', { name: 'Anime score' })).not.toBeChecked();

    await user.click(box());
    await waitFor(() => expect(box()).toBeChecked());

    await user.click(box());
    await waitFor(() => expect(box()).not.toBeChecked());

    expect(asked).toEqual(['put', 'delete']);
  });

  it('shows no switch to readers', async () => {
    open(reader);

    expect(await screen.findByRole('heading', { name: 'Reze Arc' })).toBeInTheDocument();
    expect(screen.queryByRole('checkbox', { name: 'Anime score' })).not.toBeInTheDocument();
  });
});
