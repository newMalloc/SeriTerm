// SeriTerm 片头曲。120 BPM，4/4 拍，共 18 小节。乐器和转场音效均在本地合成。
// 用法：node music.mjs [输出路径 | --stdout]，默认输出到本脚本旁的 out/music.wav。
import fs from 'node:fs';
import path from 'node:path';

const SR = 48000;
const BAR = 2;             // 每小节的秒数
const STEP = BAR / 16;     // 十六分音符
const TAU = Math.PI * 2;
const { sin, exp, min, tanh } = Math;

// 低音和上声部用 MIDI 音高表示，同一和弦在不同段落可有不同的转位。
const Dmaj9 = [38, [50, 57, 61, 64, 66]];
const A69   = [33, [52, 57, 61, 66, 71]];
const Bm9   = [35, [50, 54, 57, 61, 66]];
const Gmaj9 = [31, [50, 54, 57, 59, 62]];
const Em9   = [28, [52, 55, 59, 62, 66]];
const Fsm7  = [30, [52, 57, 61, 66]];
const DFs   = [30, Dmaj9[1]];
const A9sus = [33, [52, 57, 62, 67, 71]];
const score = [
  Dmaj9, A69,         //  0 s   品牌动机
  Bm9, Gmaj9, Dmaj9,  //  4 s   收发
  Em9, Fsm7, Gmaj9,   // 10 s   搜索
  Bm9, A69, Gmaj9,    // 16 s   HEX
  Em9, DFs, Gmaj9,    // 22 s   MCP
  A9sus, A69,         // 28 s   主题切换
  Dmaj9, null,        // 32 s   回到片头，留出混响尾音
];

const duration = BAR * score.length;
const N = SR * duration;
const band = [new Float32Array(N), new Float32Array(N)];
const drums = [new Float32Array(N), new Float32Array(N)];
const send = new Float32Array(N);
const duck = new Float32Array(N).fill(1);

// 固定噪声种子，使独立生成和管道混流的声音相同。
let seed = 131;
function noise() {
  seed = (Math.imul(1664525, seed) + 1013904223) >>> 0;
  return seed / 2147483648 - 1;
}

// 将单声道声源按声像送到立体声总线，末尾短淡出避免截断爆音。
function play(start, length, level, pan, room, sample, bus = band) {
  const first = Math.round(SR * start);
  const end = min(first + Math.round(SR * length), N);
  const left = Math.sqrt(1 - pan), right = Math.sqrt(1 + pan);
  for (let i = first; i < end; i++) {
    const v = level * min(1, (i - first) / 40, (end - i) / 300) * sample((i - first) / SR);
    bus[0][i] += left * v;
    bus[1][i] += right * v;
    send[i] += room * v;
  }
}

// MIDI 音高转为每秒相位增量。
function omega(note) {
  return TAU * 440 * 2 ** ((note - 69) / 12);
}

// 微失谐的两层和声，音头保留电钢琴的短促泛音，左右交错展开。
function chord(time, notes, length, level) {
  notes.forEach((note, index) => {
    const w = omega(note);
    const pan = [-0.66, 0.78, -0.83, 0.67, -0.4][index];
    const phase = noise() * Math.PI;
    const start = time + index * 0.008;
    const env = t => (1 - exp(-120 * t)) * (0.53 + 0.47 * exp(-3 * t))
      * min(1, (length - t) / min(0.54, length));
    play(start, length, level, pan, 0.27, t => {
      const p = w * t;
      return env(t) * (sin(p + 0.4 * exp(-5 * t) * sin(2 * p)) + 0.21 * sin(2 * p)
        + 0.14 * exp(-6 * t) * sin(5.02 * p));
    });
    play(start, length, 0.62 * level, -pan, 0.32, t => {
      const p = w * 1.003 * t + phase;
      return env(t) * (sin(p) + 0.18 * sin(3 * p));
    });
  });
}

// 玻璃质感的拨弦。左右声道交替回应，回声只保留音头。
function pluck(time, note, level, pan, sustain = 0.27) {
  const w = omega(note);
  for (const [delay, gain, side] of [[0, 1, pan], [0.375, 0.24, -0.85], [0.75, 0.12, 0.81]]) {
    play(time + delay, sustain * 5, level * gain, side, 0.43, t => {
      const p = w * t;
      const bite = exp(-17 * t);
      return (1 - exp(-340 * t)) * exp(-t / sustain) *
        (sin(p + 0.82 * bite * sin(2.002 * p)) + 0.34 * sin(2.006 * p)
          + 0.13 * sin(3.01 * p) + 0.13 * bite * sin(5.1 * p));
    });
  }
}

// 饱和低音加一层八度泛音，在小扬声器上保留低音节奏。
function bass(time, note, length, level) {
  const w = omega(note);
  play(time, length, level, 0, 0, t => {
    const p = w * t + 0.18 * (1 - exp(-40 * t));
    const body = sin(p) + 0.39 * sin(2 * p) + 0.24 * sin(3 * p) + 0.1 * sin(4 * p);
    return tanh(body * (1.3 + exp(-14 * t))) * min(1, t / 0.011, (length - t) / 0.058) * exp(-1.17 * t);
  });
}

