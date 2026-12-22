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

Download the [latest release](https://github.com/newMalloc/SeriTerm/releases/latest) for Windows x64. For regular use, choose **`-setup.exe`** and launch directly from the Start menu.

| File | Runtime | Use case |
|---|---|---|
| `SeriTerm-<version>-win-x64-setup.exe` | .NET and Windows App SDK included | Per-user offline installer with uninstaller |
| `SeriTerm-<version>-win-x64.exe` | Windows App SDK included, offers to install .NET if needed | Smaller portable download |
| `SeriTerm-<version>-win-x64-full.exe` | .NET and Windows App SDK included | Offline portable use |

The installer defaults to `%LocalAppData%\Programs\SeriTerm`. When switching from portable to installed, pin the Start menu entry again and copy the updated MCP configuration if you use it.

## Features

**Connection**

- Port list shows friendly device names (`COM5 (USB-SERIAL CH340)`)
- Baud rate / data bits / parity / stop bits / flow control; named presets can be saved and reused
- Reopens the last used port at startup; reconnects automatically with exponential backoff

**Receiving**

- Text / HEX modes; UTF-8, GB2312 and other encodings, decoded across chunk boundaries without corruption
- Framing by idle gap / delimiter / none, with a configurable buffer cap; output is per frame, never glued or partial
- Read-only text editor with a configurable buffer capped at 200,000 lines; pause display with `F6` while receiving continues
- Optional timestamps, word wrap and font size; auto-scroll pauses while you scroll up and shows the new line count

**Sending**

- Text / HEX with CR / LF / CRLF line endings
- Timed sending; chunked file sending (cancellable, with progress)
- Terminal mode: send as you type, Enter / Backspace / `Ctrl+C` pass-through, local echo

**Search and copy**

- `Ctrl+F` live search: match counter, next / previous, character-level highlighting
- Bookmarked keywords in an overlay at the log's top-right corner; click to refill the search box and jump to the first match
- Character-level selection within and across lines; `Ctrl+C` copies the selection

**Log to disk**

- Text log and a raw byte log (replayable into the log view), rolled over by size
- Background asynchronous write queue; writing never blocks receiving

**AI access (MCP)**

- Built-in [MCP](https://modelcontextprotocol.io) server; Claude Desktop / Cursor / VS Code can read the device output
  directly — left panel "AI 接入" → "复制客户端配置" to connect
- `serial_wait_for_pattern` blocks until the requested text appears (first line after a reboot, `OK`, `panic`) instead of polling
- `serial_search_frames` filters by time, cursor and direction, counts frames and occurrences separately, and reports intervals with paginated context
- Bookmark a test run and read from that point. AI annotations highlight frames in the log. Click a sidebar entry to jump to it
- Read-only access hides serial control and send tools by default. Tick "允许 AI 控制与发送" to enable sending. The status bar shows the current tier
- Sends are capped at 4096 bytes per call and 3 per second, and leave an `[AI]` audit line in the log
- Local named pipe only, current user only, no network port; see [docs/mcp.md](docs/mcp.md) (Chinese)

**UI**

![WinUI 3 workspace and log search with simulated data](docs/images/workspace-winui.png)

- Toggle line numbers, timestamps, wrapping, HEX and auto-scroll in the left sidebar. Monitor, position, size and maximized state are restored on launch.
- Switch between dark and light themes at runtime, with a custom title bar and a choice of solid, frosted glass, or image backgrounds.
- Open About from Settings or press <kbd>F1</kbd> to see the version, commit, runtime, and repository links.

## Requirements

Windows 10 1809 or later (64-bit). The offline build includes .NET and the Windows App SDK.
The lightweight portable build requires .NET 8.0.34 or a patched later major version. The launcher offers to install a compatible runtime if needed.
Building from source requires the .NET 8 SDK and NuGet restore. Building the native launcher also requires
the Visual Studio MSVC x64 toolchain.

## Build and test

```powershell
dotnet build SeriTerm.sln
dotnet run   --project src/SeriTerm.App
dotnet test  SeriTerm.sln
```

Run the automated tests with `dotnet test`.
The loopback group needs a USB-TTL adapter with TX and RX shorted and uses `COM5` by default; the port can be
overridden without touching the source (`$env:SERITERM_LOOPBACK_PORT = 'COM3'`). On a machine without loopback
hardware the group is skipped, not failed.

The MCP path spans three processes (AI client → `--mcp-stdio` bridge → UI process). Unit tests cover the protocol and
its guard rails; before a release, run `pwsh -File tools/mcp-smoke.ps1 -Exe <exe>` for an end-to-end pass.

## Packaging

```powershell
pwsh -File tools/publish.ps1                     # installer (default)
pwsh -File tools/publish.ps1 -All                # installer and both portable builds
pwsh -File tools/publish.ps1 -Bootstrapper       # smaller portable build
pwsh -File tools/publish.ps1 -SelfContained      # offline portable build
pwsh -File tools/publish.ps1 -FrameworkDependent # framework-dependent folder (local dev)
```

The first installer build downloads and verifies the pinned Inno Setup compiler and Chinese translation.
The portable launcher is a native exe built with
[NativeAOT](https://learn.microsoft.com/dotnet/core/deploying/native-aot/). It extracts the WinUI 3 application and
Windows App SDK runtime to `%LocalAppData%\SeriTerm\app\<version-fingerprint>\` on first launch and offers to install
.NET when needed. The offline build is a self-extracting single EXE.

Pushing a `v*` tag makes [release.yml](.github/workflows/release.yml) build with `-All`, check that CI passed for the same commit on main and attach all three files to the
matching Release. The release body is taken from the corresponding section of [CHANGELOG.md](CHANGELOG.md); if that
section is missing, the workflow fails instead of publishing.

## Configuration

- Settings: `%AppData%\SeriTerm\settings.json`
- Both modes share the default settings. If you used a `SeriTerm.portable` marker, close the app, back up any existing settings, and copy `data/settings.json` to the path above.
- Diagnostic log: `%AppData%\SeriTerm\ui-errors.log` (written only on failure)

## 🤝 Contributors

Thank you to everyone who contributes code, reports bugs, or suggests improvements to SeriTerm.

[![View SeriTerm code contributors](https://contrib.rocks/image?repo=newMalloc/SeriTerm)](https://github.com/newMalloc/SeriTerm/graphs/contributors)

## License

[MIT](LICENSE)

Design decisions, measured numbers and development scripts: [development spec](docs/development-plan.md) and
[verification log](docs/verification.md). AI access (MCP) usage and tool list: [docs/mcp.md](docs/mcp.md). All three
documents are in Chinese.
