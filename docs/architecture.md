# Attoy 架构说明

> 快照日期：2026-12-27。仅描述当前源码实际存在的结构与契约。

## 1. 解决方案与项目

解决方案 `Attoy.slnx` 包含 12 个源码项目与 1 个测试项目，目标框架统一为 `net10.0`，启用 Nullable 与 `TreatWarningsAsErrors`。

| 项目 | 当前行数（C#+AXAML） | 职责 |
| --- | ---: | --- |
| `src/Attoy.App` | 37,469 | Avalonia 12 桌面应用：页面/对话框/控件、对话框服务、文件面板与编辑器、终端渲染、AI 工具与审批接线、MCP 宿主、平台集成、设置与状态编排 |
| `src/Attoy.Core` | 4,460 | 记录/设置注册表、主机/转发/跳板/代理/快捷命令/工作区/高亮/触发器/身份/自动填充/命令历史/日志模型与 Catalog；JSON 补丁；数据目录解析 |
| `src/Attoy.Protocols.Ssh` | 2,807 | Tmds.Ssh 0.91.0 适配：会话、known_hosts、PPK、SFTP/SCP、转发、ProxyCommand、代理隧道、exec 通道、Shell 集成启动器、流量统计 |
| `src/Attoy.Terminal` | 2,128 | 自绘 VT/xterm 解析核心、输入编码、搜索/选区、配色方案、高亮与输入兼容性检查 |
| `src/Attoy.Sync` | 2,061 | `.attoybak` 加密备份/恢复、记录级同步引擎、6 个同步后端、Motty 数据只读导入 |
| `src/Attoy.Import` | 1,697 | OpenSSH config/PuTTY/Xshell/MobaXterm/WinSCP/WindTerm/Electerm/Tabby/Excel 主机导入器与 SSH Config 双向同步 |
| `src/Attoy.Infrastructure` | 1,069 | SQLite `config.db` 记录存储（records/local/meta、WAL、HLC、墓碑、合并、快照、恢复副本、OpenShared）与本地 `session-log.db` |
| `src/Attoy.Security` | 1,055 | AES-256-GCM 保险库、Argon2id 主密码、应用锁、macOS SecItem / Windows DPAPI / Linux secret-tool / 文件密钥库 |
| `src/Attoy.Ai` | 3,334 | AI 服务商模型/Catalog/HTTP 客户端、11 个服务商预设、附件、7 个本机 CLI 适配器与事件解析、风险分级、审批门、上下文脱敏、CLI 兼容性探测 |
| `src/Attoy.Remote` | 880 | 远程资源采样（固定脚本 + 有界解码）与远程进程固定命令/解析 |
| `src/Attoy.Mcp` | 879 | MCP JSON-RPC 2.0 会话、loopback-first HTTP 服务、stdio 服务、桥接、命名令牌与访问级别、15 个客户端配置预设 |
| `src/Attoy.Protocols.Local` | 356 | 基于 Porta.Pty/ConPTY 的本地 Shell 会话、Shell 探测与本地 Bash/Zsh/PowerShell 集成钩子 |
| `tests/Attoy.Tests` | 21,407 | MSTest 4 单元测试、VM 测试、Headless Avalonia 冒烟、性能回归、e2esshd gated 集成测试 |

当前合计：`src` 58,195 行 + `tests` 21,407 行 = **79,602 行**（不含 `bin`/`obj`）。

## 2. 应用组装与 UI 结构

- **组装方式**：`AppServices.OpenDirectory/OpenDefault` 手工创建 `ConfigStore`、`SettingsService`、`HostCatalog`、各 Catalog、`VaultStore`、`SessionLogStore`、`CommandHistoryStore`、`McpTokenStore`、`TransferHistoryStore`、`FileBookmarkStore`、`Lock` 等对象；没有引入第三方 DI 容器。
- **UI 框架**：Avalonia 12 + CommunityToolkit.Mvvm 源生成属性/命令；`MainWindowViewModel` 以 partial 拆分主题/Toast/语言与命令面板逻辑；`SettingsPageViewModel` 按 AI、自动化、备份同步、MCP 拆分 partial；`TerminalWorkspaceViewModel` 管理多标签/分屏/会话生命周期。
- **导航页面**（12 个可见真实页面 + 1 个隐藏占位页）：
  - 主机、终端、工作区、监控台、会话日志、密钥链、跳板路由、代理配置、端口转发、已知主机、快捷命令、设置。
  - 笔记：隐藏占位页，无产品功能。
