import { screen } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { AuthUser } from '../store/authSlice';
import { renderWithStore } from '../test/render';
import { server } from '../test/server';
import CurationPage from './CurationPage';

const admin: AuthUser = { id: 'admin-1', name: 'admin', roles: ['Admin'] };

const open = (spotify: boolean) => {
  server.use(
    http.get('/api/music/sources', () => HttpResponse.json({ spotify, jamendo: true })),
    http.get('/api/music/requests', () => HttpResponse.json([]))
  );

  renderWithStore(<CurationPage />, admin);
};

describe('CurationPage', () => {
  it('hides what needs Spotify while Spotify does not answer', async () => {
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
});
