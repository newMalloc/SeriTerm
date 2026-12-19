// 逐帧截取网页动画。用法：
//   node capture.mjs <起始秒> <结束秒> [fps] [输出目录] [jpeg质量]
import { openStage } from './stage.mjs';
import fs from 'node:fs';
import path from 'node:path';

const start = Number(process.argv[2] ?? 0);
const end = Number(process.argv[3] ?? 36);
const fps = Number(process.argv[4] ?? 60);
const outDir = process.argv[5] ?? 'frames';
const quality = Number(process.argv[6] ?? 98);
const { browser, page } = await openStage();

fs.mkdirSync(outDir, { recursive: true });
const n0 = Math.round(start * fps);
const n1 = Math.round(end * fps);
const began = Date.now();
for (let i = n0; i < n1; i++) {
  const frame = await page.evaluate(([ms, quality]) => {
    window.seek(ms);
    return document.querySelector('canvas').toDataURL('image/jpeg', quality / 100).split(',')[1];
  }, [i * 1000 / fps, quality]);
  fs.writeFileSync(path.join(outDir, 'f' + String(i).padStart(5, '0') + '.jpg'), Buffer.from(frame, 'base64'));
  const done = i - n0 + 1;
  if (done % 90 === 0 || i === n1 - 1) {
    const el = (Date.now() - began) / 1000;
    console.log(`帧 ${i} t=${(i / fps).toFixed(2)}s 已用 ${el.toFixed(1)}s 预计总 ${(el / done * (n1 - n0)).toFixed(0)}s`);
  }
}
console.log(`完成 ${n1 - n0} 帧，用时 ${((Date.now() - began) / 1000).toFixed(1)}s -> ${outDir}`);
await browser.close();