- **设置中心**：12 个分类（通用、外观、终端、连接、文件传输、安全与密钥、备份与同步、AI 助手、MCP、快捷键、更新、关于），共 **92 项**已注册设置（22 共享 / 70 设备级）。
- **平台集成**：单实例 IPC（Unix socket/Named pipe）与多窗口、`--reuse-window`/`--new-window`、窗口状态记忆、关闭到托盘、全局热键、系统通知、URL Scheme/`.xsh` 解析与注册脚本、GitHub Releases 更新检查。

## 3. 数据目录与存储

`DataDirectory` 解析优先级：`ATTOY_DATA_DIR` → 可写的便携目录 `attoy-data/`（与可执行文件同目录）→ 平台默认目录（macOS `~/Library/Application Support/attoy`、Linux `$XDG_CONFIG_HOME/attoy` 或 `~/.config/attoy`、Windows `%APPDATA%/attoy`）。

数据目录中的主要文件/子目录：

| 名称 | 用途 |
| --- | --- |
| `config.db` | SQLite 记录库：`records` / `local` / `meta`；WAL；HLC stamp；墓碑与合并；快照/恢复副本；跨进程 `OpenShared` |
| `session-log.db` | 本地会话日志 SQLite 数据库 |
| `command-history.json` | 本地命令历史 |
| `mcp-tokens.json` | MCP 命名令牌（哈希/访问级别/撤销状态） |
| `vault.json` | AES-256-GCM 加密的保险库密文；数据密钥由系统密钥库或 Argon2id 主密码包裹 |
| `known_hosts` | OpenSSH 格式 known_hosts（支持通配/否定/哈希/`@revoked`/`@cert-authority` 保留） |
| `schemes/` | 可选终端配色方案目录（备份可包含） |
| `logs/` | 轮转应用日志（脱敏） |
| `ai-audit.jsonl` | AI/MCP 工具审计日志（30 天保留、脱敏导出） |
| `ai-cli/` | 本机 CLI Agent 的隔离运行工作目录 |

**记录存储**：`ConfigStore` 提供 `Put/Delete/Patch/Expected/ExpectedKinds/Local/LocalPatch/MergeLocal/ExpectedLocal`、`Merge`、`Prune`、`Restore`（写 `.before-restore` 副本）、`Snapshot`、`DataVersion`、`RestoreRecords`。`AttoyJson` 使用 camelCase 与 snake_case 枚举；记录 payload 以原始 JSON 字节保存。

**记录类型**：host、forward、jump-route、proxy-profile、keychain-entry、snippet、workspace-template、highlight、trigger、identity、autofill、ai-provider、file-bookmark；`note`/`note-folder` 仅用于同步范围/预留，`known-host` 使用独立文件实现。

## 4. 安全与凭据

- **保险库**：`vault.json` 使用 AES-256-GCM（随机 256 位数据密钥）；系统密钥库按平台选择 macOS SecItem（直接 Security.framework P/Invoke）、Windows DPAPI（CryptProtectData）、Linux `secret-tool`、文件回退（0600）；主密码使用 Argon2id 包裹数据密钥；支持锁定/解锁/修改/移除主密码。
- **应用锁**：独立 Argon2id 校验，锁屏遮罩与全局锁定快捷键（`Ctrl/Cmd+Shift+L`）。
- **密钥链与 OTP**：`keychain-entry` 元数据/公钥/证书；私钥与口令在保险库；密钥链页支持 Ed25519 生成、导入/导出口令私钥、复制、证书、显示私钥、OTP 生成、部署 `authorized_keys`；支持 TOTP/HOTP。
- **主机密钥**：`KnownHostsStore` 解析/匹配/删除 OpenSSH known_hosts；连接时先确认主机密钥再发送凭据；未知/变更/撤销提示；`accept-new` 仅自动信任新主机。
- **登录后自动化**：`Host.LoginSteps` 每步 `Expect/Send`（最多 32 步，Expect 1–256，Send ≤1024，禁止控制字符）；`LoginStepRunner` 顺序匹配（大小写不敏感、剥离 ANSI、8192 缓冲、跨 chunk 安全），`{password}` 使用登录后凭据；无 LoginSteps 时保留单次密码提示自动应答。
- **凭据存储边界**：密码/私钥口令/OTP 种子/API Key/云 token 等存保险库或系统密钥库；主机记录仅保存凭据引用；日志/诊断对常见密钥与赋值做脱敏。
- **当前安全限制**：`@cert-authority` 证书未做实际校验；无 retrust/算法选择器；无自定义 agent socket、agent 转发实际通道；无 Touch ID/Windows Hello；登录步骤不支持等待/OTP/正则。

