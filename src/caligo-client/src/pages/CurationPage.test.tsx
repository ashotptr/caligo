import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { MusicSuggestion } from '../api/musicApi';
import type { AuthUser } from '../store/authSlice';
import { renderWithStore } from '../test/render';
import { server } from '../test/server';
import CurationPage from './CurationPage';

const admin: AuthUser = { id: 'admin-1', name: 'admin', roles: ['Admin'] };

const suggestion = (id: number, title: string): MusicSuggestion => ({
  id,
  title,
  artist: 'Kensuke Ushio',
  cover: null,
  releaseDate: '2025-09-19',
  reason: 'Fans of Basalt and Cinder'
});

const open = (spotify: boolean, deezer = false, suggested: () => MusicSuggestion[] = () => []) => {
  server.use(
    http.get('/api/music/sources', () => HttpResponse.json({ spotify, jamendo: true, deezer })),
    http.get('/api/music/requests', () => HttpResponse.json({ requests: [], counts: [], total: 0 })),
    http.get('/api/music/suggestions', () => HttpResponse.json(suggested()))
  );

  renderWithStore(<CurationPage />, admin);
};

describe('CurationPage', () => {
  it('warns about a credit that is not a real artist before it is published', async () => {
    server.use(http.get('/api/music/pending', () => HttpResponse.json([
      { folder: 'cast-a-star-is-born', title: 'A Star Is Born', artist: 'Cast', owners: ['ann'], tracks: 34, albumId: 8,
        singleId: null, coverUri: null, requestId: 5, requestedAt: '2026-12-10T10:00:00', genericArtist: true },
      { folder: 'band-record', title: 'Record', artist: 'Band', owners: [], tracks: 2, albumId: 9,
        singleId: null, coverUri: null, requestId: 6, requestedAt: '2026-12-10T09:00:00', genericArtist: false }
    ])));
    open(true);
    const user = userEvent.setup();

    await user.click(await screen.findByRole('button', { name: 'Pending' }));

    expect(await screen.findByText(/"Cast" doesn't look like a real artist/)).toBeInTheDocument();
    expect(screen.queryByText(/"Band" doesn't look like a real artist/)).not.toBeInTheDocument();
    expect(screen.getByText(/34 songs · asked for by ann/)).toBeInTheDocument();
    expect(screen.getByText(/2 songs · new release by an artist you watch/)).toBeInTheDocument();
  });

  it('lets an admin make a radio station and shows what is on air', async () => {
    const stations = [{ id: 3, name: 'Night drive', songs: 1, updatedAt: '2026-12-10T12:00:00' }];
    const made: unknown[] = [];
    const removed: string[] = [];

    server.use(
      http.get('/api/radio/stations', () => HttpResponse.json({
        stations,
        onAir: { stationId: 3, name: 'Night drive', since: '2026-12-10T11:00:00' },
        changed: true
      })),
      http.post('/api/radio/stations', async ({ request }) => {
        made.push(await request.json());
        stations.push({ id: 4, name: 'Morning', songs: 0, updatedAt: '2026-12-10T12:30:00' });
        return HttpResponse.json(stations[1]);
      }),
      http.get('/api/radio/stations/3/songs', () => HttpResponse.json([
        { songId: 9, contentId: 90, title: 'Shallow', artist: 'Lady Gaga', album: 'A Star Is Born' }
      ])),
      http.get('/api/radio/stations/4/songs', () => HttpResponse.json([])),
      http.delete('/api/radio/stations/3/songs/9', ({ request }) => {
        removed.push(new URL(request.url).pathname);
        return new HttpResponse(null, { status: 204 });
      })
    );
    open(true);
    const user = userEvent.setup();

    await user.click(await screen.findByRole('button', { name: 'Radio' }));

    expect(await screen.findByText('changed after it went on air', { exact: false })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Put on air again' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Delete' })).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Night drive' }));
    await user.click(await screen.findByRole('button', { name: 'Remove Shallow' }));
    await waitFor(() => expect(removed).toEqual(['/api/radio/stations/3/songs/9']));

    await user.type(screen.getByRole('textbox', { name: 'Station name' }), 'Morning');
    await user.click(screen.getByRole('button', { name: 'New station' }));

    await waitFor(() => expect(made).toEqual([{ name: 'Morning' }]));
    expect(await screen.findByText('No songs yet.', { exact: false })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Put on air' })).toBeDisabled();
  });

  it('hides what needs a music lookup while no lookup answers', async () => {
    open(false);

    expect(await screen.findByRole('button', { name: 'Free music' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Removed' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add a list' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Schedule' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Artists' })).not.toBeInTheDocument();
    expect(screen.queryByLabelText('Spotify link or search')).not.toBeInTheDocument();
  });

  it('shows everything once Spotify answers', async () => {
    open(true);

    expect(await screen.findByRole('button', { name: 'Add a list' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Schedule' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Artists' })).toBeInTheDocument();
    expect(screen.getByLabelText('Spotify link or search')).toBeInTheDocument();
  });

  it('keeps the tools when only Deezer answers', async () => {
    open(false, true);

    expect(await screen.findByRole('button', { name: 'Add a list' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Artists' })).toBeInTheDocument();
    expect(screen.getByLabelText('Spotify link or search')).toBeInTheDocument();
  });

  it('shows the suggested albums only when there are some', async () => {
    open(true);

    expect(await screen.findByRole('button', { name: 'Add a list' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Suggested' })).not.toBeInTheDocument();
  });

  it('adds a suggested album to the line and dismisses another for good', async () => {
    let left = [suggestion(1, 'Reze Arc'), suggestion(2, 'Chainsaw Man')];
    const asked: string[] = [];

    open(true, false, () => left);
    server.use(
      http.post('/api/music/suggestions/:id/queue', ({ params }) => {
        asked.push(`queue ${params.id}`);
        left = left.filter(item => item.id !== Number(params.id));
        return HttpResponse.json({ requestId: 9 });
      }),
      http.post('/api/music/suggestions/:id/dismiss', ({ params }) => {
        asked.push(`dismiss ${params.id}`);
        left = left.filter(item => item.id !== Number(params.id));
        return new HttpResponse(null, { status: 204 });
      })
    );

    await userEvent.click(await screen.findByRole('button', { name: 'Suggested' }));

    const first = (await screen.findByText('Reze Arc · Kensuke Ushio')).closest('li') as HTMLElement;
    expect(within(first).getByText('Fans of Basalt and Cinder · 2025')).toBeInTheDocument();

    await userEvent.click(within(first).getByRole('button', { name: 'Add' }));
    await waitFor(() => expect(screen.queryByText('Reze Arc · Kensuke Ushio')).not.toBeInTheDocument());

    const second = screen.getByText('Chainsaw Man · Kensuke Ushio').closest('li') as HTMLElement;
    await userEvent.click(within(second).getByRole('button', { name: 'Dismiss' }));

    await waitFor(() => expect(screen.queryByRole('button', { name: 'Suggested' })).not.toBeInTheDocument());
    expect(asked).toEqual(['queue 1', 'dismiss 2']);
  });

  it('counts every request, puts downloads first and shows more on demand', async () => {
    const asked: string[] = [];
    const request = (requestId: number, status: string, statusText: string) => ({
      requestId,
      source: 'list',
      query: `https://open.spotify.com/album/album${requestId}`,
      title: null,
      artist: null,
      ownerName: 'admin',
      status,
      statusText,
      progress: null,
      tracksExpected: null,
      tracksFetched: null,
      message: null,
      folder: null,
      attempts: 0,
      nextAttemptAt: '2026-12-08T10:00:00',
      createdAt: '2026-12-08T10:00:00',
      updatedAt: '2026-12-08T10:00:00'
    });
    const all = [
      request(1, 'fetching', 'Downloading 10 of 11'),
      request(2, 'queued', 'Waiting in line'),
      request(3, 'failed', "It couldn't be added.")
    ];

    server.use(
      http.get('/api/music/sources', () => HttpResponse.json({ spotify: true, jamendo: true, deezer: false })),
      http.get('/api/music/suggestions', () => HttpResponse.json([])),
      http.get('/api/music/requests', ({ request: sent }) => {
        const limit = new URL(sent.url).searchParams.get('limit') ?? '';
        asked.push(limit);
        return HttpResponse.json({
          requests: all.slice(0, limit === '200' ? 2 : 3),
          counts: [
            { status: 'failed', count: 1 },
            { status: 'queued', count: 1 },
            { status: 'fetching', count: 1 }
          ],
          total: 3
        });
      })
    );

    renderWithStore(<CurationPage />, admin);

    expect(await screen.findByText("3 asked for: 1 downloading · 1 waiting in line · 1 couldn't be added")).toBeInTheDocument();
    expect(screen.getByText('Showing 2 of 3.')).toBeInTheDocument();
    expect(screen.queryByText('https://open.spotify.com/album/album3')).not.toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Show more' }));

    expect(await screen.findByText('https://open.spotify.com/album/album3')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Show more' })).not.toBeInTheDocument();
    expect(asked).toContain('400');
  });
});
