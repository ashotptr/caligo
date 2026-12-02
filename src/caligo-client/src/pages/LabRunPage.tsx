import { useEffect, useMemo, useState } from 'react';
import { useNavigate, useParams } from 'react-router-dom';
import { apiError } from '../api/errors';
import { useGetLabRunQuery, useGetLabRunsQuery } from '../api/insightsApi';
import BarLineChart from '../components/BarLineChart';
import DataTable from '../components/DataTable';
import { formatDateTime, parseServerDate } from '../dates';
import type { LabContestant } from '../types';

const milliseconds = (value: number | null) => (value === null ? null : Math.round(value));

const megabytes = (value: number | null) => (value === null ? null : Math.round(value / 1048576));

const percent = (value: number | null) => (value === null ? null : Math.round(value * 10) / 10);

const describe = (row: LabContestant) =>
  `${row.contestant}: delay ${milliseconds(row.latencyP50Ms) ?? '—'} ms, `
  + `start-up ${milliseconds(row.startupP50Ms) ?? '—'} ms, ${row.connected}/${row.listeners} connected`;

const LabRunPage = () => {
  const { runId } = useParams<{ runId: string }>();
  const navigate = useNavigate();
  const { data: runs = null, error: runsError } = useGetLabRunsQuery();
  const { currentData: loadedDetail, error: detailError } = useGetLabRunQuery(runId ?? '', { skip: !runId });
  const [focus, setFocus] = useState<string>('');

  const detail = runId ? loadedDetail ?? null : null;
  const error = runsError
    ? apiError(runsError, 'Could not load the lab runs.')
    : detailError
      ? apiError(detailError, 'Could not load this run.')
      : null;

  useEffect(() => {
    if (!runId && runs && runs.runs.length > 0) {
      navigate(`/lab/${runs.runs[0].runId}`, { replace: true });
    }
  }, [runId, runs, navigate]);

  useEffect(() => {
    if (detail) {
      setFocus(current => current || detail.contestants.find(row => row.latencyP50Ms !== null)?.contestant || '');
    }
  }, [detail]);

  const ranked = useMemo(
    () => [...(detail?.contestants ?? [])].sort((left, right) =>
      (left.latencyP50Ms ?? Number.MAX_VALUE) - (right.latencyP50Ms ?? Number.MAX_VALUE)
      || left.contestant.localeCompare(right.contestant)),
    [detail]);

  const timeline = useMemo(() => {
    const points = (detail?.latency ?? []).filter(point => point.contestant === focus);
    const first = points.length > 0 ? parseServerDate(points[0].measuredAt).getTime() : 0;

    return points.map(point => {
      const offset = Math.round((parseServerDate(point.measuredAt).getTime() - first) / 1000);
      const label = `${Math.floor(offset / 60)}:${String(offset % 60).padStart(2, '0')}`;

      return {
        key: `${point.repetition}-${point.measuredAt}`,
        label,
        title: `repetition ${point.repetition}, ${label}: ${Math.round(point.latencyMs)} ms`,
        bar: point.latencyMs,
        line: null
      };
    });
  }, [detail, focus]);

  const run = detail?.run;

  return (
    <div className="stats-page">
      <h1>Lab</h1>

      {error && <p className="form-error">{error}</p>}
      {runs && (!runs.enabled || runs.runs.length === 0) && <p className="status-line">No runs yet.</p>}

      {runs && runs.runs.length > 0 && (
        <label className="lab-picker">
          <span>Run</span>
          <select value={runId ?? ''} onChange={event => navigate(`/lab/${event.target.value}`)}>
            {runs.runs.map(item => (
              <option key={item.runId} value={item.runId}>
                {formatDateTime(item.startedAt)} · {item.scenario} · {item.contestants} ways
              </option>
            ))}
          </select>
        </label>
      )}

      {run && detail && (
        <>
          <section className="stats-section">
            <h2>{run.scenario}</h2>
            <p className="hint">
              {run.listeners} listeners · {run.seconds} s · {run.repetitions} round{run.repetitions === 1 ? '' : 's'} · {formatDateTime(run.startedAt)}
            </p>
            {ranked.length > 0 && (
              <BarLineChart
                slots={ranked.map(row => ({
                  key: row.contestant,
                  label: row.contestant,
                  title: describe(row),
                  bar: row.latencyP50Ms,
                  line: row.startupP50Ms
                }))}
                barLegend="delay (left)"
                lineLegend="start-up (right)"
                ariaLabel={`Delay and start-up of ${ranked.length} ways`}
                unit=" ms"
                everyLabel
              />
            )}
          </section>

          <section className="stats-section">
            <h2>Ways</h2>
            <DataTable
              columns={[
                'way', 'protocol', 'server', 'connected', 'first byte (ms)', 'start-up (ms)', 'slowest start-up (ms)',
                'start-up range (ms)', 'stalls a minute', 'delay (ms)', 'delay range (ms)', 'data delay (ms)',
                'CPU (%)', 'CPU peak (%)', 'memory (MB)', 'packets hit / lost / dropped', 'errors'
              ]}
              rows={ranked.map(row => [
                row.contestant,
                row.protocol,
                row.server,
                `${row.connected}/${row.listeners}`,
                milliseconds(row.ttfbP50Ms),
                milliseconds(row.startupP50Ms),
                milliseconds(row.startupP95Ms),
                milliseconds(row.startupSpreadMs),
                row.stallsPerListenerMinute,
                milliseconds(row.latencyP50Ms),
                milliseconds(row.latencySpreadMs),
                milliseconds(row.dataLatencyP50Ms),
                percent(row.cpuMeanPercent),
                percent(row.cpuPeakPercent),
                megabytes(row.memoryPeakBytes),
                `${row.impairedPackets} / ${row.impairedLost} / ${row.impairedOverflowed}`,
                row.errors || null
              ])}
            />
          </section>

          <section className="stats-section">
            <h2>Delay over the run</h2>
            <label className="lab-picker">
              <span>Way</span>
              <select value={focus} onChange={event => setFocus(event.target.value)}>
                {ranked.filter(row => row.latencyP50Ms !== null).map(row => (
                  <option key={row.contestant} value={row.contestant}>{row.contestant}</option>
                ))}
              </select>
            </label>
            {timeline.length === 0
              ? <p className="status-line">Nothing measured for this way.</p>
              : (
                <BarLineChart
                  slots={timeline}
                  barLegend="delay per second"
                  ariaLabel={`Delay of ${focus} over ${timeline.length} seconds`}
                  unit=" ms"
                />
              )}
          </section>
        </>
      )}
    </div>
  );
};

export default LabRunPage;
