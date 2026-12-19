// 生成含封面、图标、视频和音频的离线单文件。
import fs from 'node:fs';
import path from 'node:path';

const root = import.meta.dirname;
const out = path.join(root, 'out');

// 将本地母版和图片嵌入 HTML，离线播放时无需访问 GitHub。
function asDataUrl(file, type) {
  const data = fs.readFileSync(path.join(root, file)).toString('base64');
  return 'data:' + type + ';base64,' + data;
}

const html = fs.readFileSync(path.join(root, 'index.html'), 'utf8')
  .replace('../images/seriterm.png', asDataUrl('../images/seriterm.png', 'image/png'))
  .replace('./poster.jpg', asDataUrl('poster.jpg', 'image/jpeg'))
  .replace(/src="https:\/\/github\.com\/user-attachments\/assets\/[^"]+"/,
    'src="' + asDataUrl('out/SeriTerm-intro-1080p.mp4', 'video/mp4') + '"');
if (!html.includes('src="data:video/mp4;base64,')) throw new Error('找不到视频源，请检查 index.html');

if (process.argv.includes('--stdout')) {
  process.stdout.write(html);
} else {
  const target = path.join(out, 'seriterm-intro.html');
  fs.writeFileSync(target, html, 'utf8');
  console.log('生成', target, (fs.statSync(target).size / 1048576).toFixed(2), 'MB');
}
