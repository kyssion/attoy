# ADR-002：记录级同步范围与本机除外项

- 状态：已接受（S3-0 冻结，S3-1 实现）
- 日期：2026-12-25
- 关联：K-02、K-03、K-04、A-19、D-08

## 背景

`ConfigStore` 已具备 HLC、墓碑（90 天）、`Put/Delete/Patch/Expected`、`Merge`、`Prune`、`Restore`、`Snapshot` 与 `OpenShared`。Motty 的同步按记录合并，支持 12 类范围与 7 个后端（WebDAV/S3/Gist/Gitee/Gitea/GitLab/CNB 单活），并明确哪些数据只留在本机。Attoy 需要冻结自己的范围映射与安全边界，避免把设备状态、密钥路径或云凭据同步出去。

## 决策

### 同步模型

- 同步单位是 `ConfigStore` 的 `records`（`kind` + `id` + `stamp` + `deleted` + `payload`），使用现有 HLC 合并规则：后到 stamp 胜出、未来 stamp 拒收、墓碑保留 90 天；冲突通过 `Patch`/`Expected` 在写入端避免，同步端不做字段级自动合并。
- 远端只保存**加密后的同步包**（或后端条件写的加密 blob），不保存明文记录；加密密钥/密码由用户配置，不随同步包上传。后端只负责条件写/读（WebDAV ETag、S3 ETag/版本、Git 仓库 commit/文件 sha）。
- 同步触发：启动后一次、本机记录变更后防抖（数秒）、手动「立即同步」；同一数据目录使用进程内锁，跨进程通过 `OpenShared`/文件锁避免并发写；失败分类（网络/认证/冲突/格式/限流）与重试提示。
- 拉取合并后调用 `Merge`，不覆盖本机更新的记录；远端恢复/覆盖必须走显式确认与 `.before-restore` 副本。

### 12 类同步范围（默认全开，可逐类关闭；当前实现已扩至 14 类：含笔记与文件书签）

| # | 范围 | 记录 kind / 数据 | 默认 | 备注 |
| --- | --- | --- | --- | --- |
| 1 | 设置 | `setting`（共享设置） | 开 | 仅 `SettingScope.Shared`；`device-setting` 永不同步 |
| 2 | 主机 | `host` | 开 | 含分组/标签/代理/跳板引用；凭据值在保险库，不随记录同步 |
| 3 | 快捷命令 | `snippet` | 开 | 含分组/图标/颜色/变量模板 |
| 4 | 高亮规则 | `highlight` | 开 | 含内置规则覆盖/自定义规则 |
| 5 | 输出触发器 | `trigger` | 开 | 含动作/范围/冷却；参数若入保险库则不同步 |
| 6 | 跳板路由 | `jump-route` | 开 | 引用主机 ID，不复制凭据 |
| 7 | 端口转发 | `forward` | 开 | 监听地址按设备保存的差异见下 |
| 8 | 代理配置 | `proxy-profile` | 开 | 密码入保险库，不同步 |
| 9 | 工作区模板 | `workspace-template` | 开 | 运行中的标签/分屏布局不同步 |
| 10 | 密钥链条目 | `keychain-entry` | 开 | 仅元数据/公钥/证书；私钥与口令在保险库，不同步 |
| 11 | 身份与自动填充规则 | `identity`、`autofill` | 开 | 密码/OTP 种子在保险库，不同步；规则本身同步 |
| 12 | AI 服务商配置 | `ai-provider` | 开 | API Key 在保险库，不同步；Endpoint/模型/名称同步 |
| 扩展 | 笔记/笔记文件夹 | `note`、`note-folder` | S3-5 加入 | 随 J-01 落地后纳入同一引擎 |
| 扩展（已纳入） | 文件书签/位置 Profile | `file-bookmark` | 开 | 本地/远程路径与可选主机 ID；旧本地书签存储一次性迁移为记录；不包含凭据 |
| 扩展 | 已知主机/证书 | `known-host` / 文件 | 评估后加入 | 需单独安全评审；默认不自动同步，避免信任扩散 |

### 本机除外项（永不同步）

- `device-setting` 全部（主题/语言/窗口/标签方向/快捷键覆盖/字体/本地 Shell/代理路径/云同步配置/本机免确认等）；
- `local` 表中的 `session_state`、窗口位置/尺寸、最近目录、命令历史、会话日志、AI 审计、传输记录；
- 保险库 `vault.json`、系统密钥库条目、私钥/口令/OTP 种子/API Key/代理密码/云 token；
- 本机路径（私钥文件路径、外部编辑器路径、自定义 Shell 路径、密钥文件路径）；
- 云同步凭据与后端配置本身（避免把 token 同步到远端）；
- 端口转发监听地址按设备保存的差异：记录中保存默认/规则，设备级覆盖放 `device-setting` 或本机表，不随同步覆盖其他设备。

### 后端接口

```csharp
public interface ISyncBackend
{
    string Id { get; }
    Task<SyncRemoteState?> FetchAsync(CancellationToken ct);
    Task<SyncPushResult> PushAsync(SyncRemoteState expected, byte[] encryptedPayload, CancellationToken ct);
}
```

- WebDAV 为默认/首个后端：支持默认路径、测试连接/建目录、ETag 条件写、AList/OpenList 302 重定向安全（最多 5 次、跨站不带凭据/Cookie/Referer、禁止 HTTPS→HTTP 降级）、上传/测试拒绝跨主机重定向。
- S3：endpoint/region/bucket/key/accessKey/secret(vault)/pathStyle；Gist/Gitee/Gitea/GitLab/CNB 用仓库文件/条件更新；同一时间只配置一个当前后端。
- 允许不安全 HTTP 仅作为本机显式开关并警告；备份/同步载荷始终客户端加密。

## 影响与验收

- 新增 `Attoy.Sync` 项目；`SettingsService` 提供共享/设备范围查询；`ConfigStore` 现有 API 足够，不改变 schema。
- 测试：三数据目录模拟同步收敛、墓碑传播/保留、未来 stamp 拒收、范围开关、本机除外项不进入同步包、WebDAV 条件写/302/ETag 契约测试、失败恢复与并发锁。
- 设置页「备份与同步」三子页（云同步/同步内容/备份文件）在 S3-1 实现；实现前保持「未启用」标识。
