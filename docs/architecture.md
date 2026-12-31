# Attoy 架构说明

> 快照日期：2026-12-31（批次 21 后实测）。仅描述当前源码实际存在的结构与契约。

## 1. 解决方案与项目

解决方案 `Attoy.slnx` 包含 13 个源码项目与 1 个测试项目，目标框架统一为 `net10.0`，启用 Nullable 与 `TreatWarningsAsErrors`。

| 项目 | 当前行数（C#+AXAML） | 职责 |
| --- | ---: | --- |
| `src/Attoy.App` | 55,357 | Avalonia 12 桌面应用：页面/对话框/控件、对话框服务、文件面板与编辑器、终端渲染、AI 工具与审批/hooks 接线、MCP 宿主、平台集成、设置与状态编排 |
| `src/Attoy.Core` | 4,835 | 记录/设置注册表、主机/转发/跳板/代理/快捷命令/工作区/高亮/触发器/身份/自动填充/命令历史/日志模型与 Catalog；JSON 补丁；数据目录解析 |
| `src/Attoy.Protocols.Ssh` | 2,822 | Tmds.Ssh 0.91.0 适配：会话、known_hosts、PPK、SFTP/SCP、转发、ProxyCommand、代理隧道、exec 通道、Shell 集成启动器、流量统计 |
| `src/Attoy.Terminal` | 2,738 | 自绘 VT/xterm 解析核心、输入编码、搜索/选区/配色方案、高亮与输入兼容性检查（含链接检测可关闭自动识别、保留 OSC 8） |
| `src/Attoy.Sync` | 2,237 | `.attoybak` 加密备份/恢复、记录级同步引擎（含 `NoteSyncReconciler` 笔记祖先链融合/冲突副本）、6 个同步后端、Motty 数据只读导入 |
| `src/Attoy.Import` | 3,079 | 17 个主机导入器（OpenSSH config/PuTTY/Xshell+`.xts`/MobaXterm/WinSCP/WindTerm+主密码/Electerm/Tabby/Excel/SecureCRT/FinalShell/Xterminal/XPipe/UniTerm+加密导出/Netcatty/RDM/mRemoteNG）与 SSH Config 双向同步 |
| `src/Attoy.Infrastructure` | 1,103 | SQLite `config.db` 记录存储（records/local/meta、WAL、HLC、墓碑、合并、快照、恢复副本、OpenShared）与本地 `session-log.db`（筛选查询/按保留期清理） |
| `src/Attoy.Security` | 1,056 | AES-256-GCM 保险库、Argon2id 主密码、应用锁、macOS SecItem / Windows DPAPI / Linux secret-tool / 文件密钥库 |
| `src/Attoy.Ai` | 3,720 | AI 服务商模型/Catalog/HTTP 客户端、11 个服务商预设、附件（文本/图片/Office Open XML 文本提取）、7 个本机 CLI 适配器与事件解析、风险分级、审批门、上下文脱敏、CLI 兼容性探测 |
| `src/Attoy.Notes` | 1,170 | 笔记域模型/校验/仓库（`Note`/`NoteFolder`/`NoteRevision`/`NoteValidator`/`NoteRepository`、`NoteMergeService` 祖先链三路合并/冲突副本、`NoteLocalStateStore` 本机草稿/链接、`NoteHostLinkParser`/`NoteHostAssociation` 内联主机标记与主机关联；1MiB 上限、`Notes` 同步范围） |
| `src/Attoy.Remote` | 888 | 远程资源采样（固定脚本 + 有界解码）与远程进程固定命令/解析 |
| `src/Attoy.Mcp` | 887 | MCP JSON-RPC 2.0 会话、loopback-first HTTP 服务、stdio 服务、桥接、命名令牌与访问级别、15 个客户端配置预设 |
| `src/Attoy.Protocols.Local` | 423 | 基于 Porta.Pty/ConPTY 的本地 Shell 会话、Shell 探测与本地 Bash/Zsh/PowerShell 集成钩子 |
| `tests/Attoy.Tests` | 28,968 | MSTest 4 单元测试、VM 测试、Headless Avalonia 交互回归、性能/吞吐基线、e2esshd 夹具集成测试 |

