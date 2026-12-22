# SeriTerm

[![CI](https://github.com/newMalloc/SeriTerm/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/newMalloc/SeriTerm/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/newMalloc/SeriTerm?label=release)](https://github.com/newMalloc/SeriTerm/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

[简体中文](README.md) | **English**

An open-source Windows serial tool built with C#, WinUI 3 and .NET 8. Send text or HEX, search logs, reconnect automatically, and connect AI clients to your serial data through MCP.

## Demo

https://github.com/user-attachments/assets/7c748617-6a3e-4342-8984-b5712fce1593

**SeriTerm v1.3.1** · 36 seconds · [Watch in browser](https://newmalloc.github.io/SeriTerm/video/) · [Download 1080p video](https://github.com/newMalloc/SeriTerm/releases/download/v1.3.1/SeriTerm-1.3.1-intro-1080p.mp4)

## Download

[Get the latest release](https://github.com/newMalloc/SeriTerm/releases/latest) for Windows 10 1809 or later (x64).

| Edition | Filename suffix | Requirements |
| --- | --- | --- |
| **Installer (recommended)** | `-win-x64-setup.exe` | Includes the runtime. Install offline and launch from the Start menu |
| Lightweight portable | `-win-x64.exe` | Requires .NET 8.0.34 or a patched later major version. The launcher offers to install it if needed |
| Offline portable | `-win-x64-full.exe` | Includes the runtime for offline use |

All three include the Windows App SDK. Portable builds extract files on first launch and after updates. The installer defaults to `%LocalAppData%\Programs\SeriTerm`.

## Using SeriTerm

![WinUI 3 workspace and log search with simulated data](docs/images/workspace-winui.png)

| Task | How |
| --- | --- |
| Connect | Select a device and baud rate. Press `F5` to open or close the port. Save presets, reopen on startup or reconnect after a disconnect |
| Receive | Display HEX or decode text with UTF-8, GB2312 and other encodings. Split frames on an idle gap or delimiter, or disable framing |
| Send | Press `Enter` for a new line and `Ctrl+Enter` to send. Send text, HEX or files, schedule repeats or use terminal mode for individual keystrokes |
| Review | Scroll up to stop following the latest line. Click the new data count to return. `F6` pauses the display while reception continues. The view holds up to 200,000 lines |
| Search | Press `Ctrl+F` to find text, navigate matches and save keywords. Select across lines and press `Ctrl+C` to copy |
| Save | `Ctrl+S` saves the current view. `Ctrl+K` clears it. Use “日志文件” to record text and raw bytes with size-based rotation or open a raw log for offline review |
| Settings | `Ctrl+,` opens encoding, line endings, log buffer, font, theme and background settings. `Ctrl+Shift+T` toggles always on top. `F1` shows version details |

## AI access

Enable MCP under “AI 接入 · MCP” in the sidebar. Click “复制客户端配置” and add the configuration to your AI client.
Read-only access lets the client wait for `OK`, measure intervals between matching frames or highlight a reboot message. Click a sidebar annotation to jump to that frame.

Only enable “允许 AI 控制与发送” if you want the client to open or close the port, change the baud rate or send data. [MCP setup and examples (Chinese)](docs/mcp.md)

## Settings and migration

- All editions share `%AppData%\SeriTerm\settings.json` by default. It stores window placement, presets, up to 30 history entries (8,192 characters each) and a draft (65,536 characters).
- To keep settings with a portable copy, create an empty `SeriTerm.portable` file next to the executable. To migrate those settings, exit SeriTerm, back up the default settings and copy `data\settings.json` into the default location.
- After switching to the installer, pin the Start menu entry to the taskbar again and update the MCP client configuration if applicable.
- Choose the recording directory in the sidebar. UI errors go to `%AppData%\SeriTerm\ui-errors.log`.

## Development

Install the .NET 8 SDK on Windows. The first build restores NuGet packages. Portable builds also require the MSVC x64 toolchain.

```powershell
dotnet build SeriTerm.sln
dotnet run --project src/SeriTerm.App
pwsh -File tools/publish.ps1       # Installer
pwsh -File tools/publish.ps1 -All  # Installer and both portable builds
```

[Roadmap](docs/development-plan.md) · [Testing](docs/verification.md) · [Changelog](CHANGELOG.md) · [Packaging script](tools/publish.ps1) (Chinese)

## 🤝 Contributors

Thank you to everyone who contributes code, reports bugs, or suggests improvements to SeriTerm.

[![View SeriTerm code contributors](https://contrib.rocks/image?repo=newMalloc/SeriTerm)](https://github.com/newMalloc/SeriTerm/graphs/contributors)

## License

[MIT](LICENSE)
