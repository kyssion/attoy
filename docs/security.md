# Attoy 安全与隐私边界（SEC-03）

> 更新日期：2026-12-30（批次 16）。描述当前实现的威胁模型、信任边界与已落实控制；批次 13 审计发现的问题已在批次 14/15 修复或继续如实标注边界。

## 1. 信任边界

- 本机数据目录（`config.db`、`vault.json`、`known_hosts`、`logs/`、`ai-audit.jsonl`、`session-log.db`、`command-history.json`、`mcp-tokens.json`）是主要本地敏感边界。
- SSH 主机、网络中间人、远程 shell 输出、粘贴/导入文件、AI 模型输出与外部 MCP 客户端均视为**不可信输入**。
- 远程操作使用固定命令/参数校验/超时/取消/审计；不接受任意拼接用户或模型文本到 shell；远程文件链接下载的 `~` 通过固定命令 `printf '%s' "$HOME"` 解析。
- 不提供遥测/分析上报；仅更新检查访问 GitHub Releases（可关闭）。

## 2. 凭据与密钥

- 密码、私钥口令、OTP 种子、身份密码、API Key、云同步令牌只写入保险库或系统密钥库（macOS SecItem / Windows DPAPI / Linux secret-tool / 0600 文件回退）。
- 保险库使用 AES-256-GCM 数据密钥 + Argon2id 主密码包裹；支持锁定/解锁/修改/移除主密码。
- 主机记录只存凭据引用，不存明文密码；导入器发现明文/解锁后的密码仅在用户确认且保险库已解锁时写入保险库（主机记录只保存引用），未确认或保险库锁定则仅导入主机并丢弃明文；备份与同步默认不包含 `vault.json`/设备密钥。
- 诊断包、应用日志、AI 上下文、AI 审计与日志 ZIP 导出会脱敏私钥块、URL 凭据、Bearer/Token/密码赋值等常见形状（旧日志未二次脱敏的边界见第 5 节）。
- 敏感登录终端（CLI 登录等）不记录输出日志、AI 上下文、录制和会话恢复。

## 3. 主机密钥与连接

- `known_hosts` 支持普通/通配/否定/哈希/`@revoked`/`@cert-authority` 行保留；未知/变更/撤销密钥必须由用户确认；`accept-new` 只自动接受首次出现的新主机。
- 连接超时、保活、自动重连、跳板/代理/ProxyCommand 均受控；代理隧道与转发遵循固定解析。
- 当前边界：不执行 `@cert-authority` 证书密码学校验（S6 处理）。

## 4. AI / MCP

- AI Ask 只读取当前终端脱敏上下文；Agent 工具调用经 `AiApprovalGate` 按风险分级审批，Critical 需输入确认文字；会话允许可通过 UI 按钮或命令撤销。
- 高风险 Web 读取/搜索每请求首次审批；AI 工具审计写入本地 `ai-audit.jsonl`（30 天、2000 条、脱敏导出）。
- MCP HTTP 默认关闭、默认仅回环；Bearer token、命名令牌（SHA-256 哈希保存）、`observe/ask/all` 访问级别；非回环需显式允许；外部 MCP 不暴露 `web_*`。
- 上传到 SSH 主机使用临时文件 ID，模型仅见文件名/大小；需用户确认，不默认覆盖，取消即停止。
- 系统通知点击聚焦回调（macOS `terminal-notifier`/Linux `notify-send --wait`/Windows 气泡）仅重新聚焦对应 Attoy 终端标签，不携带凭据或终端内容；缺少平台通知工具时回退普通通知。
- 复制标签/窗格复用底层 `ISshSession` 时只共享已认证连接并跳过启动/登录命令，引用计数确保最后一个会话关闭才释放；不绕过主机密钥/认证流程。
- 本机 CLI 在每运行隔离目录中执行，敏感认证凭据不进入提示词；第三方插件/外部 MCP 探测采用 fail-closed；Unix 上以脚本化真实子进程测试验证模型探测成功/失败回退，真实第三方 CLI 互调仍为外部验证边界。
- AI lifecycle hooks（批次 15）：仅本机设备设置 `ai_lifecycle_hooks`（不参与同步），用户显式配置本地 shell 命令并在 `run_started/completed/failed/cancelled` 与工具审批事件上执行；命令长度 ≤2000、禁止控制字符、最多 16 条、5 秒超时并杀进程树；stdin 仅传事件 JSON，`detail` 经 `AiContextSanitizer` 脱敏，同时提供 `ATTOY_AI_HOOK_EVENT/TOOL` 环境变量；hooks 不进入模型上下文、不自动执行远程操作，用户需自行审计本机命令。

## 5. 同步、备份、日志与诊断

