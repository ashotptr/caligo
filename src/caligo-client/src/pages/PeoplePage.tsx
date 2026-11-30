import { useState } from 'react';
import { apiError } from '../api/errors';
import { ROLES, useGetPeopleQuery, useSetRoleMutation } from '../api/usersApi';
import type { Role } from '../api/usersApi';
import { useAuth, useToast } from '../store/hooks';

const PeoplePage = () => {
  const { user } = useAuth();
  const toast = useToast();
  const [typed, setTyped] = useState('');
  const [search, setSearch] = useState('');
  const [page, setPage] = useState(1);
  const { currentData, error, isFetching } = useGetPeopleQuery({ search, page });
  const [setRole, { isLoading: saving }] = useSetRoleMutation();

  const change = async (id: string, role: Role) => {
    try {
      const person = await setRole({ id, role }).unwrap();
      toast(`${person.userName} is now ${person.role}.`);
    } catch (failure) {
      toast(apiError(failure, 'Could not change the role.'));
    }
  };

  const pages = currentData ? Math.max(1, Math.ceil(currentData.total / currentData.pageSize)) : 1;

  return (
    <div className="stats-page">
      <h1>People</h1>
      <p className="hint">Admin: everything. Writer: writes posts and adds music. Reader: neither.</p>
      <p className="hint">A new role reaches the person within 15 minutes, or when they sign in again. Adding music stops at once for anyone moved to Reader.</p>

      <form
        className="people-search"
        onSubmit={event => {
          event.preventDefault();
          setSearch(typed.trim());
          setPage(1);
        }}
      >
        <input
          type="search"
          placeholder="Name or email"
          aria-label="Search people"
          maxLength={100}
          value={typed}
          onChange={event => setTyped(event.target.value)}
        />
        <button type="submit" className="btn-secondary">Search</button>
      </form>

      {error && <p className="form-error">{apiError(error, 'Could not load the people.')}</p>}
      {!currentData && !error && <p className="status-line">{isFetching ? 'Loading…' : ''}</p>}

      {currentData && (
        <>
          <p className="status-line">
            {currentData.total} {currentData.total === 1 ? 'person' : 'people'}{search ? ` matching “${search}”` : ''}
          </p>

          <div className="data-table-wrap">
            <table className="data-table">
              <thead>
                <tr>
                  <th>Name</th>
                  <th>Email</th>
                  <th>Role</th>
                </tr>
              </thead>
              <tbody>
                {currentData.items.map(person => (
                  <tr key={person.id}>
                    <td>{person.userName}</td>
                    <td>{person.email ?? '—'}</td>
                    <td>
                      <select
                        value={person.role}
                        aria-label={`Role of ${person.userName}`}
                        disabled={saving || person.id === user?.id}
                        onChange={event => change(person.id, event.target.value as Role)}
                      >
                        {ROLES.map(role => <option key={role} value={role}>{role}</option>)}
                      </select>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>

          {pages > 1 && (
            <div className="album-actions">
              <button type="button" className="btn-secondary" disabled={page <= 1} onClick={() => setPage(page - 1)}>Previous</button>
              <span className="status-line">Page {page} of {pages}</span>
              <button type="button" className="btn-secondary" disabled={page >= pages} onClick={() => setPage(page + 1)}>Next</button>
            </div>
          )}
        </>
      )}
    </div>
  );
};

export default PeoplePage;
