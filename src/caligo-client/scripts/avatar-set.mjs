import { mkdir, writeFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

const COUNT = 48;
const [, , packages, output = 'public/avatars/set'] = process.argv;

if (!packages) {
  console.error('usage: node scripts/avatar-set.mjs <folder where @dicebear/core@9 and @dicebear/lorelei@9 are installed> [output folder]');
  process.exit(1);
}

const from = createRequire(join(resolve(packages), 'package.json'));
const load = name => import(pathToFileURL(from.resolve(name)).href);
const { createAvatar } = await load('@dicebear/core');
const lorelei = await load('@dicebear/lorelei');

const greys = ['1a1a1a', '333333', '4d4d4d', '666666', '808080', '999999'];
const skins = ['f2f2f2', 'e0e0e0', 'cccccc', 'b8b8b8'];
const ink = ['000000'];

await mkdir(output, { recursive: true });

for (let number = 1; number <= COUNT; number += 1) {
  const svg = createAvatar(lorelei, {
    seed: `set-${number}`,
    size: 100,
    skinColor: skins,
    hairColor: greys,
    hairAccessoriesColor: greys,
    glassesColor: greys,
    earringsColor: greys,
    eyesColor: ink,
    eyebrowsColor: ink,
    mouthColor: ink,
    noseColor: ink,
    frecklesColor: ink
  }).toString();

  await writeFile(join(output, `${String(number).padStart(2, '0')}.svg`), svg);
}

await writeFile(
  join(output, 'LICENSE.txt'),
  [
    'These pictures were made with DiceBear (https://www.dicebear.com) in the "Lorelei" style',
    'by Lisa Wischofsky (https://www.figma.com/community/file/1198749693280469639).',
    'The style is licensed under CC0 1.0 (https://creativecommons.org/publicdomain/zero/1.0/).',
    ''
  ].join('\n')
);

console.log(`made ${COUNT} pictures in ${output}`);