当前合计：`src` 80,315 行 + `tests` 28,968 行 = **109,283 行**（482 个 C#/AXAML 文件，不含 `bin`/`obj`；`spikes/rdp-poc` Go/C PoC 不计入）。

## 2. 应用组装与 UI 结构

- **组装方式**：`AppServiceFactory.CreateCore/Create/OpenDirectory` 组合根统一创建 `ConfigStore`/`SettingsService`/`HostCatalog`/全部 Catalog/`VaultStore`/`NoteRepository`/日志与任务对象并返回 `AppServicesCore`，`AppServices` 仅持有服务图（兼容构造函数委托工厂，`OpenDirectory` 委托工厂，失败释放 store）；`AppServices` 订阅 `AppBackgroundTasks.Changed` 发布 `AppTaskChangedEvent`；没有引入第三方 DI 容器。`LocalizationManager`/`LocExtension` 为全部 XAML 文案提供 `{loc:Loc}` 实时三语绑定（46 个 AXAML、1,044 处 `{loc:Loc}` 绑定、4,187 个 key）；共享三语资源同时嵌入 Core，域项目通过 `Attoy.Core.I18n.Localization` 使用同一份目录，`Attoy.App.Services.Localization` 为兼容门面。
- **UI 框架**：Avalonia 12 + CommunityToolkit.Mvvm 源生成属性/命令；`MainWindowViewModel` 主文件 1,562 行，保留主题/会话/命令面板/Dialogs/Navigation partial，并拆出 `MainWindowTriggerCoordinator`（触发器/高亮）、`MainWindowNotificationCoordinator`（铃铛节流/通知回调/最后通知文本）、`MainWindowTerminalActionCoordinator`（快捷命令/输出日志/自动填充/历史/补全/录制/回放/命令块）与 `MainWindowWorkspaceTemplateCoordinator`（工作区模板/缺失主机）；`SettingsPageViewModel` 主文件 1,716 行并拆出 9 个分类子 VM（`Mcp`/`BackupSync`/`CommandCatalog`/`Manage`/`About`/`General`/`Theme`/`Ai`/`Automation`）与 `SettingsOptionCatalog`/`SettingsSearchService`，语言切换时重建选项/分类/快捷键帮助；`TerminalWorkspaceViewModel`（811 行）拆出 `TerminalWorkspaceTabCoordinator`（321 行）处理标签/窗格/恢复/关闭；`FileBrowserViewModel`（568 行）拆出 `FileBrowserModels` 与 `FileBrowserOperationCoordinator`；`AppBackgroundTasks` 为有界并发/优先级队列调度器（活动/排队快照、进度、按 id/名称取消、历史/错误），`BackgroundTaskCenterViewModel` 与监控台提供运行中/排队/最近任务与按任务取消 UI。
- **导航页面**（13 个可见真实页面）：主机、终端、工作区、监控台、会话日志、密钥链、跳板路由、代理配置、端口转发、已知主机、快捷命令、笔记、设置；笔记导航页与侧边面板共享 `NotesPanelViewModel`（文件夹树/文件夹拖拽移动与顶层回收/标签/固定/排序/笔记拖拽/搜索/批量删除/修订恢复/基于 RevisionId 的冲突保存与冲突副本/Markdown 工具栏/分屏预览/语法高亮/滚动同步/图片/查找替换/导入导出/草稿恢复/可搜索主机选择器/主机关联/本机 Markdown·文件夹双向同步），并可打开共享 VM 的独立 `NotesWindow`（脏关闭确认）。
- **设置中心**：13 个分类（管理面板+通用、外观、终端、连接、文件传输、安全与密钥、备份与同步、AI 助手、MCP、快捷键、更新、关于），共 **131 项**已注册设置（33 共享 / 98 设备级）；新增 `terminal_sixel_advertise`、`terminal_force_cursor_style`、设备级 `ai_lifecycle_hooks`，移除无语义的 `theme_animations`、`theme_background_blur`；`startup_hosts`、`close_on_end`、`show_terminal_rtt`、`window_title_follow_session`、`terminal_background_blur`、`terminal_word_delimiters`、`ai_lifecycle_hooks` 均有 UI 与运行消费路径。
- **平台集成**：单实例 IPC（Unix socket/Named pipe）与多窗口、`--reuse-window`/`--new-window`、窗口状态记忆、关闭到托盘、全局热键、系统通知、URL Scheme/`.xsh` 解析与注册脚本、GitHub Releases 更新检查。