## 5. SSH、协议与转发层

- **传输库**：Tmds.Ssh 0.91.0（`Attoy.Protocols.Ssh` 封装）；`ISshSession` 抽象暴露连接、Shell、SFTP、exec 通道与四类转发。
- **认证与主机**：密码、加密私钥、SSH agent、Kerberos GSSAPI 标志、多问题 keyboard-interactive、PPK v2/v3、用户证书自动发现、FIDO2（通过系统 agent）；主机字段含代理、跳板、环境变量、编码、保活、重连、X11/agent 转发标志等。
- **跳板/代理**：多级 ProxyJump 链（逐跳认证、主机密钥与循环检测）；命名 SOCKS5/HTTP CONNECT 代理配置与全局默认代理；`ProxyCommand` 子进程桥接；HTTP CONNECT 隧道解析保留与响应同包的 SSH banner。
- **端口转发**：本地/远程/SOCKS5/HTTP CONNECT 四类规则，`ForwardManager` 状态机、真实字节统计、Waiting 自动续启、随会话清理。
- **文件协议**：`IFileBackend` 统一本地/SFTP/SCP/受限 sudo 后端；SFTP 支持列表、上传下载、`.attoy-part` 续传与 SHA-256 前缀校验、权限/属主、重命名覆盖语义、修改时间读写（本地/SFTP）、归档命令执行；SCP 提供无 SFTP 服务器的回退（无续传、无属主修改），手动模式支持列表/上传/下载/重命名/删除等限定命令。
- **非 SSH 协议**：HostProtocol 枚举中的 Telnet/Serial/Adb/Ftp/Mosh/Et/Rdp/Vnc/Spice 当前没有连接后端；`SshConnectionFactory` 对非 SSH 协议返回明确不支持错误。
- **本地终端**：Porta.Pty/ConPTY 会话；本地 Bash/Zsh 私有启动配置与 OSC 133/OSC 7；本地 PowerShell 提示符/目录集成。

## 6. 终端引擎与终端 UI

- `Attoy.Terminal.TerminalEmulator`：UTF-8 流式解码、VT/ANSI 解析、SGR 颜色/属性、备用屏、可配有界/无界回滚、宽字符/组合字符、插入/删除/滚动区、自动换行、resize 软换行重排、鼠标模式（X10/SGR/urxvt）、括号粘贴、应用光标键、焦点上报、DECSCUSR、同步输出延迟、Kitty 键盘基础/CSI-u、OSC 0/2/7/8/52 策略、DA1/DSR 等。
- `TerminalControl`：Avalonia 自绘网格渲染；拖选/双击选词/跨回滚复制、选择高亮、右键菜单、滚轮回看/页码回滚、查找高亮（大小写/整词/正则/跨行）、链接识别（OSC 8/HTTP/文件路径/`vscode://`/本地与远程路径）、字号缩放、输入法客户端预编辑与候选位置、基础无障碍节点。
- 配色：11 套内置方案，深浅外观独立选择并实时应用所有标签。
- 终端工作区：多标签/窗格/分屏/广播/恢复/标签颜色图标锁定/重命名/关闭其他/右侧/拖拽排序/跨窗口移动/垂直侧栏；命令面板、新标签选择器、可自定义快捷键、Toast、通知。
- 终端生产力：命令块捕获面板（基于 OSC 133）、自定义高亮、基础输出触发器、快捷命令模板、输出日志、会话日志 SQLite、`.cast` 录制/回放、命令历史与补全、输入兼容确认、密码提示自动填充。

## 7. 文件工作台、编辑器与传输

