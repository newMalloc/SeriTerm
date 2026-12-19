import { renderPlug } from './connector.mjs';

const c = document.querySelector('canvas').getContext('2d', { alpha: false });
const W = 1920, H = 1080;
const mint = '#72ffe1', frost = '#f4fbff', soft = '#b9d0de', gold = '#ffbf68';
const sans = '"Segoe UI", "Noto Sans SC", "Microsoft YaHei", sans-serif';
const mono = '"Cascadia Mono", Consolas, monospace';
const { sin, cos, PI } = Math;
const clamp = n => Math.max(0, Math.min(n, 1));
const mix = (a, b, t) => a + (b - a) * t;
const ramp = (t, a, b) => clamp((t - a) / (b - a));
const pop = t => 1 - (1 - clamp(t)) ** 4;
const smooth = t => t < .5 ? 8 * t ** 4 : 1 - 8 * (1 - t) ** 4;
const slide = (t, a, b) => smooth(ramp(t, a, b));
const enter = (t, delay = 0, span = .65) => pop((t - delay) / span);
const fract = n => n - Math.floor(n);
const random = i => fract(sin(i * 121.17 + 31) * 49203.5);

// Local layers isolate masks, blend modes and type tracking.
function layer(fn, alpha = 1) {
  if (alpha <= 0) return;
  c.save();
  c.globalAlpha *= clamp(alpha);
  fn();
  c.restore();
}

// General shapes use the same device coordinates as the 1080p stage.
function box(x, y, w, h, fill, r = 0, edge = null, width = 1) {
  c.beginPath();
  c.roundRect(x, y, w, h, r);
  if (fill) { c.fillStyle = fill; c.fill(); }
  if (edge) { c.strokeStyle = edge; c.lineWidth = width; c.stroke(); }
}

// Color stops are evenly spaced unless explicitly positioned.
function gradient(g, ...colors) {
  colors.forEach((v, i) => Array.isArray(v) ? g.addColorStop(...v) : g.addColorStop(i / (colors.length - 1), v));
  return g;
}

// Paint an elliptical pool of light without blurring small UI text.
function glow(x, y, w, h, color, angle = 0) {
  layer(() => {
    c.translate(x, y);
    c.rotate(angle);
    c.scale(w, h);
    box(-1, -1, 2, 2, gradient(c.createRadialGradient(0, 0, 0, 0, 0, 1), color, color.slice(0, 7) + '00'));
  });
}

// Draw on a shared baseline. Returning the advance makes colored runs align.
function type(str, x, y, size, color = frost, weight = 600, tracking = 0, face = sans, align = 'left') {
  c.font = weight + ' ' + size + 'px ' + face;
  c.letterSpacing = tracking + 'px';
  c.fillStyle = color;
  c.textAlign = align;
  c.fillText(str, x, y);
  return c.measureText(str).width;
}

// A signal trace echoes the engraving on the 3D connector.
function signal(x, y, scale = 1, color = mint) {
  layer(() => {
    c.translate(x, y); c.scale(scale, scale);
    c.strokeStyle = color; c.lineWidth = 5; c.lineJoin = c.lineCap = 'round';
    c.beginPath();
    for (const [u, v] of [[0,0],[17,0],[25,-15],[38,25],[52,-27],[64,11],[71,0],[89,0]]) c.lineTo(u,v);
    c.stroke();
  });
}

// Moving strands have fixed phases so renders can seek to any frame.
function strands(t, count, y, tilt, amplitude, color, spread, speed = .15) {
  layer(() => {
    c.translate(960, y);
    c.rotate(tilt);
    c.globalCompositeOperation = 'lighter';
    for (let j = 0; j < count; j++) {
      const phase = j / count;
      const offset = random(j) * .2 + phase;
      const p = fract(random(j * 8) + speed * t) * 3100 - 1550;
      const g = c.createLinearGradient(p - 780, 0, p + 90, 0);
      gradient(g, color + '05', color + '12', [.94, color + (j % 8 === 0 ? 'ba' : '59')], color + '09');
      c.beginPath();
      for (let x = -1440; x <= 1440; x += 20) {
        const f = x / 520;
        const v = sin(f + t * .55 - offset * 1.5) + .28 * sin(1.8 * f + offset * 2 - t * .7);
        c.lineTo(x, amplitude * v + spread * (offset - .55));
      }
      c.strokeStyle = g;
      c.lineWidth = j % 8 === 0 ? 2.1 : .9;
      c.stroke();
    }
  });
}