## 3. 数据目录与存储

`DataDirectory` 解析优先级：`ATTOY_DATA_DIR` → 可写的便携目录 `attoy-data/`（与可执行文件同目录）→ 平台默认目录（macOS `~/Library/Application Support/attoy`、Linux `$XDG_CONFIG_HOME/attoy` 或 `~/.config/attoy`、Windows `%APPDATA%/attoy`）。

数据目录中的主要文件/子目录：

| 名称 | 用途 |
| --- | --- |
| `config.db` | SQLite 记录库：`records` / `local` / `meta`；WAL；HLC stamp；墓碑与合并；快照/恢复副本；跨进程 `OpenShared` |
| `session-log.db` | 本地会话日志 SQLite 数据库 |
| `command-history.json` | 本地命令历史 |
| `mcp-tokens.json` | MCP 命名令牌（SHA-256 哈希、访问级别、创建时间） |
| `vault.json` | AES-256-GCM 加密的保险库密文；数据密钥由系统密钥库或 Argon2id 主密码包裹 |
| `known_hosts` | OpenSSH 格式 known_hosts（支持通配/否定/哈希/`@revoked`/`@cert-authority` 保留） |
| `schemes/` | 可选终端配色方案目录（备份可包含） |
| `logs/` | 轮转应用日志（脱敏） |
| `ai-audit.jsonl` | AI/MCP 工具审计日志（30 天保留、脱敏导出） |
| `ai-cli/` | 本机 CLI Agent 的隔离运行工作目录 |

**记录存储**：`ConfigStore` 通过 `Change`（`Put`/`Delete`/`Patch`、乐观并发 `Expected`/`ExpectedKinds`/`ExpectedLocal`、本机 `Local`/`LocalPatch`/`MergeLocal`）提交事务，并提供 `Commit`/`Restore`、`RestoreRecords`、`Merge`、`Prune`、`Snapshot`、`DataVersion`、`OpenShared` 等；`Restore`/`RestoreRecords` 写 `.before-restore` 副本。`AttoyJson` 使用 camelCase 与 snake_case 枚举；记录 payload 以原始 JSON 字节保存。

**记录类型**：host、forward、jump-route、proxy-profile、keychain-entry、snippet、workspace-template、highlight、trigger、identity、autofill、ai-provider、file-bookmark、`note`/`note-folder`/`note-revision`（`Attoy.Notes` 仓库落产品并映射 `Notes` 同步范围；`note-revision` 为不可变修订快照，上限 50/笔记）；known_hosts 使用独立文件存储；笔记本机草稿/链接路径仅使用 `local` 表（`note_draft:`/`note_link:`/`note_folder_link:`），不进入同步与备份导出。

## 4. 安全与凭据

- **保险库**：`vault.json` 使用 AES-256-GCM（随机 256 位数据密钥）；系统密钥库按平台选择 macOS SecItem（直接 Security.framework P/Invoke）、Windows DPAPI（CryptProtectData）、Linux `secret-tool`、文件回退（0600）；主密码使用 Argon2id 包裹数据密钥；支持锁定/解锁/修改/移除主密码。
- **应用锁**：独立 Argon2id 校验，锁屏遮罩与全局锁定快捷键（`Ctrl/Cmd+Shift+L`）。
- **密钥链与 OTP**：`keychain-entry` 存元数据/公钥/证书，私钥与口令在保险库；支持 Ed25519/TOTP/HOTP 及密钥链页操作（完整 UI 能力见 features.md）。
- **主机密钥**：`KnownHostsStore` 解析/匹配/删除 OpenSSH known_hosts；连接时先确认主机密钥再发送凭据；未知/变更/撤销提示；`accept-new` 仅自动信任新主机。
- **登录后自动化**：`Host.LoginSteps` 每步 `Expect/Send`（最多 32 步，Expect 1–256，Send ≤1024，禁止控制字符）；`LoginStepRunner` 顺序匹配（大小写不敏感、剥离 ANSI、8192 缓冲、跨 chunk 安全），`{password}` 使用登录后凭据；无 LoginSteps 时保留单次密码提示自动应答。
- **凭据存储边界**：密码/私钥口令/OTP 种子/API Key/云 token 等存保险库或系统密钥库；主机记录仅保存凭据引用；日志/诊断对常见密钥与赋值做脱敏。
- **当前安全限制**：`@cert-authority` 证书未做实际校验；无 retrust/算法选择器；无自定义 agent socket、agent 转发实际通道；无 Touch ID/Windows Hello；登录步骤不支持等待/OTP/正则。

