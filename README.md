# Attoy

Attoy 是一个 .NET 10 / Avalonia 12 的跨平台桌面 SSH 终端工作区（macOS / Windows / Linux）。当前版本把主机管理、SSH 连接与多跳/代理、终端、SFTP/SCP 文件面板与双栏传输、文本编辑器、四类端口转发、凭据保险库、资源监控、AI 助手、MCP 服务、加密备份与记录同步整合在一个桌面应用中。

> 本文档描述当前仓库的真实实现状态；历史路线图、迁移计划和 Motty 功能矩阵已移除。完整功能清单与边界见 [`docs/features.md`](docs/features.md)。

## 当前快照（2026-12-27）

| 指标 | 当前值 |
| --- | --- |
| 构建 | `dotnet build Attoy.slnx`：0 警告 0 错误（`TreatWarningsAsErrors=true`） |
| 默认测试 | 503 通过 + 29 跳过 = **532**（跳过项为 e2esshd gated 测试与 Windows-only 测试） |
| e2esshd 夹具测试 | 531 通过 + 1 跳过（Windows DPAPI）= **532**，连续 3 次通过 |
| 代码规模 | `src` 58,195 行 + `tests` 21,407 行 = **79,602 行**（C# + AXAML，不含 bin/obj） |
| 源码项目 | 12 个：Core / Infrastructure / Terminal / Security / Protocols.Ssh / Protocols.Local / Import / Ai / Remote / Sync / Mcp / App |
| 测试项目 | 1 个：`tests/Attoy.Tests`，89 个测试文件、532 个 `[TestMethod]` |
| 页面 | 左侧导航 13 项：12 个真实页面 + 隐藏占位页「笔记」 |
| 设置 | 92 项已注册设置（22 共享 / 70 设备级），12 个设置分类 |
| 数据文件 | `config.db`、`session-log.db`、`command-history.json`、`mcp-tokens.json`、`vault.json`、`known_hosts`、`logs/`、`ai-audit.jsonl`、`ai-cli/` |

## 快速开始

需要 .NET 10 SDK（`global.json` 固定 `10.0.405`，允许 latestFeature）；仓库内开发机路径通常为 `~/.dotnet/dotnet`：

```sh
export PATH="$HOME/.dotnet:$PATH"
dotnet build Attoy.slnx
dotnet test Attoy.slnx
dotnet run --project src/Attoy.App
```

启用 e2esshd 夹具运行全部 SSH/SFTP/转发/SCP 集成测试：

```sh
./scripts/ssh-fixture.sh start
set -a; source artifacts/ssh-fixture.env; set +a
dotnet test Attoy.slnx --no-build
./scripts/ssh-fixture.sh stop
cd tools/e2esshd && go test ./...
```

常用运行环境变量：

- `ATTOY_DATA_DIR=/path`：指定数据目录；或创建可写的便携目录 `attoy-data/`（与可执行文件同目录）。
- `ATTOY_START_PAGE=hosts|terminal|settings|...`：指定启动页。
- `ATTOY_KEYSTORE=file`：强制文件密钥库而非系统密钥库。
- `ATTOY_DISABLE_UPDATE_CHECK=1`：关闭启动更新检查。
- `ATTOY_WINDOW_LOG=/path/log`：记录窗口/托盘/热键事件，用于冒烟验证。

## 已实现能力摘要

### SSH、终端与工作台
- **主机管理**：保存/编辑/删除/搜索/分组/标签/批量移动；密码、私钥、SSH agent、Kerberos 标志、多问题 keyboard-interactive、PPK v2/v3、用户证书自动发现、FIDO2 agent；主机密钥确认与 `known_hosts` 管理；主机校验与中文错误提示。
- **连接能力**：Tmds.Ssh 0.91.0 适配层；连接超时、保活、自动重连、连接阶段日志与耗时；多级 ProxyJump 跳板链与循环校验；命名 SOCKS5 / HTTP CONNECT 代理配置、全局默认代理、ProxyCommand 子进程桥接；本地/远程/SOCKS5/HTTP CONNECT 四类端口转发规则中心、状态机、真实流量统计与随会话清理。
- **终端**：自绘 VT/xterm 核心（SGR 16/256/真彩、回滚、宽字符、组合字符、备用屏、鼠标 X10/SGR/urxvt、括号粘贴、应用光标键、焦点上报、DECSCUSR、同步输出延迟、resize 软换行、Kitty 键盘基础/CSI-u、OSC 0/2/7/8/52 策略）；拖选/双击选词/跨回滚复制、粘贴审查、右键菜单、查找高亮/正则/整词/跨行、路径与 URL 链接、11 套内置配色、字体/字号/内边距/行高/光标/背景透明度等设置。
- **多标签工作区**：多标签、分屏、窗格最大化、广播输入、标签锁定/颜色/图标/重命名/关闭其他/右侧/拖拽重排/跨窗口移动、垂直侧栏、会话状态恢复、命令面板、新标签选择器、自定义快捷键、bell 限频与系统通知。
- **Shell 生产力**：本地与 SSH Bash/Zsh 集成（OSC 133/OSC 7、私有 rc/ZDOTDIR、bash<4.4 DEBUG trap 回退、失败回退普通 shell）；本地 PowerShell 提示符/目录集成；命令块面板（折叠/展开/逐块复制）；高亮规则；基础输出触发器；快捷命令模板与导入导出；输出日志；会话日志 SQLite；`.cast` 录制/回放；命令历史与内置补全；输入兼容确认；登录后多步 `expect => send` 自动应答（`{password}` 占位、ANSI 剥离、8192 缓冲、诊断不泄露）。
- **工作区模板**：`Grid/SingleColumn/MainRight/MainBottom/Tabs` 五种真实分屏布局、保存当前布局为模板、排序与随会话恢复、未保存草稿临时打开。

