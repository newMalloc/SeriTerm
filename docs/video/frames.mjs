// Stream exactly one complete render to ffmpeg, ignoring any stale frames after the end.
import fs from 'node:fs';
import path from 'node:path';
import { once } from 'node:events';

const [directory, count] = process.argv.slice(2);
for (let i = 0; i < Number(count); i++) {
  const file = path.join(directory, 'f' + String(i).padStart(5, '0') + '.jpg');
  if (!process.stdout.write(fs.readFileSync(file))) await once(process.stdout, 'drain');
}
