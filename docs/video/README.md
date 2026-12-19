# SeriTerm v1.3.1 宣传片

[GitHub 首页播放器](https://github.com/newMalloc/SeriTerm#演示) · [网页版](https://newmalloc.github.io/SeriTerm/video/) · [下载 1080p 原片](https://github.com/newMalloc/SeriTerm/releases/download/v1.3.1/SeriTerm-1.3.1-intro-1080p.mp4)

全片 36 秒，1920 × 1080，60 帧/秒。工作台来自 Windows 上的 WinUI 3 界面，串口数据和 AI 客户端对话为模拟示例。接头是宣传片的三维模型，光轨、取景、日志滚动、指示圈和搜索特写是后期效果。

| 时间 | 镜头 |
| --- | --- |
| 00–04 秒 | 九针串口接头与 SeriTerm 标题 |
| 04–10 秒 | COM5 以 115200 波特率接收传感器数据 |
| 10–16 秒 | 用 Ctrl+F 逐条查找 TIMEOUT |
| 16–22 秒 | 以 0.5 秒为间隔定时发送 HEX 指令 |
| 22–28 秒 | AI 客户端通过 MCP 等待超时并读取设备地址 |
| 28–32 秒 | 同一组数据在深色和浅色主题下的对比 |
| 32–36 秒 | 项目名称与仓库地址 |

## 重新出片

在 `docs/video` 下执行。需要 Windows、Edge、Node.js 22.18 或更高版本、pnpm 和 PowerShell 7.4 或更高版本。使用系统字体 Segoe UI、Noto Sans SC 和 Cascadia Mono。

```powershell
pnpm install
node snap.mjs 0 5 12 14 18.5 26 30.3 34
node capture.mjs
pwsh -File build.ps1
pwsh -File build.ps1 -Preview
```

- `connector.mjs` 用 Three.js 构建接头和棚灯。`film.mjs` 将模型、`shots/` 中的界面和动效合成到 Canvas。`stage.mjs` 在无头 Edge 中加载本地素材。
- `snap.mjs` 按秒抽取预览图。`capture.mjs` 默认输出 2160 帧到 `frames/`，例如 `node capture.mjs 10 16` 只重绘搜索段。
- `music.mjs` 合成 120 BPM 的原创立体声音乐与转场音效。`build.ps1` 可用 `-FfmpegPath` 指定本机 ffmpeg，输出 `out/SeriTerm-intro-1080p.mp4` 和首帧 `out/poster.jpg`。

## 更新播放器

将原片以带版本号的文件名附到对应的 Release。`-Preview` 从同一组画面输出体积较小的首页播放版，分辨率与帧率保持不变。用 `gh issue comment 1 --attach <MP4>` 将播放版添加到[演示素材 issue](https://github.com/newMalloc/SeriTerm/issues/1)。将生成的附件地址同步到中英文 README 和 `index.html`，并更新下载链接。将 `out/poster.jpg` 复制到本目录作为网页版封面。

网页版支持全屏、空格播放或暂停、左右键快进或后退，以及用 [`?t=22`](https://newmalloc.github.io/SeriTerm/video/?t=22) 跳到指定秒数。`node inline.mjs --stdout > out/seriterm-intro.html` 生成可离线播放的单文件 HTML，`node check-single.mjs` 检查离线版，`node check-pages.mjs` 检查已发布的页面。
