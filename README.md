# Attoy

Attoy 是 Motty 的 .NET 跨平台实现（macOS / Windows / Linux），目标是在 .NET 技术栈上对齐 Motty `0.5.5` 的功能矩阵：终端、SFTP、端口转发、远程桌面、AI 助手、MCP、监控、笔记与同步。

## 文档

- [功能矩阵与交互解析](docs/motty-feature-matrix.md) — 117 个编号的验收基线（含源码复核记录）
- [迁移方案与路线图](docs/attoy-migration-plan.md) — 技术栈、模块映射、阶段 0–4 路线图与决策清单
- [现状评估、差距分析与路线图 v3.0（最新）](docs/attoy-status-and-roadmap-v3.md) — 2026-12-25 基线 `f40af6f`（S2-0..S2-5 主体交付后）复核：117 项状态（当前 2 完成 / 88 部分 / 0 骨架 / 27 未开始）、能力面差距、S3-0–S3-6 + S4 路线图、依赖风险与执行记录
- [架构决策记录（ADR）](docs/adr/README.md) — S3 契约冻结：`.attoybak` 备份格式、同步范围与本机除外项、MCP 访问模型、RDP spike 计划
- [现状评估、差距分析与路线图 v2.0（历史，117 项逐项明细与 S2 执行记录）](docs/attoy-status-and-roadmap-v2.md) — 阶段 1 收口后盘点；逐项源码锚点仍可查阅
- [现状评估、差距分析与路线图 v1.0（历史）](docs/attoy-status-and-roadmap.md) — 2026-12-24 基线 `16b6fec` 的阶段 1 收口前快照
- [打包与分发说明](docs/packaging.md) — 自包含发布脚本（app/zip/dmg/tar.gz/deb/zip）、CI/发布 workflow、签名公证与更新检查
- [阶段 1 M1–M8 逐项复核](docs/stage1-m1-m8-audit.md) — 最终严格复核（38 完成 / 0 部分 / 0 未完成，230 项测试，含 e2esshd 夹具与三平台 CI 证据）
- [性能基线](docs/performance-baseline.md) — S2-0 建立的终端解析/SQLite 提交回归门槛与后续扩展

## 当前进度

**阶段 1–2 主体已交付（当前基线 `f40af6f`，下一步 S3：备份同步、AI/MCP 产品化、终端/工作台与文件安全收尾，详见 [路线图 v3.0](docs/attoy-status-and-roadmap-v3.md)）**：

- 解决方案骨架：`Attoy.Core`、`Attoy.Infrastructure`、`Attoy.App`（Avalonia 12）、`Attoy.Tests`
- 记录存储底座（`Attoy.Infrastructure.Storage.ConfigStore`）：
  - SQLite schema `records` / `local` / `meta`（`WITHOUT ROWID`，WAL），schema 版本与 format 检查
  - 混合逻辑时钟（HLC）固定宽度 stamp（与 Motty configstore 同格式：`<wall:12hex>.<counter:4hex>.<device:8hex>`）
  - `Put` / `Delete`（墓碑）/ `Patch`（对象递归 diff、数组原子冲突）/ `Expected` / `ExpectedKinds` / `Local` / `LocalPatch` / `MergeLocal` / `ExpectedLocal`
  - 同步合并（后到 stamp 胜出、7 天未来值拒收、无效记录拒收）、`Prune`（墓碑保留期）、`Restore`（保留 `.before-restore` 副本）、`Snapshot`、`DataVersion`、`OpenShared`
  - 数据目录解析（`ATTOY_DATA_DIR`、便携 `attoy-data`、平台默认路径）