- **文件面板/双栏**：`FilePanelViewModel` 组合本地与远程 `FileBrowserViewModel`、共享 `TransferQueueViewModel`；支持 SFTP 自动回退 SCP、跟随终端目录/面板跟随终端、固定下载目录、单文件「另存为…」、本地/远程「系统显示」、sudo 提权开关、保存传输冲突策略与 `sftp_*` 设置。
- **文件操作**：统一 `IFileBackend`；新建文件/目录、重命名（`overwrite` 冲突语义，SFTP/SCP/本地一致）、普通删除/强制删除、权限/属主（Unix；SCP 不支持属主，Windows 本地不支持）、压缩/解压（本地 `System.Formats.Tar`/`ZipArchive`，远端固定命令）、属性/递归大小、文件名跨平台校验（非法字符/控制字符/Windows 保留名/255 上限/末尾空格点）。
- **传输队列**：`TransferQueueViewModel` 并发槽、暂停/继续/取消/重试、原子 partial + 续传校验、文件夹递归聚合进度/限制（100,000 项、128 层）、tar.gz 压缩上传与远端解压回退、修改时间保留（`PreserveTimes`，本地/SFTP，失败追加状态）、任务级冲突策略覆盖；`TransferHistoryStore` 保存最多 500 条本地历史并支持 CSV/JSON 导出。
- **sudo 后端**：`SudoFileBackend` 通过 `ISudoCommandExecutor` 运行固定 `sudo -S -p '' -- ...` 命令，密码只经 stdin 传入；支持列目录/读取下载/创建目录/新建空文件/删除/重命名；上传、归档、权限/属主等不支持。`FilePanelViewModel.EnableSudoAsync` 验证密码后替换远程浏览器，`DisableSudoAsync` 恢复原 SFTP/SCP 后端；密码只存在于当前后端对象内存。
- **编辑器**：`FileEditorViewModel` 保存规范文本 `Text` 与显示文本 `DisplayText`；正常编辑时同步，折叠时 `DisplayText` 使用占位行并只读；支持 15 编码、保存前哈希冲突与强制覆盖、查找替换、行操作/注释、跳转行/自动换行、智能缩进/配对输入、状态栏光标/括号匹配、JSON 与花括号语言缩进格式化、花括号折叠、Myers diff、外部编辑会话（私有临时目录/300ms 静默/哈希校验）、Markdown 解析与富预览（表格/独立图片/滚动同步）、图片探测/预览。编辑器工作区由 `EditorWorkspaceViewModel`/`EditorWorkspaceWindow` 提供多标签、脏标签关闭确认与生命周期释放。
- **编辑行号/折叠**：`EditorViewportMath` 根据 `TextPresenter` 原点与视口计算可见行范围；`FileEditorView` 虚拟化行号槽与半透明当前行高亮，自动换行时隐藏；折叠占位显示，只读。

## 8. AI 与 MCP

- **AI 服务商**：`ai-provider` 记录保存名称、类型（OpenAI 兼容/Anthropic/本机 CLI）、Endpoint、模型、API Key 保险库引用、CLI 适配器/路径；11 个预设（Claude、OpenAI、Gemini、DeepSeek、Kimi、Qwen、Zhipu、MiniMax、OpenCode、Ollama、Infistar）。
- **AI 工具**：`AiToolCatalog.CreateDefault()` 注册 20 个工具：`terminal_exec`、`terminal_start`、`terminal_poll`、`terminal_stop`、`host_query`、`host_edit`、`settings_search`、`settings_set`、`forward_list`、`forward_create`、`forward_update`、`forward_remove`、`sftp_list`、`sftp_read`、`sftp_write`、`sftp_delete`、`sftp_upload`、`sftp_download`、`web_search`、`web_fetch`。
- **审批与审计**：`AiApprovalGate` 按风险分级审批；`AiAuditLog` 记录工具/风险/批准/参数摘要/结果预览（30 天/有界/脱敏导出）；`AiContextSanitizer` 过滤上下文。
- **本机 CLI**：7 个适配器（claude-code/codex/opencode/pi/qoder/codebuddy/antigravity）；`AiCliDiscovery` 只做路径解析不调 shell；`AiCliAgentRunner` 通过短期回环 MCP 工具桥为 Agent 提供 Attoy 工具；含认证探测、隔离工作目录、第三方插件失败关闭探测、OpenCode v1/v2 兼容探测与外部 MCP 枚举/禁用。
- **MCP**：`Attoy.Mcp` 实现 JSON-RPC 2.0 会话（HTTP + stdio）；`McpHttpServer` 默认关闭、默认回环、Bearer token（主令牌仅回环、命名令牌哈希存 `mcp-tokens.json` 并支持 `observe/ask/all` 访问级别）、`Mcp-Session-Id`、`/mcp` 端点、审计；`McpStdioServer` 供 `attoy mcp-serve`；`HttpMcpBridge` 供 `attoy mcp-bridge`；`McpClientPresets` 提供 15 个客户端配置片段。外部 MCP（HTTP/stdio）过滤 `web_search`/`web_fetch`，暴露 18 个工具；桌面 AI 助手与 CLI Agent 临时工具桥使用全部 20 个内置工具；笔记/桌面/本地代理等工具尚未实现。

