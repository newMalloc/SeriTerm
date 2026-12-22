# SeriTerm

[![CI](https://github.com/newMalloc/SeriTerm/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/newMalloc/SeriTerm/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/newMalloc/SeriTerm?label=release)](https://github.com/newMalloc/SeriTerm/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

[English](README.en.md) | **简体中文**

基于 C#、WinUI 3 和 .NET 8 的开源 Windows 串口调试工具。支持文本和 HEX 收发、日志查找、自动重连，也可以通过 MCP 将串口数据交给 AI 客户端处理。

## 演示

https://github.com/user-attachments/assets/7c748617-6a3e-4342-8984-b5712fce1593

**SeriTerm v1.3.1** · 36 秒 · [网页版](https://newmalloc.github.io/SeriTerm/video/) · [下载 1080p 视频](https://github.com/newMalloc/SeriTerm/releases/download/v1.3.1/SeriTerm-1.3.1-intro-1080p.mp4)

## 下载

从 [最新发布](https://github.com/newMalloc/SeriTerm/releases/latest) 下载 Windows x64 版本。日常使用推荐 **`-setup.exe` 安装版**，自带运行时，安装后从开始菜单直接启动。

| 产物 | 运行时 | 适用场景 |
|---|---|---|
| `SeriTerm-<版本>-win-x64-setup.exe` | 包含 .NET 和 Windows App SDK | 当前用户安装，支持离线安装与卸载 |
| `SeriTerm-<版本>-win-x64.exe` | 自带 Windows App SDK，缺少 .NET 时可按提示安装 | 轻量便携版 |
| `SeriTerm-<版本>-win-x64-full.exe` | 包含 .NET 和 Windows App SDK | 离线便携版 |

安装版默认位于 `%LocalAppData%\Programs\SeriTerm`。两种便携版在首次启动或更新时解包。三者使用相同的串口和日志处理代码。
从便携版切换到安装版后，如已固定任务栏图标，请从开始菜单重新固定。使用 MCP 时，在左栏重新复制配置以更新程序路径。

## 功能

**连接**

- 端口列表显示设备友好名（`COM5 (USB-SERIAL CH340)`）
- 波特率 / 数据位 / 校验 / 停止位 / 流控；配置预设可命名保存并复用
- 启动时自动打开上次使用的端口；掉线后按指数退避自动重连

**接收**

- 文本 / HEX 双模式；UTF-8、GB2312 等多编码，跨数据块解码不产生乱码
- 断帧方式：空闲间隔 / 分隔符 / 不断帧，可设缓冲区上限；按帧输出，不粘连、不输出半包
- 日志支持跨行选择、暂停、清空和保存；缓冲区容量可调，最多显示 20 万行
- 时间戳、自动换行、字号可调；自动滚动在上翻时暂停，并在底部提示新增行数

**发送**

- 文本 / HEX，行尾 CR / LF / CRLF
- 定时发送；文件分块发送（可取消、带进度）
- 终端模式：逐键发送，回车 / 退格 / `Ctrl+C` 透传，本地回显

**查找与复制**

- `Ctrl+F` 实时搜索：命中计数、上下跳转、字符级高亮
- 关键字收藏位于搜索条下方，可折叠；点击回填搜索框并跳到首个命中
- 日志按字符选择，支持行内与跨行；`Ctrl+C` 复制所选内容

**日志落盘**

- 文本日志与原始字节日志（可重放回日志区），按大小分卷
- 后台异步写队列，落盘不阻塞接收

**AI 接入（MCP）**

- 内置 [MCP](https://modelcontextprotocol.io) 服务端，Claude Desktop / Cursor / VS Code 可直接读取设备输出；
  在左栏「AI 接入」点「复制客户端配置」接入
- `serial_wait_for_pattern` 阻塞等待指定内容出现（重启后的首行、`OK`、`panic`），无需轮询
- `serial_search_frames` 按时间、游标和方向统计命中帧数、出现次数和帧间隔，支持分页查看前后文
- 测试前可添加书签，之后按书签回溯。AI 标记的帧会高亮显示，点击左栏批注才跳转
- 默认只读，串口控制与发送工具不出现在工具清单中。勾选「允许 AI 控制与发送」后开放发送，状态栏显示当前档位
- 写入上限 4096 字节 / 次、速率 3 次/秒，每次发送在日志中留下 `[AI]` 审计行
- 仅通过本机命名管道通信（限当前用户），不开放网络端口；详见 [AI 接入文档](docs/mcp.md)

**界面**

![WinUI 3 工作台与日志搜索（模拟串口数据）](docs/images/workspace-winui.png)

- 左栏「接收与显示」可切换行号、时间戳、自动换行、HEX 显示和跟随最新。
- 右上角齿轮或 `Ctrl+,` 打开设置，可直接调整编码、发送行尾、日志缓冲、字体、主题、背景、屏幕常亮和窗口置顶。
- 关闭后记住显示器、位置、大小和最大化状态。串口报错跟随主题，可展开并复制详细信息。
- 设置菜单的「关于 SeriTerm」或 <kbd>F1</kbd> 可查看版本号、提交号、运行时与仓库入口。

## 环境要求

Windows 10 1809 或更高版本（64 位）。离线版包含 .NET 和 Windows App SDK。
轻量便携版需要 .NET 8.0.34，或已修补的更高主版本。缺少兼容运行时时，启动器会提示安装。
从源码构建需要 .NET 8 SDK 和 NuGet 还原。编译原生启动器还需要 Visual Studio 的 MSVC x64 工具链。

## 构建与测试

```powershell
dotnet build SeriTerm.sln
dotnet run   --project src/SeriTerm.App
dotnet test  SeriTerm.sln
```

核心、WinUI 3 应用层与布局回归测试由 `dotnet test` 运行。桌面交互验证见 [验证记录](docs/verification.md)。
回环测试需要把 USB-TTL 的 TX 与 RX 短接，默认使用 `COM5`；换端口不必改源码
（`$env:SERITERM_LOOPBACK_PORT = 'COM3'`）。机器上没有回环硬件时，该组测试自动跳过，不会失败。

MCP 链路跨三个进程（AI 客户端 → `--mcp-stdio` 桥 → 界面进程）。单测覆盖协议与护栏；
发版前用 `pwsh -File tools/mcp-smoke.ps1 -Exe <exe>` 做一次端到端验证（用法见 [AI 接入文档](docs/mcp.md)）。

## 发布

```powershell
pwsh -File tools/publish.ps1                     # 安装版（默认）
pwsh -File tools/publish.ps1 -All                # 安装版和两种便携版
pwsh -File tools/publish.ps1 -Bootstrapper       # 轻量便携版
pwsh -File tools/publish.ps1 -SelfContained      # 离线便携版
pwsh -File tools/publish.ps1 -FrameworkDependent # 框架依赖目录（开发自用）
```

首次构建安装版时，脚本下载并校验固定版本的 Inno Setup 编译器及简体中文翻译。
便携启动器由 [NativeAOT](https://learn.microsoft.com/dotnet/core/deploying/native-aot/) 编译为原生 exe，
启动器内嵌 WinUI 3 程序和 Windows App SDK 运行时，首次启动时解包到
`%LocalAppData%\SeriTerm\app\<版本-内容摘要>\`。缺少 .NET 时，启动器会先询问是否下载安装。
离线版是自解压单文件，双击即可运行。

推送 `v*` 标签后，[release.yml](.github/workflows/release.yml) 以 `-All` 构建，确认同一提交的 main 分支 CI 通过后，将三个 exe 附到同名 Release。
Release 正文取自 [CHANGELOG.md](CHANGELOG.md) 对应版本一节，缺失时流程报错中止。

## 配置

- 设置：`%AppData%\SeriTerm\settings.json`
- 安装版沿用默认用户设置。若此前启用了便携模式，请先退出程序，备份已有设置，再将便携目录的 `data/settings.json` 复制到上述路径。
- 诊断日志：`%AppData%\SeriTerm\ui-errors.log`（仅出错时写入）
- 便携模式：在程序同目录创建空文件 `SeriTerm.portable`，设置改存到同目录 `data/settings.json`，不覆盖原有用户配置。实时日志目录仍在界面单独选择，诊断日志仍在 AppData。
- 历史记录最多保存 30 条，每条最多 8192 字符；草稿保存上限 65536 字符。

## 🤝 贡献者

感谢每一位为 SeriTerm 贡献代码、报告问题或提出建议的朋友。

[![查看 SeriTerm 的代码贡献者](https://contrib.rocks/image?repo=newMalloc/SeriTerm)](https://github.com/newMalloc/SeriTerm/graphs/contributors)

## 许可

[MIT](LICENSE)

设计取舍、验证数字与开发脚本说明见 [开发规格与里程碑](docs/development-plan.md) 与
[验证记录](docs/verification.md)；AI 接入（MCP）的用法与工具清单见 [docs/mcp.md](docs/mcp.md)。
