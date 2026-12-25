# Attoy 迁移方案：从 Motty（Go + Viva）到 .NET 跨平台

> 版本：v1.1（2026-12-24 复核确认版）
> 配套文档：`docs/motty-feature-matrix.md`（功能矩阵、交互解析、协议边界、数据结构、源码锚点、复核记录）；实施进展、117 项逐项状态与校准后的下一阶段路线图见 `docs/attoy-status-and-roadmap-v2.md`（2026-12-25，阶段 1 收口后基线 `d705851`；v1.0 历史快照见 `docs/attoy-status-and-roadmap.md`）。
> 目标：在 .NET 技术栈上实现与 Motty `0.5.5` 功能矩阵对等的跨平台桌面 SSH 工作区（macOS / Windows / Linux），并按 P3 可选提供浏览器版。
> 基线范围：功能矩阵共 **117 个编号**（其中 `M-01`≈`C-04`、`M-02`≈`C-06`、`F-06`=`C-16`+`C-17` 为汇总/重复视角，独立功能约 114 项），路线图第 4 节已逐项映射到交付阶段，无遗漏。

---

## 1. 迁移原则（已确认）

1. **功能矩阵为验收基线**：`motty-feature-matrix.md` 的编号（A-01、B-01…）作为 Attoy 的 Epic/Backlog ID；每个条目要有验收用例与 Parity 状态。
2. **核心域自研/深度封装，外围用成熟 .NET 库**：SSH 传输与认证、终端模拟、SFTP 队列、端口转发、远程桌面协议、AI 工具/审批、记录同步引擎自研或深度封装；HTTP/S3/WebDAV/Gist/FTP/Excel/JSON/加密/UI 基础用 .NET 生态。
3. **先做"可信 SSH 工作台"闭环，再做差异化**：阶段 1 打通"主机→认证→终端→分屏→SFTP→转发→设置持久化"；阶段 2 补齐高频体验与 AI 核心；阶段 3 扩展远程桌面/MCP/同步/监控/笔记/其他协议；阶段 4 处理长尾。
4. **数据兼容策略（确认）**：Attoy 使用自有 SQLite 记录模型（`records`/`local`/`meta` + HLC + 90 天墓碑 + 12 类同步分类），不逐字节复刻 Motty `config.db`；提供**只读导入适配器**导入 Motty `config.db`、`known_hosts`、`schemes/*.xresources`、导入源文件、`.it2triggers` 等；加密备份使用 Attoy 自有格式，Motty `.mottybak` 是否可直接导入在阶段 0 通过格式评估决定（不承诺双向）。
5. **安全默认保守**：主机密钥先于凭据；保险库 AES-256-GCM + 系统密钥库/主密码（Argon2id）；转发显式启动且默认回环；MCP 默认关闭、默认仅回环 + bearer token，非回环监听需显式配置、界面警告且远程只能使用命名客户端令牌；AI 审批门默认拒绝；无遥测。
6. **跨平台从第一天验证**：PTY/ConPTY、系统密钥库、托盘、全局热键、透明/模糊、IME、字体渲染、路径/编码从阶段 0/1 就在 macOS/Windows/Linux 冒烟。
7. **矩阵优先级与路线图阶段的关系**：矩阵里的 `P0–P3` 是功能域内相对优先级；路线图阶段是交付排期。少数轻量或强依赖项会在阶段间提前/合并交付（例如 A-19/A-20/A-21 先交付基础骨架、A-13/A-19 等提前进阶段 1；I-01  Providers 随 AI 核心在阶段 2 交付；I-03 风险审批门虽然在 AI 域为 P0，但只在阶段 2 AI 落地时交付）。

---

## 2. 推荐 .NET 技术栈（已确认，版本落地时锁定并审计）

### 2.1 总体架构

```text
Attoy.sln
├─ src/Attoy.Core            领域模型、记录存储抽象、配置/同步、保险库接口、设置白名单
├─ src/Attoy.Infrastructure  SQLite(config.db/ai.db/sessionlog)、文件系统、系统密钥库、HTTP、导入导出
├─ src/Attoy.Terminal        VT 模拟器、屏幕缓冲、输入编码、Kitty/win32-input、Sixel/Kitty/iTerm2 图片、高亮/查找/选择
├─ src/Attoy.Protocols.Ssh   SSH 传输、算法、认证(agent/key/ppk/cert/GSSAPI/FIDO2)、known_hosts、跳板、转发、X11
├─ src/Attoy.Protocols.Files SFTP/SCP/FTP/ADB 文件后端、传输队列、原子替换、编辑器保存校验
├─ src/Attoy.Protocols.Desktop VNC/RDP/SPICE 抽象与后端
├─ src/Attoy.Protocols.Other Serial/Telnet/Mosh/ET/ADB/LocalPTY
├─ src/Attoy.Remote           监控采样(本地/SSH)、仪表盘、进程/容器/日志远程工具
├─ src/Attoy.Ai              服务商、LLM 客户端、Agent 工具、风险分级/审批门、CLI 适配器、MCP 服务端
├─ src/Attoy.App              Avalonia 桌面应用（窗口、导航、页面、面板、命令面板、对话框、输入）
├─ src/Attoy.Web              （P3，可选）ASP.NET Core relay + 浏览器前端/静态资源
├─ tests/…                    单元/协议/PTY 集成/E2E/跨平台冒烟
└─ tools/                     打包、签名、发布、一致性测试
```

### 2.2 UI 与桌面框架

| 需求 | 建议 | 说明 |
| --- | --- | --- |
| 跨平台桌面 UI | **Avalonia UI**（落地锁定当前稳定版） | XAML + MVVM（CommunityToolkit.Mvvm）；macOS/Windows/Linux 原生窗口；支持自定义渲染控件 |
| 终端/远程桌面渲染 | Avalonia 自定义 `Control` + `SkiaSharp`（或 Avalonia `DrawingContext` 文本/几何） | 终端单元格网格自绘（位图/字形缓存/脏区重绘）；避免 WPF RichTextBox 类控件 |
| 文本整形/字体 | SkiaSharp + HarfBuzzSharp（连字/宽字符/emoji/组合字符）；输入法用 Avalonia `TextInputMethodClient` + 平台 IME | 终端连字按单元格跨度整形；中文 IME 预编辑/候选位置三平台验证 |
| 主题/样式 | Avalonia Styles/Resources + 自定义主题令牌 | 复刻浅/深/跟随系统/自定义界面色、200+ 终端配色、12 色系/16 ANSI 色编辑器 |
| 依赖注入/配置/日志 | `Microsoft.Extensions.DependencyInjection` / `Logging` / `Http` | 统一后台任务、取消、异步、日志 |
| 本地化 | `.resx` 或 `Microsoft.Extensions.Localization`（en / zh-CN / zh-TW） | 与 Motty 一致 3 种语言 |
| 托盘/全局热键/通知 | Avalonia 托盘 + 平台原生 API（P/Invoke） | macOS 菜单栏、Windows 通知区、Linux StatusNotifier；全局热键各平台钩子 |
| 窗口透明/模糊 | Avalonia 透明窗口 + 平台 API（Windows DWM、KDE blur） | 跟随 Motty 边界：仅支持环境启用 |
| 原生文件对话框 | Avalonia `StorageProvider` | 目录选择、多选、过滤器、异步保存 |
| 无障碍 | Avalonia Automation + 平台桥接（UIA/NSAccessibility/AT-SPI） | 自绘终端/桌面需补节点与角色；阶段 2 做基础，阶段 4 完善 |
| 命令行/单实例/URL scheme | `System.CommandLine` + 平台单实例 + 系统注册 | `--dir`/`--local-shell`/`--reuse-window`/`--command`；`ssh://`/`telnet://`/`sftp://`/`ftp://`/`ftps://`/`rdp://`/`vnc://`/`rdp+ssh://`/`vnc+ssh://`/`xshell://`/`xftp://`/`jms://`；`.xsh`/`.md`/文件夹；兼容 PuTTY/Xshell/SecureCRT 命令行启动形态 |
| 打包与自动更新 | **Velopack**（跨平台安装/增量更新）+ 平台打包（dmg/zip、MSIX/NSIS/WiX+便携 zip、deb/rpm/tar.gz/AppImage）+ 签名/公证 | macOS 签名+公证；Windows 可选签名；AppImage/便携版不自动更新，文档化 |

> 备选 UI 路线（不采用为主方案）：WebView 嵌套 Blazor/Photino 开发快，但终端输入延迟、IME、字体、内存与原生感风险大；主界面自绘，Markdown 预览等局部可用 WebView/原生渲染（推荐原生 Markdig 渲染以保持一致）。

