import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Provider } from 'react-redux';
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it } from 'vitest';
import { PlayerProvider } from '../contexts/PlayerContext';
import { makeStore } from '../store/store';
import type { Track } from '../types';
import TrackList from './TrackList';

const track = (contentId: number, title: string, plays: number | null, playsHere = 0, playsFrom = 'Last.fm'): Track => ({
  contentId,
  songId: contentId,
  title,
  duration: 3,
  discNumber: null,
  trackNumber: contentId,
  audioUri: null,
  artists: ['Band'],
  plays,
  listeners: plays === null ? null : Math.round(plays / 10),
  playsHere,
  playsFrom: plays === null ? null : playsFrom
});

const show = (tracks: Track[]) =>
  render(
    <Provider store={makeStore({ auth: { user: null } })}>
      <MemoryRouter>
        <PlayerProvider>
          <TrackList tracks={tracks} rankable />
        </PlayerProvider>
      </MemoryRouter>
    </Provider>
  );

const titles = () => screen.getAllByRole('listitem').map(item => within(item).getAllByRole('link')[0].textContent);

describe('TrackList', () => {
  it('shows how often each song was played and can put the most played first', async () => {
    show([track(1, 'Quiet', 1200), track(2, 'Loud', 2_500_000, 3), track(3, 'Unknown', null)]);

    expect(screen.getByText('1.2K plays')).toBeInTheDocument();
    expect(screen.getByText('2.5M plays')).toBeInTheDocument();
    expect(screen.getByText('3 here')).toBeInTheDocument();
    expect(screen.getByTitle('2,500,000 plays by 250,000 listeners on Last.fm. Played 3 times here')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Last.fm' })).toHaveAttribute('href', 'https://www.last.fm');
    expect(titles()).toEqual(['Quiet', 'Loud', 'Unknown']);

    await userEvent.click(screen.getByRole('button', { name: 'Most played' }));

    expect(titles()).toEqual(['Loud', 'Quiet', 'Unknown']);
    expect(screen.getAllByText(/^[0-9]$/).map(number => number.textContent)).toEqual(['2', '1', '3']);

    await userEvent.click(screen.getByRole('button', { name: 'Album order' }));

    expect(titles()).toEqual(['Quiet', 'Loud', 'Unknown']);
  });

  it('shows no numbers and no order switch while nothing was played', () => {
    show([track(1, 'Quiet', null), track(2, 'Loud', null)]);

    expect(screen.queryByText(/plays/)).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Most played' })).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Last.fm' })).not.toBeInTheDocument();
  });

  it('names where each number came from', () => {
    show([track(1, 'Quiet', 1200, 0, 'ListenBrainz'), track(2, 'Loud', 2_500_000)]);

    expect(screen.getByTitle('1,200 plays by 120 listeners on ListenBrainz')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'ListenBrainz' })).toHaveAttribute('href', 'https://listenbrainz.org');
    expect(screen.getByRole('link', { name: 'Last.fm' })).toHaveAttribute('href', 'https://www.last.fm');
    expect(screen.getByText(/Play numbers from/)).toHaveTextContent('Play numbers from ListenBrainz and Last.fm');
  });
});
