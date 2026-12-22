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

[下载最新版本](https://github.com/newMalloc/SeriTerm/releases/latest) · Windows 10 1809 及以上，x64

| 选哪个 | 文件名后缀 | 运行条件 |
| --- | --- | --- |
| **安装版（推荐）** | `-win-x64-setup.exe` | 自带运行时，支持离线安装。从开始菜单直接启动 |
| 轻量便携版 | `-win-x64.exe` | 需要 .NET 8.0.34 或已修补的更高主版本，缺少时提示安装 |
| 离线便携版 | `-win-x64-full.exe` | 自带运行时，适合离线使用 |

三种版本都包含 Windows App SDK。便携版首次启动或更新时解包。安装版默认装到 `%LocalAppData%\Programs\SeriTerm`。

## 串口调试

![WinUI 3 工作台与日志搜索（模拟串口数据）](docs/images/workspace-winui.png)

| 操作 | 用法 |
| --- | --- |
| 连接 | 选设备和波特率，按 `F5` 开关串口。常用参数可存为预设，支持启动时自动打开和掉线重连 |
| 接收 | 支持 UTF-8、GB2312 等编码和 HEX 显示。可按空闲间隔或分隔符断帧，也可关闭断帧 |
| 发送 | `Enter` 换行，`Ctrl+Enter` 发送。支持文本、HEX、定时发送、分块发送文件和逐键发送的终端模式 |
| 查看 | 上滚暂停跟随，点击新数据提示回到最新。`F6` 暂停或恢复显示，接收继续。显示缓冲最多保留 20 万行 |
| 查找 | `Ctrl+F` 搜索、跳转和收藏关键词。跨行选中文本后按 `Ctrl+C` 复制 |
| 保存 | `Ctrl+S` 保存当前显示，`Ctrl+K` 清空显示。左栏「日志文件」可实时保存文本和原始字节，按大小分卷。打开原始日志只供查看 |
| 设置 | `Ctrl+,` 修改编码、发送行尾、日志缓冲、字体、主题和背景。`Ctrl+Shift+T` 切换置顶，`F1` 查看版本 |

## AI 接入

在左栏「AI 接入 · MCP」启用服务，点击「复制客户端配置」，将配置添加到 AI 客户端。
默认只读，可让 AI 等待设备返回 `OK`、统计指定时段的打印间隔，或标出重启日志。点击左栏批注才会跳转。

勾选「允许 AI 控制与发送」后，AI 才能开关串口、修改波特率和发送数据。[配置、权限与查询示例](docs/mcp.md)

## 配置与迁移

- 安装版和便携版默认共用 `%AppData%\SeriTerm\settings.json`，保存窗口位置、连接预设、发送历史和草稿。历史最多 30 条，每条上限 8,192 字符。草稿上限 65,536 字符。
- 要单独保存便携配置，在程序旁创建空文件 `SeriTerm.portable`，配置会保存到旁边的 `data\settings.json`。迁移到安装版时先退出程序并备份默认配置，再将该文件复制过去。
- 从便携版改用安装版后，从开始菜单重新固定任务栏图标。使用 MCP 时重新复制客户端配置。
- 实时日志目录在左栏选择。界面出错时，诊断信息写入 `%AppData%\SeriTerm\ui-errors.log`。

## 开发

在 Windows 上安装 .NET 8 SDK。首次构建需要还原 NuGet 包。打包便携版还需要 MSVC x64 工具链。

```powershell
dotnet build SeriTerm.sln
dotnet run --project src/SeriTerm.App
pwsh -File tools/publish.ps1       # 安装版
pwsh -File tools/publish.ps1 -All  # 安装版和两种便携版
```

[开发计划](docs/development-plan.md) · [测试与回环验证](docs/verification.md) · [更新日志](CHANGELOG.md) · [打包脚本](tools/publish.ps1)

## 🤝 贡献者

感谢每一位为 SeriTerm 贡献代码、报告问题或提出建议的朋友。

[![查看 SeriTerm 的代码贡献者](https://contrib.rocks/image?repo=newMalloc/SeriTerm)](https://github.com/newMalloc/SeriTerm/graphs/contributors)

## 许可

[MIT](LICENSE)
