// 抽查若干时刻的画面，输出 PNG 供人眼检查。用法：node snap.mjs 2.2 7.0 8.5 ...
import { openStage } from './stage.mjs';
import fs from 'node:fs';
import path from 'node:path';

const times = process.argv.slice(2).map(Number);
const dir = 'snap';
const { browser, page } = await openStage();

fs.mkdirSync(dir, { recursive: true });
for (const t of times) {
  await page.evaluate(ms => window.seek(ms), t * 1000);
  const name = t.toFixed(2).replace('.', '_');
  await page.screenshot({ path: path.join(dir, name + '.png'), type: 'png' });
  console.log('snap', t);
}
await browser.close();
