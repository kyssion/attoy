# ADR-003：MCP HTTP/stdio 访问模型与工具分层

- 状态：已接受（S3-0 冻结，S3-2 实现）
- 日期：2026-12-25
- 关联：I-05、I-06、I-07、I-03、I-04、D-08

## 背景

Attoy 已有 AI 服务商、Ask/Agent、风险分级审批门、13 个工具与本地审计，但 MCP 入口（HTTP 服务、工具矩阵、stdio `mcp-serve`/`mcp-bridge`）完全空白。Motty 的 MCP 默认关闭、默认回环、bearer token、会话隔离、访问级别与审计，并区分窗口版 HTTP 与独立 stdio 服务。Attoy 需要冻结自己的安全模型，避免外部 agent 绕过审批或越权访问主机/文件。

## 决策

### 两个入口

1. **HTTP MCP（窗口版）**：默认关闭；默认监听 `127.0.0.1:17890`；必须 bearer token；`Mcp-Session-Id` 隔离会话；非回环监听需显式警告 + 命名令牌；不暴露给 Web 版；审计保留 30 天（本地有界，不入同步/备份）。
2. **stdio 独立服务**：`attoy mcp-serve` 无窗口、无端口、随客户端结束；`--data-dir` 指定数据目录；`--host` 授权过滤与撤销即时生效；权限级别/`--allow-shell` 等参数显式开启；不启动 ProxyCommand/代理命令；`attoy mcp-bridge` 做 stdio↔HTTP 桥接。

### 访问级别

- `observe`：只读工具（`list_hosts`、`list_sessions`、`host_query`、`settings_search`、`forward_list`、`sftp_list/read`、`note_query` 等）。
- `ask`：写操作/命令执行必须走审批门（与内置 Agent 共用 `AiApprovalGate` 风险分级、编辑参数、仅本次/本次会话允许、Critical 确认文字）。
- `all`（全部允许）：仅显式开启并持续红字提示；MCP 首次启用/全部允许需风险确认；不持久化为默认；不绕过 Critical 确认与审计。
- 工具按入口分层：HTTP 窗口版可访问已授权主机/会话；stdio 独立服务按 `--host` 授权过滤，未授权主机不列出、不可连接；`list_sessions`（窗口版打开会话）与 `list_hosts`（已授权保存主机）语义分离。

### 工具矩阵（按矩阵 I-06 落地）

- 会话/终端：`list_sessions`、`list_hosts`、`terminal_open`、`terminal_duplicate`、`terminal_exec`、`terminal_send`、`terminal_start`、`terminal_poll`、`terminal_stop`。
- 文件：`sftp_list`、`sftp_read`、`sftp_write`、`sftp_delete`、`sftp_upload`、`sftp_download`、`sftp_stat`、`sftp_checksum`、`transfer_status`、`transfer_cancel`（上传/下载需本机目录授权与传输根目录限制）。
- 主机/设置：`host_query`、`host_update`（仅标签/用户名等安全字段）、`settings_search`、`settings_set`（注册表校验）。
- 转发/代理：`forward_list`、`forward_create`、`forward_update`、`forward_remove`、`forward_start`、`forward_stop`、`local_proxy_status/start/stop/test`。
- 笔记/终端传输：`note_query`、`note_edit`、`rzsz_status`（随 J-01/B-16 落地）。
- 桌面：`desktop_screenshot`、`desktop_act`（随 G-01 落地，仅原生桌面）。
- 每个工具声明 JSON Schema、风险级别、影响说明、输出上限/分页、超时/取消与审计摘要；未知工具/非法参数拒绝并审计。

### 安全边界

- 默认关闭、默认回环；非回环必须显式警告并配置命名令牌；token 只存本机/保险库，不进入日志/诊断/同步。
- 所有工具调用写本地审计（工具、风险、批准/执行、主机、参数 SHA-256 + 脱敏预览、结果预览）；审计 30 天保留/有界/可清空/可导出（脱敏）。
- MCP 不暴露给 Web 版；stdio 不读取/启动 ProxyCommand；应用锁定时结束 MCP 客户端终端（与 Motty 语义对齐，S3-2 评审确认）。
- 审批门不是沙箱：文档明确说明；危险操作仍需用户确认；Critical 不可「全部允许」。
- 15 个客户端配置预设（Claude Desktop/Claude Code/Cursor/Windsurf/VS Code 等按矩阵）只生成配置片段，不自动改用户配置。

## 影响与验收

- 新增 `Attoy.Mcp`（或 App 内独立模块）复用 `Attoy.Ai` 的 `AiTool`/`AiToolHost`/`AiApprovalGate`/`AiAuditLog`；HTTP 服务器用 ASP.NET Core 或轻量 `HttpListener`（需评估三平台/无管理员权限/端口绑定）。
- 测试：默认关闭/回环/token 拒绝、session 隔离、非回环警告、stdio 授权过滤与撤销、工具风险/审批绕过、审计脱敏/保留、真实 MCP 客户端 e2e（HTTP + stdio）。
- 设置页 MCP 分类在 S3-2 实现前保持「未启用」标识，不显示假开关。
