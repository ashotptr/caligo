import { useState } from 'react';
import { apiError } from '../../api/errors';
import { useAddJamendoMutation, useAddLinksMutation, useLazySearchJamendoQuery } from '../../api/musicApi';
import type { LicensedLinks } from '../../api/musicApi';
import { useToast } from '../../store/hooks';

const LICENCES = [
  { name: 'CC BY 4.0', url: 'https://creativecommons.org/licenses/by/4.0/' },
  { name: 'CC BY-SA 4.0', url: 'https://creativecommons.org/licenses/by-sa/4.0/' },
  { name: 'CC BY-NC 4.0', url: 'https://creativecommons.org/licenses/by-nc/4.0/' },
  { name: 'CC BY-NC-SA 4.0', url: 'https://creativecommons.org/licenses/by-nc-sa/4.0/' },
  { name: 'CC BY-ND 4.0', url: 'https://creativecommons.org/licenses/by-nd/4.0/' },
  { name: 'CC BY-NC-ND 4.0', url: 'https://creativecommons.org/licenses/by-nc-nd/4.0/' },
  { name: 'CC0 1.0', url: 'https://creativecommons.org/publicdomain/zero/1.0/' }
];

const EMPTY: LicensedLinks = {
  title: '',
  artist: '',
  sourceName: '',
  sourceUrl: '',
  licenceName: LICENCES[0].name,
  licenceUrl: LICENCES[0].url,
  attribution: '',
  coverUrl: '',
  tracks: ''
};

const JamendoSearch = () => {
  const toast = useToast();
  const [query, setQuery] = useState('');
  const [search, { currentData: albums, error, isFetching }] = useLazySearchJamendoQuery();
  const [addJamendo, { isLoading: adding }] = useAddJamendoMutation();

  const add = async (albumId: string, name: string) => {
    try {
      await addJamendo(albumId).unwrap();
      toast(`${name} is in line.`);
    } catch (failure) {
      toast(apiError(failure, 'Could not add it.'));
    }
  };

  return (
    <section className="stats-section">
      <h2>Jamendo</h2>
      <p className="hint">Free albums whose artists allow downloads. Each song keeps its licence and a link back to Jamendo.</p>

      <form
        className="people-search"
        onSubmit={event => {
          event.preventDefault();
          if (query.trim()) search(query.trim());
        }}
      >
        <input type="search" value={query} onChange={event => setQuery(event.target.value)} placeholder="Album or artist" aria-label="Search Jamendo" maxLength={100} />
        <button type="submit" className="btn-secondary" disabled={isFetching}>Search</button>
      </form>

      {error && <p className="form-error">{apiError(error, 'Could not search Jamendo.')}</p>}
      {albums && albums.length === 0 && <p className="status-line">Nothing downloadable matches.</p>}

      {albums && albums.length > 0 && (
        <ul className="removal-list">
          {albums.map(album => (
            <li key={album.id}>
              {album.image ? <img className="removal-cover" src={album.image} alt="" /> : <div className="removal-cover" />}
              <div className="removal-body">
                <p className="removal-title">
                  <a href={album.url} target="_blank" rel="noreferrer">{album.name}</a>
                  {` · ${album.artist}`}
                </p>
                <p className="post-meta">
                  {album.tracks} downloadable song{album.tracks === 1 ? '' : 's'}
                  {album.licences.length > 0 ? ` · ${album.licences.join(', ')}` : ''}
                  {album.releaseDate ? ` · ${album.releaseDate}` : ''}
                </p>
                <div className="album-actions">
                  <button type="button" disabled={adding || album.tracks === 0} onClick={() => add(album.id, album.name)}>Add</button>
                </div>
              </div>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
};

const LinksForm = () => {
  const toast = useToast();
  const [form, setForm] = useState<LicensedLinks>(EMPTY);
  const [custom, setCustom] = useState(false);
  const [addLinks, { isLoading: sending }] = useAddLinksMutation();

  const change = (field: keyof LicensedLinks) => (event: { target: { value: string } }) =>
    setForm(current => ({ ...current, [field]: event.target.value }));

  const chooseLicence = (value: string) => {
    const known = LICENCES.find(licence => licence.name === value);

    setCustom(!known);
    setForm(current => ({ ...current, licenceName: known?.name ?? '', licenceUrl: known?.url ?? '' }));
  };

  const send = async () => {
    try {
      await addLinks(form).unwrap();
      toast(`${form.title} is in line.`);
      setForm(EMPTY);
      setCustom(false);
    } catch (failure) {
      toast(apiError(failure, 'Could not add it.'));
    }
  };

  const ready = form.title.trim() && form.artist.trim() && form.licenceName.trim() && form.sourceUrl.trim() && form.tracks.trim();

  return (
    <section className="stats-section">
      <h2>Your own links</h2>
      <p className="hint">
        For music with a free licence from another site. Check the site's terms first. Each line of songs is a direct https link to an mp3, then |, then the title.
      </p>

      <div className="licensed-form">
        <label>Album<input value={form.title} onChange={change('title')} maxLength={200} /></label>
        <label>Artist<input value={form.artist} onChange={change('artist')} maxLength={200} /></label>
        <label>Where it's from<input value={form.sourceName} onChange={change('sourceName')} maxLength={120} placeholder="Free Music Archive" /></label>
        <label>Its page<input value={form.sourceUrl} onChange={change('sourceUrl')} maxLength={500} placeholder="https://..." /></label>
        <label>
          Licence
          <select value={custom ? 'custom' : form.licenceName} onChange={event => chooseLicence(event.target.value)}>
            {LICENCES.map(licence => <option key={licence.name} value={licence.name}>{licence.name}</option>)}
            <option value="custom">Another licence</option>
          </select>
        </label>
        {custom && (
          <>
            <label>Licence name<input value={form.licenceName} onChange={change('licenceName')} maxLength={120} /></label>
            <label>Licence link<input value={form.licenceUrl} onChange={change('licenceUrl')} maxLength={500} placeholder="https://..." /></label>
          </>
        )}
        <label>Credit line<input value={form.attribution} onChange={change('attribution')} maxLength={500} placeholder="Song by Artist, licensed under..." /></label>
        <label>Cover image link<input value={form.coverUrl} onChange={change('coverUrl')} maxLength={500} placeholder="Optional" /></label>
      </div>

      <textarea className="music-list" value={form.tracks} onChange={change('tracks')} rows={6}
        placeholder={'https://files.freemusicarchive.org/.../song.mp3 | Song title'} aria-label="Songs" />

      <div className="album-actions">
        <button type="button" disabled={sending || !ready} onClick={send}>{sending ? 'Adding...' : 'Add to the line'}</button>
      </div>
    </section>
  );
};

const FreeMusicTab = () => (
  <>
    <JamendoSearch />
    <LinksForm />
  </>
);

export default FreeMusicTab;
