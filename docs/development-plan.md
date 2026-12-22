# SeriTerm 开发计划

v1.4.0 已支持搜索本次会话的历史帧、统计命中间隔、添加书签和批注。用法见 [MCP 指南](mcp.md)。

## 下一步

按建议顺序排列，尚未安排发布版本。

| 优先级 | 任务 | 验收条件 |
| --- | --- | --- |
| 1 | 同时等待多个条件 | 一次调用可等待 `OK` 或 `ERROR`，返回命中的条件名。同帧命中多个条件时按请求顺序处理。保留现有单条件调用和超时行为。 |
| 2 | 查询离线日志 | 只允许查询用户在界面选定的原始日志。流式读取大文件，支持取消，能提示尾帧不完整。离线结果与实时游标分开。 |
| 3 | 多串口并行 | 每个端口独立收发、断帧、重连并管理历史和权限。一个端口掉线不影响其他端口。MCP 拒绝向目标不明确的端口写入。 |
| 4 | 识别设备重启 | 用户可启用匹配规则，并从提示跳回原始帧。用标注过的日志回放，分别检查设备重启、串口重连和应用重启时的误报与漏报。 |

## 从哪里改

- **多条件等待**沿用 [McpPatternMatcher](../src/SeriTerm.Core/Mcp/McpPatternMatcher.cs) 和 [现有等待循环](../src/SeriTerm.App/ViewModels/MainViewModel.Mcp.cs)，让所有条件检查同一批帧。重启识别可以复用这套匹配逻辑。
- **离线查询**复用 [RawLogReader.EnumerateFile](../src/SeriTerm.Core/Logging/RawLogReader.cs)。现在的[打开原始日志](../src/SeriTerm.App/ViewModels/MainViewModel.Workspace.cs)只保留最近一段用于显示，不能用它统计整个文件。
- **多串口**先从 [MainViewModel](../src/SeriTerm.App/ViewModels/MainViewModel.cs) 拆出单个端口的会话状态，再给 MCP 增加端口选择。现有 `sessionId` 在切换串口时保持不变，无法单独标识设备。

## 接收与记录

[ReceiveProcessor](../src/SeriTerm.Core/Pipeline/ReceiveProcessor.cs) 处理串口数据。主窗口先把帧交给 MCP 和已启用的文件日志，再排队刷新界面。

| 去向 | 修改时要保留的行为 |
| --- | --- |
| [日志视图](../src/SeriTerm.App/Controls/LogViewport.cs) | 暂停显示期间继续接收。恢复显示时只补画积压的行，避免重复写入文件或 MCP。 |
| [文件日志](../src/SeriTerm.Core/Logging/SessionLogger.cs) | 原始记录保留分隔符。磁盘写入队列丢弃的记录与显示队列淘汰的行分别计数。 |
| [MCP 历史](../src/SeriTerm.Core/Mcp/FrameJournal.cs) | 清空显示不清除已记录的帧。搜索只在锁内复制帧引用和游标边界，解码与匹配在锁外执行。 |

[验证指南](verification.md) · [更新日志](../CHANGELOG.md) · [早期设计与实现记录](https://github.com/newMalloc/SeriTerm/blob/v1.4.0/docs/development-plan.md)
