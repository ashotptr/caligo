import { render, screen } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { Provider } from 'react-redux';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { describe, expect, it } from 'vitest';
import { makeStore } from '../store/store';
import { server } from '../test/server';
import MeaningSearchPage from './MeaningSearchPage';

const visit = (path: string) =>
  render(
    <Provider store={makeStore({ auth: { user: null } })}>
      <MemoryRouter initialEntries={[path]}>
        <Routes>
          <Route path="/search" element={<MeaningSearchPage />} />
        </Routes>
      </MemoryRouter>
    </Provider>
  );

describe('MeaningSearchPage', () => {
  it('lists what is closest in meaning, with links', async () => {
    let asked = '';

    server.use(http.get('/api/search/meaning', ({ request }) => {
      asked = new URL(request.url).searchParams.get('q') ?? '';
      return HttpResponse.json({
        enabled: true,
        hits: [
          { kind: 'title', id: 31, title: 'Low Tide', subtitle: 'Song · Band', url: '/thesaurarium/titles/31', score: 0.61 },
          { kind: 'post', id: 12, title: 'Notes on fog', subtitle: '', url: '/posts/12', score: 0.44 }
        ]
      });
    }));

    visit('/search?q=a%20sad%20song');

    expect(await screen.findByRole('link', { name: 'Low Tide' })).toHaveAttribute('href', '/thesaurarium/titles/31');
    expect(screen.getByRole('link', { name: 'Notes on fog' })).toHaveAttribute('href', '/posts/12');
    expect(screen.getByText('· Title · Song · Band')).toBeInTheDocument();
    expect(asked).toBe('a sad song');
  });

  it('asks for something to search when the box is empty', () => {
    visit('/search');

    expect(screen.getByText('Type what you are looking for in the search box.')).toBeInTheDocument();
  });

  it('says so when search by meaning is not available', async () => {
    server.use(http.get('/api/search/meaning', () => HttpResponse.json({ enabled: false, hits: [] })));

    visit('/search?q=fog');

    expect(await screen.findByText("Search by meaning isn't available right now.")).toBeInTheDocument();
  });
});
