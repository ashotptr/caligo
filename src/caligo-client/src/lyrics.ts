export interface LyricLine {
  at: number;
  text: string;
}

const STAMP = /\[(\d{1,3}):(\d{1,2}(?:[.:]\d{1,3})?)\]/g;

export const parseLrc = (source: string): LyricLine[] => {
  const lines: LyricLine[] = [];

  for (const raw of source.split(/\r?\n/)) {
    const stamps = [...raw.matchAll(STAMP)];

    if (stamps.length === 0) {
      continue;
    }

    const text = raw.replace(STAMP, '').trim();

    for (const stamp of stamps) {
      const at = Number(stamp[1]) * 60 + Number(stamp[2].replace(':', '.'));

      if (Number.isFinite(at)) {
        lines.push({ at, text });
      }
    }
  }

  return lines.sort((left, right) => left.at - right.at);
};

export const currentLine = (lines: LyricLine[], time: number): number => {
  let found = -1;

  lines.forEach((line, index) => {
    if (line.at <= time) {
      found = index;
    }
  });

  return found;
};