## 5. SSH、协议与转发层

- **传输库**：Tmds.Ssh 0.91.0（`Attoy.Protocols.Ssh` 封装）；`ISshSession` 抽象暴露连接、Shell、SFTP、exec 通道与四类转发。
- **认证与主机**：密码、加密私钥、SSH agent、Kerberos GSSAPI 标志、多问题 keyboard-interactive、PPK v2/v3、用户证书自动发现、FIDO2（通过系统 agent）；主机字段含代理、跳板、环境变量、编码、保活、重连、X11/agent 转发标志等。
- **跳板/代理**：多级 ProxyJump 链（逐跳认证、主机密钥与循环检测）；命名 SOCKS5/HTTP CONNECT 代理配置与全局默认代理；`ProxyCommand` 子进程桥接；HTTP CONNECT 隧道解析保留与响应同包的 SSH banner。
- **端口转发**：本地/远程/SOCKS5/HTTP CONNECT 四类规则，`ForwardManager` 状态机、真实字节统计、Waiting 自动续启、随会话清理。
- **文件协议**：`IFileBackend` 统一本地/SFTP/SCP/受限 sudo 后端；SFTP 支持列表、上传下载、`.attoy-part` 续传与 SHA-256 前缀校验、权限/属主、重命名覆盖语义（目标存在时 `.attoy-bak` 备份回滚）、修改时间读写（本地/SFTP）、归档命令执行；SCP 提供无 SFTP 服务器的回退（无续传、无属主修改），支持列表/上传/下载/重命名/删除等限定命令，`UploadAtomicAsync` 以 `.attoy-part` + `mv -f` 原子替换；本地 `UploadAsync/UploadAtomicAsync` 以唯一 `.attoy-part` + `File.Move(overwrite:true)` 原子替换。
- **非 SSH 协议**：HostProtocol 枚举中的 Telnet/Serial/Adb/Ftp/Mosh/Et/Rdp/Vnc/Spice 当前没有连接后端；`SshConnectionFactory` 对非 SSH 协议返回明确不支持错误。
- **本地终端**：Porta.Pty/ConPTY 会话；本地 Bash/Zsh 私有启动配置与 OSC 133/OSC 7；本地 PowerShell 提示符/目录集成；WSL 发行版探测使用 `WslDistroParser` 解码 UTF-16LE（含/不含 BOM）与 UTF-8 `wsl.exe -l -q` 输出（真实 Windows 执行仍为手工验证边界）。

## 6. 终端引擎与终端 UI

- `Attoy.Terminal.TerminalEmulator`：UTF-8 流式解码、VT/ANSI 解析、SGR 颜色/属性、备用屏、可配有界/无界回滚、宽字符/组合字符、插入/删除/滚动区、自动换行、resize 软换行重排、鼠标模式（X10/SGR/urxvt）、括号粘贴、应用光标键、焦点上报、DECSCUSR、同步输出延迟、Kitty 键盘基础/CSI-u、OSC 0/2/7/8/52 策略、DA1/DSR 等；Kitty 图形协议支持 raw PNG/RGB/RGBA、分块多 id、zlib 压缩（有界解压）、查询响应、仅传输后放置（相对放置/像素偏移/裁剪/层级）、按 id/placement/区域/数据删除、4MiB/2000 维/16MP/32 图上限。
- `TerminalControl`：Avalonia 自绘网格渲染；拖选/双击选词/跨回滚复制、选择高亮、右键菜单、滚轮回看/页码回滚、查找高亮（大小写/整词/正则/跨行）、链接识别（OSC 8/HTTP/文件路径/`vscode://`/本地与远程路径）、字号缩放、输入法客户端预编辑与候选位置、基础无障碍节点。
- 配色：11 套内置方案，深浅外观独立选择并实时应用所有标签。
- 终端工作区：`TerminalWorkspaceViewModel` 管理多标签/分屏/广播/会话恢复/侧栏/Toast/通知；命令面板与快捷键见 features.md。
- 终端生产力：命令块捕获（OSC 133）、高亮、输出触发器、快捷命令、输出/会话日志、`.cast` 录制回放、命令历史与补全、输入兼容确认、密码提示自动填充。

