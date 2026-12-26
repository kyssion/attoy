# ADR-001：`.attoybak` 加密备份格式

- 状态：已接受（S3-0 冻结，S3-1 实现）
- 日期：2026-12-25
- 关联：K-01、K-04、D-04、D-08

## 背景

Attoy 的配置数据保存在本机 `config.db`（`records` / `local` / `meta`，HLC + 墓碑），另有 `known_hosts`、`vault.json` 与数据目录下的配色文件。当前没有可移植的加密备份格式，重装、换机或误删后无法恢复；Motty 使用 `.mottybak`，但 Attoy 需要自己的格式与版本策略。

## 决策

采用**单文件 JSON 信封 + AES-256-GCM 加密 + Argon2id 密钥派生**的 `.attoybak` v1 格式。文件扩展名 `.attoybak`，UTF-8 JSON，写入使用临时文件 + 原子替换，权限 0600。

### 信封（明文可见，不含敏感内容）

```json
{
  "format": "attoybak",
  "version": 1,
  "createdAt": "2026-12-25T12:00:00.0000000+00:00",
  "appVersion": "0.1.0",
  "kdf": {
    "algorithm": "argon2id",
    "salt": "<base64 16 bytes>",
    "memoryKiB": 65536,
    "iterations": 3,
    "parallelism": 4
  },
  "cipher": {
    "algorithm": "aes-256-gcm",
    "nonce": "<base64 12 bytes>",
    "tag": "<base64 16 bytes>"
  },
  "ciphertext": "<base64>"
}
```

- AAD 固定为 ASCII `attoybak-v1`，同时覆盖格式/版本语义；信封字段（除密文外）在解密后需与载荷中的 `format`/`version` 一致。
- KDF 参数范围与 `VaultStore` 相同：`memoryKiB` 1024–1048576、`iterations` 1–20、`parallelism` 1–64、salt ≥ 8 字节；默认 64 MiB / 3 / 4。测试可使用 `TestFast` 等价参数，但生产导出不得低于默认值。
- 密码为空时拒绝导出（`.attoybak` 必须加密）；密码不写入日志、诊断或命令行参数。

### 明文载荷（加密后）

```json
{
  "format": 1,
  "schemaVersion": 1,
  "createdAt": "...",
  "createdByDevice": "<device id>",
  "appVersion": "...",
  "includeSecrets": false,
  "records": [
    { "kind": "host", "id": "host_...", "stamp": "...", "deleted": false, "payload": "<base64 JSON>" }
  ],
  "local": { "<key>": "<base64>" },
  "files": {
    "known_hosts": "<base64 or omitted>",
    "schemes": { "<name>": "<base64>" }
  }
}
```

- `records` 包含全部记录（含墓碑，保留 HLC stamp 以便合并/恢复）；`payload` 为原始 JSON 字节的 base64，避免二次转义破坏字节一致性。
- `local` 仅包含明确选择的设备本机值（默认不包含 `session_state`、窗口状态、快捷键覆盖等本机状态）；S3-1 实现先导出 `local` 中非敏感且可移植项，恢复时按白名单合并。
- `files` 为可选扩展：`known_hosts` 与 `schemes/*.xresources` 以 base64 保存；`vault.json` 与系统密钥库**不进入备份**（凭据由用户另行迁移或重新输入；`includeSecrets` 仅表示是否包含记录中已有的非保险库字段，不包含保险库密文）。
- 恢复流程：
  1. 校验信封结构、版本、KDF 参数、密文长度上限（64 MiB）与 GCM tag；
  2. 解密并校验载荷 JSON、`format`/`schemaVersion`、记录数量与单条 payload 上限；
  3. 预览（记录数/类型统计、冲突数、是否含本机值）；
  4. 用户确认后调用 `ConfigStore.Restore`（保留 `.before-restore` 安全副本），再写回可选文件（同样原子写）；
  5. 任何一步失败不得修改现有数据；恢复后重新加载设置/主机/保险库状态。
- 版本策略：`version` 为信封格式版本，`schemaVersion` 为载荷结构版本；遇到更高版本明确拒绝并提示升级 Attoy，不尝试猜测。旧版本通过显式迁移函数升级，不静默丢弃未知字段。
- 导入 Motty `.mottybak` 不在此格式内强行兼容；S3-1 先做只读评估/独立导入器，失败时给出明确原因。

## 备选方案

1. **直接复制 `config.db`**：简单但无法加密、无法跨版本、无法选择性导出，且包含本机状态/墓碑语义不清晰；拒绝。
2. **zip + 加密 zip**：跨平台库支持不一致、AES 强度/元数据泄漏与流式认证弱于 AES-GCM；拒绝。
3. **复用 `vault.json` 封装**：保险库密钥在系统密钥库，备份需要独立密码可移植；不直接复用。

## 影响与验收

- 新增 `Attoy.Sync` 项目承载备份/恢复与同步；`Attoy.Security` 可复用 Argon2id 依赖或提供共享 KDF 辅助。
- 测试：往返（记录/墓碑/本机值/文件）、错误密码、篡改密文/tag、截断/超长、未知版本、空密码拒绝、恢复前 `.before-restore`、原子写失败不破坏原文件、日志/诊断不含密码与明文载荷。
- 文档：`docs/attoy-status-and-roadmap-v3.md` S3-1 验收；设置页备份/恢复入口在实现后替换占位说明。
