import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { renderWithStore } from '../test/render';
import { server } from '../test/server';
import CatalogPage from './CatalogPage';

describe('CatalogPage', () => {
  it('offers only the genres songs have', async () => {
    const asked: string[] = [];

    server.use(
      http.get('/api/genres', ({ request }) => {
        asked.push(new URL(request.url).searchParams.toString());

        return HttpResponse.json([{ id: 51, name: 'Rock' }]);
      }),
      http.get('/api/content', () => HttpResponse.json({ items: [], nextCursor: null }))
    );

    renderWithStore(<CatalogPage />);

    await waitFor(() => expect(asked).toEqual(['kind=song']));
    const genre = screen.getByRole('combobox', { name: 'Genre' });

    await waitFor(() => expect(within(genre).getByRole('option', { name: 'Rock' })).toBeInTheDocument());
  });
});
