import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import type { ReactElement } from 'react';
import { Provider } from 'react-redux';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { describe, expect, it } from 'vitest';
import { PlayerProvider } from '../contexts/PlayerContext';
import type { AuthUser } from '../store/authSlice';
import { makeStore } from '../store/store';
import { reader } from '../test/render';
import { server } from '../test/server';
import type { CollectionTitle } from '../types';
import CollectionPage from './CollectionPage';
import SharedCollectionPage from './SharedCollectionPage';

const TOKEN = 'abcdefghijklmnopqrstuv';

const song: CollectionTitle = {
  contentId: 31,
  title: 'One',
  kind: 'song',
  duration: 3,
  audioUri: '/mixtape/band-record/one.mp3',
  artists: ['Band'],
  albumId: 4,
  albumTitle: 'Record',
  coverUri: null,
  position: 1
};

const visit = (path: string, route: string, page: ReactElement, user: AuthUser | null) =>
  render(
    <Provider store={makeStore({ auth: { user } })}>
      <MemoryRouter initialEntries={[path]}>
        <PlayerProvider>
          <Routes>
            <Route path={route} element={page} />
          </Routes>
        </PlayerProvider>
      </MemoryRouter>
    </Provider>
  );

describe('sharing a collection', () => {
  it('gives the owner a link, and a way to stop sharing it', async () => {
    let token: string | null = null;

    server.use(
      http.get('/api/collections/7', () => HttpResponse.json({ collectionId: 7, name: 'Late Night', titles: [song], shareToken: token })),
      http.post('/api/collections/7/share', () => {
        token = TOKEN;
        return HttpResponse.json({ token });
      }),
      http.delete('/api/collections/7/share', () => {
        token = null;
        return new HttpResponse(null, { status: 204 });
      })
    );

    visit('/thesaurarium/collections/7', '/thesaurarium/collections/:id', <CollectionPage />, reader);

    await userEvent.click(await screen.findByRole('button', { name: 'Share' }));

    const link = await screen.findByRole('link', { name: `${window.location.origin}/shared/${TOKEN}` });

    expect(link).toHaveAttribute('href', `/shared/${TOKEN}`);
    expect(screen.queryByRole('button', { name: 'Share' })).not.toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Stop sharing' }));

    expect(await screen.findByRole('button', { name: 'Share' })).toBeInTheDocument();
    expect(screen.queryByText(/Anyone with this link/)).not.toBeInTheDocument();
  });

  it('opens for anyone with the link, and says who made it', async () => {
    server.use(
      http.get(`/api/shared/${TOKEN}`, () => HttpResponse.json({ name: 'Late Night', owner: 'Ani Hakobyan', titles: [song] }))
    );

    visit(`/shared/${TOKEN}`, '/shared/:token', <SharedCollectionPage />, null);

    expect(await screen.findByRole('heading', { name: 'Late Night' })).toBeInTheDocument();
    expect(screen.getByText('Shared collection · 1 title · by Ani Hakobyan')).toBeInTheDocument();
    expect(screen.getByText('One')).toBeInTheDocument();
  });

  it('says so when sharing has been stopped', async () => {
    server.use(http.get(`/api/shared/${TOKEN}`, () => new HttpResponse(null, { status: 404 })));

    visit(`/shared/${TOKEN}`, '/shared/:token', <SharedCollectionPage />, null);

    expect(await screen.findByText('This link no longer works.')).toBeInTheDocument();
  });
});