// A small parallax field keeps the dark areas of the composition alive.
function space(t, brightness = 1) {
  box(0, 0, W, H, '#030911');
  layer(() => {
    glow(1420 + 80 * sin(t), 520, 1080, 870, '#113656');
    glow(1270, 260, 720, 490, '#197c837a', -.42);
    glow(1840, 570, 770, 480, '#5732d360', -.65);
    glow(440, 1060, 880, 440, '#04597956', -.28);
    for (let i = 0; i < 420; i++) {
      const v = random(i + 32);
      const x = fract(random(i) + t * (.004 + .014 * v)) * W;
      const y = fract(random(i * 9) - t * .013 * v) * H;
      const r = .5 + 1.9 * v ** 6;
      layer(() => box(x, y, r, r, '#a4eeff'), (.3 + .24 * sin(i + 3 * t)) * v);
    }
  }, brightness);
}

// The poster is already fully composed at t=0. Rack the camera into the contacts on beat seven.
function intro(t) {
  const push = slide(t, 2.75, 3.91);
  space(t);
  strands(t + 1.4, 70, 884, -.27, 127, '#24ffe1', 155, .21);
  strands(t + 3.4, 40, 925, -.25, 84, '#826eff', 153);
  glow(1450, 500, 740, 390, '#0edbcb52', -.5);
  box(0, 0, 1100, H, gradient(c.createLinearGradient(0, 0, 1100, 0), '#0309119e', '#03091100'));
  const orbit = sin(t * 1.5);
  const image = renderPlug(1334 - t * 10 - 344 * push, 604 + 20 * sin(t * 2) - 80 * push,
    11.65 - .34 * t - 8.1 * push, (.50 - .10 * orbit) * (1 - push),
    (-.51 - .12 * orbit) * (1 - push), (.18 + .12 * orbit) * (1 - push));
  c.drawImage(image, 0, 0);
  layer(() => {
    c.globalCompositeOperation = 'screen';
    c.filter = 'blur(19px)';
    c.drawImage(image, 0, 0);
  }, .22);
  layer(() => {
    c.translate(124 - 560 * push, 0);
    signal(7, 352, 1.08);
    type('SERIAL   /   WINDOWS', 134, 362, 28, mint, 500, 4, mono);
    const sheen = gradient(c.createLinearGradient(10, 390, 645, 630), '#ffffff', '#e9f8ff', '#75ffe6');
    type('SeriTerm', -7, 566, 181, sheen, 700, -6);
    type('串口调试助手', 6, 665, 62, frost, 600, 8);
    type('WINUI 3     /     v1.3.1', 10, 748, 26, soft, 500, 3, mono);
  }, 1 - push * 2);
}

// Source material is captured from the WinUI 3 visual tree at 1280 × 800.
const shots = {};
await Promise.all(['dark','boot','search','search2','light','hex','timed','mcp','settings'].map(async key => {
  const image = new Image();
  image.src = './shots/' + key + '.png';
  await image.decode();
  shots[key] = image;
}));

// Project a crop of the application onto the stage, with level borders at any zoom.
function frame(key, sx, sy, w, h, x, y, scale, draw, radius = 26) {
  const width = w * scale, height = h * scale;
  layer(() => {
    c.shadowColor = '#000a'; c.shadowBlur = 60; c.shadowOffsetY = 24;
    box(x, y, width, height, '#0b1119', radius);
  });
  layer(() => {
    box(x, y, width, height, null, radius);
    c.clip();
    c.translate(x, y);
    c.scale(scale, scale);
    c.translate(-sx, -sy);
    c.imageSmoothingQuality = 'high';
    c.drawImage(shots[key], 0, 0);
    draw?.();
  });
  box(x, y, width, height, null, radius, '#dfffff48', 1.6);
}

