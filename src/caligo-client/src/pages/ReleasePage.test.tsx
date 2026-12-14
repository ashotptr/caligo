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
const admin: AuthUser = { id: 'admin-1', name: 'admin', roles: ['Admin'] };
const noStations = { stations: [], onAir: { stationId: null, name: null, since: null }, changed: false };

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
    expect(screen.queryByRole('button', { name: 'Edit artists' })).not.toBeInTheDocument();
  });

  it('lets an admin set the real artists of an album', async () => {
    const sent: unknown[] = [];
    let artists = [{ id: 9, name: 'Cast' }];

    server.use(
      http.get('/api/albums/8', () => HttpResponse.json({
        title: 'A Star Is Born',
        releaseDate: null,
        coverUri: '/mixtape/a-star-is-born/cover.jpg',
        artists,
        tracks: [],
        genres: []
      })),
      http.get('/api/ml/releases/album/8/info', () => HttpResponse.json({ summary: null, sourceName: null, sourceUrl: null })),
      http.get('/api/ml/albums', () => HttpResponse.json({ songs: [] })),
      http.get('/api/music/pending', () => HttpResponse.json([])),
      http.get('/api/radio/stations', () => HttpResponse.json(noStations)),
      http.put('/api/music/albums/8/artists', async ({ request }) => {
        sent.push(await request.json());
        artists = [{ id: 10, name: 'Lady Gaga' }, { id: 11, name: 'Bradley Cooper' }];
        return new HttpResponse(null, { status: 204 });
      })
    );

    render(
      <Provider store={makeStore({ auth: { user: admin } })}>
        <MemoryRouter initialEntries={['/albums/8']}>
          <PlayerProvider>
            <Routes>
              <Route path="/albums/:id" element={<ReleasePage kind="album" />} />
            </Routes>
          </PlayerProvider>
        </MemoryRouter>
      </Provider>
    );

    const user = userEvent.setup();

    await user.click(await screen.findByRole('button', { name: 'Edit artists' }));

    const box = screen.getByRole('textbox', { name: 'Artists, one per line' });
    expect(box).toHaveValue('Cast');

    await user.clear(box);
    await user.type(box, 'Lady Gaga{enter}Bradley Cooper');
    await user.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByRole('link', { name: 'Bradley Cooper' })).toBeInTheDocument();
    expect(sent).toEqual([{ artists: ['Lady Gaga', 'Bradley Cooper'] }]);
  });

  it('lets an admin add an album to the station they pick', async () => {
    const sent: { url: string; body: unknown }[] = [];

    server.use(
      http.get('/api/albums/7', () => HttpResponse.json({
        title: 'Reze Arc', releaseDate: null, coverUri: '/mixtape/reze-arc/cover.jpg',
        artists: [{ id: 3, name: 'Composer' }], tracks: [], genres: []
      })),
      http.get('/api/ml/releases/album/7/info', () => HttpResponse.json({ summary: null, sourceName: null, sourceUrl: null })),
      http.get('/api/ml/albums', () => HttpResponse.json({ songs: [] })),
      http.get('/api/radio/stations', () => HttpResponse.json({
        ...noStations,
        stations: [
          { id: 1, name: 'Morning', songs: 0, updatedAt: '2026-12-10T10:00:00' },
          { id: 2, name: 'Night drive', songs: 4, updatedAt: '2026-12-10T10:00:00' }
        ]
      })),
      http.post('/api/radio/stations/:id/songs', async ({ request }) => {
        sent.push({ url: new URL(request.url).pathname, body: await request.json() });
        return HttpResponse.json(2);
      })
    );

    render(
      <Provider store={makeStore({ auth: { user: admin } })}>
        <MemoryRouter initialEntries={['/albums/7']}>
          <PlayerProvider>
            <Routes>
              <Route path="/albums/:id" element={<ReleasePage kind="album" />} />
            </Routes>
          </PlayerProvider>
        </MemoryRouter>
      </Provider>
    );

    const user = userEvent.setup();

    await user.selectOptions(await screen.findByRole('combobox', { name: 'Station' }), 'Night drive');
    await user.click(screen.getByRole('button', { name: 'Add to a station' }));

    await waitFor(() => expect(sent).toEqual([{ url: '/api/radio/stations/2/songs', body: { albumId: 7 } }]));
  });
});
