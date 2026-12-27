# ADR-001：`.attoybak` 加密备份格式

- 状态：已实现
- 日期：2026-12-25（2026-12-27 按当前实现复核）
- 实现：`src/Attoy.Sync/BackupModels.cs`、`src/Attoy.Sync/EnvelopeCodec.cs`
- 测试：`tests/Attoy.Tests/Sync/BackupAndSyncTests.cs`

## 背景

Attoy 的配置数据保存在本机数据目录：`config.db`（`records` / `local` / `meta`，HLC + 墓碑），以及可选的 `known_hosts`、配色方案目录等文件。需要一个可移植的加密备份格式，支持重装、换机或误删后恢复，同时不把保险库密文/密钥库密钥混入备份。

## 决策

采用单文件 JSON 信封 + **AES-256-GCM** 加密 + **Argon2id** 密钥派生的 `.attoybak` 格式；写入采用临时文件 + 原子替换，权限 0600。

- **信封**：`format = "attoybak"`、`version`、`createdAt`、`appVersion`、KDF 参数（salt/memory/iterations/parallelism）、AES-GCM nonce/tag 与 base64 密文；AAD 固定覆盖格式/版本语义。密码为空拒绝导出。
- **加密**：KDF 参数有范围校验；默认 Argon2id 64 MiB / 3 次 / 并行 4；密码不写入日志、诊断或命令行参数。
- **载荷**：`records`（保留原始 kind/id/HLC stamp/deleted 与 base64 JSON payload，含墓碑便于恢复合并）、可选 `files`（`known_hosts`、`schemes` 配色文件）；API 另有 `IncludeLocal` 选项（导出 `local` 表但排除 `session_state`），当前设置页 UI 导出未启用该选项。`vault.json` 与系统密钥库密钥**不包含**在备份中。
- **恢复**：校验信封/版本/KDF/长度上限/密文 tag，解密并校验载荷，预览记录/墓碑/文件统计，用户确认后恢复；恢复前写 `.before-restore` 安全副本；任何校验失败不得修改现有数据。高版本明确拒绝并提示升级。当前导入只恢复 `records` 与 `known_hosts`/`schemes` 文件，不写回 `local` 值。
- **不支持**：不直接兼容导入 Motty `.mottybak`；Motty 数据通过独立的只读导入器（`MottyDataImporter`）导入主机/快捷命令/高亮/known_hosts/配色方案。

## 边界

- 备份恢复不做字段级冲突合并，采用记录级恢复/HLC 语义。
- 仓库内不包含真实密码/密钥；测试覆盖往返、错误密码、篡改、截断、版本拒绝、`.before-restore` 与原子写。
