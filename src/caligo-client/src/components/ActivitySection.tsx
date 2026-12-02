import { useGetActivityQuery } from '../api/analyticsApi';
import DataTable from './DataTable';

const LABELS: Record<string, string> = {
  'sign-in': 'Sign-ins',
  'sign-up': 'Sign-ups',
  post: 'Posts',
  comment: 'Comments',
  rating: 'Likes and ratings',
  'collection-add': 'Added to collections',
  share: 'Shared collections',
  'music-request': 'Music requests',
  'music-publish': 'Music published',
  'music-remove': 'Music removed',
  search: 'Searches',
  'ai-question': 'AI questions'
};

const label = (kind: string): string => LABELS[kind] ?? kind;

const when = (value: string): string =>
  new Date(value).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' });

const ActivitySection = () => {
  const { data: report = null } = useGetActivityQuery(7);
  const daily = report?.daily ?? [];
  const kinds = [...new Set(daily.map(entry => entry.kind))].sort((a, b) => label(a).localeCompare(label(b)));
  const days = [...new Set(daily.map(entry => entry.day))].sort().reverse();
  const count = (day: string, kind: string): number =>
    daily.find(entry => entry.day === day && entry.kind === kind)?.count ?? 0;

  return (
    <section className="stats-section">
      <h2>Activity</h2>
      <p className="hint">
        What people did on the site in the last {report?.days ?? 7} days. Kept for 90 days, with no typed text and no e-mail addresses.
      </p>
      {report && !report.enabled && <p className="status-line">Activity analytics are switched off on this server.</p>}
      {report?.enabled && daily.length === 0 && <p className="status-line">Nothing has happened yet.</p>}
      {report?.enabled && daily.length > 0 && (
        <>
          <DataTable columns={['day', ...kinds.map(label)]} rows={days.map(day => [day, ...kinds.map(kind => count(day, kind))])} />

          <h3>Latest</h3>
          <DataTable
            columns={['when', 'what', 'who', 'on']}
            rows={report.latest.map(item => [when(item.occurredAt), label(item.kind), item.user ?? 'a visitor', item.subject || null])}
          />

          <h3>Most active</h3>
          <DataTable columns={['who', 'actions']} rows={report.people.map(person => [person.user, person.actions])} />
        </>
      )}
    </section>
  );
};

export default ActivitySection;