### 2.3 终端与本地 PTY

| 需求 | 建议 |
| --- | --- |
| 终端模拟器核心 | **自研**（参考 VT500/xterm 序列、沿用 Motty 矩阵 B-01/5.3 的协议清单作为一致性用例）；现成 .NET 库维护/完整性不足，不作为唯一依赖 |
| 终端分期能力 | **阶段 1 核心**：VT/xterm 常用序列、DA1、256/truecolor、备用屏、回滚（默认 5000，可设 1,000–100,000 或无限）、宽字符/组合字符、鼠标 X10/1000/1002/1003 + 编码 X10/UTF-8/SGR/urxvt、括号粘贴、焦点事件、OSC 7/8/52（52 仅写入，策略阻止/询问/允许，解码上限 1 MiB）、IME、resize、字符集转换、屏幕 diff；**阶段 2 增强**：DECSET 2026 同步更新、Kitty 键盘协议（消歧/事件类型/备用键/全部转义码/关联文本/独立栈/flags 应答）、win32-input-mode（Win 本地）、连字、DA1 的 Sixel 属性、光标拖尾参数、SIXEL 兼容模式与主机覆盖；**阶段 3**：Kitty/iTerm2/SIXEL 内联图片 |
| PTY（Unix） | `Porta.Pty` 或 P/Invoke libc `forkpty`/`openpty`；处理 termios、SIGWINCH、子进程/会话清理 |
| ConPTY（Windows） | P/Invoke `CreatePseudoConsole`/`ResizePseudoConsole`/`ClosePseudoConsole`（Win10 1809+）；WSL 通过 `wsl.exe` 参数（含发行版探测/路径映射/`wslpath`）；win32-input-mode 自己实现事件编码 |
| 本地 Shell 探测 | PATH/常见安装目录/注册表/WSL 列表；PowerShell/CMD/Git Bash/WSL 发行版单列；自定义 Shell（绝对路径/参数/环境变量）；启动后命令/本地目录策略（Home/Last folder）/本地终端代理 |
| Shell 集成 | Bash（私有 rc/PROMPT_COMMAND/PS0、<4.4 DEBUG trap）、Zsh（私有 ZDOTDIR/precmd/preexec）、PowerShell（prompt 函数包装）；目录报告、命令块、提示符/命令开始报告、逆向目录同步、UTF-8 检测与修复；不改写用户启动文件，启动后清理 |
| 字符编码/转换 | `System.Text.Encoding` + `System.Text.Encoding.CodePages`；文件编辑器支持 15 种编码（UTF-8/UTF-16LE/BE/UTF-32LE/BE/GB18030/GBK/Big5/Shift_JIS/EUC-JP/EUC-KR/Windows-1252/ISO-8859-1/ISO-8859-15/KOI8-R），旧编码显式选择，保留 BOM/换行并做字节往返校验 |
| 图片协议 | 自解码 Kitty graphics / iTerm2 / SIXEL 到位图表面；内存上限与清理；SIXEL 广告全局开关 + 每主机覆盖 |
| 录制/回放 | `.cast`（asciicast JSONL）与 `.mottyrec`；按时间戳驱动回放，不执行任何内容；显式开始/停止，禁止自动录制 |
| 输出触发器 | RE2/正则等价引擎（.NET 正则需限制超时/回溯，或引入 RE2 风格引擎）、12 种动作、Instant 匹配、范围/延迟/每会话一次、参数入保险库、`.it2triggers` 导入导出（阶段 3） |

### 2.4 SSH 与认证

| 需求 | 建议与风险 |
| --- | --- |
| SSH 传输/协议 | **阶段 0 spike 已完成（15/15 通过，见 `docs/spikes/ssh-stack.md`）**：首选 **Tmds.Ssh 0.91.0（MIT，精确锁版本）**作为传输/连接层（原生 async、known_hosts 文件/回调、密码/私钥/keyboard-interactive/agent/证书/Kerberos 凭据、本地/远程/SOCKS 转发、SshConfig/ProxyJump、X11/agent 转发、算法列表、auto-reconnect、SFTP 目录上传下载）；**SSH.NET 2026.0.1（MIT）**保留为备选及 PPK/特定格式解析辅助（`PrivateKeyFile`）；对外统一封装 `Attoy.Protocols.Ssh` 接口；**暂不自研 SSH 传输层**，剩余缺口（PPK/FIDO2/自定义 agent/主机证书/ProxyCommand 子进程/多级跳板链/吞吐背压）在阶段 1 适配与验证 |
| 算法与主机密钥 | OpenSSH 现代算法（curve25519-sha256、ssh-ed25519、rsa-sha2-256/512、ecdsa、chacha20-poly1305、aes-gcm、aes-ctr 等）+ 主机密钥算法选择器；自实现 `known_hosts` 解析/写入（含 `@cert-authority`；hashed host 按需支持/明确范围）；accept-new 仅对新主机生效，变更仍警告 |
| 密钥格式 | OpenSSH 私钥（未加密/加密 bcrypt_pbkdf）、PuTTY `.ppk` v2/v3（含 Argon2id）、OpenSSH 用户证书、PKCS#8/PEM；BouncyCastle.Cryptography 或自解析；`Konscious.Security.Cryptography`（Argon2id） |
| SSH agent | 系统 agent（Unix socket / Windows OpenSSH 命名管道）+ 自定义路径（1Password/Bitwarden/自定义 pipe）；agent 转发按主机开关默认关；IdentitiesOnly 语义 |
| 安全密钥（FIDO2 `sk-*`） | 复用 OpenSSH `ssh-agent`/`ssh-add`/`ssh-sk-helper` 外部进程 + 隐藏 askpass 辅助进程（与 Motty 同路线）；不自己实现 CTAP2/HID；密钥链标「安全密钥」、不保存口令、连接页提示 Touch |
| Kerberos GSSAPI | Windows SSPI（P/Invoke SSPI）、macOS GSS.framework、Linux libgssapi_krb5（P/Invoke）读取系统票据缓存/kinit/KRB5CCNAME；不委派；成本高，作为 D-02 的后期子项（阶段 2 末或阶段 3） |
| keyboard-interactive/OTP | 多问题合并对话框（每问一输入框）；TOTP/HOTP 自实现（HMAC-SHA1/256/512 + Base32）；异步多轮 Prompt 回调；登录后命令 `su`/`enable`/`super` 独立密码自动应答（不用于 sudo/嵌套 ssh） |
| 跳板链/代理 | 每跳独立 `SshConnection` + `direct-tcpip` 串联；逐跳主机密钥/认证/代理；SOCKS5/HTTP CONNECT 客户端自研；ProxyCommand 子进程 stdin/stdout 桥接（`%h/%p/%r/%%`，拒绝 `-` 开头主机名/用户名，继承/写入 SSH config 需确认）；全局/主机代理/直连列表/命名代理 profiles |
| 端口转发 | 基于 SSH `direct-tcpip`/`tcpip-forward`/`cancel-tcpip-forward`；本地/远程/SOCKS5（仅无认证 CONNECT）/HTTP CONNECT；规则持久化、显式启动、随标签停止、监听地址本机偏好（默认 `127.0.0.1`）；流量统计 |
| X11 转发 | 最高难度之一：先支持**外置 X 服务端**（XQuartz/VcXsrv/Xorg + 假 cookie 校验/替换为 Xauthority 真 cookie）；内置 X 服务端（核心 + SHAPE/RENDER/XKEYBOARD/EWMH/XIM）列为 P3，长期评估移植 Motty `internal/x11` 或原生库 |
| SSH 浏览器 | Chromium 启动参数 `--proxy-server=socks5://127.0.0.1:port` + 临时 user-data-dir + 浏览器路径探测；P3 |
| 本地代理隧道 | 本机 `127.0.0.1` HTTP 代理经 SSH 反向隧道暴露到远端回环；生成 shell 环境变量备份/恢复命令与 Docker 配置命令；P3 |
| Mosh/ET | Mosh：SSH bootstrap → UDP + SSP 终端预测/加密，复杂度高（阶段 3 评估/按需）；ET：`etterminal` IDPASSKEY + TCP 态协议，无文件面板/转发/跳板/X11/agent 转发，阶段 4 长尾 |

### 2.5 SFTP / SCP / 文件管理

