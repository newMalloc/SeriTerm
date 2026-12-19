import { chromium } from 'playwright-core';
import fs from 'node:fs';
import path from 'node:path';

// Serve the render inputs in memory. No network listener or unrestricted file access is needed.
export async function openStage() {
  const browser = await chromium.launch({
    channel: 'msedge', args: ['--enable-unsafe-swiftshader', '--force-color-profile=srgb']
  });
  try {
    const page = await browser.newPage({ viewport: { width: 1920, height: 1080 }, deviceScaleFactor: 1 });
    const origin = 'https://render.invalid/';
    const types = { '.js': 'text/javascript', '.mjs': 'text/javascript', '.html': 'text/html', '.png': 'image/png' };
    await page.route('**/*', route => {
      const url = route.request().url();
      const name = url.slice(origin.length);
      const contentType = types[path.extname(name)];
      if (!url.startsWith(origin) || !contentType || !/^[\w./-]+$/.test(name) || name.includes('..')) return route.abort();
      return route.fulfill({ contentType, body: fs.readFileSync(path.join(import.meta.dirname, name)) });
    });
    page.on('pageerror', err => console.error(err.stack));
    page.on('console', m => { if (m.type() === 'error') console.error(m.text()); });
    await page.goto(origin + 'render.html');
    await page.waitForFunction(() => window.__ready === true, null, { timeout: 20000 });
    return { browser, page };
  } catch (error) {
    await browser.close();
    throw error;
  }
}
