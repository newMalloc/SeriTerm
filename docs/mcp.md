# 用 MCP 读取串口日志

## 连接客户端

1. 在 SeriTerm 左栏展开「AI 接入 · MCP」，勾选「启用 MCP 服务」，点击「复制客户端配置」。
2. 将配置添加到客户端的 MCP 设置，重启客户端。升级后刷新工具列表，程序路径改变后重新复制配置。
3. 让客户端调用 `serial_get_status`，核对端口、波特率和权限。用 `serial_list_ports` 查看可用端口。

使用 `mcpServers` 的客户端配置示例，实际路径以界面复制的内容为准。

```json
{
  "mcpServers": {
    "seriterm": {
      "command": "C:\\Users\\Alice\\AppData\\Local\\Programs\\SeriTerm\\SeriTerm.exe",
      "args": ["--mcp-stdio"]
    }
  }
}
```

客户端启动 `--mcp-stdio` 进程，通过限当前用户访问的本机命名管道连接 SeriTerm 窗口，无需开放网络端口。窗口未运行时会尝试自动启动，最多等 20 秒。

**默认只读**，可查询日志、等待新帧、管理本地书签和批注。勾选「允许 AI 控制与发送」可开放[串口控制](#串口控制)。权限会随配置保存，取消勾选即可收回。

## 查一段时间内的打印频率

给 `serial_search_frames` 传入以下参数，按实际采集日期和时区调整时间。`limit: 0` 只返回统计。

```json
{
  "pattern": "getsleep day=",
  "direction": "rx",
  "fromTime": "2026-12-01T15:47:24+08:00",
  "toTime": "2026-12-01T16:42:58+08:00",
  "limit": 0
}
```

先看 `historyTruncated`，确认查询时段是否可能缺帧。要判断是否每秒打印一次，除了平均值，还要看最短和最长间隔。

| 结果 | 含义 |
| --- | --- |
| `scannedFrames` | 筛选范围内检查过的帧数 |
| `matchedFrames`、`occurrences` | 同一帧中关键词出现两次，计为 1 个命中帧、2 次出现。只计不重叠的匹配 |
| `firstTime`、`lastTime` | 按帧序号取首末命中的电脑时间 |
| `intervals` | 至少命中两帧时返回相邻命中帧的 `minMs`、`averageMs`、`maxMs`。同帧内的多次打印没有独立时间戳，电脑时钟回拨可能产生负间隔 |

**筛选** 按帧匹配，包含原始行尾，不跨帧拼接。`mode` 可选 `text`（默认）、`regex` 或 `hex`。文本和正则默认忽略大小写，可设 `caseSensitive: true`。
`direction` 可选 `rx`（默认）、`tx`、`system` 或 `all`。时间范围包含两端，省略时区时按本地时间解析。与游标范围 `since < seq <= until` 同时使用时取交集。

**查看前后文** 设 `limit: 5`、`context: 2`，每条命中返回 `frame`、`occurrences` 和筛选范围内前后各两帧（`before`、`after`）。每页最多 50 条命中，每侧最多 20 帧，且 `limit × (2 × context + 1) ≤ 150`。

**续页** 若 `hasMore` 为真，保留筛选条件，传回 `sessionId`、`until`，将 `nextAfter` 填入 `after`。每页统计覆盖整个查询范围，无需相加。新帧不会进入续页，旧帧仍可能被淘汰。

## 跟踪一次测试

| 时机 | 调用 |
| --- | --- |
| 烧录前 | `serial_add_bookmark` 传入 `{"label":"烧录前"}` 记录最新游标。指定历史位置需同时提供 `sessionId` 和 `seq` |
| 等待新输出 | `serial_wait_for_pattern` 传入 `{"pattern":"boot","timeoutMs":10000}`。默认从调用时开始等，传 `since` 可包含之前的帧 |
| 回看测试 | 把书签的 `id` 作为 `bookmarkId` 传给 `serial_read_frames` 或 `serial_search_frames`。从书签之后开始，同时给出 `since` 时取较晚的位置。读帧每页最多 500 帧，用 `since=nextCursor` 续读 |
| 标出关键帧 | `serial_mark_frame` 传入 `sessionId`、`seq` 和可选的 `label`。日志高亮该帧，点击左栏「AI 书签与批注」中的条目才跳转。目标行不可见时，状态栏会提示 |
| 整理标记 | `serial_list_bookmarks` 列出所有标记，`isBookmark` 区分书签和批注。点击 × 或向 `serial_remove_mark` 传入 `id` 删除 |

书签和批注只存在本次应用会话中，合计最多 100 条，每条最多 160 个 UTF-16 代码单元。添加和删除标记均不改原日志，也不向串口发送数据。重连、改波特率或切换设备会沿用同一会话，换设备时建议另加书签。

## 数据完整性

MCP 独立保留最近 **20,000 帧或 16 MiB** 的数据，先达到任一上限就开始淘汰。暂停、清空显示或断开串口后仍能查询已保留的帧。手动打开的日志文件不进入 MCP 历史。

| 字段 | 如何判断 |
| --- | --- |
| `sessionId` + `seq` | 唯一定位一帧。重启应用后会话改变，界面行号不能代替帧序号 |
| `bytes`、`originalChars` | 原始字节数、解码后的 UTF-16 长度。未请求文本时省略字符数 |
| `textTruncated`、`hexTruncated` | 返回的预览超过 `maxChars`（默认 512，上限 4096），不影响匹配。`truncated` 表示任一字段截断 |
| `decodeError`、`decodeErrors` | 单帧解码异常及异常帧数。检查编码、多字节字符是否跨帧。HEX 搜索省略异常总数 |
| `historyTruncated`、`evictedFrames` | 查询范围可能缺帧、会话累计淘汰帧数。用 `oldestCursor` 查看最早保留位置 |
| `open`、`lastLinkError` | 用 `serial_get_status` 查看连接状态和最近的链路故障。重连成功后故障会清除 |

预览截断、解码异常和历史淘汰都不能单独证明串口丢字节。排查时对照原始字节日志、断帧设置和链路状态。

## 串口控制

以下四个工具仅在完全权限下可用，共享每秒 3 次、突发 6 次的限额。

- `serial_open` 沿用界面未被参数覆盖的设置。打开时 DTR/RTS 的变化可能令设备复位。
- `serial_close` 关闭当前串口。
- `serial_set_baud_rate` 在串口打开时修改波特率，保留收发缓冲。
- `serial_write` 发送文本或 HEX，可指定行尾 `none`、`cr`、`lf`、`crlf`。单次最多 4096 字节，日志用 `[AI]` 标记发送记录。

## 常见错误

工具失败时返回 `isError: true`，错误文本以原因代码开头。

| 代码 | 处理 |
| --- | --- |
| `not_connected` | 确认同一 Windows 用户下的 SeriTerm 已启用 MCP。服务启动失败时检查是否有多个实例 |
| `permission_denied` | 核对界面权限，刷新客户端工具列表 |
| `session_mismatch`、`cursor_expired` | 前者需重新获取会话，后者表示历史已淘汰。检查书签的 `expired`，重新选择有效范围 |
| `search_timeout` | 缩小查询范围或简化正则。超时不返回部分统计 |
| `rate_limited`、`payload_too_large` | 降低调用频率或缩短单次发送内容 |
| `serial_fault` | 检查端口、参数和设备连接 |

[完整参数定义](../src/SeriTerm.Core/Mcp/McpToolCatalog.cs) · [端到端验证](verification.md#mcp-端到端验证)