- 设置服务：`SettingsService` + `SettingsRegistry`（共享 `setting` / 设备 `device-setting`、默认值、类型/范围/枚举校验、并发保护、重置）
- 主机模型与目录：`Host`（协议/认证/分组/标签/环境变量/跳板/代理等字段）、校验规范化、连接目标派生稳定 `host_` ID、`HostCatalog` 乐观并发 CRUD
- Avalonia 桌面外壳：左侧导航（11 页）、页面搜索、数据目录展示
- 主机页已接入真实数据：主机列表/搜索、新建/编辑/删除（二次确认）、字段校验中文提示、乐观并发冲突处理；数据持久化到 `config.db`
- 设置页：界面主题（跟随系统/浅色/深色）持久化到设备设置；展示语言/字号/回滚摘要
- **阶段 0 SSH 栈 spike 完成**：SSH.NET 2026.0.1 vs Tmds.Ssh 0.91.0，15/15 场景通过；结论见 `docs/spikes/ssh-stack.md`（首选 Tmds.Ssh，封装在协议适配层后）
- **`Attoy.Protocols.Ssh` 适配层（阶段 1）**：
  - `KnownHostsStore`：OpenSSH 格式 known_hosts 解析/匹配/写入（普通/通配符/否定/hashed host、`@revoked`、原子写入 0600、保留未知行）
  - `TmdsSshSession`：密码/私钥/agent/prompt 驱动的 password+keyboard-interactive 认证；主机密钥 `Unknown/Changed/Revoked` 回调（拒绝/仅本次/保存）；PTY shell（读写/窗口大小/信号）；SFTP（列表/读写/上传下载/重命名/删除）；本地/远程/SOCKS5 转发
  - 6 个单元测试 + 6 个 e2esshd 集成测试（设置 `ATTOY_SSH_IT_PORT`/`ATTOY_SSH_IT_IDENTITY`/`ATTOY_SSH_IT_ECHO_PORT` 后运行，默认 inconclusive）
