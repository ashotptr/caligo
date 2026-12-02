import { useEffect, useRef, useState } from 'react';
import { Link, useLocation, useNavigate, useSearchParams } from 'react-router-dom';
import { useGetReleaseArtistsQuery } from '../api/catalogApi';
import { usePlayer } from '../contexts/PlayerContext';
import { useAuth, useToast } from '../store/hooks';
import { THESAURARIUM, inThesaurarium } from '../thesaurarium';

type Scope = 'posts' | 'thesaurarium' | 'meaning';

const MEANING = '/search';

const LIVE_SEARCH_MS = 250;
const SEARCHABLE = ['', '/titles', '/series', '/artists', '/collections'].map(section => `${THESAURARIUM}${section}`);

const TopBar = ({ onMenu }: { onMenu: () => void }) => {
  const { isAuthenticated, user, logout } = useAuth();
  const { stop } = usePlayer();
  const toast = useToast();
  const location = useLocation();
  const navigate = useNavigate();
  const [params, setParams] = useSearchParams();

  const inside = inThesaurarium(location.pathname);
  const meaning = location.pathname === MEANING;
  const searchable = SEARCHABLE.includes(location.pathname);
  const onGrid = location.pathname === THESAURARIUM;
  const current = location.pathname === '/' || meaning ? params.get('q') ?? '' : searchable ? params.get('query') ?? '' : '';
  const artistId = onGrid ? params.get('artistId') ?? '' : '';
  const home: Scope = inside ? 'thesaurarium' : meaning ? 'meaning' : 'posts';

  const [scope, setScope] = useState<Scope>(home);
  const [text, setText] = useState(current);
  const { data: artists = [] } = useGetReleaseArtistsQuery(undefined, { skip: !onGrid });
  const typing = useRef<number | undefined>(undefined);

  useEffect(() => {
    setScope(home);
  }, [home]);

  useEffect(() => {
    setText(current);
  }, [current]);

  useEffect(() => () => window.clearTimeout(typing.current), []);

  const filter = (changes: Record<string, string>) => {
    setParams(previous => {
      const next = new URLSearchParams(previous);

      for (const [key, value] of Object.entries(changes)) {
        if (value) {
          next.set(key, value);
        } else {
          next.delete(key);
        }
      }

      return next;
    }, { replace: true });
  };

  const typed = (value: string) => {
    setText(value);

    if (scope !== 'thesaurarium' || !searchable) {
      return;
    }

    window.clearTimeout(typing.current);
    typing.current = window.setTimeout(() => filter({ query: value }), LIVE_SEARCH_MS);
  };

  const search = (event: React.FormEvent) => {
    event.preventDefault();
    window.clearTimeout(typing.current);

    const term = text.trim();

    if (scope === 'meaning') {
      navigate(term ? `${MEANING}?q=${encodeURIComponent(term)}` : MEANING);
    } else if (scope === 'thesaurarium') {
      if (searchable) {
        filter({ query: term });
      } else {
        navigate(term ? `${THESAURARIUM}?query=${encodeURIComponent(term)}` : THESAURARIUM);
      }
    } else {
      navigate(term ? `/?q=${encodeURIComponent(term)}` : '/');
    }
  };

  const signOut = () => {
    logout();
    stop();
    toast('Logged out');
    navigate('/');
  };

  return (
    <header className="top-bar">
      <button type="button" className="menu-button" aria-label="Open the menu" onClick={onMenu}>☰</button>

      <form className="search-container" role="search" onSubmit={search}>
        <select
          className="scope-select"
          value={scope}
          onChange={event => setScope(event.target.value as Scope)}
          aria-label="Search in"
        >
          <option value="posts">Posts</option>
          <option value="thesaurarium">Thesaurarium</option>
          <option value="meaning">By meaning</option>
        </select>
        {onGrid && scope === 'thesaurarium' && (
          <select
            className="artist-filter"
            value={artistId}
            onChange={event => filter({ artistId: event.target.value })}
            aria-label="Artist"
          >
            <option value="">All Artists</option>
            {artists.map(artist => (
              <option key={artist.id} value={artist.id}>{artist.name}</option>
            ))}
          </select>
        )}
        <input
          type="search"
          placeholder="Search..."
          value={text}
          maxLength={100}
          aria-label="Search"
          onChange={event => typed(event.target.value)}
        />
      </form>

      <div className="auth-section">
        {isAuthenticated ? (
          <div className="user-display">
            <span>{user?.name}</span>
            <button type="button" className="logout-icon" title="Logout" aria-label="Logout" onClick={signOut}>✕</button>
          </div>
        ) : (
          <>
            <Link to="/register" className="btn-secondary">Sign up</Link>
            <Link to="/login" className="btn-primary">Log in</Link>
          </>
        )}
      </div>
    </header>
  );
};

export default TopBar;
