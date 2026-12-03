import { screen, waitFor } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { accountApi } from '../api/accountApi';
import { renderWithStore } from '../test/render';
import { server } from '../test/server';
import SubscribeForm from './SubscribeForm';

const health = (smtp: boolean) =>
  server.use(http.get('/api/subscriptions/health', () => HttpResponse.json({ rabbit: true, smtp })));

describe('SubscribeForm', () => {
  it('shows when emails can go out', async () => {
    health(true);

    renderWithStore(<SubscribeForm />);

    expect(await screen.findByLabelText('Get new posts by email')).toBeInTheDocument();
  });

  it('stays hidden while emails cannot be sent', async () => {
    health(false);

    const { store, container } = renderWithStore(<SubscribeForm />);

    await waitFor(() => expect(accountApi.endpoints.getEmailHealth.select()(store.getState()).isSuccess).toBe(true));

    expect(container).toBeEmptyDOMElement();
  });
});