## 9. 备份与同步

- **备份**：`BackupService`（`Attoy.Sync`）导出/预览/导入 `.attoybak`，AES-256-GCM + Argon2id；载荷含 records（含墓碑/stamp）、可选 `known_hosts`/schemes；API 可选 `IncludeLocal` 导出 `local`（排除 `session_state`），当前 UI 导出未启用，导入也只恢复 records 与文件；不包含 `vault.json` 或密钥库密钥；恢复前写 `.before-restore` 副本。
- **同步**：`SyncService` 使用加密同步包（仅 records），按 14 类 `SyncScope` 过滤记录，拉取后 HLC `Merge` 合并不覆盖较新本机记录；`SyncScopeMapper` 映射记录 kind；设备设置/本机状态/保险库/凭据等不同步；同一时间配置一个后端；启动后/变更后 5 秒防抖/手动同步；`sync.lock` 跨进程锁与失败分类。
- **后端**：`WebDavSyncBackend`（If-Match/ETag、拒绝 HTTPS→HTTP 降级；上传拒绝跨主机重定向，下载跨主机不带认证）、`S3SyncBackend`（SigV4/条件写/pathStyle）、`GistSyncBackend`（GitHub Gist/Gitee）、`RepoFileSyncBackend`（Gitea/Forgejo/GitLab）；当前无 CNB 后端。
- **Motty 导入**：`MottyDataImporter` 只读导入 Motty `config.db` 主机、快捷命令、高亮规则，合并 `known_hosts`，复制配色方案；不导入保险库/加密备份 `.mottybak`。

## 10. 监控、导入与平台

- **远程监控/进程**：`Attoy.Remote` 固定采样脚本与有界解码（CPU/内存/Swap/磁盘/网络/负载/启动时间/可选 NVIDIA GPU 字段）；`MonitorPageViewModel` 与终端侧边监控面板；进程列表/信号/renice 固定命令与受限解析（仅 SSH Linux 场景）。
- **导入/互操作**：`HostImportService.BuiltIn` 9 个导入器（OpenSSH config、PuTTY、Xshell、MobaXterm、WinSCP、WindTerm、Electerm、Tabby、Excel）；`SshConfigSyncService` 托管区块双向同步；快捷命令/高亮/触发器导入导出。
- **平台**：单实例 IPC/多窗口、托盘、全局热键、系统通知、URL Scheme/.xsh 注册；`UpdateService` 查询 GitHub Releases（稳定/测试通道），仅检查与提示，不做原地安装/差分更新。

## 11. 构建、测试与发布

- 构建：`dotnet build Attoy.slnx`；Release 构建用于打包。
- 测试：MSTest 4；e2esshd Go 夹具（`scripts/ssh-fixture.sh`）提供主/KBI/跳板/jump2/SCP-only 5 个实例；默认跳过 gated/平台测试，启用夹具后运行真实 SSH/SFTP/SCP/转发/跳板/代理/监控等集成测试。
- 发布：`scripts/package.sh` 支持自包含发布（macOS app/zip/dmg、Linux tar.gz/deb/可选 AppImage/rpm、Windows zip/可选签名与 Inno Setup）；GitHub Actions `ci.yml`（三平台 build/test/package/冒烟）与 `release.yml`（标签/手动发布）；签名/公证需外部 secrets 注入，未提供时 macOS ad-hoc、其余跳过。详见 [packaging.md](packaging.md)。
