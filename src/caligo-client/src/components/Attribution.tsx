import type { Licence } from '../types';

const safe = (url: string | null): string | null => (url && /^https?:\/\//i.test(url) ? url : null);

const Attribution = ({ licence }: { licence: Licence | null | undefined }) => {
  if (!licence) {
    return null;
  }

  const licenceUrl = safe(licence.url);
  const sourceUrl = safe(licence.sourceUrl);

  return (
    <span className="attribution">
      {licenceUrl ? <a href={licenceUrl} target="_blank" rel="noreferrer">{licence.name}</a> : licence.name}
      {licence.attribution && ` · ${licence.attribution}`}
      {sourceUrl && (
        <>
          {' · '}
          <a href={sourceUrl} target="_blank" rel="noreferrer">{licence.sourceName ?? 'Source'}</a>
        </>
      )}
    </span>
  );
};

export default Attribution;
