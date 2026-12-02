import { screen, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { renderWithStore } from '../test/render';
import { server } from '../test/server';
import ActivitySection from './ActivitySection';

describe('ActivitySection', () => {
  it('shows what people did each day, newest first, with plain names', async () => {
    server.use(http.get('/api/admin/activity', () => HttpResponse.json({
      enabled: true,
      days: 7,
      daily: [
        { day: '2026-12-01', kind: 'search', count: 4 },
        { day: '2026-12-02', kind: 'sign-in', count: 2 },
        { day: '2026-12-02', kind: 'search', count: 1 }
      ],
      latest: [
        { occurredAt: '2026-12-02T10:00:00Z', kind: 'sign-in', user: 'ani', subject: '' },
        { occurredAt: '2026-12-02T09:00:00Z', kind: 'search', user: null, subject: '' }
      ],
      people: [{ user: 'ani', actions: 3 }]
    })));

    renderWithStore(<ActivitySection />);

    const [byDay] = await screen.findAllByRole('table');
    const rows = within(byDay).getAllByRole('row');
    const cells = (row: HTMLElement) => within(row).getAllByRole('cell').map(cell => cell.textContent);

    expect(within(rows[0]).getAllByRole('columnheader').map(header => header.textContent)).toEqual(['day', 'Searches', 'Sign-ins']);
    expect(cells(rows[1])).toEqual(['2026-12-02', '1', '2']);
    expect(cells(rows[2])).toEqual(['2026-12-01', '4', '0']);
    expect(screen.getByText('a visitor')).toBeInTheDocument();
    expect(screen.getAllByText('ani')).toHaveLength(2);
  });

  it('says so when activity analytics are off', async () => {
    server.use(http.get('/api/admin/activity', () => HttpResponse.json({ enabled: false, days: 7, daily: [], latest: [], people: [] })));

    renderWithStore(<ActivitySection />);

    expect(await screen.findByText('Activity analytics are switched off on this server.')).toBeInTheDocument();
  });
});
