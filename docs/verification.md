# 验证指南

在 Windows x64 上从仓库根目录执行。日常开发按改动选测，[CI](../.github/workflows/ci.yml) 负责 Release 构建和两组自动化测试，报告保存在 `test-results`。

## 不接设备

MCP 历史查询测试使用合成帧。WinUI 日志定位测试使用模拟串口和内存配置。

```powershell
dotnet test src/SeriTerm.Tests -c Release --filter 'FullyQualifiedName~McpHistoryTests'
dotnet build src/SeriTerm.App.Tests -c Release
& .\src\SeriTerm.App.Tests\bin\Release\net8.0-windows10.0.19041.0\win-x64\SeriTerm.App.Tests.exe -class SeriTerm.App.Tests.McpHistoryUiTests
```

[历史查询用例](../src/SeriTerm.Tests/Mcp/McpHistoryTests.cs) 按每页 500 帧独立扫描 19,002 帧，再与一次查询的结果对比。
预期有 **3,253 帧命中，关键词出现 3,579 次**。首末时间和相邻命中帧的最小、平均、最大间隔也应一致。

改动其他模块时，替换上面的测试类名。WinUI 的 `-class` 参数保留 `SeriTerm.App.Tests.` 前缀。

| 改动 | Core 测试 | WinUI 测试 |
| --- | --- | --- |
| 断帧和解码 | `DelimiterFrameSplitterTests`、`GapFrameSplitterTests`、`StatefulTextDecoderTests` | `WorkspaceTests` |
| 日志显示和选区 | `LogDocumentTests`、`LogTextSelectionTests` | `WinUiLogTests` |
| 文件读写 | `SessionLoggerTests`、`RawLogReaderTests` | `WorkspaceTests` |
| 连接与重连 | `ReconnectSupervisorTests` | `WorkspaceTests` |
| MCP 权限、协议和游标 | `McpSessionDispatcherTests`、`McpStdioServerTests`、`FrameJournalTests` | `McpHistoryUiTests` |

## 桌面交互

用 64 位 Windows PowerShell 5.1 在可交互桌面运行。下面的 `$exe` 指向 Release 构建，也可替换成待测便携版。

```powershell
$exe = '.\src\SeriTerm.App\bin\Release\net8.0-windows10.0.19041.0\win-x64\SeriTerm.exe'
.\tools\ui-smoke-test.ps1 -ExePath $exe -OutDir artifacts\ui-validation -CheckPicker
```

[桌面脚本](../tools/ui-smoke-test.ps1) 把程序复制到独立便携目录，检查工作台、主题、关于窗口、搜索和设置保存。`-CheckPicker` 另测图片选择器的打开与取消。检查磨砂效果时，开启系统透明效果并让窗口保持前台。

## 串口回环

**只使用专用 USB-TTL 适配器，断开目标设备并短接 TX 与 RX。** [回环测试](../src/SeriTerm.Tests/Serial/LoopbackFactAttribute.cs) 默认检查 `COM5` 是否存在，无法判断接线。直接运行整套测试也可能向该端口发送数据。

```powershell
$env:SERITERM_LOOPBACK_PORT = 'COM3'  # 换成实际回环端口
dotnet test src/SeriTerm.Tests -c Release --filter 'FullyQualifiedName~SerialPortLoopbackTests'
```

桌面脚本另用 `-Port COM3` 指定回环端口。端口不存在时，Core 回环测试会跳过，桌面脚本会报错。

## MCP 端到端验证

[脚本](../tools/mcp-smoke.ps1) 在两种模式下都会尝试打开串口和发送数据。`-ExpectFullPermission` 只改变预期结果。先在待测界面选好专用回环端口，启用 MCP 并核对当前权限。将上面的 `$exe` 设为同一程序的路径。

1. **只读**时执行 `pwsh -File tools/mcp-smoke.ps1 -Exe $exe`。检查状态读取成功，打开和发送均返回 `permission_denied`。
2. **完全权限**时执行 `pwsh -File tools/mcp-smoke.ps1 -Exe $exe -ExpectFullPermission -Pattern ([guid]::NewGuid().ToString())`。检查 `matched` 为 `true`，日志中有本次发送的内容和 `[AI]` 记录。未命中时脚本可能只报警告。
3. 测完关闭测试串口，恢复原权限。

## 打包与升级

[打包脚本](../tools/publish.ps1) 默认生成安装版。首次构建会下载并校验 Inno Setup 编译器和中文翻译。

| 参数（任选一个） | 输出 |
| --- | --- |
| `-Bootstrapper` | 轻量便携版 |
| `-SelfContained` | 离线便携版 |
| `-FrameworkDependent` | 依赖本机运行时的应用目录 |
| `-All` | 安装版和两种便携版 |

在独立测试账户中覆盖安装，检查开始菜单快捷方式、`F1` 版本号和原有配置。便携版分别检查首次解包和再次启动。卸载安装版后确认程序与快捷方式已移除，用户配置仍在。

## 历史数据

v1.3.1 在同一台电脑上测得的启动耗时如下，从创建进程计到主窗口可见，不含安装时间。

| 分发方式 | 首次启动 | 后续两次 |
| --- | ---: | ---: |
| 安装版 | 1,087 ms | 762 / 758 ms |
| 离线便携版 | 3,079 ms | 982 / 995 ms |

同版 1 MiB 连续 HEX 接收用例在打开搜索、关闭换行、不断帧时，由 4.37 秒降至 1.43 秒。测量条件和历次原始记录见 [v1.4.0 存档](https://github.com/newMalloc/SeriTerm/blob/v1.4.0/docs/verification.md)。