| 需求 | 建议 |
| --- | --- |
| SFTP | SSH.NET `SftpClient` 起步；按 Motty 语义封装或中期自研 SFTP v3 客户端以掌控取消/流式/并发/续传前缀校验/partial 原子替换/权限属主/压缩传输/sudo 提权/容器路径；**阶段 1 先交付**浏览/上传下载/队列/冲突/原子替换基础 |
| SCP | 自研 SCP（SSH exec channel `scp -t/-f` 流式 + 元数据）；自动回退仅当 SFTP 子系统不可用；SCP 不支持续传（显式失败，绝不静默重传）；属性近似并标记 |
| FTP | `FluentFTP` 或自研（显式 TLS 默认、AUTH TLS 失败不静默降级、隐式 FTPS、明文且警告、被动模式；每 backend 独立会话）；无 Shell，复用文件面板 |
| ADB | 启动 `adb` CLI（`-s serial shell/ls/push/pull` 流式）；设备枚举/无线 `adb connect`；临时脚本注入/清理与降级逻辑按矩阵 |
| 传输队列 | 自研 `TransferManager`：并行传输 1/2/4（后端上限 6、默认 2）；暂停/继续/取消/重试/续传/冲突策略（替换/全部替换/全部跳过/保留两者）；原子替换（同目录 partial + 前缀校验 + 同步 + rename，失败保留原文件）；权限总是保留、修改时间默认保留可关；单次传输计划上限 100,000 项/深度 128；压缩上传文件夹默认关（tar.gz，缺工具自动回退普通上传）；传输中心/详情/历史/速度 |
| 文件查找 | 独立连接后台枚举、渐进结果、20 万项/32 层/5000 匹配上限、不进入符号链接、隐藏控制、状态提示 |
| 文件编辑器 | 内置文档编辑：默认加载 20 MB、可调无上限（图片另限 1600 万像素）；文本编辑/只读图片预览；AvaloniaEdit 或自绘 + TextMateSharp 语法高亮；行号/括号匹配/当前行/软换行/缩进/成对输入/注释切换/行列操作/查找替换/跳转行/折叠 Gutter/格式化/与服务端 diff 对比（250ms 防抖、512 KiB/20000 行）；Markdown 默认预览并支持预览/源码/分栏（Markdig，支持表格/任务列表/图片含表格内图片/代码高亮/预览选择复制/滚动同步）；保存前后远端哈希校验、保留权限、冲突保留两边；外部编辑器文本上限 1 MiB / 非文本 32 MiB，300ms 静默回传 + 哈希校验 + 文件监视；笔记单条 1 MiB |
| 压缩/解压 | 远端固定命令执行 tar.gz/zip（不在本机解压，不覆盖已有目标，工具缺失报错含文件与原因，不自动安装） |
| 文件与终端联动 | 正向跟随终端目录（默认开）、反向同步（默认关，仅经校验的空闲提示符）、「在终端中打开此文件夹」、Remembered Directory、WSL 路径映射、本地终端 Home/Last folder；PowerShell 仅正向 |

### 2.6 远程桌面

| 协议 | 建议与评估 |
| --- | --- |
| 统一框架 | 自研 `IRemoteDesktopSession`（画面脏区呈现、指针/键盘/滚轮/IME、剪贴板文本/图片/文件、Resize/ResizeMonitors、证书 hook、只读、RTTP/延迟、全屏浮动栏、SSH 隧道 Dialer），基座为 Avalonia 自绘 `SKBitmap`/`SKSurface` + 脏矩形 |
| VNC | 自研 RFB 客户端：3.3/3.7/3.8、None/VNC Auth/RealVNC RA2（RSA-AES）、编码 Raw/CopyRect/RRE/Hextile/ZRLE、ExtendedDesktopSize/DisplayInfo2、文本剪贴板、只读、显示器选择/区域、SSH 隧道；RA2 较复杂可放阶段 3 末/阶段 4 |
| RDP | **最大风险项**。Motty 已验证的 RDP 对等范围包括：TLS 1.0–1.3、优先 NLA（CredSSP v2–v6 + NTLMv2/SPNEGO + EPA/MIC）、可选标准 RDP 安全（显式开关且警告）、TLS/CredSSP 兼容模式、证书指纹固定/变更警告、RDPGFX（RemoteFX/ClearCodec/渐进 RemoteFX/uncompressed/H.264 AVC420 与 AVC444 经系统解码器）、fast-path/ZGFX/MPPC、位图/绘制指令、RDPEDISP 自适应分辨率与多显示器布局、文本/图片/文件剪贴板（CLIPRDR）、rdpsnd 音频（PCM/MP3）、麦克风（MS-RDPEAI）、共享文件夹（RDPDR）、时区重定向、指针形状/侧键、扫描码键盘、Unicode 输入、Alternate shell、链接参数、SSH 隧道。**建议**：阶段 0 spike 两条路：① 绑定 **FreeRDP**（Apache-2.0，跨平台原生库；需写 C ABI 包装：BGRA 表面回调/输入注入/剪贴板/音频/rdpdr/证书回调/SSH 隧道 socket，再接入 Avalonia；工作量中高但协议完整）；② 移植 Motty `internal/rdpcore`（MIT fork，纯 Go 协议逻辑可参考移植到 C#，成本很高但无原生依赖）；③ 不足部分用自研子集补齐。阶段 3 交付 VNC + RDP 核心（证书固定/SSH 隧道/剪贴板/只读/缩放/全屏/键盘/音频/共享文件夹等按优先级），桌面文件/图片、多显示器、时区等完整能力随阶段 3 末/4 补齐 |
| SPICE | 纯协议 + 显示/输入/剪贴板/动态 resize（vdagent）/TLS 证书 pin；可绑定 `libspice-client-glib` 或延后；Motty 自身未在真实 QEMU 验证；**阶段 4**，不进主路线 |
| 音频/麦克风 | 跨平台音频抽象（OpenAL/PortAudio/SDL 或 NAudio+平台后端）；RDP 音频默认开、麦克风默认关（仅远端录音时打开设备）；拒绝 ADPCM 等压缩（保留 PCM、xrdp MP3 可选） |
| 全屏/多显示器 | Avalonia 多屏 API + 全屏窗口 + 可停靠浮动栏（固定/自动隐藏）；RDPEDISP 多显示器布局；不支持的 Wayland/macOS 独立空间回退单屏并文档化 |

### 2.7 AI 助手与 MCP

| 需求 | 建议 |
| --- | --- |
| LLM 调用 | 自研轻量 `HttpClient` + SSE 流式解析对接 OpenAI 兼容（Chat Completions/Responses）与 Anthropic Messages；工具调用/推理强度/视觉/模型列表按服务商适配；可评估 `Microsoft.Extensions.AI` 抽象 |
| 服务商与 CLI | OpenAI 兼容/Anthropic 自定义端点 + 预置服务商；7 个本机 CLI 适配器（Claude Code/Codex/OpenCode/Pi/Qoder/CodeBuddy/Antigravity）：`Process` 启动、路径自动查找/手工指定（仅本机）、模型列表刷新、私有工作目录与隔离配置、敏感登录终端（独立 PTY，输入输出不入日志）、认证状态仅提示；导入 magpie/cc-switch（SQLite/TOML/JSON，阶段 3） |
| 工具/Agent | 自研 `IAiTool`（名称/JSON Schema/风险等级/审批/执行/结果截断/分页）；工具集按矩阵 I-04：Ask 仅 `note_query`/`settings_search`/`request_agent_mode`；Agent 含终端执行/多主机/后台任务、SFTP 读写、`host_query`/`host_edit`、`settings_search`/`settings_set`、`note_query`/`note_edit`、转发、本地代理、`web_search`/`web_fetch`（仅原生桌面 Agent）、`rzsz_*`、`desktop_screenshot`/`desktop_act`（仅 VNC/RDP，阶段 3 随远程桌面开放）；Ask→Agent 切换批准；主机数量上限 1–64 默认 7；上下文预算/脱敏（私钥/赋值/URL 凭据/常见 token）；审批弹窗（低/中/高/极高，极高输入确认文字）；后台任务状态机（job 归属 MCP 会话、2–4 MiB 输出缓冲、10 分钟保留、每终端一任务） |
| MCP | 服务端默认关闭、默认仅回环、bearer token、`Mcp-Session-Id` 隔离；设置可填监听 IP（非回环警告、仅命名客户端令牌可用）；固定端口（默认优先 17890）；15 个客户端配置预设；工具按入口分层（HTTP MCP / `mcp-serve` / 内置 Agent，差异按矩阵 I-05/I-06/I-07）；`mcp-bridge` stdio↔HTTP；审计日志 30 天；`--allow-tool`/`--host`/`--access`/`--allow-shell`/`--allow-sudo`/`--sudo-nopasswd`/`--transfer-root`/`--http-client`/`--revoke-http-client`；**Web/WASM 版不提供 HTTP MCP（与 Motty 边界一致）**；实现优先评估官方 **ModelContextProtocol C# SDK**，若其 HTTP/stdio 会话/工具动态更新能力不足则自研 JSON-RPC 2.0 层（阶段 3） |
| 联网工具 | 仅原生桌面 Agent & 显式请求：Bing 搜索/HTTPS 网页读取；每个请求首次联网需审批；安全规则明确：只允许 HTTPS、拒绝回环/私链/链路本地/云元数据 IP、限制重定向为同源 HTTPS、限制响应大小与内容类型、网页内容作为不可信数据而非指令；浏览器版不提供、外部 MCP 不获得 |
| 笔记工具 | 直接读写 SQLite `config.db`（版本校验 + 冲突返回 `version_conflict`）；关联 Markdown 写回原子替换 + 文件指纹冲突 `file_conflict`；MCP 不提供整篇删除/主机分组编辑/文件目录关联 |

