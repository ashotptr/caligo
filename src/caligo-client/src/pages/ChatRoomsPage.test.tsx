import { act, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { renderWithStore } from '../test/render';
import { server } from '../test/server';
import ChatRoomsPage from './ChatRoomsPage';

class FakeSocket {
  static readonly OPEN = 1;
  static all: FakeSocket[] = [];

  readyState = 0;
  sent: Record<string, unknown>[] = [];
  onopen: (() => void) | null = null;
  onmessage: ((message: { data: unknown }) => void) | null = null;
  onclose: (() => void) | null = null;

  readonly url: string;

  constructor(url: string) {
    this.url = url;
    FakeSocket.all.push(this);
  }

  send(data: string) {
    this.sent.push(JSON.parse(data) as Record<string, unknown>);
  }

  close() {
    this.readyState = 3;
  }

  accept() {
    this.readyState = 1;
    this.onopen?.();
  }

  receive(event: object) {
    act(() => this.onmessage?.({ data: JSON.stringify(event) }));
  }
}

const rooms = [
  { name: 'lobby', people: 2, limit: 8 },
  { name: 'null', people: 0, limit: 8 },
  { name: 'enjoyers', people: 8, limit: 8 },
  { name: 'haters', people: 0, limit: 8 }
];

const opened = async () => {
  renderWithStore(<ChatRoomsPage />);

  const socket = FakeSocket.all[0];

  act(() => socket.accept());
  await waitFor(() => expect(socket.sent).toHaveLength(1));
  socket.receive({ type: 'welcome', name: 'Guest-3', guest: true, avatar: '' });
  socket.receive({ type: 'rooms', open: true, rooms });

  return socket;
};

beforeEach(() => {
  FakeSocket.all = [];
  vi.stubGlobal('WebSocket', FakeSocket);
  server.use(http.get('/avatars/own/index.json', () => HttpResponse.json({ pictures: ['abcdef12'] })));
});

afterEach(() => {
  vi.unstubAllGlobals();
  localStorage.clear();
});

describe('chat rooms page', () => {
  it('lists the rooms with how many people are in each', async () => {
    const socket = await opened();

    expect(socket.sent[0]).toEqual({ type: 'hello', avatar: '' });
    expect(screen.getByText('You are Guest-3.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /#lobby/ })).toHaveTextContent('2 here');
    expect(screen.getByRole('button', { name: /#null/ })).toHaveTextContent('Empty');
    expect(screen.getByRole('button', { name: /#enjoyers/ })).toBeDisabled();
    expect(screen.queryByText(/create/i)).not.toBeInTheDocument();
    expect(screen.queryByText(/xmpp|signal/i)).not.toBeInTheDocument();
  });

  it('joins a room, shows earlier messages as plain text and sends new ones', async () => {
    const socket = await opened();

    await userEvent.click(screen.getByRole('button', { name: /#lobby/ }));

    expect(socket.sent.at(-1)).toEqual({ type: 'join', room: 'lobby' });

    socket.receive({
      type: 'joined',
      room: 'lobby',
      nick: 'Guest-3',
      people: [{ nick: 'Ann', avatar: 'set/02' }, { nick: 'Guest-3', avatar: '' }],
      history: [{ id: 'm1', nick: 'Ann', avatar: 'set/02', text: '<b>hello</b>', at: '2026-12-04T10:00:00Z' }]
    });

    expect(screen.getByText('# lobby')).toBeInTheDocument();
    expect(screen.getByText('2 here')).toBeInTheDocument();
    expect(screen.getByText('<b>hello</b>')).toBeInTheDocument();
    expect(document.querySelector('.chat-line img')).toHaveAttribute('src', '/avatars/set/02.svg');

    await userEvent.type(screen.getByRole('textbox', { name: 'Message' }), 'hi there{Enter}');

    expect(socket.sent.at(-1)).toEqual({ type: 'say', text: 'hi there' });

    socket.receive({ type: 'message', room: 'lobby', id: 'm2', nick: 'Guest-3', avatar: '', text: 'hi there', at: '2026-12-04T10:01:00Z' });
    socket.receive({ type: 'error', code: 'slow_down' });

    expect(screen.getByText('hi there')).toBeInTheDocument();
    expect(screen.getByText('Slow down a little.')).toBeInTheDocument();
  });

  it('lets a visitor pick a character from the set or their own pictures', async () => {
    const socket = await opened();

    await userEvent.click(screen.getByRole('button', { name: /pick your character/i }));
    await waitFor(() => expect(screen.getByRole('button', { name: 'Picture' })).toBeInTheDocument());
    await userEvent.click(screen.getByRole('button', { name: 'Character 07' }));

    expect(socket.sent.at(-1)).toEqual({ type: 'avatar', avatar: 'set/07' });
    expect(localStorage.getItem('chatAvatar')).toBe('set/07');
  });

  it('says plainly when the chat is closed', async () => {
    const socket = await opened();

    socket.receive({ type: 'rooms', open: false, rooms });

    expect(screen.getByText('Chat is closed right now.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /#null/ })).toBeDisabled();
  });
});