- **终端引擎 `Attoy.Terminal`（阶段 1）**：UTF-8 流式解码、VT/ANSI 解析（SGR 颜色/属性、光标移动、清屏/清行、插入/删除行列、滚动区域、备用屏、自动换行、宽字符/组合字符、OSC 标题/目录、DA1/DSR 应答、鼠标/括号粘贴等模式）、5000 行回滚、输入编码器（方向键应用光标模式、修饰键、Ctrl/Alt、括号粘贴）
- **本地 PTY `Attoy.Protocols.Local`**：基于 Porta.Pty（macOS/Linux PTY、Windows ConPTY）的本地 Shell 会话与 Shell 探测
- **Avalonia 自绘终端控件与「本地终端」页面**：网格渲染、256/真彩/ANSI 16 色、粗体/斜体/下划线/反显、光标、键盘输入、窗口 resize 同步 PTY；侧边栏「本地终端」可直接打开交互 Shell（`ATTOY_START_PAGE=local-terminal` 可指定启动页）
- **主机 SSH 连接已打通（阶段 1/2 核心路径）**：主机页「连接…」→ 凭据对话框（密码/私钥文件/私钥口令/SSH agent）→ 主机密钥确认对话框（首次/变更/撤销，信任并保存/仅本次/拒绝）→ 密码与 keyboard-interactive 提问对话框 → `SshTerminalViewModel` 通过 `TmdsSshSession` 打开 PTY shell 并渲染到 `TerminalControl`；`known_hosts` 写入数据目录
- **保险库 `Attoy.Security`（PoC）**：AES-256-GCM 加密 `vault.json`（数据密钥随机 256 位）；密钥存 macOS Keychain（`security` CLI，后续替换为 SecItem P/Invoke）或文件回退（`ATTOY_KEYSTORE=file` 可强制，权限 0600）；主密码 Argon2id 派生密钥包裹/解锁数据密钥；原子写入；连接对话框从保险库预填主机凭据，认证成功后可按勾选保存；设置页显示保险库状态并支持锁定/主密码解锁/设置/修改（验证当前主密码）/移除主密码（确认后重新写入系统密钥）
- **终端工作区（多标签）**：`TerminalWorkspaceViewModel` + `TerminalWorkspaceView`：侧边栏「终端」打开工作区，支持同时保留多个本地/SSH 会话标签、切换、关闭单个标签、新建本地标签、左右/上下分屏与工作区模板真实布局（Grid/SingleColumn/MainRight/MainBottom/Tabs，布局随会话恢复）；切换页面后会话继续运行；退出时统一关闭
- **终端交互补齐**：滚轮回看回滚缓冲（备用屏不滚回；Shift+PageUp/PageDown 翻页；`↑ N` 偏移指示）、鼠标拖选/双击选词（跨回滚与屏幕、宽字符整体复制、行尾空白裁剪）、选择高亮与输入时自动回到底部、复制（macOS ⌘C / 其他 Ctrl+Shift+C）与粘贴（⌘V / Ctrl+Shift+V，支持括号粘贴）、多行或含控制字符的粘贴审查对话框（可编辑后确认）
- **终端配色方案**：移植 Motty 内置配色（`windows-terminal`、`dracula`、`nord`、`one-dark`、`tokyo-night`、`gruvbox-dark`、`monokai`、`solarized-dark`、`solarized-light`、`github-light`、`one-light`）；设置页分别为深色/浅色界面外观选择终端配色（`terminal_scheme_dark` / `terminal_scheme_light`，默认跟随外观），切换界面主题、系统外观或配色设置时所有已打开标签实时生效；选区颜色按方案深浅自动取前景色/ANSI 蓝色着色
- **已知主机管理页**：替换占位页，列出 `known_hosts` 记录（主机/通配符/哈希模式、已信任/已撤销/证书颁发机构标记、密钥类型、SHA256 指纹、备注、行号）；支持搜索过滤、查看详情、二次确认后按行精确删除（可删除哈希/通配符/@revoked 记录）；每次进入页面自动刷新，`KnownHostsStore.RemoveEntry` 校验原始行防止误删
- **阶段 1 收口 M1–M8（38/38 完成；按严格目标复核，详见 `docs/stage1-m1-m8-audit.md`）**：
  - M1：主机字段映射（含环境变量/保活/重连/编码/代理/跳板/认证/X11/agent/颜色图标/凭据 ID 回退）、协议分发保护、连接阶段/取消/重连、KBI 多问题合并、终端显示与自定义 Shell 设置（字体/字号/内边距/行高/光标形状闪烁/亮色加粗/回滚/剪贴板/Shell 路径参数环境）实时生效
  - M2：命令面板、新标签选择器（主机分组/本地 Shell/协议 URL）、会话状态持久化与启动恢复（本地+SSH）、bell 标签提醒/2 秒限频/Toast/系统通知、标签颜色/图标/锁定/关闭其他/右侧/拖拽重排/双击重命名、窗格标题与广播输入、应用菜单栏、9 类可搜索设置中心与全量恢复默认
  - M3：SFTP 侧边面板与独立双栏文件窗口、多选/复制剪切粘贴/拖放/递归目录、按名称·大小·时间排序、面板宽度/目录跟随/自动打开/并发设置、断点续传前缀校验与暂停恢复、真实 e2esshd 面板/续传测试
  - M4：四类转发（本地/远程/SOCKS5/HTTP CONNECT）规则中心、状态机、全类型真实流量统计、Waiting 自动续启、会话生命周期清理与 e2esshd 四类集成测试
  - M5：多跳跳板链/命名路由批量应用/两跳 e2esshd 测试、SOCKS5/HTTP CONNECT 认证代理真实测试、ProxyCommand（`nc`）真实测试、保险库凭据与全局默认代理
  - M6：密钥链页（生成/导入口令私钥/导出/删除/OTP 生成/连接选密钥/原始私钥）、PPK v2/v3 转换测试、证书自动发现/FIDO2 agent/Kerberos 标志、OTP 生成与连接提示自动填入、Argon2id 应用锁、Windows DPAPI/Linux secret-tool 提供方
  - M7：终端查找高亮/正则/全词/跨行高亮、OSC 8/HTTP/文件路径/`vscode://`/跨软换行/相对文件链接与远程文件面板定位、urxvt/右中键鼠标编码、IME 客户端预编辑/候选光标位置/无障碍节点、resize 软换行重排、字体族/内边距/行高/光标闪烁/亮色加粗/背景图透明/滚动条、自定义 Shell 与 WSL 路径映射、DECSCUSR/焦点上报/Kitty 键盘基础/fixture 协议套件+Motty fuzz 语料
  - M8：单实例 IPC（Unix socket/Named pipe）+ 单进程多窗口 + `--reuse-window`/`--new-window`/窗口状态记忆/关闭到托盘/移动到新窗口、Avalonia 托盘菜单、三平台全局热键（macOS 实测）、系统通知、`attoy://`/`.xsh`/PuTTY/Xshell/SecureCRT CLI 与三平台注册脚本、三 RID 自包含打包（macOS app/zip/dmg、Linux tar.gz/deb/可选 AppImage/rpm、Windows zip/可选签名与 Inno Setup）、三平台 CI（Ubuntu/Windows 最新通过）与 release workflow、GitHub Releases 更新检查