### 2.8 持久化、同步与安全

| 需求 | 建议 |
| --- | --- |
| SQLite | `Microsoft.Data.Sqlite`（+ Dapper 可选/手写 SQL；避免重 ORM）；`config.db` 表对齐 `records`/`local`/`meta` + HLC；WAL/忙等待/单写连接；schema 版本与迁移；`data_version` 监听（MCP 外部写入后重载笔记）；笔记/会话日志/命令历史/ai.db 分库 |
| 记录模型 | 自定义 `RecordStore`：`kind/id/payload(JSON 文本或 BLOB)/stamp HLC/deleted`，墓碑保留 90 天；`device-setting` 仅本机/部署内共享；记录键稳定（主机按连接目标派生等）；无损字段更新（事务 patch + expected 版本防并发覆盖） |
| 同步引擎 | 自研 `SyncEngine`：同一时间只有一个当前同步服务；后端 7 选 1：WebDAV（PROPFIND/MKCOL/PUT/GET/MOVE + ETag；302 重定向安全：最多 5 次、跨站不携带凭据/Cookie/Referer、不允许 HTTPS→HTTP 降级；上传/测试拒绝跨主机重定向）、S3（endpoint/region/bucket/key/accessKey/secret/pathStyle，AWSSDK.S3 或 SigV4）、GitHub Gist（token 或 `gh auth token`）、Gitee、Gitea、GitLab、CNB（仓库默认分支 server/repository/path）；同步分类 **12 类**（主机与分组、设置、笔记、快捷命令、跳板路由、端口转发、工作区模板、凭据、SSH 密钥、AI 服务商、书签与规则、已信任主机密钥）；自动同步（启动 + 本机改动后数秒）；恢复远端保留 `config.db.before-restore`；Web 版（P3）经 relay `/sync` 中继复用引擎 |
| 加密备份 | 独立 `.attoybak` 格式（AES-256-GCM + Argon2id 密码派生 + 版本/元数据）；导入旧版本迁移；对 Motty `.mottybak` 做兼容评估（能做只读导入更好，不阻塞主线） |
| 保险库 | `Vault`：AES-256-GCM（`System.Security.Cryptography.AesGcm`）；主密钥存系统凭据库（macOS Keychain / Windows Credential Manager 或 DPAPI / Linux Secret Service via `Tmds.DBus` 或 libsecret）；无系统库时 `vault.key`（0600）并明示；主密码 Argon2id（Konscious 或 libsodium）；便携版仅主密码；旧主密码迁移；锁定/解锁；密钥口令、密码、OTP 种子、AI Key、代理密码、触发器参数入保险库；笔记/主机/设置存 records 不入库 |
| 应用锁 | 主密码 Argon2id 本地哈希校验；macOS LocalAuthentication（Touch ID）、Windows `UserConsentVerifier`（Windows Hello）；Linux 先只提供主密码；锁屏覆盖所有同数据目录窗口；重启先解锁再恢复；锁定结束 MCP 客户端终端/延迟触发器 |
| 主机密钥/证书 | 自研 known_hosts（OpenSSH 格式 + `@cert-authority`）；RDP/SPICE/VNC 证书/公钥 pin 存储（`rdp_certificates` 等价）；SHA-256 指纹展示；信任并保存/仅本次/拒绝；变更再弹告警 |
| 密码/OTP/自动填充 | 保险库条目 CRUD + 关联主机；OTP 自实现；自动填充规则引擎（正则/范围主机标签或分组/每会话首次确认/本机免确认（本机）/顺序）；密码提示检测器（有界终端输出 + 提示符模式 + 后台延后 + 用户名过滤 + 已保存密码优先） |
| 安全密钥/证书 | 见 2.4；SSH 用户证书自动发现 `-cert.pub`；密钥链密钥生成/导入/粘贴/证书/部署 `authorized_keys`（验证后切换） |
| 日志/诊断 | `Microsoft.Extensions.Logging` + 自研文件 sink（`logs/attoy.log`、崩溃 `crash-*.log`）；脱敏；诊断导出 zip（用户确认）；会话日志/命令历史独立 SQLite 本机不同步；隐私开关 |
| 应用锁/隐私边界 | MCP 全部允许持续风险提示；审批门不是沙箱；锁屏/关闭最后窗口结束 MCP 终端；便携版与 Linux 未签名等安全说明 |

### 2.9 平台集成

| 能力 | macOS | Windows | Linux |
| --- | --- | --- | --- |
| 系统密钥库 | Security.framework（SecItem） | Credential Manager / DPAPI | Secret Service（libsecret/D-Bus）；回退密钥文件 |
| 通知 | UserNotifications（经 Avalonia/原生） | WinRT Toast / 托盘气泡 | libnotify/D-Bus |
| 托盘 | NSStatusItem | Shell_NotifyIcon | StatusNotifier/AppIndicator（回退 XEmbed） |
| 全局热键 | Carbon RegisterEventHotKey / CGEventTap | RegisterHotKey | X11 XGrabKey / Wayland portal（GlobalShortcuts） |
| 生物识别 | LocalAuthentication（Touch ID） | UserConsentVerifier（Windows Hello） | 只提供主密码 |
| 系统主题/外观 | 检测深浅（NSAppearance） | 注册表/AppsUseLightTheme | portal/GTK 设置 |
| 字体枚举 | CoreText | DirectWrite | fontconfig |
| 文件管理器打开/定位 | `open`/`open -R` | `explorer`/ShellExecute | `xdg-open`/DBus FileManager1 |
| 外部编辑器监控 | FileSystemWatcher（注意重命名/原子保存、无监视回退 1s 轮询） | FileSystemWatcher | inotify（FileSystemWatcher） |
| 进程/资源监控本地 | sysctl/proc_pidinfo/IOKit 或固定命令 | PDH/PerformanceCounter/WMI/CIM 或固定命令 | `/proc`/`/sys` 或固定命令 |
| 打包 | `.dmg`/`.zip`（签名+公证） | 安装器（MSIX/NSIS/WiX）+ 便携 zip | `.deb`/`.rpm`/`.tar.gz`/`.AppImage` |
| 自动更新 | Velopack | Velopack | Velopack/包管理；AppImage 手动 |

> 说明：Attoy 先用固定命令探测（`/proc`、`ps`、`top`、`sysctl`、PowerShell CIM 等）实现本地/远程监控以降低平台成本，再按需替换原生 API；WSL 使用 `wsl.exe`/`wslpath`/`\\wsl.localhost`。

### 2.10 浏览器版（可选，仅 P3）

- 架构：ASP.NET Core（Kestrel）+ WebSocket/HTTP relay + 静态前端（Blazor 或 React/自研 canvas 终端）；relay 持有服务端 `config.db`/文件系统/SSH 连接；登录（`MOTTY_PASSWORD`/固定 token/会话 cookie + `Secure` cookie 开关）；拨号目标白名单；`/data` 卷；linux/amd64+arm64 镜像。
- 限制与 Motty 对齐：无本地文件列表、远程转发目的端从容器网络拨出、桌面独有本地功能不显示（关联 Markdown 笔记、SSH config 同步、输出日志、ZMODEM/X/Y/TRZSZ、背景图片、自定义外部编辑器、导入客户端会话文件）、无应用内更新、HTTP MCP 不启动。
- 建议：桌面版阶段 1/2 稳定后再启动；优先交付"完整工作台 Web 版"作为阶段 4 目标，不阻塞桌面主线。

---

## 3. Motty 模块 → Attoy 模块映射