// Follow a log burst from the first status line through to the last visible frame.
function stream(elapsed) {
  const rows = Math.min(34, 1 + Math.floor(Math.max(0, elapsed) * 10));
  const top = 45, rowHeight = 20, width = 952;
  const scroll = Math.max(rows - 32, 0);
  const first = Math.max(0, 2 - scroll);
  box(294, top + 3, width, 635, '#161616');
  if (first) c.drawImage(shots.boot, 294, top + scroll * rowHeight, width, Math.min(first, rows) * rowHeight,
    294, top, width, Math.min(first, rows) * rowHeight);
  if (rows > 2) {
    const height = (rows - 2) * rowHeight;
    c.drawImage(shots.dark, 294, top, width, height, 294, top + first * rowHeight, width, height);
  }
}

// Pulse the original action target without covering its label.
function ring(x, y, age, size = 65, color = mint) {
  const u = ramp(age, 0, .68);
  if (u <= 0 || u === 1) return;
  layer(() => {
    const r = size * pop(u);
    box(x - r, y - r, 2 * r, 2 * r, color + '1a', r, color, 2);
  }, (1 - u) ** 1.5);
}

// Small editorial header, kept clear of the video controls.
function heading(index, label, t, accent = mint) {
  const k = enter(t, 0, .5);
  layer(() => {
    signal(106, 102, .7, accent);
    type('0' + index + '    /    ' + label, 202, 112, 29, accent, 500, 3, mono);
  }, k);
}

// Wipe each headline up from a fixed baseline, one row at a time.
function headline(str, x, y, size, t, color = frost) {
  const k = enter(t);
  layer(() => {
    box(x - 8, y - size * 1.13, W, size * 1.32, null);
    c.clip();
    type(str, x, y + (1 - k) * size * 1.23, size, color, 700, -2);
  }, k);
}

// Match the live connection close-up to a full-width shot of its scrolling log.
function connect(t) {
  const pan = slide(t, 1.98, 2.85);
  const drift = 1 - enter(t, 0, .85);
  space(t + 4);
  strands(t, 44, 963, -.12, 56, '#3beace', 127);
  glow(945, 268, 670, 620, '#0fa59347');
  layer(() => {
    c.translate(-780 * pan, 0);
    heading(1, 'SERIAL', t);
    headline('连接串口', 99, 433, 108, t - .05);
    headline('实时收发', 99, 565, 108, t - .22, mint);
    type('COM5   /   115200 bps', 108, 678, 36, soft, 500, 0, mono);
  }, 1 - pan);
  const zoom = mix(1.30 + .025 * t, 1.82 + .035 * (t - 2.8), pan);
  const follow = ramp(t, 2.83, 5.52);
  const x = mix(730 + 500 * drift - 14 * t, 110 - 295 * zoom, pan);
  const y = mix(146 + 80 * drift - 19 * t, 186 - (47 + 236 * follow) * zoom, pan);
  layer(() => {
    c.translate(x, y);
    c.rotate(-.045 * (1 - pan) - drift * .08);
    frame('dark', 0, 0, 1280, 800, 0, 0, zoom, () => {
      stream(t - .49);
      ring(120, 235, t - .40, 90);
    });
  });
  layer(() => {
    box(0, 0, W, H, gradient(c.createLinearGradient(0, 0, 0, H),
      '#020712ff', [.20, '#020712d8'], [.48, '#02071200'], [.68, '#02071200'], '#020712ff'));
    type('实时日志', 106, 127, 58);
    type('RX    /    10 Hz', 1810, 123, 32, mint, 500, 1, mono, 'right');
    const cycle = fract(t * 2);
    for (let i = 0; i < 146; i++) {
      const h = 4 + 56 * Math.exp(-((i - 10 - cycle * 126) ** 2) / 23) + random(i) * 12;
      box(109 + i * 11.65, 960 - h / 2, 4, h, mint, 2);
    }
  }, pan);
}

// A short typographic cut connects the device warning to the search keyword.
function warning(t) {
  const k = enter(t, 0, .4);
  const out = slide(t, .96, 1.33);
  box(0, 0, W, H, '#ffb954');
  layer(() => {
    c.translate(960, 550 - 1250 * out);
    c.scale(1.05 + (1 - k) * .9 + .05 * t, 1.05 + (1 - k) * .9 + .05 * t);
    for (let i = -2; i <= 2; i++) {
      const sign = Math.sign(i);
      type('TIMEOUT', sign * (210 - 135 * t), 100 + 264 * i, 323, i === 0 ? '#120d0b' : '#15100a1e',
        800, -12, sans, 'center');
    }
  });
}

