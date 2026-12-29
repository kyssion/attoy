# Attoy 安全与隐私边界（SEC-03）

> 更新日期：2026-12-29。描述当前实现的威胁模型、信任边界与已落实控制。

## 1. 信任边界

- 本机数据目录（`config.db`、`vault.json`、`known_hosts`、`logs/`、`ai-audit.jsonl`、`session-log.db`）是主要本地敏感边界。
- SSH 主机、网络中间人、远程 shell 输出、粘贴/导入文件、AI 模型输出与外部 MCP 客户端均视为**不可信输入**。
- 远程操作使用固定命令/参数校验/超时/取消/审计；不接受任意拼接 shell。
- 不提供遥测/分析上报；仅更新检查会访问 GitHub Releases（可关闭）。

## 2. 凭据与密钥

- 密码、私钥口令、OTP 种子、身份密码、API Key、云同步令牌只写入保险库或系统密钥库（macOS SecItem / Windows DPAPI / Linux secret-tool / 0600 文件回退）。
- 保险库使用 AES-256-GCM 数据密钥 + Argon2id 主密码包裹；支持锁定/解锁/修改/移除主密码。
- 主机记录只存凭据引用，不存明文密码；备份与同步默认不包含 `vault.json`/设备密钥。
- 诊断包、应用日志、AI 上下文、AI 审计与日志 ZIP 导出会脱敏私钥块、URL 凭据、Bearer/Token/密码赋值等常见形状。
- 敏感登录终端（CLI 登录等）不记录输出日志、AI 上下文、录制和会话恢复。

## 3. 主机密钥与连接

- `known_hosts` 支持普通/通配/否定/哈希/`@revoked`/`@cert-authority` 行保留；未知/变更/撤销密钥必须由用户确认；`accept-new` 只自动接受首次出现的新主机。
- 连接超时、保活、自动重连、跳板/代理/ProxyCommand 均受控；代理隧道与转发遵循固定解析。
- 当前边界：不执行 `@cert-authority` 证书密码学校验（S6 处理）。

## 4. AI / MCP

- AI Ask 只读取当前终端脱敏上下文；Agent 工具调用经 `AiApprovalGate` 按风险分级审批，Critical 需输入确认文字；会话允许可撤销。
- 高风险 Web 读取/搜索每请求首次审批；AI 工具审计写入本地 `ai-audit.jsonl`（30 天、2000 条、脱敏导出）。
- MCP HTTP 默认关闭、默认仅回环；Bearer token、命名令牌（SHA-256 哈希保存）、`observe/ask/all` 访问级别；非回环需显式允许；外部 MCP 不暴露 `web_*`。
- 上传到 SSH 主机使用临时文件 ID，模型仅见文件名/大小；需用户确认，不默认覆盖，取消即停止。
- 本机 CLI 在每运行隔离目录中执行，敏感认证凭据不进入提示词；第三方插件/外部 MCP 探测采用 fail-closed。

## 5. 同步、备份与日志

- `.attoybak` 使用 AES-256-GCM + Argon2id 的客户端加密；恢复前写 `.before-restore`；密码/篡改/版本/截断校验失败不修改数据。
- 云同步包客户端加密；同一时间仅一个后端；WebDAV/S3 拒绝 HTTPS 降级；设备设置、本机状态、密钥、审计、日志不同步。
- 应用日志按大小轮转、可配置保留天数（`log_retention_days`）；日志包导出仅包含脱敏诊断报告与轮转日志。
- 隐私掩码开关（`privacy_mask`）可遮蔽主机列表地址/用户名/名称；最近错误中心仅在内存保留最近 50 条脱敏错误摘要。
- 会话日志/命令历史/传输记录可在设置中清除；输入时间线采集默认关闭。

## 6. 审批绕过测试矩阵

- AI Ask/Agent 工具风险分级、编辑参数/仅本次/会话允许/全部允许、Critical 确认文字、取消/超时。
- MCP 访问级别 observe/ask/all、命名令牌、非回环拒绝、审计脱敏导出。
- 远程工具固定命令/参数校验/注入尝试/超时/取消。
- 只读编辑器与符号链接/权限保留、上传文件名校验与不覆盖策略。
- 自动验证见 `tests/Attoy.Tests/Ai/*`、`tests/Attoy.Tests/Mcp/*`、`tests/Attoy.Tests/App/*`。
