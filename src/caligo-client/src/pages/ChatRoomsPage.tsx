import { useCallback, useEffect, useRef, useState } from 'react';
import api from '../api/axios';
import Modal from '../components/Modal';
import RadioVisualizer from '../components/RadioVisualizer';
import { ChatGateway, avatarUrl } from '../chat/gateway';
import type { ChatEvent, ChatLine, ChatPerson, ChatRoomInfo, ConnectionState } from '../chat/gateway';
import { useAuth } from '../store/hooks';

const MAX_LENGTH = 400;
const SET_SIZE = 48;
const AVATAR_KEY = 'chatAvatar';
const SET = Array.from({ length: SET_SIZE }, (_, index) => `set/${String(index + 1).padStart(2, '0')}`);

const ERRORS: Record<string, string> = {
  full: 'Chat is full right now. Try again in a minute.',
  room_full: 'That room is full.',
  too_long: 'That message is too long.',
  slow_down: 'Slow down a little.',
  closed: 'Chat is closed right now.',
  too_many: 'You have too many chat windows open.'
};

const LEFT: Record<string, string> = {
  elsewhere: 'You opened the chat somewhere else.',
  idle: 'You were away, so you left the room.',
  closed: 'Chat is closed right now.'
};

type Line = (ChatLine & { kind: 'message' }) | { kind: 'note'; id: string; text: string };

const readAvatar = () => {
  try {
    return localStorage.getItem(AVATAR_KEY) ?? '';
  } catch {
    return '';
  }
};

const keepAvatar = (avatar: string) => {
  try {
    localStorage.setItem(AVATAR_KEY, avatar);
  } catch {
    return;
  }
};

const clock = (at: string) => {
  const date = new Date(at);

  return Number.isNaN(date.getTime()) ? '' : date.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
};

const Avatar = ({ avatar, nick, size = 50 }: { avatar: string; nick: string; size?: number }) => {
  const url = avatarUrl(avatar);

  if (!url) {
    return (
      <span className="chat-avatar empty" style={{ width: size, height: size }} aria-hidden="true">
        {nick.slice(0, 1).toUpperCase()}
      </span>
    );
  }

  return <img className="chat-avatar" src={url} width={size} height={size} alt="" loading="lazy" />;
};