- `.attoybak` 使用 AES-256-GCM + Argon2id 的客户端加密；恢复前写 `.before-restore`；密码/篡改/版本/截断校验失败不修改数据。
- 云同步包客户端加密；同一时间仅一个后端；WebDAV/S3 拒绝 HTTPS 降级；设备设置、本机状态、密钥、审计、日志不同步；新增共享设置（`terminal_sixel_advertise`/`terminal_force_cursor_style`）随设置范围同步，设备设置（如 `window_title_follow_session`）保持本机。
- 应用日志按大小轮转并脱敏；`log_retention_days` 在启动时清理，修改设置时**立即**清理过期日志；设置→关于提供“清理应用日志”按钮，删除活动/轮转 `attoy.log*` 与 `crash-*.log`。
- **隐私掩码已生效**：`privacy_mask` 开关在启动与设置变更时通过 `ApplyPrivacyMask` 刷新主/侧主机页，`HostsPageViewModel.Reload` 传递隐私标志，遮蔽 `HostListItem` 的名称/地址/用户名（代码与 `S4Batch14ClosureTests` 覆盖）。
- **诊断包敏感项审核**：设置→关于展示诊断内容审核清单（包含项/不包含项/脱敏策略/本地写入说明），可点击“预览脱敏报告”在导出前查看 `DiagnosticsService.CreateReport` 结果（UI 仅显示，报告写入本地 `diagnostics/`，不上传）。
- **最近错误**：`AppLog.RecentErrors` 保留最近 50 条脱敏摘要，设置页在可滚动区域完整显示并提供清空按钮；不再只显示前 10 条。
- 日志包导出包含诊断报告与按大小截取的日志目录文件；`LogBundleService` 打包旧日志/外部文件时不做二次脱敏（依赖 `AppLog` 写入时脱敏）——仍是明确边界。
- 会话日志/命令历史/传输记录可在设置中清除；输入时间线采集默认关闭；可选输入时间线与命令历史在写入前经 `SessionLogRedactor` 脱敏，关闭原因不包含连接异常原始文本。

## 6. 审批绕过测试矩阵

以下矩阵按回归测试类映射（批次 14 校正，不再是空泛条目汇总）：

| 控制项 | 自动化覆盖位置 |
| --- | --- |
| AI Ask/Agent 工具风险分级、编辑参数/仅本次/会话允许/全部允许、Critical 确认文字、取消/超时、会话审批撤销 | `tests/Attoy.Tests/Ai/AiAgentAndApprovalTests.cs`、`AiS25ClosureTests.cs`、`AiTests.cs` |
| AI 上下文脱敏/预算、附件上传确认、笔记 `@` 提及脱敏；笔记图片限 data URI/路径根/大小/像素上限，笔记 MCP 访问级别与版本校验，笔记本机路径/草稿不进入同步/备份 | `tests/Attoy.Tests/Ai/AiAttachmentAndMentionTests.cs`、`S4AuditClosureTests.cs`、`S4Batch14ClosureTests.cs`、`S5Batch20NotesIntegrationTests.cs` |
| 本机 CLI 隔离/探测/认证/模型保留边界 | `tests/Attoy.Tests/Ai/AiCliAdapterTests.cs`、`S4AuditClosureTests.cs`、`S4Batch14ClosureTests.cs`、`S4Batch15ClosureTests.cs`（7 适配器 Unix 脚本化进程） |
| AI lifecycle hooks 校验/脱敏/超时/仅本机 | `tests/Attoy.Tests/App/S4Batch15ClosureTests.cs`（Parse/Save/真实子进程/助手事件） |
| MCP 访问级别 observe/ask/all、命名令牌、非回环拒绝、审计脱敏导出 | `tests/Attoy.Tests/Mcp/*`（含 HTTP 会话、stdio、令牌与访问级别测试） |
| 隐私掩码列表与设置即时刷新、密码提示后台通知不泄露文本、日志清理/保留/诊断预览 | `tests/Attoy.Tests/App/S4Batch14ClosureTests.cs`、`S4CompletionTests.cs` |
| 远程工具固定命令/参数校验/注入尝试/超时/取消 | `tests/Attoy.Tests/Remote/*`、`tests/Attoy.Tests/Ssh/*`、`tests/Attoy.Tests/App/S4CompletionTests.cs` |
| 只读编辑器、符号链接/权限保留、上传文件名校验、不覆盖与原子替换 | `tests/Attoy.Tests/App/S4CompletionTests.cs`、`S4AuditClosureTests.cs`、`S34FileRenameConflictTests.cs`、`S34DownloadDestinationTests.cs` |
| 导入明文密码确认后仅入保险库且不回显 | `tests/Attoy.Tests/App/S4AuditClosureTests.cs`、`Import/*` |

该矩阵仍为测试类级映射，不是逐用例 ID 报告；真实外部客户端/真机验证见 `docs/windows-validation.md` 与 `docs/testing.md` 边界说明。