// Move the lens from the real search field to its first two highlighted results.
function find(t) {
  if (t < 1.24) { warning(t); return; }
  const u = t - 1.24;
  const fly = slide(u, 1.28, 2.01);
  const next = slide(u, 3.03, 3.55);
  const sc = mix(2.77 + .04 * u, 2.98 + .06 * next, fly);
  const x = mix(752, 94, fly) + (1 - enter(u)) * 336;
  const y = 248 + (1 - fly) * 156;
  const sx = mix(875, 435, fly);
  const sy = mix(55, 105 + 200 * next, fly);
  space(t + 10);
  glow(1603, 536, 1050, 720, '#b879381c');
  strands(t, 32, 973, .10, 61, '#ff9a3e', 82);
  heading(2, 'SEARCH', u, gold);
  layer(() => {
    c.translate(-500 * fly, 0);
    headline('查找异常', 99, 532, 110, u, frost);
    type('Ctrl + F', 105, 651, 64, gold, 600, 0, mono);
  }, 1 - fly);
  const key = next > .4 ? 'search2' : 'search';
  layer(() => {
    c.translate(x + sc * (1280 - sx) / 2, y);
    c.rotate(.032 * (1 - fly));
    const cropW = mix(370, 1728 / sc, fly);
    frame(key, sx, sy, cropW, mix(102, 220, fly), -sc * (1280 - sx) / 2, 0, sc, () => {
      // Let the floating search panel slide away before reframing the matching lines.
      layer(() => c.drawImage(shots.dark, 867, 47, 390, 125, 867, 47, 390, 125), fly);
      layer(() => {
        box(sx, sy, cropW, 220, gradient(c.createLinearGradient(0, sy, 0, sy + 220),
          '#040912e6', [.39, '#04091268'], [.46, '#04091200'], [.54, '#04091200'], [.61, '#04091268'], '#040912e6'));
      }, fly);
      ring(1214, 127, u - 1.09, 42, gold);
      const pos = next > .4 ? 415 : 215;
      const focus = enter(u, 1.77, .46);
      layer(() => {
        box(460, pos - 13, 519, 26, '#ffbe5312', 5, gold, .9);
        ring(572, pos, u - (next > .4 ? 3.4 : 1.84), 60, gold);
      }, focus);
    }, 36);
  });
  layer(() => {
    type('逐条定位', 103, 202, 58);
    type((next > .4 ? '02' : '01') + '   /   03', 1810, 193, 42, gold, 600, 2, mono, 'right');
  }, fly);
}

// Resolve the rolling hex digits to the exact bytes in the send box.
function bytes(t) {
  const packet = ['01','03','00','00','00','0A','C5','CD'];
  const compress = slide(t, 1.18, 1.95);
  for (let i = 0; i < packet.length; i++) {
    const k = enter(t, i * .065, .54);
    const x = mix(204 + i * 216, 164 + i * 46.8, compress);
    const y = mix(626, 594, compress) - (1 - k) * 128;
    const code = k > .93 ? packet[i] : Math.floor(random(i + Math.floor(t * 24)) * 256).toString(16).toUpperCase().padStart(2, '0');
    type(code, x, y, mix(148, 26, compress), i < 2 ? mint : i < 6 ? frost : gold, 600, 0, mono, 'center');
    layer(() => {
      box(x - 83, 681, 166, 3, i < 2 ? mint : i < 6 ? frost : gold);
      type('0' + i, x, 737, 24, soft, 400, 2, mono, 'center');
    }, k * (1 - compress));
  }
}

