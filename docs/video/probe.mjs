// 在 Edge 中检查播放器。直接运行时检查本地 HTML，传入网址可检查线上资源。
import { chromium } from 'playwright-core';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';

// 复用 Pages 与离线版的播放、布局和定位检查，仅在测试页面中静音。
export async function probe(url, width, height, { offline = false, snapshots = false } = {}) {
  const browser = await chromium.launch({ channel: 'msedge' });
  try {
    const page = await browser.newPage({ viewport: { width, height }, offline });
    const errors = [];
    page.on('pageerror', e => errors.push(e.message));
    page.on('response', r => {
      if (r.status() >= 400) errors.push('HTTP ' + r.status() + ' ' + r.url().split('?')[0]);
    });
    await page.goto(url, { waitUntil: 'domcontentloaded' });
    const video = page.locator('video');
    await page.waitForFunction(() => {
      const v = document.querySelector('video');
      return v.error || v.readyState >= HTMLMediaElement.HAVE_METADATA;
    }, null, { timeout: 60000 });
    const info = await video.evaluate(async v => {
      if (v.error) throw new Error(v.error.message);
      const cover = new Image();
      cover.src = v.poster;
      await cover.decode();
      const { width, height, x, y } = v.getBoundingClientRect();
      return {
        width, height, x, y, duration: v.duration,
        controls: v.controls, inline: v.playsInline,
        frame: [v.videoWidth, v.videoHeight],
        cover: [cover.naturalWidth, cover.naturalHeight]
      };
    });
    assert.ok(info.controls && info.inline, '缺少播放控件或内联播放属性');
    assert.deepEqual(info.frame, [1920, 1080], '视频分辨率异常');
    assert.ok(Math.abs(info.duration - 36) < 0.15, '片长异常 ' + info.duration);
    assert.ok(Math.abs(info.cover[0] / info.cover[1] - 16 / 9) < 0.01, '封面比例异常');
    assert.ok(Math.abs(info.width - Math.min(width, height * 16 / 9)) < 1 &&
      Math.abs(2 * info.x + info.width - width) < 1 &&
      Math.abs(2 * info.y + info.height - height) < 1, '播放器超出视口或未居中');

    // 确认浏览器实际解码播放，再跳转到选定的镜头抽取画面。
    await video.evaluate(v => { v.muted = true; });
    const start = await video.evaluate(v => v.currentTime);
    await page.keyboard.press('Space');
    await page.waitForFunction(t => document.querySelector('video').currentTime > t + .15, start);
    await page.keyboard.press('Space');
    assert.ok(await video.evaluate(v => v.paused && v.webkitAudioDecodedByteCount > 0), '暂停或音频解码异常');

    if (snapshots) {
      const dir = path.join(import.meta.dirname, 'verify');
      fs.mkdirSync(dir, { recursive: true });
      const prefix = offline ? 'single' : 'pages';
      for (const t of [0, 12.5, 24, 34]) {
        await video.evaluate((v, sec) => { v.currentTime = sec; }, t);
        await page.waitForFunction(sec => {
          const v = document.querySelector('video');
          return !v.seeking && v.readyState >= HTMLMediaElement.HAVE_CURRENT_DATA && Math.abs(v.currentTime - sec) < .05;
        }, t);
        await page.screenshot({ path: path.join(dir, `${prefix}-${width}x${height}-${t}.png`) });
      }
    }
    assert.deepEqual(errors, []);
    console.log('视频、音频和封面检查通过', info);
  } finally {
    await browser.close();
  }
}

if (import.meta.main) {
  await probe(process.argv[2] ?? new URL('./index.html', import.meta.url).href, 1920, 1080);
}