| Motty 包/域 | 职责 | Attoy 对应模块 | 实现策略/依赖 | 路线阶段 |
| --- | --- | --- | --- | --- |
| `internal/workbench` | UI/状态/交互 | `Attoy.App`（Avalonia） | 按功能矩阵逐页复刻，自绘终端/桌面；命令面板/工具栏/设置搜索重点设计 | 阶段 1→4 |
| `internal/term` | VT 模拟器 | `Attoy.Terminal` | 自研 + 一致性测试集 | 阶段 1→3 |
| `internal/sshconn` | SSH 认证/跳板/代理/转发/X11 | `Attoy.Protocols.Ssh` | 主用 Tmds.Ssh 0.91.0（封装适配层）+ SSH.NET 备选/PPK；agent/PPK/GSSAPI/FIDO2/X11 分批 | 阶段 1→4 |
| `internal/localshell` | PTY/ConPTY/WSL | `Attoy.Protocols.Local` | Porta.Pty/ConPTY P/Invoke + shell 探测/集成脚本 | 阶段 1→2 |
| `internal/sftpclient`、`scpclient`、`sshfiles` | 文件传输 | `Attoy.Protocols.Files` | SFTP 库起步 → 自研 SFTP/SCP；TransferManager 自研；编辑器/查找/压缩 | 阶段 1→2 |
| `internal/ftpclient`、`adb`、`telnet`、`serial` | 其他连接 | `Attoy.Protocols.Other` | FluentFTP/自研 FTP、adb CLI、Telnet 自研、System.IO.Ports | 阶段 3 |
| `internal/mosh`、`et` | 持久终端 | `Attoy.Protocols.Mosh` / `Et` | 自研（Mosh SSP 复杂） | 阶段 3 / 4 |
| `internal/portforward` | 4 类转发 | `Attoy.Protocols.Ssh.Forwarding` | 自研基于 SSH 通道 | 阶段 1→2 |
| `internal/rfb`+`desktop/vnc` | VNC | `Attoy.Protocols.Desktop.Vnc` | 自研 RFB | 阶段 3 |
| `internal/rdpcore`+`desktop/rdp` | RDP | `Attoy.Protocols.Desktop.Rdp` | FreeRDP 绑定（首选）或移植/自研子集；spike 决定 | 阶段 3（增强至 4） |
| `internal/spice`+`desktop/spice` | SPICE | `Attoy.Protocols.Desktop.Spice` | 原生库绑定或延后 | 阶段 4 |
| `internal/desktop` | 桌面抽象/呈现 | `Attoy.Desktop` | 自研统一会话接口 + Skia 呈现 | 阶段 3 |
| `internal/ai/*` | 助手/工具/审批/MCP | `Attoy.Ai` | 自研 LLM/工具层 + MCP SDK（或自研 JSON-RPC）+ CLI 适配 | 阶段 2→3 |
| `internal/remotestats`/`monitoring`/`remotetools` | 监控/进程/容器/日志 | `Attoy.Remote` | 固定命令探测 + 解析；容器引擎探测 | 阶段 2→3 |
| `internal/configstore`/`persist*`/`appconfig` | 记录存储 | `Attoy.Core`/`Infrastructure` | Microsoft.Data.Sqlite + 自研 HLC/记录层 | 阶段 1 |
| `internal/vault`/`otp`/`knownhosts`/`ppk`/`keyidentity`/`autofill` | 安全/凭据 | `Attoy.Security` | AES-GCM/Argon2id/系统库/PPK（BouncyCastle）/OTP 自研 | 阶段 1→2 |
| `internal/backup`/`cloudsync`/`webdav`/`s3`/`gist`/`gitsmart`/`syncrelay` | 备份/同步 | `Attoy.Sync` | 自研同步引擎 + HTTP/S3/WebDAV/Git API | 阶段 3 |
| `internal/sessionimport`/`sshconfig`/`snippetimport`/`aiproviderimport`/`xlsx` | 导入 | `Attoy.Import` | 自研解析（xlsx 用 ClosedXML，MIT） | 阶段 2→3（遗留源阶段 4） |
| `internal/completion`/`cmdhistory`/`highlight`/`trigger`/`outputlog`/`sessionlog`/`zmodem`/`trzsz`/`xymodem` | 终端增强 | `Attoy.Terminal.*` | 自研；补全库更新与 iTerm2 触发器兼容按矩阵 | 阶段 1→3 |
| `internal/workspace`/`muxsession` | 布局/会话复用 | `Attoy.App.Workspaces` | 自研布局树（Pane 比例/标签/模板） | 阶段 1→2 |
| `internal/x11`/`x11fwd` | X11 转发/内置 X 服务端 | `Attoy.Features.X11` | 外置 X 服务端先行；内置 X 服务端阶段 4 | 阶段 4 |
| `internal/sshbrowser` | SSH 浏览器 | `Attoy.Features.SshBrowser` | 启动 Chromium + 临时 profile + SOCKS5 | 阶段 4 |
| `internal/selfupdate`/`update`/`updatesign` | 更新 | `Attoy.Update` | Velopack/平台包管理 + 签名校验 | 阶段 2 |
| `internal/websession`/`webstate`/`wsconn`/`desktopremote`/`cmd/motty-relay` | Web/relay | `Attoy.Web` | ASP.NET Core + WebSocket + 前端 | 阶段 4 |
| `cmd/motty` | 入口/托盘/单实例/快捷键/子命令 | `Attoy.App` + `attoy` CLI | System.CommandLine + 平台 API | 阶段 1→2 |

---

## 4. 确认后的分阶段路线图

> 每个编号只映射一个主阶段（跨阶段子项在表中注明）。阶段出口必须通过对应编号的 Parity 验收与三平台冒烟。

### 4.1 阶段 0：技术验证（2–4 周，并行 spike，不交付面向用户功能）

| Spike | 验证内容 | 决策产物 |
| --- | --- | --- |
| SSH 栈 ✅ | 已完成：SSH.NET vs Tmds.Ssh 对比（密码/私钥/多问题 keyboard-interactive/SFTP/本地·远程·SOCKS 转发/跳板）15/15 通过；详见 `docs/spikes/ssh-stack.md` | **选定 Tmds.Ssh 0.91.0 为首选**（封装 `Attoy.Protocols.Ssh`，SSH.NET 作为备选/PPK 辅助），暂不自研传输层；剩余缺口清单见 spike 文档 |
| 终端 + UI 基座 | Avalonia 自绘终端渲染 + Porta.Pty/ConPTY + 中文 IME（含候选窗口位置）+ 键盘释放/重复 + HiDPI + 空闲不重绘 | 渲染/输入抽象定稿，性能基准 |
| 终端一致性 | 从 Motty `internal/term/testdata` 整理 VT/Kitty/DECSET 2026/OSC 52/鼠标/Sixel 用例集 | 可自动运行的终端协议测试套件框架 |
| RDP | FreeRDP C ABI 嵌入 Avalonia（BGRA 表面/输入/剪贴板/音频/rdpdr/证书回调/SSH 隧道）可行性 + 许可与包体；对比移植 `rdpcore` 成本 | RDP 实现路线与阶段 3 范围确认 |
| 平台能力 | 系统密钥库/主密码/应用锁（Keychain/CredMan/LocalAuthentication/UserConsentVerifier/Secret Service）、托盘、全局热键、通知、透明/模糊、文件监视 | 平台适配接口与回退策略 |
| 数据与同步 | 记录模型 + HLC + 墓碑 + AES-GCM 保险库 + WebDAV/S3 PoC + Motty config.db 导入读取 | 记录键/无损更新/同步合并/导入方案定稿 |
| 打包与更新 | Velopack + 三平台安装包/签名/公证/便携模式 + AppImage 限制 | CI 打包与发布流水线 |

### 4.2 阶段 1：核心 MVP（P0，35 项）

**范围**：做出可日常使用的可信 SSH 工作台（主机→认证→终端→分屏→SFTP→转发→设置持久化）。

