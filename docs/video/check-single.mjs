// 验证离线 HTML 能在完全断网的情况下播放、跳转并显示封面。
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { probe } from './probe.mjs';

const file = process.argv[2] ?? path.join(import.meta.dirname, 'out', 'seriterm-intro.html');
await probe(pathToFileURL(file).href, 1920, 1080, { offline: true, snapshots: true });
