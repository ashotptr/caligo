import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { Provider } from 'react-redux';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { describe, expect, it } from 'vitest';
import type { AuthUser } from '../store/authSlice';
import { makeStore } from '../store/store';
import { server } from '../test/server';
import PdfImport from './PdfImport';

const writer: AuthUser = { id: 'writer-1', name: 'writer', roles: ['Writer'] };

const job = (status: string, step: string | null, postId: number | null = null, error: string | null = null) => ({
  id: 7,
  status,
  step,
  pages: 2,
  textPages: 1,
  scannedPages: 1,
  dropped: 0,
  error,
  postId
});

const visit = (open: boolean) => {
  let asked = false;

  server.use(
    http.get('/api/screenshots/status', () => {
      asked = true;
      return HttpResponse.json({ open, dailyReads: 5, readsLeft: 5 });
    })
  );

  render(
    <Provider store={makeStore({ auth: { user: writer } })}>
      <MemoryRouter initialEntries={['/posts/new']}>
        <Routes>
          <Route path="/posts/new" element={<PdfImport />} />
          <Route path="/posts/:id/edit" element={<p>Editing the draft</p>} />
        </Routes>
      </MemoryRouter>
    </Provider>
  );

  return () => asked;
};

const send = async () =>
  fireEvent.change(await screen.findByLabelText('Start from a PDF'), {
    target: { files: [new File(['%PDF-1.7'], 'night-radio.pdf', { type: 'application/pdf' })] }
  });

describe('PdfImport', () => {
  it('stays hidden while reading is closed', async () => {
    const asked = visit(false);

    await waitFor(() => expect(asked()).toBe(true));

    expect(screen.queryByText('Start from a PDF')).not.toBeInTheDocument();
  });

  it('follows the steps and opens the draft', async () => {
    let polls = 0;

    server.use(
      http.post('/api/pdf-imports', () => HttpResponse.json(job('waiting', 'Waiting for its turn'), { status: 202 })),
      http.get('/api/pdf-imports/7', () => {
        polls++;
        return HttpResponse.json(polls === 1 ? job('reading', 'Reading page 1 of 2') : job('done', null, 42));
      })
    );

    visit(true);
    await send();

    expect(await screen.findByText('Reading page 1 of 2')).toBeInTheDocument();
    expect(await screen.findByText('Editing the draft', {}, { timeout: 4000 })).toBeInTheDocument();
    expect(polls).toBe(2);
  }, 10000);

  it('shows why a PDF could not be read', async () => {
    server.use(
      http.post('/api/pdf-imports', () => HttpResponse.json(job('waiting', 'Waiting for its turn'), { status: 202 })),
      http.get('/api/pdf-imports/7', () =>
        HttpResponse.json(job('failed', null, null, "This PDF can't be opened. It may be locked or damaged.")))
    );

    visit(true);
    await send();

    expect(await screen.findByText("This PDF can't be opened. It may be locked or damaged.")).toBeInTheDocument();
    expect(screen.getByLabelText('Start from a PDF')).toBeEnabled();
  });

  it('shows a refused upload', async () => {
    server.use(http.post('/api/pdf-imports', () => HttpResponse.json('Your last PDF is still being read.', { status: 409 })));

    visit(true);
    await send();

    expect(await screen.findByText('Your last PDF is still being read.')).toBeInTheDocument();
  });
});