### 文件工作台与编辑器
- **文件浏览**：侧边本地面板与 SSH 远程面板（SFTP，失败自动回退 SCP）、独立双栏多标签窗口、前进/后退、面包屑/路径输入切换、懒加载目录树、大目录虚拟滚动、错误详情复制、递归子目录查找、筛选/隐藏/排序/多选。
- **文件操作**：新建文件/目录、重命名冲突确认与覆盖（本地/SFTP/SCP，目录拒绝覆盖）、普通删除（首错即停）与强制删除（逐项继续、忽略已不存在、失败项保留选中与详情）、复制/剪切/粘贴与 `KeepBoth/Skip/Replace` 冲突策略、符号链接安全处理、非法字符与 Windows 保留名校验、本机文件管理器显示、本地文件/目录拖出到系统、属性与递归文件夹大小。
- **压缩/解压**：本地与服务器端 tar.gz/zip 创建/解压；缺工具报错不自动安装；zip-slip 与符号链接防护；远端压缩上传 tar.gz 后解压，缺 tar/gzip 自动回退逐文件上传。
- **传输中心**：共享传输队列、并发 1–4、进度/速度/ETA、暂停/继续/取消/重试、`.attoy-part` 续传与 SHA-256 前缀校验、文件夹递归传输（100k 项/128 层上限）、传输历史本地保存（最多 500 条）与搜索/状态筛选/定位/移除/清空、CSV/JSON 当前视图导出、失败记录单条与批量重试、失败 Toast/系统通知、保留修改时间设置（本地/SFTP，可关）、固定下载目录/按服务器日期归档、单文件远程「另存为」。
- **内置编辑器**：多标签模型化工作区（复用窗口、多选打开、脏标签关闭确认、关闭释放外部监视）；15 种编码检测/手动重解码/严格往返校验/保存冲突与强制覆盖；查找替换（大小写/整词/正则）；行操作/注释切换/跳转行/自动换行；Tab/Shift+Tab 缩进、配对括号引号、闭合符跳过与配对退格、Enter 自动缩进、状态栏行列/选区/括号匹配；行号槽与当前行高亮（关闭自动换行时）；JSON 格式化与 C/C#/JS/TS/Go/Rust 等花括号语言缩进格式化；花括号代码折叠（折叠视图只读，支持光标处/全部折叠/展开全部）；与磁盘 Myers diff；外部编辑器（system/vscode/zed/自定义命令、私有临时副本、300ms 静默监视、哈希冲突校验）；Markdown 分栏预览（标题/列表/引用/代码块/表格对齐/独立图片加载/源码与预览滚动同步）；只读图片预览（PNG/JPEG/GIF/BMP，1600 万像素/32 MiB 上限）。
- **sudo 提权（受限）**：文件面板「sudo 提权…」输入密码后切换到固定命令 sudo 后端，支持列目录、读取/下载、创建目录/空文件、删除、重命名；密码仅在内存，带横幅与退出按钮；上传/压缩/权限属主修改暂不支持。

