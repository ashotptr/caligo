import { screen, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { LovedSong } from '../types';
import { reader, renderWithStore } from '../test/render';
import { server } from '../test/server';
import StreamingProfilePage from './StreamingProfilePage';

const profile = {
  userId: 21,
  firstName: 'Ani',
  lastName: 'Listener',
  dob: '2000-01-01',
  email: 'ani@example.test',
  gender: 'Female',
  subscriptionPlanId: 1,
  subscriptionStartDate: '2026-01-01',
  subscriptionEndDate: '2027-01-01',
  active: true
};

const listener = (loved: LovedSong[]) =>
  server.use(
    http.get('/api/me/streaming-profile', () => HttpResponse.json(profile)),
    http.get('/api/subscription/plans', () => HttpResponse.json([])),
    http.get('/api/me/spending', () => HttpResponse.json({ allTimeSpending: 0, payments: [] })),
    http.get('/api/me/history', () => HttpResponse.json([])),
    http.get('/api/me/recommendations', () => HttpResponse.json([])),
    http.get('/api/me/love', () => HttpResponse.json(loved)),
    http.get('/api/me/notifications', () => HttpResponse.json([]))
  );

describe('StreamingProfilePage', () => {
  it('shows the songs someone will probably love, with the reason', async () => {
    listener([
      { contentId: 207, title: 'Basalt 7', reason: 'More from Basalt' },
      { contentId: 301, title: 'Cinder 1', reason: 'Fans of Basalt play this' }
    ]);

    renderWithStore(<StreamingProfilePage />, reader);

    const heading = await screen.findByRole('heading', { name: 'You’ll probably love' });
    const section = within(heading.closest('section') as HTMLElement);

    expect(section.getByRole('link', { name: 'Basalt 7' })).toHaveAttribute('href', expect.stringContaining('207'));
    expect(section.getByText('More from Basalt')).toBeInTheDocument();
    expect(section.getByText('Fans of Basalt play this')).toBeInTheDocument();
  });

  it('leaves the section out when there is nothing to suggest', async () => {
    listener([]);

    renderWithStore(<StreamingProfilePage />, reader);

    expect(await screen.findByRole('heading', { name: 'Recommended for you' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'You’ll probably love' })).not.toBeInTheDocument();
  });
});
