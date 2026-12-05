import { useState } from 'react';
import { Link } from 'react-router-dom';
import {
  useCreateStreamingProfileMutation,
  useGetHistoryQuery,
  useGetLoveQuery,
  useGetNotificationsQuery,
  useGetPlansQuery,
  useGetRecommendationsQuery,
  useGetSpendingQuery,
  useGetStreamingProfileQuery
} from '../api/profileApi';
import { SHOW_VIDEO, catalogError, formatAmount, formatDay, isVideo, kindLabel, planName, statusOf } from '../catalog';
import { formatDateTime } from '../dates';
import { titlePath } from '../thesaurarium';

const GENDERS = ['Female', 'Male', 'Other'];

const REASONS: Record<string, string> = {
  'Jaccard index': 'similar to your history'
};

const position = (seconds: number | null): string => {
  if (seconds == null) {
    return '';
  }

  const whole = Math.round(seconds);

  return ` · stopped at ${Math.floor(whole / 60)}:${String(whole % 60).padStart(2, '0')}`;
};

const StreamingProfilePage = () => {
  const { data: found, error: profileError, isLoading: loading } = useGetStreamingProfileQuery();
  const profile = found ?? null;
  const skip = { skip: !profile };

  const { data: plans = [] } = useGetPlansQuery(undefined, skip);
  const { data: spending = null } = useGetSpendingQuery(undefined, skip);
  const { data: allHistory = [] } = useGetHistoryQuery(undefined, skip);
  const { data: allRecommendations = [] } = useGetRecommendationsQuery(undefined, skip);
  const history = allHistory.filter(entry => SHOW_VIDEO || !isVideo(entry.kind));
  const recommendations = allRecommendations.filter(item => SHOW_VIDEO || !isVideo(item.kind));
  const { data: loved = [] } = useGetLoveQuery(undefined, skip);
  const { data: notifications = [] } = useGetNotificationsQuery(undefined, skip);
  const [createProfile, { isLoading: busy }] = useCreateStreamingProfileMutation();
  const [saveError, setSaveError] = useState<string | null>(null);

  const [firstName, setFirstName] = useState('');
  const [lastName, setLastName] = useState('');
  const [dateOfBirth, setDateOfBirth] = useState('');
  const [gender, setGender] = useState(GENDERS[0]);

  const error = saveError
    ?? (profileError && statusOf(profileError) !== 404 ? catalogError(profileError, 'Could not load your profile.') : null);

  const create = async (e: React.FormEvent) => {
    e.preventDefault();
    setSaveError(null);
    try {
      await createProfile({ firstName, lastName, dateOfBirth, gender }).unwrap();
    } catch (err) {
      setSaveError(catalogError(err, 'Could not save your profile.'));
    }
  };

  if (loading) {
    return <p className="status-line">Loading…</p>;
  }

  if (!profile) {
    return (
      <div className="editor-page">
        <h1>Your profile</h1>
        <p className="lede">
          Set up your profile to rate and comment, keep a history of what you listen to, and get recommendations.
        </p>

        {error && <p className="form-error">{error}</p>}

        <form onSubmit={create} className="editor-form">
          <label>
            First name
            <input type="text" value={firstName} onChange={e => setFirstName(e.target.value)} maxLength={50} required />
          </label>

          <label>
            Last name
            <input type="text" value={lastName} onChange={e => setLastName(e.target.value)} maxLength={50} required />
          </label>

          <label>
            Date of birth
            <input type="date" value={dateOfBirth} onChange={e => setDateOfBirth(e.target.value)} required />
          </label>

          <label>
            Gender
            <select value={gender} onChange={e => setGender(e.target.value)}>
              {GENDERS.map(option => (
                <option key={option} value={option}>{option}</option>
              ))}
            </select>
          </label>

          <button type="submit" disabled={busy}>
            {busy ? 'Saving…' : 'Set up profile'}
          </button>
        </form>
      </div>
    );
  }

  const plan = plans.find(candidate => candidate.subscriptionPlanId === profile.subscriptionPlanId);

  return (
    <div className="editor-page">
      <h1>{[profile.firstName, profile.lastName].filter(Boolean).join(' ') || 'Your profile'}</h1>
      <p className="post-meta">
        {profile.email} · born {formatDay(profile.dob)} · {profile.gender}
      </p>

      {error && <p className="form-error">{error}</p>}

      <section className="catalog-section">
        <h2>
          Subscription{' '}
          <span className={profile.active ? 'badge badge-scheduled' : 'badge badge-expired'}>
            {profile.active ? 'active' : 'expired'}
          </span>
        </h2>
        {plan && (
          <p className="status-line">
            {planName(plan)} · {formatAmount(plan.monthlyPrice)} a month ·{' '}
            {profile.active ? 'renews on' : 'ended on'} {formatDay(profile.subscriptionEndDate)}
          </p>
        )}
      </section>

      <section className="catalog-section">
        <h2>Payments</h2>
        <p className="status-line">
          {spending ? <>All time: <strong>{formatAmount(spending.allTimeSpending)}</strong></> : 'Loading…'}
        </p>
        <ul className="dashboard-list">
          {(spending?.payments ?? []).map(payment => {
            const paidFor = plans.find(candidate => candidate.subscriptionPlanId === payment.subscriptionPlanId);

            return (
              <li key={payment.paymentId}>
                <span>{formatDateTime(payment.date)} · {paidFor ? planName(paidFor) : `Plan ${payment.subscriptionPlanId}`}</span>
                <span className="post-meta">{formatAmount(payment.amount)}</span>
              </li>
            );
          })}
        </ul>
      </section>

      <section className="catalog-section">
        <h2>Recommended for you</h2>
        {recommendations.length === 0 && (
          <p className="status-line">Listen to anything and recommendations appear here.</p>
        )}
        <ul className="dashboard-list">
          {recommendations.map(item => (
            <li key={item.contentId}>
              <Link to={titlePath(item.contentId)}>{item.title}</Link>
              <span className="post-meta">
                {[kindLabel(item.kind), item.reason ? REASONS[item.reason] ?? item.reason : undefined, formatDay(item.date)].filter(Boolean).join(' · ')}
              </span>
            </li>
          ))}
        </ul>
      </section>

      {loved.length > 0 && (
        <section className="catalog-section">
          <h2>You’ll probably love</h2>
          <ul className="dashboard-list">
            {loved.map(item => (
              <li key={item.contentId}>
                <Link to={titlePath(item.contentId)}>{item.title}</Link>
                <span className="post-meta">{item.reason}</span>
              </li>
            ))}
          </ul>
        </section>
      )}

      {notifications.length > 0 && (
        <section className="catalog-section">
          <h2>Notifications</h2>
          <ul className="dashboard-list">
            {notifications.map(notification => (
              <li key={notification.notificationId}>
                <span>{notification.reason}</span>
                <span className="post-meta">{formatDateTime(notification.date)}</span>
              </li>
            ))}
          </ul>
        </section>
      )}

      <section className="catalog-section">
        <h2>History</h2>
        {history.length === 0 && <p className="status-line">Nothing listened to yet.</p>}
        <ul className="dashboard-list">
          {history.map(entry => (
            <li key={entry.watchedContentId}>
              <Link to={titlePath(entry.contentId)}>{entry.title}</Link>
              <span className="post-meta">
                {kindLabel(entry.kind)} · {formatDateTime(entry.date)}{position(entry.timestamp)}
              </span>
            </li>
          ))}
        </ul>
      </section>
    </div>
  );
};

export default StreamingProfilePage;