### 安全、备份与同步
- **保险库与密钥**：`vault.json` AES-256-GCM + Argon2id 主密码；macOS SecItem、Windows DPAPI、Linux Secret Service（`secret-tool`）与文件密钥库回退；应用锁；Ed25519 密钥链页（生成/导入/导出/证书/OTP/部署 `authorized_keys`）；OTP（TOTP/HOTP）；身份与自动填充规则。
- **主机与会话安全**：主机密钥先于凭据；`known_hosts` 解析/匹配/写入与已知主机页精确删除；`accept-new` 仅自动信任新主机；敏感登录终端默认隔离；应用日志/诊断脱敏，诊断包导出。
- **加密备份**：`.attoybak`（AES-256-GCM + Argon2id）导出/预览/导入，恢复前保留 `.before-restore` 副本；包含记录与可选 `known_hosts`/配色文件，不包含保险库密钥。
- **记录级同步**：14 类同步范围（设置、主机、快捷命令、高亮、触发器、跳板路由、转发、代理配置、工作区模板、密钥链元数据、身份/自动填充规则、AI 服务商、笔记/笔记文件夹、文件书签）；本机设备设置/密钥/路径/会话状态不同步；6 个后端：WebDAV、S3 兼容存储、GitHub Gist、Gitee、Gitea/Forgejo、GitLab；设置页配置/测试/立即同步/自动同步；加密同步包、HLC 合并与墓碑、跨进程锁/失败分类。
- **Motty 数据导入**：只读导入 Motty 数据目录中的主机、快捷命令、高亮规则、`known_hosts` 与配色方案；不承诺完整导入 Motty 全部记录类型。

### AI 与 MCP
- **AI 助手**：OpenAI 兼容/Anthropic 服务商 CRUD 与 API Key 入保险库；11 个内置服务商预设；7 种本机 CLI 适配器（Claude Code、Codex CLI、OpenCode、Pi、Qoder、CodeBuddy、Antigravity，支持发现/隔离启动/流式事件/认证探测/第三方插件失败关闭探测/OpenCode v1-v2 与外部 MCP 探测）；Ask/Agent 模式；审批门与风险分级；上下文脱敏/预算；取消/超时；AI 会话历史；文本/图片附件；多终端 `@` 提及；联网搜索/网页读取（每请求首次审批）；AI 审计日志（30 天保留/导出）；20 个内置工具（终端执行/启动/轮询/停止、主机查询/编辑、设置搜索/设置、转发列表/增删改、SFTP 列表/读/写/删/上传/下载、联网搜索/网页读取）。
- **MCP**：应用内 HTTP MCP（默认关闭、默认 `127.0.0.1:17890`、Bearer token、`Mcp-Session-Id`、命名令牌与 `observe/ask/all` 访问级别、审计）；`attoy mcp-serve` stdio 服务与 `attoy mcp-bridge` 桥接；外部 MCP 暴露除联网工具外的 18 个内置工具；15 个客户端配置预设。

### 监控、进程、导入与平台
- **监控/进程**：Linux SSH 固定脚本资源采样（CPU/内存/Swap/磁盘/网络/负载/运行时间/GPU 探测字段）、监控台页面与终端侧边监控面板；远程进程列表/搜索/排序/详情/信号/renice 工具窗口。
- **导入/互操作**：OpenSSH config、PuTTY、Xshell、MobaXterm、WinSCP、WindTerm、Electerm、Tabby 主机导入 + Excel 主机目录导入/导出；SSH Config 双向同步（托管区块）；快捷命令/高亮/触发器导入导出；`attoy://`、`ssh://`、`.xsh` 解析与三平台协议注册脚本；CLI 参数与启动页。
- **界面与外观**：12 个真实导航页面（主机、终端、工作区、监控台、会话日志、密钥链、跳板路由、代理配置、端口转发、已知主机、快捷命令、设置）；12 个设置分类；主题跟随系统/浅色/深色、终端 11 套配色、中英繁三语资源框架；Toast、系统托盘、通知、单实例/多窗口、全局热键、命令面板、快捷键配置、侧栏显隐/排序。
- **打包与发布**：自包含发布脚本（macOS `.app/.zip/.dmg`、Linux `.tar.gz/.deb/可选 AppImage/.rpm`、Windows `.zip/可选签名与 Inno Setup`）、三平台 CI 与 release workflow、GitHub Releases 更新检查、URL Scheme/文件关联注册脚本。

## 明确未实现 / 当前边界

以下能力**当前代码未实现或仅部分实现**，不要按已完成能力使用：

