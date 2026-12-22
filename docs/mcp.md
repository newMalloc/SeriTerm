# AI 接入（MCP）

SeriTerm 内置 [MCP](https://modelcontextprotocol.io)（Model Context Protocol）服务端。
接上之后，Claude Desktop / Cursor / VS Code 这类 AI 客户端里的模型**能直接读到你设备的输出**，
不必再"把日志复制粘贴给它"。

要核对某条打印的频率，可直接在 SeriTerm 内搜索历史帧并统计间隔。
测试前先加书签，测试后从书签回溯。要等下一条新打印，可用 `serial_wait_for_pattern`。

## 怎么接

1. 打开 SeriTerm，**保持窗口开着**（串口在它手里）；
2. 在左栏「AI 接入 · MCP」启用 MCP 服务，点「复制客户端配置」；
3. 把这段 JSON 粘进 AI 客户端的 MCP 设置（Claude Desktop 是 `claude_desktop_config.json`，
   Cursor / VS Code 是各自的 `mcp.json`），然后重启客户端。

```json
{
  "mcpServers": {
    "seriterm": {
      "command": "C:\\Users\\<你>\\AppData\\Local\\Programs\\SeriTerm\\SeriTerm.exe",
      "args": ["--mcp-stdio"]
    }
  }
}
```

以上为默认安装路径示例，请以「复制客户端配置」给出的路径为准。使用便携版时可将 `command` 指向启动器。
升级后重启 MCP 客户端刷新工具清单。可执行文件路径改变时请重新复制配置。

界面里那一栏同时会显示：服务状态、当前权限档位、已接入的客户端数量。

## 权限只有两档

| 档位 | 能力 | 说明 |
|---|---|---|
| **只读**（默认） | 列端口、看状态、读帧、等关键词、搜历史、管理本地书签和批注 | 串口控制与发送工具不会出现在工具清单里 |
| **完全权限** | 上面全部 + 打开/关闭串口、改波特率、发送数据 | 必须由用户在界面上勾选；状态栏会常驻显示 `MCP: 完全权限` |

只读是默认档：**读错只是答复没用，写错可能把设备写进 bootloader、擦掉 Flash 或触发执行器**。
状态栏常驻 `MCP: 完全权限`，切换权限后不必翻左栏卡片确认。

完全权限下仍然有四条护栏：

| 护栏 | 取值 | 为什么 |
|---|---|---|
| 单次长度上限 | 4096 字节 | 够发一帧协议命令；防止一口气灌几十 KB |
| 发送速率 | 3 次/秒，突发 6 次 | 够"看日志 → 发一条 → 再看日志"，又不至于让跑偏的模型把设备刷死 |
| 审计行 | 每次发送都在日志里留一行 `[AI] 发送 N 字节：…` | 事后能分清"哪条数据是我发的、哪条是它发的" |
| 一键收回 | 取消勾选「允许 AI 控制与发送」 | 立即生效，无需重启 |

另外，通信只走**本机命名管道，且仅当前用户可连**（`PipeOptions.CurrentUserOnly`），
同机器上的其它用户连不上；也不需要开任何网络端口。

## 工具清单

| 工具 | 需要完全权限 | 干什么 |
|---|---|---|
| `serial_list_ports` | | 列出可用串口（含设备友好名）与当前选中项 |
| `serial_get_status` | | 会话快照：是否已打开、端口与参数、收发字节数、编码与断帧方式、自动重连状态、权限档位、帧缓冲游标范围 |
| `serial_read_frames` | | 按游标读帧（方向过滤、HEX/文本、字符上限），返回 `nextCursor` / `hasMore` / `evictedFrames` |
| `serial_search_frames` | | 按时间、序号、方向搜索和统计，支持前后文分页 |
| `serial_add_bookmark` | | 在最新游标或指定帧处添加测试书签 |
| `serial_list_bookmarks` | | 列出本次应用会话的书签和批注，含过期状态 |
| `serial_mark_frame` | | 用 `sessionId` 和 `seq` 标记日志帧，可带单行批注 |
| `serial_remove_mark` | | 按 `id` 移除一条书签或批注 |
| `serial_wait_for_pattern` | | 阻塞等到出现指定内容（文本 / 正则 / 十六进制字节），可带上下文帧，默认从现在开始等 |
| `serial_open` | ✔ | 打开串口，参数省略时沿用界面当前设置（注意：会按设置拉 DTR/RTS，很多板子因此复位） |
| `serial_close` | ✔ | 关闭串口 |
| `serial_set_baud_rate` | ✔ | 保持打开的情况下改波特率（收发缓冲不清空） |
| `serial_write` | ✔ | 发送文本 / 十六进制，可带行尾（none/cr/lf/crlf） |

工具失败时按 MCP 约定返回 `isError: true`，文案前缀是机器可读的原因，
例如 `[permission_denied]`、`[rate_limited]`、`[payload_too_large]`、`[not_connected]`、`[serial_fault]`。

## 核对打印频率

例如，向 `serial_search_frames` 传入以下参数，只返回统计。日期和时区请按实际采集时间填写。

```json
{
  "pattern": "getsleep day=",
  "direction": "rx",
  "fromTime": "2026-12-01T15:47:24+08:00",
  "toTime": "2026-12-01T16:42:58+08:00",
  "limit": 0
}
```

- 时间范围包含两端，使用电脑记录的帧时间，省略时区时按电脑本地时间解析。游标范围为 `since < seq <= until`。两个范围同时提供时取交集。
- `mode` 支持 `text`（默认）、`regex` 和 `hex`。文本和正则默认忽略大小写。方向可选 `rx`（默认）、`tx`、`system`、`all`。逐帧匹配完整内容，包含原始行尾，不拼接相邻帧。
- `scannedFrames` 是范围内检查的帧数，`matchedFrames` 是命中帧数，`occurrences` 是各帧内不重叠匹配的总次数。同一帧打印两次只算一帧。
- `firstTime` 和 `lastTime` 按帧序号取首末命中。至少命中两帧时，`intervals` 返回相邻命中帧的 `minMs`、`averageMs`、`maxMs`。多条打印可能在同一帧中，帧间隔只能反映电脑侧观测。时钟回拨或不同方向的成帧延迟可能产生负间隔。
- 取样时设置 `limit=5, context=2`，每个 `hits` 元素带有 `frame`、`occurrences` 和同一筛选范围内的 `before`、`after`。每页最多 50 个命中，每侧最多 20 帧，含上下文的预算为 150 帧。
- `hasMore=true` 时保留原条件，传回 `sessionId`、`until`，并将 `nextAfter` 传给 `after`。统计覆盖完整查询范围。续页不会纳入后来到达的帧，但旧帧仍可能被淘汰，请检查每页的 `historyTruncated`。正则或搜索超时返回 `search_timeout`，不返回部分统计。

## 书签与日志定位

1. 烧录前调用 `serial_add_bookmark`，参数为 `{"label":"烧录前"}`。默认记录当前最新游标。指定历史位置时需同时传入 `sessionId` 与 `seq`。
2. 将返回的 `id` 作为 `bookmarkId` 传给 `serial_read_frames` 或 `serial_search_frames`，从书签**之后**开始。传入 `since` 时从两个游标中较晚的一个开始。读帧续页用 `since=nextCursor`。
3. 找到启动打印后，调用 `serial_mark_frame`，传入结果的 `sessionId`、目标帧的 `seq` 和可选的 `label`。左栏显示「AI 书签与批注」，日志高亮对应帧。只有用户点卡片才暂停跟随并跳转。显示暂停、清空或淘汰使目标行不可见时，状态栏会提示。
4. 用 `serial_list_bookmarks` 查看列表，`isBookmark` 区分书签和批注。点卡片右侧的 × 或调用 `serial_remove_mark` 传入 `id` 可移除标记。

标记只在当前应用进程的内存里保留，最多 100 条，每条最多 160 个 UTF-16 单元。标记操作不修改原日志，不向串口发数据。重新连接设备或更改波特率会沿用同一应用会话，切换设备时请另设书签。重新启动应用后，旧标记或旧 `sessionId` 会返回 `session_mismatch`。关联历史已淘汰时列表显示 `expired=true`，按失效书签读取会返回 `cursor_expired`。

## 如何判断数据是否完整

| 观察项 | 含义 |
|---|---|
| `sessionId` + `seq` | 稳定标识一帧。界面行号可能因换行和显示淘汰而变化 |
| `bytes` / `originalChars` | 原始字节数和解码后的 UTF-16 长度。未请求文本时省略字符数 |
| `textTruncated` / `hexTruncated` | 返回字段受 `maxChars` 限制，旧字段 `truncated` 表示任一字段截断。可提高至 4096 |
| `decodeError` / `decodeErrors` | 当前编码下逐帧解码遇到异常字节，可能是编码不符或多字节字符跨帧。HEX 搜索不统计解码异常总数 |
| `historyTruncated` / `evictedFrames` | 请求范围可能缺少已淘汰的帧 / 应用会话累计淘汰数。可用 `oldestCursor` 检查保留边界 |
| `serial_get_status` 中的 `open`、`lastLinkError` | 当前是否打开、最近一次链路故障及时间。重连成功会清除故障。断开后仍可查已保留的历史 |

单凭以上任一现象都无法确认设备或驱动丢字节。核对原始数据时要同时检查断帧设置和原始日志。

## 工作原理

```
AI 客户端 ──stdio──▶ SeriTerm.exe --mcp-stdio ──命名管道──▶ SeriTerm.exe（界面进程，持有串口）
```

为什么是两个进程：MCP 客户端要求 server 用 **stdio** 说话，而 stdio 只属于它自己拉起的那个子进程。
界面进程同时拿着串口、还要给人看日志，不能走 stdio；所以对外只暴露一个"桥"：

- `--mcp-stdio` 模式下的 exe **不建窗口**，只把每条 MCP 请求转成一次管道往返；
- 界面进程监听命名管道 `SeriTerm.Mcp.<用户标识短哈希>`，一次连接处理一个请求；
- 桥在启动时先探一次；界面没开就**把界面拉起来**（最多等 20 秒），不用你手动先去点图标。

AI 读取独立的帧缓冲（默认 2 万帧 / 16 MiB）。暂停或清空界面显示不清除此缓冲，手动导入的离线日志也不会进入缓冲。

## 排障

| 现象 | 原因与处理 |
|---|---|
| 工具调用返回 `[not_connected]` | 界面进程没在运行（或被别的用户账户运行着）。启动 SeriTerm 后重试 |
| 工具清单里没有 `serial_write` | 当前是只读档。需要发送时在界面上勾「允许 AI 控制与发送」 |
| 返回 `[permission_denied]` | 客户端缓存了旧工具清单，或权限刚被收回。让用户确认权限档位后重试 |
| 界面里显示「MCP 服务启动失败」 | 管道名被别的进程占用（同一账户跑了第二个实例）。关掉多余的实例 |
| 想手工看协议 | `SeriTerm.exe --mcp-stdio`，然后按行喂 JSON-RPC（如 `{"jsonrpc":"2.0","id":1,"method":"tools/list"}`） |

发版前建议跑一次冒烟脚本（它会真的拉起桥、走完 initialize → tools/list → 打开 → 发送 → 等关键词）：

```powershell
pwsh -File tools/mcp-smoke.ps1 -Exe src/SeriTerm.App/bin/Debug/net8.0-windows10.0.17763.0/SeriTerm.exe
pwsh -File tools/mcp-smoke.ps1 -Exe <同一个 exe> -ExpectFullPermission   # 完全权限档下
```