## 7. 文件工作台、编辑器与传输

- **文件面板/双栏**：`FilePanelViewModel` 组合本地与远程 `FileBrowserViewModel`、共享 `TransferQueueViewModel`；支持 SFTP 自动回退 SCP、跟随终端目录/面板跟随终端、固定下载目录、单文件「另存为…」、本地/远程「系统显示」、sudo 提权开关、保存传输冲突策略与 `sftp_*` 设置。
- **文件操作**：统一 `IFileBackend`；新建文件/目录、重命名（`overwrite` 冲突语义，SFTP/SCP/本地一致）、普通删除/强制删除、权限/属主（Unix；SCP 不支持属主，Windows 本地不支持）、压缩/解压（本地 `System.Formats.Tar`/`ZipArchive`，远端固定命令）、属性/递归大小、文件名跨平台校验（非法字符/控制字符/Windows 保留名/255 上限/末尾空格点）。
- **传输队列**：`TransferQueueViewModel` 并发槽、暂停/继续/取消/重试、原子 partial + 续传校验、文件夹递归聚合进度/限制（100,000 项、128 层）、tar.gz 压缩上传与远端解压回退、修改时间保留（`PreserveTimes`，本地/SFTP，失败追加状态）、任务级冲突策略覆盖；`TransferHistoryStore` 保存最多 500 条本地历史并支持 CSV/JSON 导出。
- **sudo 后端**：`SudoFileBackend` 通过 `ISudoCommandExecutor` 运行固定 `sudo -S -p '' -- ...` 命令，密码只经 stdin 传入；支持列目录/读取下载/创建目录/新建空文件/删除/重命名；上传、归档、权限/属主等不支持。`FilePanelViewModel.EnableSudoAsync` 验证密码后替换远程浏览器，`DisableSudoAsync` 恢复原 SFTP/SCP 后端；密码只存在于当前后端对象内存。
- **编辑器**：`FileEditorViewModel` 支持 `EditorLanguageCatalog` 语言检测/手选、`CodeSyntaxHighlighter.IncrementalSyntaxCache` 增量词法缓存（保留跨行块注释/标签状态、Markdown profile/行内 Markdown）、大文件降级、YAML/TOML/CSS（词法安全）/SQL 格式化、扩展折叠与 gutter 点击、格式化快捷键、`ConflictMergeService`（冲突标记左/右/双解决 + 行级三方基线合并）、600ms 实时防抖磁盘 diff、替换预览面板、远程保存错误分类、远程失败 `CanRetrySave`/`SaveRecoveryHint`/「重试保存」；Markdown 预览具有源行块锚点映射与 HTML section 布局；图片预览支持缩放与拖拽平移；`FileEditorViewModel` 保存规范文本 `Text` 与折叠显示文本 `DisplayText`（折叠时只读，使用占位行）；`EditorTextOperations` 负责格式化/折叠/缩进检测等文本操作（支持 JSON、XML 与花括号语言，XML 保留注释/命名空间/实体/CDATA/`xml:space="preserve"`），`EditorWorkspaceViewModel`/`EditorWorkspaceWindow` 管理多标签与生命周期；`FileEditorView` 与 `EditorViewportMath` 实现虚拟化行号槽、当前行高亮（自动换行时隐藏）与折叠显示；加载后按文件检测 Tab/空格缩进用于 Tab 缩进与自动换行缩进；加载上限来自 `file_preview_limit_mb`（默认 20MB，0 不限制），本地保存保留 Unix 文件权限。Markdown 预览由 `MarkdownParser`（含块起始源行输出）、`MarkdownHtmlSanitizer`（含 `ParseSections` 块布局）、`MarkdownBlockText` 与 `CodeSyntaxHighlighter` 组成：支持行内/表格图片、受限安全 HTML 转换与常见块布局、围栏代码块词法高亮、可选中文本与复制全文、预览查找/高亮计数/下一个·上一个定位；编码、查找替换、Myers diff、外部编辑会话、图片预览的完整行为见 [features.md](features.md)。