// Match-cut the bytes to the real editor and follow the half-second Tx/Rx cadence.
function transmit(t) {
  space(16 + t);
  glow(641, 416, 900, 650, '#1367a14a');
  strands(t, 46, 1005, -.11, 82, '#46daff', 122);
  const send = t >= 2.97;
  const reveal = slide(t, 1.28, 1.90);
  const track = slide(t, 3.73, 4.36);
  heading(3, 'HEX', t);
  headline('定时发送', 98, 316 - track * 51, 112 - track * 28, t - .05);
  layer(() => {
    type('0.5', 1649, 309 - 61 * track, 105, mint, 650, -3, sans, 'right');
    type('秒', 1671, 307 - 61 * track, 52, soft);
  }, reveal);
  if (t < 1.95) layer(() => bytes(t), 1 - slide(t, 1.63, 1.95));
  const y = 488 + 208 * (1 - reveal) + 775 * track;
  layer(() => {
    const k = 1.74;
    frame(send ? 'timed' : 'hex', 288, send ? 654 : 697, 980, send ? 100 : 57, 106, y, k, () => {
      ring(1016, send ? 684 : 725, t - 2.71, 69);
    }, 28);
    const px = 1374;
    const phase = fract(2 * (t - 2.97));
    for (let j = 0; j < 4; j++) {
      const x = 108 + j * 426;
      box(x, 810, 404, 6, '#a3c5df2e', 3);
      box(x, 810, 404 * clamp((t - 1.81) * 2 - j), 6, mint, 3);
    }
    if (send) glow(px, y + 50, 208, 124, '#34ffdb36');
    else type('TX', 109, 788, 28, mint, 500, 3, mono);
    if (send) ring(px, y + 50, phase / 2, 67);
  }, reveal);
  if (track) {
    const bursts = Math.floor((t - 3.73) * 2);
    const top = 310 - (1 - track) * 610;
    frame('timed', 290, 84 + bursts * 40, 960, 320, 96, top, 1.8);
    layer(() => {
      const v = fract((t - 3.73) * 2);
      const bar = gradient(c.createLinearGradient(96, 0, 1824, 0), '#24ffdf19', '#24ffdf00');
      box(96, top, 1728, 72, bar);
      box(96, top, 5, 72, mint);
      ring(392, top + 18, v / 2, 53, gold);
    }, track);
  }
}

// Suggest a client-side prompt and its reply alongside the app's read-only MCP panel.
function mcp(t) {
  space(t + 22);
  glow(495, 388, 868, 839, '#4c48bb48');
  strands(t + 8, 45, 905, -.25, 126, '#7965fb', 90);
  heading(4, 'MCP', t);
  headline('让 AI 读懂串口日志', 98, 280, 99, t);
  const k = enter(t, .12, .8);
  const x = 100 - 678 * (1 - k);
  const y = 372 + sin(t) * 8;
  frame('mcp', 10, 517, 270, 238, x, y, 2.28, () => ring(34, 590, t - .66, 47));
  const connected = enter(t, .78, .6);
  layer(() => {
    for (let i = 0; i < 3; i++) {
      const n = fract(t * 1.6 - i * .21);
      const px = 739 + 114 * n;
      glow(px, 642, 41, 36, '#58ffe040');
      box(px, 637, 11, 11, mint, 6);
    }
  }, connected);
  layer(() => {
    c.translate(892 + 190 * (1 - connected), 399);
    type('AI 客户端   /   调用示例', 0, 0, 31, '#c2b8ff', 500, 3);
    type('等到超时，告诉我设备地址。', 0, 99, 53, frost, 600);
    const tool = 'serial_wait_for_pattern';
    type(tool.slice(0, Math.floor(28 * clamp((t - 1.18) / .76))), 0, 202, 41, mint, 500, 0, mono);
    layer(() => {
      type('{ "pattern": "TIMEOUT", "context": 2 }', 0, 260, 34, soft, 400, 0, mono);
    }, enter(t, 1.89, .5));
    const result = enter(t, 2.98, .55);
    layer(() => {
      box(0, 334, 5, 147, gold, 2);
      type('Rx   TIMEOUT   I2C1   0x48   100 ms', 35, 370, 35, gold, 500, 0, mono);
      type('超时设备地址为 0x48。', 32, 465, 54, frost);
    }, result);
    if (!result && t > 2.12) type('等待设备' + '.'.repeat(1 + Math.floor(t * 6) % 3), 0, 380, 38, soft);
  }, connected);
}