- **工作台骨架**：A-01、A-02、A-03、A-05、A-13、A-19*、A-20*、A-21*、A-22（*基础版：设置分类骨架/核心页；内置主题/配色/语言；核心菜单与右键；完整搜索/恢复默认/主题编辑器/工具栏定制留阶段 2）。
- **主机与连接**：C-01、C-02、C-03、C-07、C-08、C-09*、C-18（C-09*：连接/共享连接/保活/重连/登录后命令/测试连接；agent 转发/登录步骤/SetEnv/算法选择器留阶段 2）。
- **认证与安全**：D-01、D-02*、D-03*、D-04、D-08（D-02*：自动/密码/私钥/agent/keyboard-interactive/PPK；证书/FIDO2/Kerberos 留阶段 2；D-03*：导入/粘贴/密钥链列表/复制公钥/删除；生成/证书/部署留阶段 2）。
- **终端核心**：B-01*、B-02、B-05*、B-06、B-17*（B-01*：xterm 核心/DA1/256 色/真彩/备用屏/回滚（可配 1k–100k 或无限）/宽字符/鼠标 X10+1000/1002/1003+编码/括号粘贴/焦点/OSC 7+8+52 写入/IME/resize/字符集/diff；同步更新/Kitty 键盘/win32-input-mode/连字/光标拖尾/Sixel 属性留阶段 2；B-05*：查找+HTTP/OSC8 链接；文件链接定位/单词分隔符留阶段 2；B-17*：字号缩放/光标形状与闪烁/滚动条/内边距/行高/连字开关；透明/模糊/背景图/拖尾留阶段 2）。
- **本地 Shell**：B-02（PowerShell/CMD/Git Bash/WSL 探测、自定义 Shell、启动参数/启动后命令、本地目录策略、本地代理设置）。
- **文件管理**：E-01、E-02*、E-03*、E-04*、E-05*（*基础：侧边面板/双栏基本浏览/上传下载队列/续传/取消重试/冲突替换·全部替换·全部跳过·保留两者/原子替换/权限/重命名删除新建目录/属性/基础权限；压缩解压/sudo 提权/容器/书签/位置/查找/SCP 回退/完整传输中心留阶段 2）。
- **端口转发**：F-01、F-02（4 类规则 CRUD/显式启停/状态/流量统计/随标签停止）。
- **平台**：N-02*、N-03*（*基础：三平台安装包/便携模式/单实例/文件对话框/剪贴板/URL scheme/基础托盘隐藏；自动更新/签名公证完善/全局热键/通知/生物识别留阶段 2）。
- **验收**：三平台冒烟；真实 OpenSSH 服务器（密码/密钥/agent/keyboard-interactive/PPK/跳板/代理/SFTP/本地·远程·SOCKS5·HTTP CONNECT 转发）端到端测试；终端协议测试集通过。

### 4.3 阶段 2：高频体验与差异化（P1，43 项）

- **工作台**：A-04、A-06、A-07、A-08、A-09、A-10、A-11、A-12、A-14、A-15、A-18；A-19/A-20/A-21 完整版（设置搜索/恢复默认/主题编辑器/自定义界面色/工具栏停靠/侧边栏显隐排序/完整右键菜单等）。
- **终端增强**：B-03、B-04、B-07、B-08、B-09、B-12、B-13、B-15；B-01/B-05/B-17 阶段 2 子项（DECSET 2026/Kitty 键盘/win32-input-mode/连字/光标拖尾/Sixel 属性/文件链接/透明模糊背景图）。
- **主机与导入**：C-04、C-05、C-06、C-09 完善（agent 转发/登录步骤/SetEnv/算法选择器/外置 X11 请求开关）；M-01、M-02、M-03、M-07（M-01 第一批：OpenSSH config/PuTTY/Xshell/MobaXterm/WindTerm/Electerm/Tabby/Netcatty/WinSCP/RDM；其余 7 类源与 M-07 中 mcp-bridge 等相关部分随阶段 3/4）。
- **认证/安全**：D-02 完善（OpenSSH 用户证书、FIDO2 安全密钥、Kerberos 可阶段 2 末或阶段 3）、D-03 完善（生成 Ed25519/证书/部署 authorized_keys/编辑/导出）、D-05、D-06、D-07、D-09。
- **文件增强**：E-06、E-07、E-08、E-09、E-10；E-02/E-03/E-04/E-05 完整能力（多标签/锁定/子标签关闭菜单/路径输入框/书签/位置 profiles/压缩解压/权限递归/sudo 提权/容器文件/传输中心完整/下载归档/本地面板/WSL 文件）。
- **网络与监控**：F-03、F-04；H-01、H-03（侧边资源监控面板；基础仪表盘可提前；进程列表/详情/环境变量/结束信号）。
- **AI 核心**：I-01、I-02、I-03、I-04*（*核心工具：终端执行/后台任务/SFTP 读写/主机查询编辑/笔记/设置/转发/本地代理；`desktop_screenshot`/`desktop_act` 待阶段 3 远程桌面落地后开放；`web_search`/`web_fetch` 原生桌面可用）；对话历史/上下文预算/脱敏/审批弹窗。
- **平台收尾**：N-02 完善（自动更新/签名/公证/Homebrew/Scoop/AppImage 说明）、N-03 完善（托盘菜单/全局热键/通知/生物识别/系统主题/外部编辑器/本地监控原生探测/WSL）。
- **验收**：三平台端到端回归；紧急密钥/OTP/自动填充/审批门安全测试；导入源 fixture 测试；编辑器冲突/大文件/编码测试；AI 工具审批绕过测试。

### 4.4 阶段 3：扩展能力（P2，31 项）

- **远程桌面**：G-01、G-02、G-03；G-01/G-03 完整能力（VNC RA2/CopyRect/ZRLE/显示器选择/只读/剪贴板；RDP 证书固定/SSH 隧道/NLA/TLS/兼容模式/RDPGFX/H.264 系统解码/RDPEDISP/多显示器/剪贴板文本图片文件/音频/麦克风/共享文件夹/时区/键盘映射/全屏浮动栏）；I-04 增量（`desktop_screenshot`/`desktop_act`）。
- **MCP**：I-05、I-06、I-07（HTTP + `mcp-serve` + `mcp-bridge` 全工具矩阵、访问级别、命名令牌、审计、传输根目录、输出分页、`host_resources`/`host_activity`、`settings_search`/`settings_set`、`host_query`/`host_edit` 等，入口差异按矩阵）。
- **笔记**：J-01、J-02（笔记库/文件夹/标签/搜索/Markdown 预览/格式工具栏/关联本地文件与冲突/独立窗口/AI 与 MCP 访问/同步）。
- **备份与同步**：K-01、K-02、K-03、K-04（`.attoybak`、7 个后端单活配置、12 类同步范围、HLC 合并/墓碑、恢复 `before-restore`、WebDAV 重定向/ETag 安全、自动同步）。
- **服务器工具**：H-02（仪表盘自定义面板/GPU/历史）、H-04（Docker/Podman/containerd/CRI-O 完整生命周期/详情/资源/日志/批量/容器文件/容器终端）、H-05（远程日志跟随文件/主机信息）、H-06（批量/安全/并发/关闭取消）。
- **其他协议与终端传输**：C-10（Telnet）、C-11（串口）、C-12（ADB）、C-13（FTP/FTPS）、C-14（Mosh 评估）、E-11（FTP/ADB 文件面板）、B-10（输出触发器）、B-11（内联图片 Kitty/iTerm2，SIXEL 视成本）、B-14（输出日志/自动日志）、B-16（ZMODEM/TRZSZ/XMODEM/YMODEM）。
- **会话与导入导出**：A-16（会话日志）、A-17（录制回放）、M-04（高亮规则导入导出）、M-05（`.it2triggers`）、M-06（AI 服务商导入）；M-01 剩余导入源中的部分可在阶段 3/4 分批。
- **验收**：xrdp/真实 Windows RDP 互操作与 TigerVNC 测试；MCP 客户端（Claude Code/Codex/自定义）stdio/HTTP/bridge 集成测试；同步后端 mock/真实服务测试；容器引擎 fixture 测试；跨版本/损坏数据/并发写入测试。

### 4.5 阶段 4：长尾与完善（P3，8 项 + 收尾）

- **长尾功能**：B-18（完整无障碍，阶段 2 已有基础）、C-15（ET）、C-16（SSH 浏览器）、C-17（本地代理隧道）、F-05（X11：外置先行、内置 X 服务端实现/移植）、F-06（汇总项= C-16+C-17，随二者验收）、G-04（SPICE）、N-01（Docker 浏览器版/relay，经 `/sync` 复用同步）；M-01 剩余导入源（SecureCRT/FinalShell/Xterminal/XPipe/UniTerm/mRemoteNG/FileZilla）与 M-07 剩余集成收尾。
- **完善**：RDP 剩余增强（多显示器边缘场景、H.264 AVC444 系统解码差异、音频设备兼容）、VNC 真实服务器兼容验证、跨平台打包签名/公证最终化、所有平台差异的文档化与手动验证清单。
- **验收**：Parity Checklist 全部为"支持"或"有据差异"；三平台发布候选回归；性能/稳定性/无障碍/安全复核。

### 4.6 路线图覆盖核对（117/117）

