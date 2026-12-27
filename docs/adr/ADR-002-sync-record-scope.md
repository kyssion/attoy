# ADR-002：记录级同步范围与本机除外项

- 状态：已实现
- 日期：2026-12-25（2026-12-27 按当前实现复核）
- 实现：`src/Attoy.Sync/SyncModels.cs`、`SyncSupport.cs`、各 `*SyncBackend.cs`、`src/Attoy.App/ViewModels/SettingsPageViewModel.BackupSync.cs`
- 测试：`tests/Attoy.Tests/Sync/SyncBackendsTests.cs`、`BackupAndSyncTests.cs`

## 同步模型

- 同步单位是 `ConfigStore` 的记录（`records`：kind + id + stamp + deleted + payload），使用 HLC 合并规则：较新 stamp 胜出、未来 stamp 拒收，墓碑参与合并；`ConfigLimits.TombstoneRetention` 定义 90 天，`ConfigStore.Prune` 可显式清理；同步端不做字段级自动合并。
- 远端只保存**客户端加密后的同步包**（仅含 `records`，不含 `local`/`known_hosts`/文件）；同步密码由用户配置、保存在本机保险库，不上传；后端只负责条件读写（WebDAV ETag/If-Match、S3 条件写、Gist/Gitee/Gitea/GitLab 文件 sha）。
- 同步触发：启动后一次、本机记录变更后 5 秒防抖、手动「立即同步」；同数据目录通过 `sync.lock` 独占文件锁阻止并发/多开同步；提供 `SyncFailureClassifier` 失败分类与提示。
- 拉取后调用 `Merge`，不覆盖较新本机记录；恢复/覆盖走显式确认与 `.before-restore` 副本。

## 同步范围（14 类）

`SyncScope` 枚举与 `SyncScopeMapper` 当前映射：

| 范围 | 记录 kind / 数据 | 说明 |
| --- | --- | --- |
| 设置 | `setting` | 仅 `SettingScope.Shared`；设备设置永不同步 |
| 主机 | `host` | 分组/标签/代理/跳板引用；凭据值在保险库不同步 |
| 快捷命令 | `snippet` | 分组/图标/颜色/变量模板 |
| 高亮规则 | `highlight` | 内置规则覆盖/自定义规则 |
| 输出触发器 | `trigger` | 动作/范围/冷却；参数入保险库的部分不同步 |
| 跳板路由 | `jump-route` | 引用主机 ID，不含凭据 |
| 端口转发 | `forward` | 监听地址的本机差异不覆盖其他设备 |
| 代理配置 | `proxy-profile` | 密码入保险库不同步 |
| 工作区模板 | `workspace-template` | 运行中标签/分屏布局不同步 |
| 密钥链 | `keychain-entry` | 仅元数据/公钥/证书；私钥与口令在保险库 |
| 身份与自动填充规则 | `identity`、`autofill` | 密码/OTP 种子在保险库；规则本身同步 |
| AI 服务商 | `ai-provider` | Endpoint/模型/名称；API Key 在保险库 |
| 笔记 | `note`、`note-folder` | 范围映射已存在；笔记产品 UI 当前为隐藏占位页 |
| 文件书签 | `file-bookmark` | 本地/远程路径与可选主机 ID；旧本地书签一次性迁移；不含凭据 |

`known_hosts` 不参与记录级同步（仅备份可选包含文件）。

## 本机除外项（永不同步）

- 全部 `device-setting`（主题/语言/窗口/标签栏/快捷键覆盖/字体/本地 Shell/云同步配置/本机免确认等）；
- 本机状态与独立文件：`local` 表中的 `session_state`、窗口位置/尺寸、最近目录，以及命令历史、会话日志、AI 审计、传输记录；
- `vault.json`、系统密钥库、私钥/口令/OTP 种子/API Key/代理密码/云 token；
- 本机路径（私钥路径、外部编辑器路径、自定义 Shell 路径等）；
- 云同步凭据与后端配置本身。

## 后端（当前 6 个，单活）

同一时间只配置一个当前同步后端：

1. **WebDAV**：默认路径、测试连接、ETag/If-Match 条件写；手动跟随重定向（默认最多 5 次、拒绝 HTTPS→HTTP 降级；上传/测试拒绝跨主机重定向，下载允许跨主机但不发送认证头）。
2. **S3 兼容存储**：SigV4、endpoint/region/bucket/key/accessKey/secret(vault)/pathStyle、条件写。
3. **GitHub Gist** / **Gitee 代码片段**：文件读取/条件更新。
4. **Gitea/Forgejo** 与 **GitLab** 仓库文件：按路径/分支读取与条件提交。

允许不安全 HTTP 仅作为本机显式开关并警告；备份/同步载荷始终客户端加密。**CNB 后端当前未实现。**

## 边界

- 同步范围映射包含 Notes，但笔记 UI/产品层尚未实现（隐藏占位页）；当前用户可见的同步数据主要是书签与其它已启用记录。
- 设置页在「备份与同步」分类中提供加密备份、云同步后端配置、同步范围勾选与 Motty 数据目录导入；同步配置（后端、路径、加密密码引用等）保存在本机设备设置/保险库中，不随同步上传。
