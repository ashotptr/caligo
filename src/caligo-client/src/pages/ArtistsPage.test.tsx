import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { renderWithStore } from '../test/render';
import { server } from '../test/server';
import ArtistsPage from './ArtistsPage';

const open = (played: boolean) => {
  const asked: string[] = [];
  const told = { filters: false };

  server.use(
    http.get('/api/artists', ({ request }) => {
      asked.push(new URL(request.url).searchParams.toString());

      return HttpResponse.json({ items: [{ artistId: 1, name: 'Band', songs: 3, coverUri: null }], nextCursor: null });
    }),
    http.get('/api/releases/filters', () => {
      told.filters = true;

      return HttpResponse.json({ genres: [], decades: [], albums: 1, singles: 0, played, newReleases: 0, listeners: 0 });
    })
  );

  renderWithStore(<ArtistsPage />);

  return { asked, told };
};

describe('ArtistsPage', () => {
  it('orders the artists by their number of songs', async () => {
    const { asked } = open(true);

    expect(await screen.findByText('Band')).toBeInTheDocument();

    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Order' }), 'songs');

    await waitFor(() => expect(asked).toContain('sort=songs'));
    await waitFor(() => expect(screen.getByRole('option', { name: 'Most played' })).toBeEnabled());
  });

  it('dims the order by plays before anything was counted', async () => {
    const { told } = open(false);

    expect(await screen.findByText('Band')).toBeInTheDocument();
    await waitFor(() => expect(told.filters).toBe(true));

    expect(screen.getByRole('option', { name: 'Most played' })).toBeDisabled();
  });
});
