import { useEffect, useState } from 'react';
import { Link, NavLink, Navigate, Route, Routes, useLocation } from 'react-router-dom';
import { useAuth } from './store/hooks';
import ProtectedRoute from './components/ProtectedRoute';
import RequireRole from './components/RequireRole';
import PostsListPage from './pages/PostsListPage';
import PostDetailPage from './pages/PostDetailPage';
import PostEditorPage from './pages/PostEditorPage';
import PostStatsPage from './pages/PostStatsPage';
import DashboardPage from './pages/DashboardPage';
import LoginPage from './pages/LoginPage';
import RegisterPage from './pages/RegisterPage';
import ThesaurariumPage from './pages/ThesaurariumPage';
import CatalogPage from './pages/CatalogPage';
import ContentDetailPage from './pages/ContentDetailPage';
import SeriesListPage from './pages/SeriesListPage';
import SeriesDetailPage from './pages/SeriesDetailPage';
import ActorPage from './pages/ActorPage';
import ArtistsPage from './pages/ArtistsPage';
import ArtistDetailPage from './pages/ArtistDetailPage';
import ReleasePage from './pages/ReleasePage';
import CollectionsPage from './pages/CollectionsPage';
import CollectionPage from './pages/CollectionPage';
import SharedCollectionPage from './pages/SharedCollectionPage';
import MeaningSearchPage from './pages/MeaningSearchPage';
import StreamingProfilePage from './pages/StreamingProfilePage';
import InsightsPage from './pages/InsightsPage';
import LabRunPage from './pages/LabRunPage';
import RadioPage from './pages/RadioPage';
import ChatRoomsPage from './pages/ChatRoomsPage';
import OmniscientPage from './pages/OmniscientPage';
import PeoplePage from './pages/PeoplePage';
import CurationPage from './pages/CurationPage';
import ScreenshotsPage from './pages/ScreenshotsPage';
import { useGetScreenshotStatusQuery } from './api/screenshotsApi';
import FogGate from './components/FogGate';
import PlayerBar from './components/PlayerBar';
import TopBar from './components/TopBar';
import { PROFILE } from './catalog';
import { ARTISTS, COLLECTIONS, SERIES, THESAURARIUM, TITLES, inThesaurarium } from './thesaurarium';
import './App.css';

const App = () => {
  const { isAuthenticated, hasRole } = useAuth();
  const location = useLocation();
  const [menuOpen, setMenuOpen] = useState(false);
  const { data: screenshots } = useGetScreenshotStatusQuery();

  const thesaurariumActive = inThesaurarium(location.pathname);

  useEffect(() => {
    setMenuOpen(false);
    window.scrollTo(0, 0);
  }, [location.pathname]);

  return (
    <div className="shell">
      <FogGate />

      <aside className={`sidebar${menuOpen ? ' open' : ''}`}>
        <Link to="/" className="brand">./caligo</Link>

        <nav className="sidebar-nav" aria-label="Main">
          <NavLink to="/" end className="nav-btn">Posts</NavLink>
          <Link to={THESAURARIUM} className={`nav-btn${thesaurariumActive ? ' active' : ''}`}>Thesaurarium</Link>
          <NavLink to="/listen" className="nav-btn">Radio</NavLink>
          <NavLink to="/chat-rooms" className="nav-btn">Chat Rooms</NavLink>
          <NavLink to="/omniscient" className="nav-btn">Omniscient AI</NavLink>
          {screenshots?.open && <NavLink to="/screenshots" className="nav-btn">Screenshots</NavLink>}

          {isAuthenticated && <div className="nav-divider" />}
          {isAuthenticated && <NavLink to={PROFILE} className="nav-btn">Profile</NavLink>}
          {hasRole('Admin', 'Writer') && <NavLink to="/dashboard" className="nav-btn">My Posts</NavLink>}
          {hasRole('Admin') && <NavLink to="/insights" className="nav-btn">Insights</NavLink>}
          {hasRole('Admin') && <NavLink to="/lab" className="nav-btn">Lab</NavLink>}
          {hasRole('Admin', 'Writer') && <NavLink to="/curation" className="nav-btn">Curation</NavLink>}
          {hasRole('Admin') && <NavLink to="/people" className="nav-btn">People</NavLink>}
          {hasRole('Admin', 'Writer') && <NavLink to="/posts/new" className="nav-btn">Write</NavLink>}
        </nav>
      </aside>

      {menuOpen && <div className="sidebar-scrim" onClick={() => setMenuOpen(false)} />}

      <div className="main-view">
        <TopBar onMenu={() => setMenuOpen(open => !open)} />

        <main className="content-area">
          <Routes>
            <Route path="/" element={<PostsListPage />} />
            <Route path="/posts/:id" element={<PostDetailPage />} />
            <Route path="/login" element={<LoginPage />} />
            <Route path="/register" element={<RegisterPage />} />

            <Route path={THESAURARIUM} element={<ThesaurariumPage />} />
            <Route path={TITLES} element={<CatalogPage />} />
            <Route path={`${TITLES}/:id`} element={<ContentDetailPage />} />
            <Route path={SERIES} element={<SeriesListPage />} />
            <Route path={`${SERIES}/:id`} element={<SeriesDetailPage />} />
            <Route path={ARTISTS} element={<ArtistsPage />} />
            <Route path={`${ARTISTS}/:id`} element={<ArtistDetailPage />} />
            <Route path={`${THESAURARIUM}/albums/:id`} element={<ReleasePage kind="album" />} />
            <Route path={`${THESAURARIUM}/singles/:id`} element={<ReleasePage kind="single" />} />
            <Route path={`${THESAURARIUM}/actors/:id`} element={<ActorPage />} />

            <Route path="/listen" element={<RadioPage />} />
            <Route path="/chat-rooms" element={<ChatRoomsPage />} />
            <Route path="/omniscient" element={<OmniscientPage />} />
            <Route path="/screenshots" element={<ScreenshotsPage />} />
            <Route path="/shared/:token" element={<SharedCollectionPage />} />
            <Route path="/search" element={<MeaningSearchPage />} />

            <Route element={<ProtectedRoute />}>
              <Route path={COLLECTIONS} element={<CollectionsPage />} />
              <Route path={`${COLLECTIONS}/:id`} element={<CollectionPage />} />
              <Route path={PROFILE} element={<StreamingProfilePage />} />
            </Route>

            <Route element={<RequireRole roles={['Admin']} />}>
              <Route path="/insights" element={<InsightsPage />} />
              <Route path="/lab" element={<LabRunPage />} />
              <Route path="/lab/:runId" element={<LabRunPage />} />
              <Route path="/people" element={<PeoplePage />} />
            </Route>

            <Route element={<RequireRole roles={['Admin', 'Writer']} />}>
              <Route path="/dashboard" element={<DashboardPage />} />
              <Route path="/curation" element={<CurationPage />} />
              <Route path="/posts/new" element={<PostEditorPage />} />
              <Route path="/posts/:id/edit" element={<PostEditorPage />} />
              <Route path="/posts/:id/stats" element={<PostStatsPage />} />
            </Route>

            <Route path="*" element={<Navigate to="/" replace />} />
          </Routes>
        </main>
      </div>

      <footer className="player-footer">
        <PlayerBar />
      </footer>
    </div>
  );
};

export default App;