- **非 SSH 协议**：Telnet、串口、ADB、FTP/FTPS、Mosh、ET、RDP、VNC、SPICE、SSH 浏览器、本地代理隧道、外置/内置 X11；主机协议下拉虽含部分选项，连接后端目前只有 SSH（以及本地 PTY）。
- **远程桌面**：统一桌面框架、VNC/RDP/SPICE 均未实现。
- **笔记**：「笔记」导航为隐藏占位页；`note`/`note-folder` 仅有记录常量/同步范围定义，没有笔记库产品界面。
- **容器**：Docker/Podman/containerd/CRI-O 容器管理、容器文件与容器终端未实现。
- **远程工具长尾**：本地/Windows/WSL 监控、GPU 完整探测、多主机仪表盘、远程日志跟随/主机信息、批量安全工具、进程端口/容器归属/完整环境变量未实现。
- **安全残项**：`@cert-authority` 证书实际校验、retrust、主机密钥算法选择、自定义 agent socket、agent 转发实际通道、登录步骤等待/OTP/正则、Touch ID/Windows Hello、应用锁全窗口覆盖未实现；隐私掩码/安全边界文档仍在建设中。
- **文件/传输残项**：远程文件直接拖出（本地条目可拖出）、活动传输队列跨重启恢复、容器文件、压缩包精细进度、sudo 上传/权限属主/压缩/续传/修改时间保留；sudo 依赖远端标准 `sudo -S` 与 POSIX 工具。
- **编辑器残项**：语法高亮、XML/SQL 等深格式化、diff 合并/实时防抖、Markdown 行内图片实际渲染/HTML/脚注/任务列表；代码折叠仅支持花括号块且折叠时只读；行号/当前行高亮在自动换行时隐藏。
- **终端残项**：PowerShell 命令边界/SSH PowerShell、内联图片（Kitty/iTerm2/SIXEL）、ZMODEM/X/YMODEM、连字/光标拖尾/win32-input-mode/完整无障碍、终端行内命令块底色与折叠。
- **同步/导入**：CNB 同步后端、Motty `.mottybak` 直接导入、其余客户端导入源（SecureCRT/FinalShell/Xterminal/XPipe/UniTerm/mRemoteNG/FileZilla/RDM/Netcatty 等）。
- **发布/平台**：真实 Apple 签名/公证与 Windows 签名（依赖外部凭据，仓库内未验证）、Homebrew/Scoop、Velopack 差分/原地升级、系统代理跟随、WSL 完整集成、真机三平台 IME 验证、Web/relay 浏览器版。

## 工程结构

```text
src/Attoy.Core            记录/设置/主机/转发/跳板/代理/快捷命令/工作区/高亮/触发器/身份/自动填充/历史模型与 Catalog
src/Attoy.Infrastructure  SQLite 记录存储 config.db、HLC/墓碑/合并/恢复/快照、本地 session-log.db
src/Attoy.Terminal        VT/xterm 终端模拟核心、输入编码、搜索/选区/配色/高亮/输入兼容
src/Attoy.Security        AES-256-GCM 保险库、Argon2id 主密码、应用锁、macOS SecItem/Windows DPAPI/Linux Secret Service/文件密钥库
src/Attoy.Protocols.Ssh   Tmds.Ssh 封装、known_hosts、PPK、SFTP 续传/权限/属主、SCP 客户端与后端、转发/代理/ProxyCommand/exec/Shell 集成
src/Attoy.Protocols.Local Porta.Pty/ConPTY 本地 Shell、Shell 探测、本地 Bash/Zsh/PowerShell 集成
src/Attoy.Import          9 个主机导入器（含 OpenSSH config 与 Excel）、SSH Config 双向同步
src/Attoy.Ai              AI 服务商/客户端/预设、7 个本机 CLI 适配器、风险分级、审批门、上下文脱敏、附件、CLI 事件解析
src/Attoy.Remote          远程资源采样脚本/解码、远程进程固定命令与解析
src/Attoy.Sync            .attoybak 加密备份/恢复、记录级同步引擎、WebDAV/S3/Gist/Gitee/Gitea/GitLab 后端、Motty 只读导入
src/Attoy.Mcp             MCP JSON-RPC 2.0 会话、HTTP 服务、stdio 服务、stdio↔HTTP 桥、命名令牌、15 个客户端预设
src/Attoy.App             Avalonia 12 桌面应用：主机/终端/文件/编辑器/转发/密钥链/监控/设置/AI/MCP UI 与平台集成
tests/Attoy.Tests         MSTest 单元/VM/Headless UI 测试与 e2esshd gated 集成测试
tools/e2esshd             Go 编写的测试用 SSH/SFTP/SCP/转发夹具（支持 KBI、SCP-only、跳板、X11/agent 转发实验）
scripts/                  ssh-fixture.sh、package.sh、协议注册脚本、Windows Inno/注册表模板
docs/                     当前架构、功能、测试、打包与 ADR 文档
```

## 文档

- [文档索引](docs/README.md)
- [架构说明](docs/architecture.md)
- [当前功能清单与边界](docs/features.md)
- [测试与性能基线](docs/testing.md)
- [打包与分发](docs/packaging.md)
- [架构决策记录](docs/adr/README.md)