// 低频下滑的底鼓。起音前 5 毫秒压低和声和贝斯，随后平滑释放。
function kick(time, level) {
  play(time, 0.45, level, 0, 0, t => {
    const p = TAU * (46 * t + 3.9 * (1 - exp(-29 * t)) + 1.4 * (1 - exp(-390 * t)));
    return tanh(1.65 * sin(p)) * exp(-12 * t) + 0.18 * noise() * exp(-440 * t);
  }, drums);
  const start = Math.round(time * SR);
  for (let i = Math.max(0, start - SR * 0.005); i < min(N, start + SR * 0.45); i++) {
    const t = (i - start) / SR;
    duck[i] = min(duck[i], 1 - level * (t < 0 ? 1 + t / 0.005 : exp(-12 * t)));
  }
}

// 带通噪声。三连短脉冲合成拍手，单脉冲用作踩镲。
function percussion(time, level, pan, clap = false, tail = 0.025) {
  let high = 0, low = 0, smooth = 0;
  play(time, 5 * tail, level, pan, clap ? 0.17 : 0.04, t => {
    const n = noise();
    high += (clap ? 0.49 : 0.8) * (n - high);
    low += (clap ? 0.11 : 0.44) * (n - low);
    smooth += (clap ? 0.46 : 0.68) * (high - low - smooth);
    const burst = clap && t < 0.024 ? exp(-180 * (t % 0.008)) : 0;
    return 1.46 * smooth * (burst + exp(-t / tail));
  }, drums);
}

// 数据脉冲在声场里从左往右散开，每组都有不同的停顿。
function packet(time, notes) {
  notes.forEach((note, i) => {
    const w = omega(note);
    play(time + [0, 0.0625, 0.09375, 0.25, 0.3125][i], 0.06, 0.04, -0.75 + 0.37 * i, 0.45,
      t => (sin(w * t) + 0.35 * noise()) * exp(-123 * t));
  });
}

// 每次剪辑前扫入气流声，在落点收束到短促冲击。
function sweep(cut, rise, level) {
  for (const pan of [-0.73, 0.73]) {
    let high = 0, low = 0;
    play(cut - rise, rise + 0.7, level, pan, 0.24, t => {
      const env = t < rise ? (t / rise) ** 2 : exp(-7 * (t - rise));
      const n = noise();
      high += (0.08 + 0.46 * env) * (n - high);
      low += (0.01 + 0.12 * env) * (n - low);
      return env * (high - low);
    });
  }
}

// 节奏组。奇数十六分音符后移一点，主要画面切点仍由正拍强调。
function groove(bar, root, notes) {
  const t = BAR * bar;
  const off = step => t + STEP * step + (step % 2 ? 0.011 : 0);
  const busy = bar >= 8 && bar <= 13;
  const fill = [4, 7, 10, 13, 15].includes(bar);
  const kicks = busy ? [0, 3, 6, 8, 11] : bar % 2 ? [0, 6, 10] : [0, 3, 8, 10];
  for (const step of kicks) kick(off(step), step % 4 ? 0.41 : 0.56);
  for (const step of [4, 12]) {
    percussion(off(step), 0.23, -0.47, true, 0.057);
    percussion(off(step) + 0.009, 0.19, 0.58, true, 0.042);
    play(off(step), 0.11, 0.105, 0, 0.12, s => sin(TAU * 194 * s) * exp(-38 * s), drums);
  }
  for (let i = 0; i < 16; i++) {
    if (i % 2 && !busy && !fill) continue;
    const level = [0.064, 0.039, 0.132, 0.043][i % 4];
    percussion(off(i), level, i % 2 ? -0.38 : 0.32, false, i === 6 ? 0.062 : 0.019);
  }
  const pattern = busy ? [[0, 3], [3, 2], [6, 1], [8, 3], [11, 2], [14, 1]]
    : [[0, 5], [6, 2], [8, 4], [12, 2], [15, 1]];
  for (const [step, length] of pattern) {
    if (fill && step >= 12) break;
    const octave = [6, 14].includes(step);
    bass(off(step), root + (octave ? 12 : 0), length * STEP, octave ? 0.13 : 0.21);
  }
  if (busy) {
    for (const step of [3, 7, 10]) chord(off(step), notes.slice(1), 0.18, 0.052);
  }
}

// 片头、搜索停顿、MCP 切入与尾声分别留白，避免每小节重复同一节奏。
score.forEach((key, bar) => {
  if (!key) return;
  const [root, notes] = key;
  const t = BAR * bar;
  const sparse = [0, 1, 5, 11, 16].includes(bar);
  chord(t, notes, bar === 16 ? 3.28 : 2.24, sparse ? 0.073 : 0.061);
  if (!sparse) {
    groove(bar, root, notes);
    return;
  }
  kick(t, 0.55);
  bass(t, root, bar === 16 ? 2.38 : 1.12, 0.21);
  if (bar === 16) return;
  if (bar > 0) {
    kick(t + 1.25, 0.38);
    bass(t + 1.25, root, 0.38, 0.165);
    for (const step of [8, 10, 12, 13, 14, 15]) percussion(t + STEP * step, 0.096, -0.34);
  }
});

