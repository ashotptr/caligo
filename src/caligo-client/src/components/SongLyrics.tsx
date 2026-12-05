import { useMemo } from 'react';
import { useGetLyricsQuery } from '../api/mlApi';
import { usePlayerClock } from '../contexts/PlayerContext';
import { currentLine, parseLrc } from '../lyrics';
import type { LyricLine } from '../lyrics';

interface TimedLyricsProps {
  lines: LyricLine[];
  playing: boolean;
  onSeek?: (seconds: number) => void;
}

const TimedLyrics = ({ lines, playing, onSeek }: TimedLyricsProps) => {
  const { time } = usePlayerClock();
  const lit = playing ? currentLine(lines, time) : -1;

  return (
    <ol className="lyric-lines">
      {lines.map((line, index) => (
        <li key={`${line.at}-${index}`} className={index === lit ? 'current' : undefined} aria-current={index === lit ? 'true' : undefined}>
          {onSeek && line.text
            ? <button type="button" className="lyric-line" onClick={() => onSeek(line.at)}>{line.text}</button>
            : <span className="lyric-line">{line.text || '♪'}</span>}
        </li>
      ))}
    </ol>
  );
};

interface SongLyricsProps {
  contentId: number;
  written: string | null;
  playing: boolean;
  onSeek?: (seconds: number) => void;
}

const SongLyrics = ({ contentId, written, playing, onSeek }: SongLyricsProps) => {
  const { currentData: found } = useGetLyricsQuery(contentId, { skip: Boolean(written) });
  const lines = useMemo(() => (found?.synced ? parseLrc(found.synced) : []), [found]);

  if (written) {
    return (
      <section className="catalog-section">
        <h2>Lyrics</h2>
        <p className="lyrics">{written}</p>
      </section>
    );
  }

  if (!found) {
    return null;
  }

  return (
    <section className="catalog-section">
      <h2>Lyrics</h2>
      {lines.length > 0
        ? <TimedLyrics lines={lines} playing={playing} onSeek={onSeek} />
        : found.plain
          ? <p className="lyrics">{found.plain}</p>
          : <p className="status-line">Instrumental</p>}
      <p className="post-meta">
        Lyrics from <a href={found.sourceUrl} target="_blank" rel="noopener noreferrer">{found.sourceName}</a>
      </p>
    </section>
  );
};

export default SongLyrics;
