import { readFileSync } from 'node:fs';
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
console.log('RC preview source checks passed: private markers, reachable sections, reduced motion, no download.');
