export interface ChatRoomInfo {
  name: string;
  people: number;
  limit: number;
}

export interface ChatPerson {
  nick: string;
  avatar: string;
}

export interface ChatLine {
  id: string;
  nick: string;
  avatar: string;
  text: string;
  at: string;
}

export type ChatEvent =
  | { type: 'welcome'; name: string; guest: boolean; avatar: string }
  | { type: 'rooms'; open: boolean; rooms: ChatRoomInfo[] }
  | { type: 'joined'; room: string; nick: string; people: ChatPerson[]; history: ChatLine[] }
  | { type: 'presence'; room: string; nick: string; avatar: string; here: boolean }
  | ({ type: 'message'; room: string } & ChatLine)
  | { type: 'left'; room: string; reason: string }
  | { type: 'error'; code: string }
  | { type: 'reconnecting' };

export type ConnectionState = 'connecting' | 'open' | 'closed';

export interface GatewayOptions {
  token: () => Promise<string | null>;
  avatar: () => string;
  event: (event: ChatEvent) => void;
  state: (state: ConnectionState) => void;
  url?: string;
  open?: (url: string) => WebSocket;
}

const KNOWN = new Set(['welcome', 'rooms', 'joined', 'presence', 'message', 'left', 'error', 'reconnecting']);

export const socketUrl = (where: Pick<Location, 'protocol' | 'host'> = window.location, base: string = import.meta.env.VITE_API_URL ?? '') => {
  if (base) {
    const api = new URL(base, `${where.protocol}//${where.host}`);

    return `${api.protocol === 'https:' ? 'wss:' : 'ws:'}//${api.host}/api/chat/socket`;
  }

  return `${where.protocol === 'https:' ? 'wss:' : 'ws:'}//${where.host}/api/chat/socket`;
};

export const parseEvent = (data: unknown): ChatEvent | null => {
  if (typeof data !== 'string') {
    return null;
  }

  try {
    const parsed = JSON.parse(data) as { type?: unknown };

    return typeof parsed?.type === 'string' && KNOWN.has(parsed.type) ? (parsed as ChatEvent) : null;
  } catch {
    return null;
  }
};

export class ChatGateway {
  private socket: WebSocket | null = null;
  private stopped = false;
  private attempt = 0;
  private retry: ReturnType<typeof setTimeout> | undefined;
  private room: string | null = null;
  private triedRefresh = false;
  private readonly options: GatewayOptions;

  constructor(options: GatewayOptions) {
    this.options = options;
  }

  connect() {
    this.stopped = false;
    this.open();
  }

  disconnect() {
    this.stopped = true;
    clearTimeout(this.retry);

    const socket = this.socket;

    this.socket = null;
    socket?.close();
  }

  join(room: string) {
    this.room = room;
    this.send({ type: 'join', room });
  }

  leave() {
    this.room = null;
    this.send({ type: 'leave' });
  }

  forget() {
    this.room = null;
  }

  say(text: string) {
    return this.send({ type: 'say', text });
  }

  setAvatar(avatar: string) {
    this.send({ type: 'avatar', avatar });
  }

  active() {
    this.send({ type: 'active' });
  }

  private send(payload: object) {
    if (this.socket?.readyState !== WebSocket.OPEN) {
      return false;
    }

    this.socket.send(JSON.stringify(payload));

    return true;
  }

  private open() {
    if (this.stopped) {
      return;
    }

    this.options.state('connecting');

    const url = this.options.url ?? socketUrl();
    const socket = this.options.open ? this.options.open(url) : new WebSocket(url);

    this.socket = socket;

    socket.onopen = async () => {
      const token = await this.options.token();

      if (this.socket !== socket) {
        return;
      }

      socket.send(JSON.stringify({ type: 'hello', token: token ?? undefined, avatar: this.options.avatar() }));
    };

    socket.onmessage = message => {
      const event = parseEvent(message.data);

      if (!event || this.socket !== socket) {
        return;
      }

      if (event.type === 'welcome') {
        this.attempt = 0;
        this.triedRefresh = false;
        this.options.state('open');

        if (this.room) {
          socket.send(JSON.stringify({ type: 'join', room: this.room }));
        }
      }

      if (event.type === 'left') {
        this.room = null;
      }

      if (event.type === 'error' && event.code === 'token' && !this.triedRefresh) {
        this.triedRefresh = true;
        this.attempt = 0;
      }

      this.options.event(event);
    };

    socket.onclose = () => {
      if (this.socket !== socket) {
        return;
      }

      this.socket = null;
      this.options.state('closed');

      if (this.stopped) {
        return;
      }

      const wait = Math.min(30000, 1000 * 2 ** this.attempt);

      this.attempt += 1;
      this.retry = setTimeout(() => this.open(), wait);
    };
  }
}

export const avatarUrl = (avatar: string) => {
  const set = /^set\/(\d{2})$/.exec(avatar);

  if (set) {
    return `/avatars/set/${set[1]}.svg`;
  }

  const own = /^own\/([0-9a-f]{8,16})$/.exec(avatar);

  return own ? `/avatars/own/${own[1]}.webp` : null;
};
