// Renders the SVG icon sources in this folder to the app's WinConvert.ico and WinConvert.png.
// Usage: npm install --no-save playwright && npx playwright install chromium && node build/icon/render.mjs
import { createRequire } from 'node:module';
import { readFileSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const { chromium } = createRequire(import.meta.url)('playwright');
const here = dirname(fileURLToPath(import.meta.url));
const assets = join(here, '../../src/WinConvert/Assets');

const sources = { 16: 'WinConvert-16', 20: 'WinConvert-20', 24: 'WinConvert-24', 32: 'WinConvert-32' };
const sizes = [16, 20, 24, 32, 40, 48, 64, 256];

const browser = await chromium.launch();
const page = await browser.newPage();
const images = [];
for (const size of sizes) {
  const svg = readFileSync(join(here, `${sources[size] ?? 'WinConvert'}.svg`), 'utf8');
  await page.setViewportSize({ width: size, height: size });
  await page.setContent(`<style>*{margin:0}svg{display:block;width:${size}px;height:${size}px}</style>${svg}`);
  images.push(await page.screenshot({ omitBackground: true }));
}
await browser.close();

// ICO: a 6-byte header, a 16-byte entry per image, then the PNGs themselves.
const header = Buffer.alloc(6 + 16 * sizes.length);
header.writeUInt16LE(1, 2);
header.writeUInt16LE(sizes.length, 4);
let offset = header.length;
sizes.forEach((size, i) => {
  const entry = 6 + 16 * i;
  header.writeUInt8(size % 256, entry); // 0 means 256
  header.writeUInt8(size % 256, entry + 1);
  header.writeUInt16LE(1, entry + 4);
  header.writeUInt16LE(32, entry + 6);
  header.writeUInt32LE(images[i].length, entry + 8);
  header.writeUInt32LE(offset, entry + 12);
  offset += images[i].length;
});
writeFileSync(join(assets, 'WinConvert.ico'), Buffer.concat([header, ...images]));
writeFileSync(join(assets, 'WinConvert.png'), images.at(-1));
