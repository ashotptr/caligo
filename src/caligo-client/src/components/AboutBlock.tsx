import { formatDay } from '../catalog';
import type { MusicInfo } from '../types';

const external = (url: string | null): string | null => {
  if (!url) {
    return null;
  }

  try {
    const parsed = new URL(url);

    return parsed.protocol === 'https:' || parsed.protocol === 'http:' ? parsed.href : null;
  } catch {
    return null;
  }
};

const AboutBlock = ({ info, showSummary }: { info: MusicInfo | undefined; showSummary: boolean }) => {
  const source = external(info?.sourceUrl ?? null);
  const news = (info?.news ?? []).filter(item => external(item.link));

  return (
    <>
      {showSummary && info?.summary && (
        <section className="catalog-section about-block">
          <h2>About</h2>
          <p className="content-description">{info.summary}</p>
          {source && (
            <p className="post-meta">
              From <a href={source} target="_blank" rel="noopener noreferrer">{info.sourceName ?? 'the source'}</a>
            </p>
          )}
        </section>
      )}

      {news.length > 0 && (
        <section className="catalog-section">
          <h2>News</h2>
          <ul className="review-list">
            {news.map(item => (
              <li key={item.link}>
                <a href={external(item.link)!} target="_blank" rel="noopener noreferrer">{item.title}</a>
                <span className="post-meta">
                  {' · '}{item.source}{item.publishedAt ? ` · ${formatDay(item.publishedAt)}` : ''}
                </span>
              </li>
            ))}
          </ul>
        </section>
      )}
    </>
  );
};

export default AboutBlock;