- **526 个测试**（默认 497 通过 + 29 个 gated/平台测试跳过；`scripts/ssh-fixture.sh start` 启用 e2esshd 夹具后 **525 通过 + 1 Windows-only 跳过 = 526 全绿**）；GitHub Actions 三平台工作流已在 S2-0 接入自包含 e2esshd 夹具（macOS/Ubuntu 运行 gated 集成测试，Windows 保留 Windows-only 用例）；macOS 打包二进制完成启动/单实例复用/新窗口/托盘/全局热键冒烟；Linux/Windows 产物已交叉发布
- **S3-0 工程收口首批 + S3-1 备份/同步 + S3-2 MCP/AI 核心**：新增 `Attoy.Sync`（`.attoybak` AES-256-GCM + Argon2id 加密备份/恢复、记录级同步引擎、WebDAV/S3/GitHub Gist/Gitee/Gitea/GitLab 6 个后端、跨进程锁/失败分类、Motty 数据只读导入）、ADR-001..004、Avalonia.Headless 真实窗口冒烟、i18n JSON 资源框架、设置页备份/同步真实 UI（导出/导入/多后端/范围/自动同步/Motty 导入）、MainWindow/Settings partial 拆分与 `SessionLogCoordinator`、新增 `Attoy.Mcp`（JSON-RPC/MCP HTTP/stdio/bridge、`attoy mcp-serve`/`mcp-bridge` CLI、应用内 HTTP MCP 启停/令牌/访问级别 UI 与审批接线、12 个 AI 服务商预设、15 个 MCP 客户端配置预设、MCP 命名令牌/权限分层、AI 会话历史持久化/重命名/复制/删除、联网搜索/网页读取工具（每请求首次审批）、转发规则创建/更新/删除 AI 工具、授权根目录内 sftp_upload/sftp_download 工具、AI 审计 30 天保留/导出、7 种本机 CLI 适配器（发现/隔离启动/流式解析/真实 Ask 运行/认证检测）、本机 CLI Agent 模式短期回环 MCP 工具桥（随机端口/一次性令牌/共享审批门）、Claude/CodeBuddy/Qoder 第三方插件失败关闭探测、敏感登录终端隔离（不入日志/AI上下文/录制/会话恢复）、AI 文本/图片附件（限额校验/多模态编码/会话持久化）、@提及多终端上下文、OpenCode v1/v2 兼容探测与外部 MCP 枚举/禁用、SSH 远端 Bash/Zsh Shell 集成（私有 rc/ZDOTDIR、OSC 133/OSC 7、失败回退、bash<4.4 DEBUG trap）、本地 PowerShell 提示符/目录集成、工作区模板五种真实分屏布局（Grid/SingleColumn/MainRight/MainBottom/Tabs）、保存当前布局为模板与布局恢复、命令块面板折叠/展开/状态/逐块复制、工作区模板拖拽/上下移动排序、未保存草稿临时打开、独立传输中心首批（筛选/速度 ETA/批量重试/清理/取消）、文件夹聚合传输（递归进度/100k 文件与 128 层上限/符号链接跳过/SCP 无续传回退）、tar.gz 压缩上传与远端解压（缺 tar/gzip 自动回退、解压失败清理）、传输失败 Toast/系统通知）、新建文件、属性面板与递归文件夹大小、本地/服务器端 tar.gz·zip 压缩解压（缺工具报错不安装、zip-slip 防护、失败清理）、面包屑/路径输入切换与位置书签（内置位置、本地持久化、按主机过滤、本地+远程配对联动）、懒加载目录树、大目录虚拟滚动与可复制错误详情、传输历史本地持久化/移除/清空与失败项本地·远程定位、编辑器 15 编码/严格往返校验/查找替换（大小写·整词·正则）/行操作与注释切换/与磁盘 Myers diff、只读图片预览（PNG/JPEG/GIF/BMP，1600 万像素/32 MiB 上限）、外部编辑器（system/vscode/zed/自定义命令、私有临时副本、300ms 静默监视、哈希冲突校验写回）、跳转行/自动换行/Markdown 分栏预览、位置书签记录化（云同步/备份/旧本地书签自动迁移）、传输历史搜索/状态筛选与从历史重试文件/文件夹传输、多标签编辑器工作区（复用窗口/多选打开/脏标签确认/关闭释放外部编辑监视）、Tab/Shift+Tab 缩进与括号引号配对输入、Enter 自动缩进/闭合符跳过/配对退格、状态栏光标行列与括号匹配、JSON 格式化、传输历史 CSV/JSON 导出与当前失败项批量重试、Markdown 表格/独立图片加载/源码-预览滚动同步、重命名冲突确认与文件覆盖（本地/SFTP/SCP，目录拒绝覆盖）、传输保留修改时间（本地/SFTP，可关，失败提示）、非法字符/Windows 保留名文件名校验、本机文件管理器系统显示、固定下载目录与远程文件另存为（覆盖确认）、登录后多步 expect/send 自动应答（`{password}` 凭据占位、ANSI 剥离、诊断不泄露）、强制删除（逐项继续/忽略已缺失/失败项保留选中与详情）、本地文件/目录拖出到系统、花括号语言缩进格式化）；修复 HTTP CONNECT 响应与 SSH banner 合并丢失及 RemoteStats 状态发布竞态（gated 夹具连续 8+3 次全绿）