## 8. AI、MCP 与扩展服务

- **运行时服务**：`AppServiceFactory` 组合根（`CreateCore` 返回 `AppServicesCore`，无第三方 DI 容器）；`AppEventBus` + `AppBackgroundTasks` 提供统一事件与有界并发/优先级调度（活动/排队快照、进度、按 id/名称取消、历史/错误、`task changed` 事件含 active/queued/completed/failed 与任务 id；监控台/状态栏任务中心展示运行中、排队、最近任务并支持取消全部/单个任务；更新检查/自动同步/会话恢复经调度器）；`NavigationController`、`SidePanelController`、`ToolbarDockController`（terminal/window/sftp 三作用域）、`PanelDragGestures`、`ThemeCatalog`/`XresourcesPaletteImporter` 管理工作台状态；`SidePanelHost`/`DetachedPanelWindow` 承载左/右/独立面板真实内容（含`NotesPanelView`/`AiAssistantView`/`TransferCenterView` 等）；`LogBundleService` 导出脱敏日志 ZIP；`RdpSpikeProbe` 探测 FreeRDP 能力，真实协议 PoC 位于 `spikes/rdp-poc/`（FreeRDP 3.35 TLS+NLA+位图/输入）。


- **AI 服务商**：`ai-provider` 记录保存名称、类型（OpenAI 兼容/Anthropic/本机 CLI）、Endpoint、模型、API Key 保险库引用、CLI 适配器/路径与可选推理档位（默认/关闭/最低/低/中/高/超高/最高；CLI 也会保存并映射到 Claude Code/CodeBuddy `--effort` 与 Codex `-c model_reasoning_effort`）；`AiCliModelService` 对 7 个 CLI 适配器做隔离临时目录下的动态模型探测并在失败时回退推荐列表；登录终端关闭后刷新认证状态；OpenAI 兼容请求发送 `reasoning_effort`，Anthropic 启用 `thinking` 预算并按需扩展 `max_tokens`，响应解析 `reasoning_content`/`reasoning` 与 `thinking` 块；11 个预设（Claude、OpenAI、Gemini、DeepSeek、Kimi、Qwen、Zhipu、MiniMax、OpenCode、Ollama、Infistar）。
- **AI 工具**：`AiToolCatalog.CreateDefault()` 注册 20 个工具（终端 4、主机/设置 4、转发 4、SFTP 6、联网 2；完整清单见 [features.md](features.md) 与 [ADR-003](adr/ADR-003-mcp-access-model.md)）。
- **审批与审计**：`AiApprovalGate` 按风险分级审批；`AiAuditLog` 记录工具/风险/批准/参数摘要/结果预览（30 天/有界/脱敏导出）；`AiContextSanitizer` 过滤上下文。
- **本机 CLI**：7 个适配器（claude-code/codex/opencode/pi/qoder/codebuddy/antigravity）；`AiCliDiscovery` 只做路径解析不调 shell；`AiCliAgentRunner` 通过短期回环 MCP 工具桥为 Agent 提供 Attoy 工具；含认证探测、隔离工作目录、第三方插件失败关闭探测、OpenCode v1/v2 兼容探测与外部 MCP 枚举/禁用；`AiCliProcess` 支持 Windows npm 风格 `.cmd/.bat` shim 安全启动；测试含真实 `opencode v2.5.1` + 本地 loopback mock 服务真实互调（其余第三方 CLI 未安装为外部边界）。
- **MCP**：`Attoy.Mcp` 实现 JSON-RPC 2.0 会话（HTTP + stdio）；`McpHttpServer` 默认关闭、默认回环、Bearer token（主令牌仅回环、命名令牌哈希存 `mcp-tokens.json` 并支持 `observe/ask/all` 访问级别）、`Mcp-Session-Id`、`/mcp` 端点、审计；`McpStdioServer` 供 `attoy mcp-serve`；`HttpMcpBridge` 供 `attoy mcp-bridge`；`McpClientPresets` 提供 15 个客户端配置片段。AI 面板包含 RunState/Inbox/插话/撤销审批入口；`@note` 记录进入提及目标；模型刷新保留手动模型；导入器 UI 支持选择器与旧编码回退。外部 MCP（HTTP/stdio）过滤 `web_search`/`web_fetch`，暴露 20 个工具（其中 `note_edit` 仅 `all` 访问级别暴露，observe/ask 过滤/拒绝；`note_query` Low 可观察读取）；桌面 AI 助手与 CLI Agent 临时工具桥使用全部 22 个；访问模型详见 [ADR-003](adr/ADR-003-mcp-access-model.md)。