// 主旋律。首尾四音呼应，中段在新和声上缩短、移位和变奏。
// 每项依次是小节内的十六分音符位置、MIDI 音高、力度、衰减时间（秒）。
const motifs = [
  [[0, 78, 1, 0.42], [3, 76], [6, 69], [8, 74, 1, 0.45]],
  [[2, 73], [6, 71], [10, 69]],
  [[0, 66], [3, 69], [6, 73], [10, 74, 1]],
  [[2, 71], [7, 69], [10, 66]],
  [[0, 69], [3, 73], [6, 76], [8, 78, 1]],
  [[0, 76, 0.8, 0.6], [10, 71]],
  [[3, 69], [6, 73], [10, 76]],
  [[0, 74], [3, 71], [6, 69], [10, 66]],
  [[0, 66], [3, 69], [6, 73], [10, 74, 1], [14, 73, 0.53]],
  [[2, 71], [6, 69], [11, 64]],
  [[0, 66], [3, 69], [6, 71], [8, 74, 1]],
  [[0, 76, 0.87, 0.52], [8, 71]],
  [[0, 78], [3, 76], [6, 69], [8, 74, 1]],
  [[2, 71], [6, 74], [10, 78]],
  [[0, 76, 1], [6, 74], [10, 71]],
  [[0, 73], [3, 76], [6, 81], [10, 76]],
  [[0, 78, 1, 0.46], [3, 76], [6, 69], [8, 74, 1, 0.63]],
];
motifs.forEach((phrase, bar) => {
  phrase.forEach(([step, note, strength = 0.78, sustain], i) => {
    pluck(BAR * bar + STEP * step, note, strength * 0.14, i % 2 ? 0.25 : -0.14, sustain);
  });
});
for (const t of [2.625, 5.375, 11, 17.5, 20.75, 22.5, 26.75, 29.5]) {
  packet(t, [81, 88, 90, 85, 81]);
}
for (const cut of [4, 10, 16, 22, 28, 32]) sweep(cut, cut % 4 ? 0.47 : 0.94, 0.115);

// 八条互质长度的反馈延时线，高频先衰减，尾音在左右声道间扩散。
function reverb() {
  const taps = [1559, 1613, 1747, 1913, 2017, 2089, 2203, 2381];
  const lines = taps.map(n => new Float32Array(n));
  const state = new Float64Array(taps.length);
  for (let i = 0; i < N; i++) {
    let sum = 0;
    for (let k = 0; k < taps.length; k++) {
      const line = lines[k];
      state[k] += 0.39 * (line[i % line.length] - state[k]);
      sum += state[k];
      band[k % 2][i] += state[k] * 0.26;
    }
    for (let k = 0; k < taps.length; k++) {
      const line = lines[k];
      line[i % line.length] = send[i] + 0.81 * (sum / 4 - state[k]);
    }
  }
}
reverb();

// 总线滤去次声，保留鼓点动态，留出 AAC 编码余量。最后一秒平滑收尾。
function master() {
  for (const [channel, mix] of band.entries()) {
    let dc = 0;
    for (let i = 0; i < N; i++) {
      const v = mix[i] * duck[i] + drums[channel][i];
      dc += 0.0026 * (v - dc);
      mix[i] = 0.89 * tanh(1.29 * (v - dc)) * min(1, (N - i) / SR);
    }
  }
}
master();

/* ---------- 写 16bit PCM WAV ---------- */
const bytes = 44 + N * 4;
const buf = Buffer.alloc(bytes);
buf.write('RIFF', 0); buf.writeUInt32LE(bytes - 8, 4); buf.write('WAVE', 8);
buf.write('fmt ', 12); buf.writeUInt32LE(16, 16); buf.writeUInt16LE(1, 20); buf.writeUInt16LE(2, 22);
buf.writeUInt32LE(SR, 24); buf.writeUInt32LE(SR * 4, 28); buf.writeUInt16LE(4, 32); buf.writeUInt16LE(16, 34);
buf.write('data', 36); buf.writeUInt32LE(N * 4, 40);
for (let i = 0; i < N; i++) {
  const l = Math.max(-1, Math.min(1, band[0][i])), r = Math.max(-1, Math.min(1, band[1][i]));
  buf.writeInt16LE((l * 32767) | 0, 44 + i * 4);
  buf.writeInt16LE((r * 32767) | 0, 46 + i * 4);
}

const target = process.argv[2] ?? path.join(import.meta.dirname, 'out', 'music.wav');
if (target === '--stdout') {
  process.stdout.write(buf);
} else {
  const out = path.resolve(target);
  fs.mkdirSync(path.dirname(out), { recursive: true });
  fs.writeFileSync(out, buf);
  console.log(`生成 ${out}：${duration.toFixed(2)} 秒，${(bytes / 1048576).toFixed(1)} MB`);
}