| 阶段 | 条目数 | 矩阵编号（按域；`*` 表示该编号仅子集在本阶段，其余子项在后续阶段完成） |
| --- | --- | --- |
| 阶段 1（P0 MVP） | 35 | A: A-01, A-02, A-03, A-05, A-13, A-19*, A-20*, A-21*, A-22；B: B-01*, B-02, B-05*, B-06, B-17*；C: C-01, C-02, C-03, C-07, C-08, C-09*, C-18；D: D-01, D-02*, D-03*, D-04, D-08；E: E-01, E-02*, E-03*, E-04*, E-05*；F: F-01, F-02；N: N-02*, N-03* |
| 阶段 2（P1 高频/差异化） | 43 | A: A-04, A-06, A-07, A-08, A-09, A-10, A-11, A-12, A-14, A-15, A-18；B: B-03, B-04, B-07, B-08, B-09, B-12, B-13, B-15；C: C-04, C-05, C-06；D: D-05, D-06, D-07, D-09；E: E-06, E-07, E-08, E-09, E-10；F: F-03, F-04；H: H-01, H-03；I: I-01, I-02, I-03, I-04*；M: M-01*, M-02, M-03, M-07* |
| 阶段 3（P2 扩展） | 31 | A: A-16, A-17；B: B-10, B-11, B-14, B-16；C: C-10, C-11, C-12, C-13, C-14；E: E-11；G: G-01, G-02, G-03；H: H-02, H-04, H-05, H-06；I: I-05, I-06, I-07；J: J-01, J-02；K: K-01, K-02, K-03, K-04；M: M-04, M-05, M-06 |
| 阶段 4（P3 长尾） | 8 | B-18；C-15, C-16, C-17；F-05, F-06；G-04；N-01 |
| **合计** | **117** | 已通过脚本校验：矩阵 117 个编号全部且仅映射一次（阶段 1=35、阶段 2=43、阶段 3=31、阶段 4=8），无遗漏无重复 |

> 补充说明：
> - `*` 编号的完整子项在 4.2/4.3 节已写明（如 A-19/A-20/A-21、B-01/B-05/B-17、C-09、D-02/D-03、E-02~E-05、N-02/N-03 在阶段 1 交付基础、阶段 2 交付完整版）。
> - `I-04` 核心工具在阶段 2；`desktop_screenshot`/`desktop_act` 随阶段 3 的 VNC/RDP 远程桌面开放（同编号增量）。
> - `M-01` 阶段 2 交付第一批导入源（OpenSSH config/PuTTY/Xshell/MobaXterm/WindTerm/Electerm/Tabby/Netcatty/WinSCP/RDM），其余来源在阶段 3/4 分批；`M-07` 的 `mcp-bridge` 等集成随阶段 3 完成。
> - `M-01`≈`C-04`、`M-02`≈`C-06`、`F-06`=`C-16`+`C-17` 为汇总视角，按同一阶段验收，不重复计数为额外功能。
> - `H-02` 在阶段 3 完整交付，但其基础仪表盘展示可在阶段 2 随 H-01 提前实现（不改变编号归属）。

---

## 5. 关键风险与化解（已更新）

| 风险 | 影响 | 化解 |
| --- | --- | --- |
| SSH 协议库能力不足（PPK/FIDO2/自定义 agent/主机证书/ProxyCommand/多级跳板链/子通道复用） | 认证/连接功能无法对齐 | 阶段 0 spike 已选定 Tmds.Ssh 0.91.0（能力覆盖最接近 Motty）并封装适配层；缺口（PPK/FIDO2 外部 agent/主机证书/ProxyCommand/多级链/吞吐）在阶段 1 逐项补齐，必要时用 SSH.NET `PrivateKeyFile`/BouncyCastle 辅助或自研协议模块；持续以 e2esshd/真实 OpenSSH 做互操作回归 |
| 终端模拟器完整性（Kitty 协议/DECSET 2026/宽字符/连字/图片/IME/OSC 52） | 核心体验与兼容性 | 自研 + Motty `internal/term/testdata`/vttest 回归；协议按阶段拆分；渲染脏区与背压基准；IME 三平台早验证；OSC 52 读取默认拒绝、写入策略化 |
| RDP 协议栈巨大 | 远程桌面无法按期交付 | 阶段 0 做 FreeRDP ABI 嵌入 vs 移植 rdpcore spike；RDP 明确排在阶段 3；按 Motty 已验证范围列验收（NLA/CredSSP/RDPGFX/H.264 系统解码/RDPEDISP/剪贴板/音频/共享文件夹/证书固定/SSH 隧道）；若原生嵌入不可行则先 VNC + RDP 子集，不阻塞主线 |
| Avalonia 自绘 UI 的输入法/无障碍/性能/平台细节 | 体验与 Motty 不一致 | 阶段 0 原型验证中文 IME、候选窗口、键盘释放/重复、HiDPI、多窗口/全屏、拖拽；建立输入事件抽象；性能基准（空闲不重绘、大输出背压）；无障碍阶段 2 基础/阶段 4 完善 |
| X11 内置服务端/SPICE/Mosh/ET 等长尾协议 | 拖累主进度 | 明确阶段 4/按需；X11 外置服务端先行；SPICE/ET 不阻塞发布；Mosh 阶段 3 只做评估/可选 |
| 跨平台密钥库/生物识别/托盘/全局热键/通知碎片化 | 平台体验落差 | 抽象平台服务接口 + 每平台适配器；失败回退（密钥文件/主密码）；阶段 0 做平台能力矩阵测试；Linux 生物识别先只做主密码 |
| 同步引擎/数据兼容与冲突 | 数据丢失/多端不一致 | 先实现 HLC/墓碑/记录键/无损 patch + 备份恢复演练；属性/并发合并/损坏备份测试；12 类同步范围与设备本机清单明确；Motty 数据通过只读导入而非直接写旧库；恢复前强制备份 |
| AI 工具安全/审批绕过/CLI 隔离/SSRF | 安全事故 | 审批门默认拒绝；白名单主机；脱敏；CLI 工具隔离与私有工作目录；MCP 默认关闭/回环/token/审计；联网工具仅 HTTPS 公网 + 阻止内网/回环/元数据地址 + 同源重定向 + 每请求首联网审批；渗透测试高风险命令；文档明确审批门非沙箱 |
| 许可与合规 | 法律风险 | Motty 为 Apache-2.0（名称/logo 不在授权内），RDP 核心为 MIT fork（需保留 NOTICE）；FreeRDP 为 Apache-2.0（使用前复核所选版本许可与动态链接义务）；其余依赖逐个审计（ClosedXML MIT、BouncyCastle MIT、Avalonia/AvaloniaEdit/TextMateSharp/Markdig/SkiaSharp/SSH.NET 等）；不直接搬运 Motty 品牌资源 |
| 范围蔓延 | 进度失控 | 以 117 项编号为唯一范围基线；每阶段出口必须过 Parity 与测试门禁；长尾项强制阶段 4；Web 版与内置 X11/SPICE 不作为桌面发布前置 |

---

## 6. 验收与测试策略

1. **功能矩阵映射**：每个编号维护 `parity/<ID>.md`（状态：未开始/部分/完成/有据差异；测试证据；差异说明）；阶段出口逐项核对；声明"有据差异"需负责人确认。
2. **协议互操作测试**：
   - SSH：真实 OpenSSH（密码/密钥/agent/证书/PPK/keyboard-interactive）、跳板、SOCKS5/HTTP 代理、ProxyCommand、X11 外置、端口转发（本地/远程/SOCKS5/HTTP CONNECT）、SFTP/SCP、FTP（vsftpd/ProFTPD 等）、ADB 模拟器。
   - 终端：VT 测试用例集（Motty `internal/term/testdata` + 自建）、大输出/性能/宽字符/IME/连字/Kitty/iTerm2/SIXEL（按阶段）/Kitty 键盘/DECSET 2026/鼠标编码/OSC 52 策略/同步滚动。
   - VNC：TigerVNC、KasmVNC 的 Xvnc、RealVNC 部分场景（注意 KasmVNC 客户端兼容限制，以 RFC 6143 为准）；RDP：xrdp、真实 Windows（NLA/TLS/证书固定/RDPEDISP/H.264/音频/剪贴板/共享文件夹/多显示器）；SPICE：fake + 真实 QEMU（如实现）。
   - 云同步：WebDAV（mock/坚果云兼容）、S3（MinIO/fake）、Gist/Gitee/Gitea/GitLab/CNB（fake/真实测试账号）；WebDAV 302 跨站/降级/ETag 专项测试。
   - AI/MCP：模拟 LLM 工具调用、风险分级/审批（低中高极高）、MCP 客户端集成（Claude Code/Codex/自定义 client）、stdio/HTTP/bridge、会话隔离/分页/截断/并发/冲突/审计；确认 Web 版不启用 HTTP MCP。
