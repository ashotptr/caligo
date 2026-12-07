import { fireEvent, render, screen } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { Provider } from 'react-redux';
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it } from 'vitest';
import type { AuthUser } from '../store/authSlice';
import { makeStore } from '../store/store';
import { server } from '../test/server';
import ScreenshotsPage from './ScreenshotsPage';

const curator: AuthUser = { id: 'writer-1', name: 'writer', roles: ['Writer'] };
const listener: AuthUser = { id: 'reader-1', name: 'reader', roles: ['Reader'] };

const read = {
  id: 3,
  kind: 'Playlist',
  title: 'late night drive',
  service: 'Spotify',
  year: null,
  minutesListened: null,
  summary: 'Quiet and a bit sad.',
  pictures: 1,
  dropped: 1,
  createdAt: '2026-12-07T15:00:00Z',
  screenText: 'late night drive',
  items: [
    { kind: 'Song', position: 1, name: 'Motion Sickness', artist: 'Phoebe Bridgers', album: null, contentId: 7, artistId: null, curationLine: null },
    { kind: 'Song', position: 2, name: 'Weird Fishes/Arpeggi', artist: 'Radiohead', album: null, contentId: null, artistId: null, curationLine: 'Radiohead - In Rainbows' }
  ]
};

const visit = (user: AuthUser | null) =>
  render(
    <Provider store={makeStore({ auth: { user } })}>
      <MemoryRouter>
        <ScreenshotsPage />
      </MemoryRouter>
    </Provider>
  );

const open = (readsLeft: number | null) => {
  server.use(
    http.get('/api/screenshots/status', () => HttpResponse.json({ open: true, dailyReads: 5, readsLeft })),
    http.get('/api/screenshots', () => HttpResponse.json([])),
    http.get('/api/screenshots/3', () => HttpResponse.json(read))
  );
};

describe('ScreenshotsPage', () => {
  it('says so when reading is closed', async () => {
    server.use(http.get('/api/screenshots/status', () => HttpResponse.json({ open: false, dailyReads: 5, readsLeft: null })));

    visit(listener);

    expect(await screen.findByText('Reading screenshots is closed right now.')).toBeInTheDocument();
  });

  it('asks guests to sign in', async () => {
    open(null);

    visit(null);

    expect(await screen.findByRole('link', { name: 'Sign in' })).toHaveAttribute('href', '/login');
  });

  it('reads the pictures and links what is already here', async () => {
    open(3);
    let sent = 0;
    server.use(http.post('/api/screenshots', async ({ request }) => {
      sent = (await request.formData()).getAll('files').length;
      return HttpResponse.json(read, { status: 201 });
    }));

    visit(listener);

    expect(await screen.findByText('3 of 5 reads left today.')).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Pictures'), { target: { files: [new File(['x'], 'a.png', { type: 'image/png' })] } });
    fireEvent.click(screen.getByRole('button', { name: 'Read' }));

    expect(await screen.findByRole('link', { name: 'Motion Sickness' })).toHaveAttribute('href', '/thesaurarium/titles/7');
    expect(screen.getByText('Quiet and a bit sad.')).toBeInTheDocument();
    expect(screen.getByText("1 name was left out because it wasn't in the pictures.")).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /to Curation/ })).not.toBeInTheDocument();
    expect(sent).toBe(1);
  });

  it('lets curators send the missing albums to Curation', async () => {
    open(null);
    let text = '';
    server.use(
      http.post('/api/screenshots', () => HttpResponse.json(read, { status: 201 })),
      http.post('/api/music/lists', async ({ request }) => {
        text = ((await request.json()) as { text: string }).text;
        return HttpResponse.json({ queued: 1, alreadyWaiting: 0, refused: 0, lines: [] });
      })
    );

    visit(curator);

    fireEvent.change(await screen.findByLabelText('Pictures'), { target: { files: [new File(['x'], 'a.png', { type: 'image/png' })] } });
    fireEvent.click(screen.getByRole('button', { name: 'Read' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Add 1 album to Curation' }));

    expect(await screen.findByText('Sent to Curation: 1 in line, 0 already waiting, 0 refused.')).toBeInTheDocument();
    expect(text).toBe('Radiohead - In Rainbows');
  });

  it('refuses too many pictures before sending anything', async () => {
    open(5);

    visit(listener);

    const pictures = Array.from({ length: 7 }, (_, i) => new File(['x'], `${i}.png`, { type: 'image/png' }));
    fireEvent.change(await screen.findByLabelText('Pictures'), { target: { files: pictures } });

    expect(screen.getByText('Pick up to 6 pictures.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Read' })).toBeDisabled();
  });
});