// A diagonal comparison wipe preserves every UI landmark across both real themes.
function themes(t) {
  const pull = slide(t, .78, 1.55);
  const wipe = slide(t, 1.65, 3.04);
  const leave = slide(t, 3.48, 4.17);
  const z = mix(1.86, 1.06, pull) - .11 * leave;
  const x = mix(-744, 960 - 640 * z, pull), y = mix(-575, 123, pull) + 882 * leave;
  space(28 + t);
  glow(1350, 455, 875, 702, '#3a389981');
  frame('dark', 0, 0, 1280, 800, x, y, z, () => {
    layer(() => c.drawImage(shots.settings, 0, 0), 1 - pull);
  });
  layer(() => {
    box(0, 0, 1020, H, gradient(c.createLinearGradient(0, 0, 1020, 0), '#030911', '#030911ef', '#03091100'));
    headline('深色', 105, 491, 118, t);
    headline('或浅色', 105, 634, 118, t - .09, mint);
  }, 1 - pull);
  if (wipe === 0) return;
  const line = 2250 - 2700 * wipe;
  layer(() => {
    c.beginPath();
    c.moveTo(line + 226, 0); c.lineTo(W, 0); c.lineTo(W, H); c.lineTo(line - 226, H);
    c.clip();
    box(0, 0, W, H, gradient(c.createLinearGradient(0,0,W,H), '#e8fff8', '#b1dadc', '#8cbeed'));
    frame('light', 0, 0, 1280, 800, x, y, z);
  });
  glow(line, 540, 1540, 34, '#e2fffbce', -1.174);
}

// Close on the same hardware from another angle, leaving the repository legible.
function outro(t) {
  space(t + 32);
  strands(t, 59, 932, -.17, 119, '#4aeabf', 153);
  strands(t + 1.3, 42, 954, -.23, 84, '#695aff', 97);
  const k = enter(t, 0, 1.18);
  const image = renderPlug(504 - 824 * (1 - k), 565 + 18 * sin(t * 1.3),
    12.5 - .25 * t, .40 + .09 * sin(t), .52 + .14 * cos(t), -.18 - .066 * cos(t));
  c.drawImage(image, 0, 0);
  layer(() => {
    c.translate(1032, 0);
    signal(3, 342, .9);
    type('v1.3.1', 111, 352, 34, mint, 500, 2, mono);
    type('SeriTerm', -6, 543, 169, frost, 700, -6);
    type('开源的 Windows 串口调试助手', 0, 632, 47, soft);
    type('github.com/newMalloc/SeriTerm', 1, 746, 38, mint, 500, 0, mono);
  }, enter(t, .12, .85));
}

// A light sweep bridges the lens push and the cut from light mode back to the brand.
function flare(t, duration) {
  if (Math.abs(t) >= duration) return;
  const p = t / duration;
  layer(() => {
    c.globalCompositeOperation = 'screen';
    glow(960 + p * 740, 536, 1980, 1220, '#a4fff2');
    glow(960 + p * 740, 536, 1770, 108, '#f3fffd', -.11);
    glow(960 + p * 740, 536, 620, 580, '#ffffff');
  }, (1 - Math.abs(p)) ** 2);
}

// Staggered strips accelerate the cut without changing the timing of the adjacent scenes.
function shutter(t, color) {
  if (Math.abs(t) > .26) return;
  for (let i = 0; i < 9; i++) {
    const u = (t + .26 - .012 * i) / .44;
    const a = slide(u, 0, .45), b = slide(u, .48, 1);
    if (a > b) box((i % 2 ? b : 1 - a) * W, 120 * i, W * (a - b), 121, color);
  }
}

// Each scene is keyed in seconds against the 120 BPM score, independent of frame rate.
const scenes = [[0,intro], [4,connect], [10,find], [16,transmit], [22,mcp], [28,themes], [32,outro]];
window.seek = ms => {
  const t = ms / 1000;
  const [start, render] = scenes.findLast(([s]) => t >= s);
  layer(() => render(t - start));
  flare(t - 4, .35);
  shutter(t - 10, '#ffb954');
  shutter(t - 16, '#71fee2');
  flare(t - 22, .23);
  shutter(t - 28, '#111829');
  flare(t - 32, .43);
};
window.__ready = true;