const ChatRoomsPage = () => {
  const { isAuthenticated } = useAuth();

  const [connection, setConnection] = useState<ConnectionState>('connecting');
  const [open, setOpen] = useState(true);
  const [rooms, setRooms] = useState<ChatRoomInfo[]>([]);
  const [name, setName] = useState('');
  const [room, setRoom] = useState<string | null>(null);
  const [nick, setNick] = useState('');
  const [people, setPeople] = useState<ChatPerson[]>([]);
  const [lines, setLines] = useState<Line[]>([]);
  const [notice, setNotice] = useState<string | null>(null);
  const [draft, setDraft] = useState('');
  const [avatar, setAvatar] = useState(readAvatar);
  const [picking, setPicking] = useState(false);
  const [own, setOwn] = useState<string[]>([]);

  const gateway = useRef<ChatGateway | null>(null);
  const avatarRef = useRef(avatar);
  const awayFrom = useRef<string | null>(null);
  const box = useRef<HTMLDivElement>(null);
  const noteId = useRef(0);

  const note = useCallback((text: string) => {
    noteId.current += 1;
    setLines(previous => [...previous, { kind: 'note', id: `note-${noteId.current}`, text }]);
  }, []);

  const handle = useCallback((event: ChatEvent) => {
    switch (event.type) {
      case 'welcome':
        setName(event.name);
        if (event.avatar) {
          avatarRef.current = event.avatar;
          setAvatar(event.avatar);
        }
        break;
      case 'rooms':
        setOpen(event.open);
        setRooms(event.rooms);
        break;
      case 'joined':
        setRoom(event.room);
        setNick(event.nick);
        setPeople(event.people);
        setNotice(null);
        setLines(event.history.map(line => ({ ...line, kind: 'message' as const })));
        break;
      case 'presence':
        setPeople(previous => {
          const others = previous.filter(person => person.nick !== event.nick);

          return event.here ? [...others, { nick: event.nick, avatar: event.avatar }] : others;
        });
        break;
      case 'message':
        setLines(previous => previous.some(line => line.id === event.id)
          ? previous
          : [...previous, { kind: 'message', id: event.id, nick: event.nick, avatar: event.avatar, text: event.text, at: event.at }]);
        break;
      case 'left':
        setRoom(null);
        setPeople([]);
        if (event.reason === 'idle') {
          awayFrom.current = event.room;
        }
        setNotice(LEFT[event.reason] ?? null);
        break;
      case 'reconnecting':
        note('Reconnecting…');
        break;
      case 'error':
        if (event.code !== 'token' && ERRORS[event.code]) {
          setNotice(ERRORS[event.code]);
        }
        break;
    }
  }, [note]);

  useEffect(() => {
    const client = new ChatGateway({
      token: async () => {
        if (!localStorage.getItem('accessToken')) {
          return null;
        }

        try {
          const profile = await api.get<{ avatar: string }>('/api/chat/profile');

          if (profile.data.avatar) {
            avatarRef.current = profile.data.avatar;
            setAvatar(profile.data.avatar);
          }
        } catch {
          return localStorage.getItem('accessToken');
        }

        return localStorage.getItem('accessToken');
      },
      avatar: () => avatarRef.current,
      event: handle,
      state: setConnection
    });

    gateway.current = client;
    client.connect();

    return () => {
      gateway.current = null;
      client.disconnect();
    };
  }, [handle, isAuthenticated]);

  useEffect(() => {
    fetch('/avatars/own/index.json')
      .then(response => (response.ok ? response.json() : null))
      .then((found: { pictures?: unknown } | null) => {
        const pictures = Array.isArray(found?.pictures) ? found.pictures : [];

        setOwn(pictures.filter((item): item is string => typeof item === 'string' && /^[0-9a-f]{8,16}$/.test(item)));
      })
      .catch(() => setOwn([]));
  }, []);

  useEffect(() => {
    const beat = setInterval(() => {
      if (document.visibilityState === 'visible') {
        gateway.current?.active();
      }
    }, 60000);

    const back = () => {
      if (document.visibilityState === 'visible' && awayFrom.current) {
        const again = awayFrom.current;

        awayFrom.current = null;
        gateway.current?.join(again);
      }
    };

    document.addEventListener('visibilitychange', back);

    return () => {
      clearInterval(beat);
      document.removeEventListener('visibilitychange', back);
    };
  }, []);

  useEffect(() => {
    if (box.current) {
      box.current.scrollTop = box.current.scrollHeight;
    }
  }, [lines]);

  const join = (target: string) => {
    setNotice(null);
    setLines([]);
    gateway.current?.join(target);
  };

  const leave = () => {
    gateway.current?.leave();
    setRoom(null);
    setPeople([]);
  };

  const send = () => {
    const text = draft.trim();

    if (!text || text.length > MAX_LENGTH || !gateway.current?.say(text)) {
      return;
    }

    setDraft('');
  };

  const pick = (choice: string) => {
    avatarRef.current = choice;
    setAvatar(choice);
    keepAvatar(choice);
    setPicking(false);
    gateway.current?.setAvatar(choice);

    if (isAuthenticated) {
      api.put('/api/chat/profile', { avatar: choice }).catch(() => undefined);
    }
  };

  const picker = picking && (
    <Modal title="Pick your character" onClose={() => setPicking(false)}>
      <div className="avatar-grid">
        {SET.map(choice => (
          <button
            key={choice}
            type="button"
            className={`avatar-choice${choice === avatar ? ' chosen' : ''}`}
            onClick={() => pick(choice)}
            aria-label={`Character ${choice.slice(4)}`}
          >
            <Avatar avatar={choice} nick="" size={56} />
          </button>
        ))}
        {own.map(picture => {
          const choice = `own/${picture}`;

          return (
            <button
              key={choice}
              type="button"
              className={`avatar-choice${choice === avatar ? ' chosen' : ''}`}
              onClick={() => pick(choice)}
              aria-label="Picture"
            >
              <Avatar avatar={choice} nick="" size={56} />
            </button>
          );
        })}
      </div>
      <div className="modal-actions">
        <button type="button" className="btn-secondary" onClick={() => setPicking(false)}>Close</button>
      </div>
    </Modal>
  );

  if (room) {
    return (
      <div className="chat-interface">
        <div className="chat-header-bar">
          <button type="button" className="chat-leave" onClick={leave} aria-label="Leave the room">←</button>
          <div className="chat-header-text">
            <div className="chat-room-name"># {room}</div>
            <div className="chat-room-stats">{people.length} here</div>
          </div>
          <button type="button" className="chat-me" onClick={() => setPicking(true)} aria-label="Pick your character">
            <Avatar avatar={avatar} nick={nick || name} size={36} />
          </button>
        </div>

        <div className="chat-people" aria-label="Here now">
          {people.map(person => (
            <span key={person.nick} className="chat-person" title={person.nick}>
              <Avatar avatar={person.avatar} nick={person.nick} size={28} />
              <span>{person.nick}</span>
            </span>
          ))}
        </div>

        <div className="chat-messages-area" ref={box}>
          {lines.length === 0 && <div className="chat-system">No messages yet. Say something.</div>}
          {lines.map(line =>
            line.kind === 'note' ? (
              <div key={line.id} className="chat-system">{line.text}</div>
            ) : (
              <div key={line.id} className={`chat-line${line.nick === nick ? ' mine' : ''}`}>
                <Avatar avatar={line.avatar} nick={line.nick} />
                <div className="chat-line-body">
                  <div className="chat-line-meta">
                    <span className="chat-line-nick">{line.nick}</span>
                    <time dateTime={line.at}>{clock(line.at)}</time>
                  </div>
                  <div className="chat-line-text">{line.text}</div>
                </div>
              </div>
            )
          )}
        </div>

        {notice && <div className="chat-notice" role="status">{notice}</div>}

        <RadioVisualizer />

        <div className="chat-input-bar">
          <input
            type="text"
            className="chat-input-field"
            placeholder="Say something..."
            autoComplete="off"
            maxLength={MAX_LENGTH}
            value={draft}
            aria-label="Message"
            onChange={event => setDraft(event.target.value)}
            onKeyDown={event => {
              if (event.key === 'Enter') send();
            }}
          />
          <span className="chat-count">{draft.length}/{MAX_LENGTH}</span>
          <button type="button" className="chat-send-btn" onClick={send} aria-label="Send">➤</button>
        </div>

        {picker}
      </div>
    );
  }

  return (
    <div>
      <h1>Chat Rooms</h1>

      <div className="chat-lobby-header">
        <p className="status-line">
          {connection === 'connecting' && 'Connecting…'}
          {connection === 'closed' && 'Reconnecting…'}
          {connection === 'open' && (open ? `You are ${name}.` : 'Chat is closed right now.')}
        </p>
        <button type="button" className="chat-me-button" onClick={() => setPicking(true)}>
          <Avatar avatar={avatar} nick={name} size={28} />
          <span>Pick your character</span>
        </button>
      </div>

      {notice && <div className="chat-notice" role="status">{notice}</div>}

      <div className="chat-rooms-grid">
        {rooms.map(item => (
          <button
            key={item.name}
            type="button"
            className="chat-room-card"
            disabled={!open || connection !== 'open' || item.people >= item.limit}
            onClick={() => join(item.name)}
          >
            <span className="chat-room-title">#{item.name}</span>
            <span className={`chat-room-users${item.people > 0 ? ' online' : ''}`}>
              {item.people === 0 ? 'Empty' : `${item.people} here`}
            </span>
          </button>
        ))}
      </div>

      {picker}
    </div>
  );
};

export default ChatRoomsPage;
