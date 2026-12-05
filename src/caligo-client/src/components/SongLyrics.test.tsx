import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { describe, expect, it, vi } from 'vitest';
import { currentLine, parseLrc } from '../lyrics';
import { renderWithStore } from '../test/render';
import { server } from '../test/server';
import SongLyrics from './SongLyrics';

const SYNCED = '[ar:Band]\n[00:01.00] First line\n[00:04.50][01:10.25] Chorus\n[00:08.00]\nplain words';

describe('lyrics', () => {
  it('reads timed lines in order, with repeats and gaps', () => {
    expect(parseLrc(SYNCED)).toEqual([
      { at: 1, text: 'First line' },
      { at: 4.5, text: 'Chorus' },
      { at: 8, text: '' },
      { at: 70.25, text: 'Chorus' }
    ]);
  });

  it('finds the line the song is on', () => {
    const lines = parseLrc(SYNCED);

    expect(currentLine(lines, 0.5)).toBe(-1);
    expect(currentLine(lines, 1)).toBe(0);
    expect(currentLine(lines, 6)).toBe(1);
    expect(currentLine(lines, 200)).toBe(3);
  });

  it('shows timed lyrics with their source, and a line plays the song from there', async () => {
    const onSeek = vi.fn();

    server.use(http.get('/api/ml/lyrics/4', () => HttpResponse.json({
      plain: 'First line\nChorus',
      synced: SYNCED,
      instrumental: false,
      sourceName: 'LRCLIB',
      sourceUrl: 'https://lrclib.net'
    })));

    renderWithStore(<SongLyrics contentId={4} written={null} playing={false} onSeek={onSeek} />);

    await userEvent.click(await screen.findByRole('button', { name: 'First line' }));

    expect(onSeek).toHaveBeenCalledWith(1);
    expect(screen.getAllByRole('button', { name: 'Chorus' })).toHaveLength(2);
    expect(screen.getByRole('link', { name: 'LRCLIB' })).toHaveAttribute('href', 'https://lrclib.net');
  });

  it('says when a song is instrumental', async () => {
    server.use(http.get('/api/ml/lyrics/4', () => HttpResponse.json({
      plain: null,
      synced: null,
      instrumental: true,
      sourceName: 'LRCLIB',
      sourceUrl: 'https://lrclib.net'
    })));

    renderWithStore(<SongLyrics contentId={4} written={null} playing={false} />);

    expect(await screen.findByText('Instrumental')).toBeInTheDocument();
  });

  it('keeps lyrics written on the site first and asks for nothing else', () => {
    renderWithStore(<SongLyrics contentId={4} written="Our own words" playing={false} />);

    expect(screen.getByText('Our own words')).toBeInTheDocument();
    expect(screen.queryByText(/Lyrics from/)).not.toBeInTheDocument();
  });

  it('shows nothing when no lyrics are known', async () => {
    let asked = false;

    server.use(http.get('/api/ml/lyrics/4', () => {
      asked = true;
      return new HttpResponse(null, { status: 404 });
    }));

    const { container } = renderWithStore(<SongLyrics contentId={4} written={null} playing={false} />);

    await vi.waitFor(() => expect(asked).toBe(true));
    expect(container).toBeEmptyDOMElement();
  });
});
