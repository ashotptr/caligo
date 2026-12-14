import { describe, expect, it } from 'vitest';
import { tokensRenewed } from './authSlice';
import { makeStore } from './store';

const token = (claims: object) =>
  `x.${btoa(JSON.stringify(claims)).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '')}.y`;

const soon = () => Math.floor(Date.now() / 1000) + 900;

describe('tokensRenewed', () => {
  it('shows a new role as soon as the sign-in is renewed', () => {
    const store = makeStore({ auth: { user: { id: 'u1', name: 'reader', roles: [] } } });

    store.dispatch(tokensRenewed(token({ sub: 'u1', unique_name: 'reader', role: 'Writer', exp: soon() })));

    expect(store.getState().auth.user).toEqual({ id: 'u1', name: 'reader', roles: ['Writer'] });
  });

  it('keeps the same user object when nothing changed', () => {
    const store = makeStore({ auth: { user: { id: 'u1', name: 'reader', roles: ['Writer'] } } });
    const before = store.getState().auth.user;

    store.dispatch(tokensRenewed(token({ sub: 'u1', unique_name: 'reader', role: 'Writer', exp: soon() })));

    expect(store.getState().auth.user).toBe(before);
  });
});
