# ADR-003：MCP HTTP/stdio 访问模型与工具分层

- 状态：已实现
- 日期：2026-12-25（2026-12-27 按当前实现复核）
- 实现：`src/Attoy.Mcp/*`、`src/Attoy.App/Services/McpServerHost.cs`、`McpToolHandlerAdapter.cs`、`McpCli.cs`
- 测试：`tests/Attoy.Tests/Mcp/McpServerTests.cs`、`tests/Attoy.Tests/App/S30EngineeringTests.cs`

## 两个入口

1. **HTTP MCP（应用内）**：默认关闭，默认监听 `127.0.0.1:17890`，必须 Bearer token；`Mcp-Session-Id` 隔离会话；默认仅允许回环，非回环需显式允许并使用命名令牌；不暴露给 Web 版；工具调用写入 AI 审计（30 天/有界/可导出）。
2. **stdio 独立服务**：`attoy mcp-serve` 无窗口/无端口、随客户端结束；支持 `--data-dir`、`--access observe|ask|all`、`--allow-shell`、`--help` 参数；`attoy mcp-bridge` 做 stdio↔HTTP 桥接（`--url`、`--token` 或 `ATTOY_MCP_TOKEN`）。

## 访问级别

- `observe`：仅 Low 风险工具可见/可调用（工具列表与调用均过滤非 Low 风险工具）；
- `ask`：Low 自动放行，Medium/High 走审批门；stdio 无审批界面，只有 Low 工具与带 `--allow-shell` 的 `terminal_*` 可执行，Critical 被拒绝；
- `all`：Medium/High 直接放行；Critical 仍必须通过审批门——HTTP 模式需在界面输入确认短语，stdio 无界面时拒绝；
- 命名令牌各自携带 `observe/ask/all` 访问级别，可撤销，最多 32 个；主令牌仅允许回环客户端使用，非回环监听需 `AllowRemote` 且 token 至少 16 字符；
- 设置页主 Bearer token 存保险库（`mcp:token`）；命名令牌仅在 `mcp-tokens.json` 保存 SHA-256 哈希，明文只在创建时返回一次。

## 工具矩阵（内置 AI/CLI Agent 20 个，外部 MCP 18 个）

- 终端：`terminal_exec`、`terminal_start`、`terminal_poll`、`terminal_stop`；
- 主机/设置：`host_query`、`host_edit`、`settings_search`、`settings_set`；
- 转发：`forward_list`、`forward_create`、`forward_update`、`forward_remove`；
- 文件：`sftp_list`、`sftp_read`、`sftp_write`、`sftp_delete`、`sftp_upload`、`sftp_download`（上传/下载受 `ai_transfer_root` 本机授权目录限制）；
- 联网（仅桌面 AI 助手与 CLI Agent 临时工具桥）：`web_search`、`web_fetch`（每请求首次审批）。
- 外部 MCP（应用内 HTTP 服务、`attoy mcp-serve`）通过 `McpToolHandlerAdapter` 的 `includeWebTools=false` 过滤掉联网工具，只暴露其余 18 个工具，并直接拒绝联网工具调用。

**尚未实现**：`list_hosts`、`list_sessions`、`terminal_open`、`terminal_duplicate`、`terminal_send`、`sftp_stat`、`sftp_checksum`、`transfer_status`、`transfer_cancel`、`local_proxy_*`、`note_*`、`desktop_*`、`rzsz_status` 等旧规划工具不在当前目录中。

## 安全边界

- 默认关闭/默认回环；主 token 存保险库、命名令牌仅存哈希，不进入日志/诊断/同步。
- 所有工具调用写本地审计（工具/风险/批准/主机/参数 SHA-256 + 脱敏预览/结果预览），审计 30 天/最多 2000 条、可清空/导出。
- 审批门不是沙箱；危险操作仍需用户确认。
- 15 个客户端配置预设只生成配置片段，不自动修改用户配置。

## 边界

- 当前没有 Web 端 MCP（无 Web 版应用）；工具矩阵不包含笔记/桌面/本地代理/容器等尚未实现域；OpenCode v2 全局插件隔离受上游限制。
- 内置 AI、CLI Agent 临时工具桥与外部 MCP 共用同一 `AiToolCatalog`/`McpToolHandlerAdapter`，外部 MCP 仅按上述规则过滤联网工具，不另设一套工具实现。
