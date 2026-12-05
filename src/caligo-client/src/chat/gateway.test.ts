import { afterEach, describe, expect, it, vi } from 'vitest';
import { ChatGateway, avatarUrl, parseEvent, socketUrl } from './gateway';
import type { ChatEvent, ConnectionState } from './gateway';

class FakeSocket {
  readyState = 0;
  sent: Record<string, unknown>[] = [];
  onopen: (() => void) | null = null;
  onmessage: ((message: { data: unknown }) => void) | null = null;
  onclose: (() => void) | null = null;

  send(data: string) {
    this.sent.push(JSON.parse(data) as Record<string, unknown>);
  }

  close() {
    this.readyState = 3;
    this.onclose?.();
  }

  accept() {
    this.readyState = 1;
    this.onopen?.();
  }

  receive(event: object) {
    this.onmessage?.({ data: JSON.stringify(event) });
  }
}

const start = (token: string | null = 'jwt') => {
  const sockets: FakeSocket[] = [];
  const events: ChatEvent[] = [];
  const states: ConnectionState[] = [];
  const gateway = new ChatGateway({
    token: async () => token,
    avatar: () => 'set/05',
    event: event => events.push(event),
    state: state => states.push(state),
    url: 'ws://test/api/chat/socket',
    open: () => {
      const socket = new FakeSocket();

      sockets.push(socket);

      return socket as unknown as WebSocket;
    }
  });

  gateway.connect();

  return { gateway, sockets, events, states };
};

afterEach(() => {
  vi.useRealTimers();
});

describe('chat gateway', () => {
  it('builds the socket address from the page or the api address', () => {
    expect(socketUrl({ protocol: 'https:', host: 'caligo.example.test' }, '')).toBe('wss://caligo.example.test/api/chat/socket');
    expect(socketUrl({ protocol: 'http:', host: 'localhost:5173' }, '')).toBe('ws://localhost:5173/api/chat/socket');
    expect(socketUrl({ protocol: 'http:', host: 'localhost:5173' }, 'https://api.example.test')).toBe('wss://api.example.test/api/chat/socket');
  });

  it('only accepts known events', () => {
    expect(parseEvent('{"type":"rooms","open":true,"rooms":[]}')).toEqual({ type: 'rooms', open: true, rooms: [] });
    expect(parseEvent('{"type":"ping"}')).toBeNull();
    expect(parseEvent('{"type":"evil"}')).toBeNull();
    expect(parseEvent('not json')).toBeNull();
    expect(parseEvent(42)).toBeNull();
  });

  it('turns avatars into picture addresses and ignores anything else', () => {
    expect(avatarUrl('set/07')).toBe('/avatars/set/07.svg');
    expect(avatarUrl('own/abcdef12')).toBe('/avatars/own/abcdef12.webp');
    expect(avatarUrl('own/../secret')).toBeNull();
    expect(avatarUrl('https://example.test/a.png')).toBeNull();
    expect(avatarUrl('')).toBeNull();
  });

  it('says hello with the token and picture, then joins', async () => {
    const { gateway, sockets, states } = start();

    sockets[0].accept();
    await vi.waitFor(() => expect(sockets[0].sent).toHaveLength(1));

    expect(sockets[0].sent[0]).toEqual({ type: 'hello', token: 'jwt', avatar: 'set/05' });

    sockets[0].receive({ type: 'welcome', name: 'Ann', guest: false, avatar: 'set/05' });
    gateway.join('lobby');
    gateway.say('hi');

    expect(states).toEqual(['connecting', 'open']);
    expect(sockets[0].sent.slice(1)).toEqual([{ type: 'join', room: 'lobby' }, { type: 'say', text: 'hi' }]);
  });

  it('comes back after a drop and goes back into the same room', async () => {
    vi.useFakeTimers();

    const { gateway, sockets, states } = start(null);

    sockets[0].accept();
    await vi.waitFor(() => expect(sockets[0].sent).toHaveLength(1));
    sockets[0].receive({ type: 'welcome', name: 'Guest-1', guest: true, avatar: '' });
    gateway.join('null');
    sockets[0].close();

    expect(states.at(-1)).toBe('closed');

    await vi.advanceTimersByTimeAsync(1000);

    expect(sockets).toHaveLength(2);

    sockets[1].accept();
    await vi.waitFor(() => expect(sockets[1].sent).toHaveLength(1));
    sockets[1].receive({ type: 'welcome', name: 'Guest-1', guest: true, avatar: '' });

    expect(sockets[1].sent[0]).toEqual({ type: 'hello', avatar: 'set/05' });
    expect(sockets[1].sent[1]).toEqual({ type: 'join', room: 'null' });

    gateway.disconnect();
    await vi.advanceTimersByTimeAsync(60000);

    expect(sockets).toHaveLength(2);
  });

  it('forgets the room when the server says the visitor left', async () => {
    const { gateway, sockets, events } = start();

    sockets[0].accept();
    await vi.waitFor(() => expect(sockets[0].sent).toHaveLength(1));
    sockets[0].receive({ type: 'welcome', name: 'Ann', guest: false, avatar: '' });
    gateway.join('lobby');
    sockets[0].receive({ type: 'left', room: 'lobby', reason: 'elsewhere' });

    expect(events.at(-1)).toEqual({ type: 'left', room: 'lobby', reason: 'elsewhere' });

    sockets[0].receive({ type: 'welcome', name: 'Ann', guest: false, avatar: '' });

    expect(sockets[0].sent.filter(item => item.type === 'join')).toHaveLength(1);
  });
});