## 9. 备份与同步

- **备份**：见 [ADR-001](adr/ADR-001-attoybak-backup-format.md)；`BackupService`/`EnvelopeCodec` 实现 AES-256-GCM + Argon2id 的 `.attoybak` 导出/预览/导入，恢复前写 `.before-restore`；默认不含 `vault.json`、密钥库密钥与 `local` 值；导入恢复 records 与可选 `known_hosts`/schemes 文件。
- **同步**：见 [ADR-002](adr/ADR-002-sync-record-scope.md)；`SyncService` 按 14 类 `SyncScope` 过滤 records，加密同步包拉取后按 HLC `Merge`，不覆盖较新本机记录；设备设置/本机状态/保险库/凭据不同步；同一时间一个后端；`sync.lock` 防并发，启动/5 秒防抖/手动触发。
- **后端**：`WebDavSyncBackend`（ETag/If-Match、拒绝 HTTPS→HTTP 降级；上传拒绝跨主机重定向，下载跨主机不带认证）、`S3SyncBackend`（SigV4/条件写/pathStyle）、`GistSyncBackend`（GitHub Gist/Gitee）、`RepoFileSyncBackend`（Gitea/Forgejo/GitLab）；无 CNB 后端。
- **Motty 导入**：`MottyDataImporter` 只读导入 Motty `config.db` 主机、快捷命令、高亮规则，合并 `known_hosts`，复制配色方案；不导入保险库或 `.mottybak`。

## 10. 监控、导入与平台

- **远程监控/进程**：`Attoy.Remote` 固定采样脚本与有界解码（CPU/内存/Swap/磁盘/网络/负载/启动时间/可选 NVIDIA GPU 字段）；`MonitorPageViewModel` 与终端侧边监控面板；进程列表/信号/renice 固定命令与受限解析（仅 SSH Linux 场景）。
- **导入/互操作**：`HostImportService.BuiltIn` 17 个导入解析器（OpenSSH config、PuTTY、Xshell/`.xts`、MobaXterm、WinSCP、WindTerm、Electerm、Tabby、Excel、SecureCRT、FinalShell、Xterminal、XPipe、UniTerm、Netcatty、RDM、mRemoteNG）；界面提供导入器选择下拉与自动识别（覆盖 XML/YAML/INI/JSON/目录），`ImportUtil.ReadAllText` 支持 BOM/严格 UTF-8/GB18030 回退；`HostImportService.ImportWithPassword` 统一解锁/明文确认/仅写入保险库回调；`WindTermCrypto`（托管 HMAC-SHA3-512 + AES-CBC）与 `UniTermCrypto`（PBKDF2-SHA256 + AES-GCM）提供导入密码解密；`SshConfigSyncService` 托管区块双向同步；快捷命令/高亮/触发器导入导出。
- **平台**：单实例 IPC/多窗口、托盘、全局热键、系统通知、URL Scheme/.xsh 注册；`UpdateService` 查询 GitHub Releases（稳定/测试通道），仅检查与提示，不做原地安装/差分更新。

## 11. 构建、测试与发布

- 构建：`dotnet build Attoy.slnx`；测试命令、e2esshd 夹具与性能回归见 [testing.md](testing.md)。
- 打包、签名/公证、CI 与 Release 流程见 [packaging.md](packaging.md)。
