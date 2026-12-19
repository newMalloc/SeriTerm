// 用法：node check-pages.mjs [url] [宽] [高]
import { probe } from './probe.mjs';

const url = process.argv[2] ?? 'https://newmalloc.github.io/SeriTerm/video/';
const width = Number(process.argv[3] ?? 1280);
const height = Number(process.argv[4] ?? 720);
await probe(url, width, height, { snapshots: true });