## 开发

需要 .NET 10 SDK（当前开发机位于 `~/.dotnet/dotnet`）：

```sh
export PATH="$HOME/.dotnet:$PATH"
dotnet build Attoy.slnx
dotnet test Attoy.slnx
dotnet run --project src/Attoy.App
```

## 目录

```text
src/Attoy.Core            记录模型、HLC、JSON 补丁、设置/主机模型、数据目录
src/Attoy.Infrastructure  SQLite 记录存储
src/Attoy.Terminal        终端模拟核心（VT 解析、屏幕/回滚、输入编码）
src/Attoy.Security        保险库（AES-256-GCM、Argon2id 主密码、Keychain/文件密钥存储）
src/Attoy.Protocols.Ssh   SSH 适配层（Tmds.Ssh 封装、known_hosts、shell/SFTP/转发）
src/Attoy.Protocols.Local 本地 PTY 会话（Porta.Pty / ConPTY）
src/Attoy.Import          客户端主机导入、Excel 目录、SSH Config 双向同步
src/Attoy.Ai              AI 服务商/工具/风险分级/审批门/上下文脱敏
src/Attoy.Remote          远程资源监控采样与进程管理
src/Attoy.Sync            .attoybak 加密备份/恢复、记录级同步引擎、WebDAV 后端
src/Attoy.App             Avalonia 桌面应用（主机/设置/终端/文件/监控/AI）
tests/Attoy.Tests         单元测试与 Headless UI 冒烟（MSTest）
spikes/SshSpike           SSH 栈对比验证（不在主解决方案内）
docs/                     功能矩阵、迁移方案、路线图、ADR、阶段 0 追踪、spike 结论
```
