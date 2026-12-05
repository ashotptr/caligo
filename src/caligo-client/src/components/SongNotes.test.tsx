import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { AuthUser } from '../store/authSlice';
import { passingMoment } from '../moments';
import { reader, renderWithStore } from '../test/render';
import { server } from '../test/server';
import AboutSong from './AboutSong';
import SongNoteBox from './SongNoteBox';

const writer: AuthUser = { id: 'writer-1', name: 'writer', roles: ['Writer'] };

describe('song notes', () => {
  it('keeps a private note that can be saved and deleted', async () => {
    let stored: string | null = null;
    const asked: string[] = [];

    server.use(
      http.get('/api/content/4/note', () =>
        (stored === null
          ? new HttpResponse(null, { status: 404 })
          : HttpResponse.json({ note: stored, updatedAt: '2026-12-04T10:00:00Z' }))),
      http.put('/api/content/4/note', async ({ request }) => {
        const { note } = await request.json() as { note: string };
        asked.push('put');
        stored = note;
        return HttpResponse.json({ note, updatedAt: '2026-12-04T10:00:00Z' });
      }),
      http.delete('/api/content/4/note', () => {
        asked.push('delete');
        stored = null;
        return new HttpResponse(null, { status: 204 });
      })
    );

    renderWithStore(<SongNoteBox contentId={4} />, reader);

    const box = await screen.findByPlaceholderText('What this song means to you');

    expect(screen.queryByRole('button', { name: 'Delete note' })).not.toBeInTheDocument();

    await userEvent.type(box, 'Our first dance');
    await userEvent.click(screen.getByRole('button', { name: 'Save note' }));

    expect(await screen.findByText('Note saved.')).toBeInTheDocument();

    await userEvent.click(await screen.findByRole('button', { name: 'Delete note' }));

    expect(await screen.findByText('Note deleted.')).toBeInTheDocument();
    expect(box).toHaveValue('');
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Delete note' })).not.toBeInTheDocument());
    expect(asked).toEqual(['put', 'delete']);
  });

  it('shows no note box to guests', () => {
    renderWithStore(<SongNoteBox contentId={4} />);

    expect(screen.queryByPlaceholderText('What this song means to you')).not.toBeInTheDocument();
  });

  it('lets a writer write what the song is about', async () => {
    const sent: unknown[] = [];

    server.use(
      http.put('/api/content/4/description', async ({ request }) => {
        sent.push(await request.json());
        return new HttpResponse(null, { status: 204 });
      })
    );

    renderWithStore(<AboutSong contentId={4} description={null} canEdit />, writer);

    expect(screen.getByText('Nothing written yet.')).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Write it' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'About this song' }), 'A song about leaving home.');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(sent).toEqual([{ description: 'A song about leaving home.' }]));
    expect(await screen.findByRole('button', { name: 'Write it' })).toBeInTheDocument();
  });

  it('shows the summary without an edit button to listeners, and nothing when there is none', () => {
    const { unmount } = renderWithStore(<AboutSong contentId={4} description="About a long drive." canEdit={false} />, reader);

    expect(screen.getByRole('heading', { name: 'About this song' })).toBeInTheDocument();
    expect(screen.getByText('About a long drive.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Edit' })).not.toBeInTheDocument();

    unmount();
    renderWithStore(<AboutSong contentId={4} description={null} canEdit={false} />, reader);

    expect(screen.queryByRole('heading', { name: 'About this song' })).not.toBeInTheDocument();
  });

  it('finds the moment the song is passing', () => {
    const moments = [
      { commentId: 1, at: 10, author: 'a', comment: 'first' },
      { commentId: 2, at: 12, author: 'b', comment: 'second' }
    ];

    expect(passingMoment(moments, 9.9)).toBeNull();
    expect(passingMoment(moments, 11)?.comment).toBe('first');
    expect(passingMoment(moments, 13)?.comment).toBe('second');
    expect(passingMoment(moments, 17.9)?.comment).toBe('second');
    expect(passingMoment(moments, 18)).toBeNull();
    expect(passingMoment(undefined, 5)).toBeNull();
  });
});
