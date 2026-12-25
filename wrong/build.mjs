// Pack the page into one file that opens anywhere: node wrong/build.mjs
import { readFileSync, writeFileSync } from 'node:fs';

const at = (name) => new URL(name, import.meta.url);
const text = (name) => readFileSync(at(name), 'utf8').replaceAll('\r\n', '\n');
const font = (name) => readFileSync(at(`page/${name}.woff2`)).toString('base64');

let page = text('page/source.html');
for (const [key, value] of Object.entries({
  '@@SHOW@@': font('Shoulders'),
  '@@TEXT@@': font('Barlow'),
  '@@BOLD@@': font('BarlowBold'),
  '@@DATA@@': text('results.json').trim(),
  '@@CODE@@': (text('digits.js') + text('page/page.js')).replace(/^export /gm, ''),
}))
  page = page.replace(key, () => value);
writeFileSync(at('index.html'), page);
