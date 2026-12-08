import { readFileSync } from 'node:fs';
import { createHash } from 'node:crypto';
import { strict as assert } from 'node:assert';
const read = (file) => readFileSync(new URL(file,import.meta.url),'utf8');
const html = read('index.html');
const css = read('style.css');
assert.match(html, /<html lang="ru">/);
assert.match(html, /noindex,nofollow/);
assert.match(html, /имитация|не скриншот сборки/);
assert.match(html, /СКАЧИВАНИЕ ПОКА ЗАКРЫТО/);
assert.match(html, /name="viewport"/);
assert.match(css, /prefers-reduced-motion:reduce/);
assert.match(css, /animation:none/);
assert.doesNotMatch(html, /<script|<iframe|\sdownload(?:\s|=|>)/i);
assert.doesNotMatch(css, /@import|url\(/i);
for (const [,anchor] of html.matchAll(/href="#([^"]+)"/g)) {
  assert.ok(html.includes('id="' + anchor + '"'), 'broken anchor: ' + anchor);
}
const ids = [...html.matchAll(/\sid="([^"]+)"/g)].map(([,id])=>id);
assert.equal(new Set(ids).size,ids.length);
const captures = new Map([
  ['captures/smoke-window.png', ['46ae58b4e9e184e7f4d55549524b7983c72b2717f88823568cf0860d72351cba', 1024, 720]],
  ['captures/widget-layout.png', ['293e475f81f4cff59e61af54d719dd6a070273ab4c6a3892d9555a522272d6a6', 1024, 720]],
  ['captures/effects-winter-night.png', ['8c3faf2b760a6404b0ac85142639b6f2029480c4fc61d0341cf997dd9278ccc5', 675, 218]],
]);
assert.match(html, /Кадры с тестового Windows Server/);
assert.match(css, /@media\(max-width:760px\).*capture-grid.*,.*capture-scene.*grid-template-columns:1fr/);
const links = [...html.matchAll(/\b(?:src|href)="([^"]+)"/g)].map(([,value]) => value);
for (const value of links) assert.ok(value.startsWith('#') || value === 'style.css' || captures.has(value), 'unexpected external or unpinned reference: ' + value);
for (const [file, [sha, width, height]] of captures) {
  const img = [...html.matchAll(/<img\b[^>]+>/g)].map(([tag]) => tag).filter(tag => tag.includes('src="' + file + '"'));
  assert.equal(img.length, 1, 'expected exactly one image for ' + file);
  assert.match(img[0], /alt="[^"]+"/);
  assert.ok(img[0].includes('width="' + width + '"') && img[0].includes('height="' + height + '"'));
  assert.ok(links.includes(file) && html.includes('href="' + file + '"'));
  const bytes = readFileSync(new URL(file,import.meta.url));
  assert.equal(bytes.subarray(0,8).toString('hex'), '89504e470d0a1a0a');
  assert.equal(bytes.readUInt32BE(16), width);
  assert.equal(bytes.readUInt32BE(20), height);
  assert.equal(createHash('sha256').update(bytes).digest('hex'), sha, 'capture mismatch: ' + file);
}
console.log('RC installed-screenshot gallery checked: three pinned local PNGs, dimensions, text alternatives and responsive source.');
console.log('RC preview source checks passed: private markers, reachable sections, reduced motion, no download.');