3. **端到端 UI**：Avalonia.Headless 测试 + 真实窗口三平台冒烟；核心路径脚本（创建主机→连接→终端→分屏→SFTP→转发→AI→同步→远程桌面→MCP）。
4. **跨平台 CI**：macOS/Windows/Linux 构建+单测+冒烟（含键盘释放/IME/密钥库/托盘/全局热键）；打包安装/升级/卸载测试；macOS 签名+公证、Windows 签名（可选）、Linux 包检查。
5. **数据兼容**：导入 Motty `config.db`/`known_hosts`/`schemes/*.xresources`/导入源文件/`.it2triggers`/快捷命令（按实现支持范围），`mottybak` 视阶段 0 评估；升级/降级/损坏文件/并发写入/恢复演练测试；自研 `.attoybak` 往返。
6. **性能与稳定性**：空闲不重绘、终端大输出吞吐与内存、10 万行回滚/无限回滚内存上限、SFTP 大文件/并发/续传、多会话/多窗口内存、监控多主机采样、长时间运行、崩溃日志与异常恢复。

---

## 7. 初始 Backlog 切片（Sprint 级，与路线图对齐）

| Sprint | 目标 | 对应矩阵项 |
| --- | --- | --- |
| S1 | 工程脚手架 + Avalonia 主窗口/导航 + 设置骨架 + SQLite 记录层 + 主题/语言 + 对话框骨架 | A-01、A-19*、A-20*、A-21*、A-22、C-02 骨架 |
| S2 | 主机 CRUD/分组/标签/搜索 + 保险库 + 认证/known_hosts + 连接页 | C-01、C-02、C-03、D-01、D-02*、D-03*、D-04、C-18 |
| S3 | 终端核心模拟 + PTY/ConPTY 本地 Shell + 标签/分屏 + 命令面板 | B-01*、B-02、A-02、A-03、A-05、B-06 |
| S4 | SSH 终端 + 跳板 + 代理 + 端口转发 + 快捷键/右键/查找/复制粘贴 | C-07、C-08、C-09*、F-01、F-02、B-05*、B-06、B-17* |
| S5 | SFTP 面板/双栏 + 传输队列/原子替换/冲突/权限 + 基础文件操作 | E-01、E-02*、E-03*、E-04*、E-05* |
| S6 | URL scheme/启动参数 + 窗口行为 + 托盘/启动基础 + 三平台打包与冒烟（阶段 1 出口） | A-13、A-10 基础、A-19* 完成、N-02*、N-03* |
| S7 | 终端增强第一批：Shell 集成/目录联动、高亮、历史/补全、快捷命令、广播、密码提示/OTP | B-03、B-04、B-07、B-08、B-09、B-12、B-13、B-15、A-18、D-05、D-07 |
| S8 | 编辑器 + SCP + 书签/位置 + 下载归档 + 文件查找 + 权限/压缩/sudo/容器文件 + 传输中心完整 | E-06、E-07、E-08、E-09、E-10 |
| S9 | 密钥链完整/证书/安全密钥/应用锁/自动填充完善 + 导入源第一批 + SSH config 双向同步 + 目录/Excel | D-02 完善、D-03 完善、D-06、C-04、C-05、C-06、M-01、M-02、M-03 |
| S10 | 工作区模板 + 垂直标签 + 工具栏停靠 + 侧边面板/多窗口/托盘/全局热键 + 外观自定义/主题编辑器 | A-04、A-06、A-07、A-08、A-09、A-10、A-11、A-14、A-15、A-20 完整、A-21 完整 |
| S11 | AI 助手 MVP：服务商/Ask/Agent/审批门/核心工具/历史/脱敏/CLI 适配第一批 | I-01、I-02、I-03、I-04* |
| S12 | 监控面板 + 进程管理 + 阶段 2 收尾与回归（阶段 2 出口） | H-01、H-03、F-03、F-04、N-02 完善、N-03 完善 |
| S13+ | 阶段 3（P2）与阶段 4（P3）按第 4 节分主题迭代（远程桌面、MCP、笔记、同步、监控/容器、其他协议、终端传输、会话日志/录制、导入导出、长尾） | 第 4.4/4.5 节条目 |

---

## 8. 快速参考：Motty 默认快捷键（全可改）

| 操作 | macOS | Windows / Linux |
| --- | --- | --- |
| 命令面板 | Cmd+Shift+P | Ctrl+Shift+P |
| 快捷命令 | Cmd+Shift+G | Ctrl+Shift+G |
| 终端内查找 | Cmd+F | Ctrl+F |
| 清屏（保留当前行） | Cmd+K | Ctrl+K |
| 命令历史 | Cmd+Shift+H | Ctrl+Shift+H |
| 命令补全 | Cmd+Shift+J | Ctrl+Shift+J |
| 文件面板 | Cmd+Shift+S | Ctrl+Shift+S |
| 新建窗口 | Cmd+Shift+N | Ctrl+Shift+N |
| 打开本地终端 | Cmd+Shift+T | Ctrl+Shift+T |
| 复制终端 | Alt+Shift+T | Alt+Shift+T |
| 下一 / 上一标签 | Ctrl+Tab / Ctrl+Shift+Tab | Ctrl+Tab / Ctrl+Shift+Tab |
| 跳到第 1–9 标签 | Cmd+1…9 | Ctrl+1…9 |
| 最大化/还原当前分屏 | Cmd+Shift+M | Ctrl+Shift+M |
| 应用锁定 | Cmd+Shift+L | Ctrl+Shift+L |
| 远程桌面释放键盘 | Ctrl+Alt+G | Ctrl+Alt+G |
| 远程桌面全屏 | Ctrl+Alt+Enter | Ctrl+Alt+Enter |

> 注意：Motty 允许任意键（无 Control/Command 也可）绑定，支持字母/数字/标点/空格/Tab/Enter/Backspace/Delete/方向/Home/End/PageUp/Down/Insert/F1–F12；冲突提示；「将快捷键发送到当前聚焦的终端」与「终端中按 Ctrl+W 关闭标签页」有专门开关；远程桌面的 macOS Command 映射另有开关。

---

## 9. 决策清单（默认结论 + 需负责人拍板项）

以下为本次"确认迁移方案和路线图"时采用的默认结论；如无异议即按此执行，如需调整请指出编号：

| # | 决策点 | 默认结论 | 影响 |
| --- | --- | --- | --- |
| 1 | 运行时与 UI 框架 | .NET 10 LTS + Avalonia UI（自绘终端/远程桌面）+ SkiaSharp/HarfBuzzSharp | 全项目 |
| 2 | 交付顺序 | 桌面三平台优先；浏览器版（N-01）放阶段 4 | 范围/排期 |
| 3 | 功能基线 | 以 `motty-feature-matrix.md` 117 项编号为验收基线；阶段 1=35、阶段 2=43、阶段 3=31、阶段 4=8 | 验收口径 |
| 4 | SSH 库路线 | 2026-12-24 spike 结论：首选 Tmds.Ssh 0.91.0（MIT，封装在 `Attoy.Protocols.Ssh` 后），SSH.NET 作为备选/PPK 解析辅助；暂不自研传输层 | 阶段 1 工期/风险 |
| 5 | RDP 路线 | 阶段 0 做 FreeRDP（Apache-2.0）ABI 嵌入 spike；可接受原生依赖则阶段 3 用 FreeRDP，否则移植 rdpcore/子集 | 阶段 3 RDP 范围/包体/许可 |
| 6 | 数据兼容 | Attoy 自有 SQLite schema + Motty 只读导入；`.attoybak` 自有格式；`.mottybak` 兼容看阶段 0 评估 | 迁移/同步/备份 |
| 7 | AI 核心提前 | I-01 Providers / Ask-Agent 放阶段 2（矩阵标记 P2，但产品价值高且依赖已有终端/SFTP/主机工具）；审批门 I-03 同步落地 | 阶段 2 范围 |
| 8 | 长尾边界 | 内置 X11 服务端、SPICE、ET、SSH 浏览器、本地代理、Web 版全部放阶段 4，不作为桌面发布前置 | 阶段 4 范围 |
| 9 | 同步范围 | 12 类分类、7 后端同一时间单活、恢复前保留 `before-restore`；Web 版经 relay `/sync` | 阶段 3 |
| 10 | MCP 边界 | 桌面 HTTP + `mcp-serve` + `mcp-bridge`；默认仅回环+token，非回环仅命名令牌；Web 版不做 HTTP MCP | 阶段 3 |
| 11 | 语言与平台 | UI 语言 en/zh-CN/zh-TW；三平台桌面；Linux 生物识别仅主密码；Linux 包不签名（与 Motty 一致） | 阶段 1-4 |
| 12 | 许可与合规 | 仅移植思想/协议/测试用例并在必要时保留 NOTICE；不复制 Motty 名称/logo 资源；依赖逐个审计 | 全项目 |
