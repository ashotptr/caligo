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
    http.get('/api/music/requests', () => HttpResponse.json([])),
    http.get('/api/music/suggestions', () => HttpResponse.json(suggested()))
  );

  renderWithStore(<CurationPage />, admin);
};

describe('CurationPage', () => {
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
});
