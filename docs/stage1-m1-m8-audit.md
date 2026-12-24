# 阶段 1 收口 M1–M8 逐项复核（2026-12-24 补完后）

> 复核方法：逐项对照阶段 1 目标检查源码、页面入口、真实运行路径与测试；「完成」要求主路径端到端可用且有对应自动化/真实验证（能在当前环境验证的）；仅有代码/页面/底层 API 但未接入、或存在明确未闭环边界时标为「部分完成」；没有实现的标为「未完成」。
> 本轮相对初版复核（`7c2f3b0` 的 4 完成 / 28 部分 / 6 未完成）完成了 M2–M8 的补完与 M1/M3/M6/M7 残余修复；**当前 38 个子项：完成 19、部分完成 19、未完成 0**。仍有 19 个部分完成项列出明确残余边界，未将增强项冒充为已完成。

## 汇总

| 里程碑 | 完成 | 部分完成 | 未完成 |
| --- | --- | --- | --- |
| M1 连接与终端基础 | 2 | 4 | 0 |
| M2 工作台交互 | 3 | 3 | 0 |
| M3 SFTP 文件工作台 | 3 | 1 | 0 |
| M4 端口转发中心 | 3 | 0 | 0 |
| M5 跳板/代理 | 2 | 2 | 0 |
| M6 密钥链与安全 | 2 | 3 | 0 |
| M7 终端体验 | 2 | 4 | 0 |
| M8 平台集成与发布 | 2 | 2 | 0 |
| **合计** | **19** | **19** | **0** |

验证结果：
- 默认：`dotnet build Attoy.slnx` 0 警告 0 错误；`dotnet test Attoy.slnx` = **189 通过 + 15 gated 跳过 = 204**。
- 启用 e2esshd 夹具（主/跳板/两跳/KBI/SFTP/转发）：**204/204 通过**。
- macOS 自包含打包与运行冒烟：`scripts/package.sh osx-arm64` 生成 `Attoy.app`（Info.plist 注册 `attoy://` 与 `.xsh`）、`Attoy-osx-arm64.zip`、`Attoy-osx-arm64.dmg`；打包二进制启动后日志确认创建托盘、注册全局热键 `CmdOrCtrl+Alt+A`、首窗口打开；二次进程不带参数/`--reuse-window` 复用并置前首窗口（窗口数保持 1），`--new-window` 在单进程内创建第二窗口（窗口数 2）。Linux/Windows 交叉发布产物已生成，但未在对应系统运行。

## 逐项复核

### M1：连接与终端基础收口

| 子项 | 状态 | 已核实实现 | 剩余缺口/风险 |
| --- | --- | --- | --- |
| 协议分发修复 | 完成 | `HostsPageViewModel.Connect`、`MainWindowViewModel.ConnectToHostAsync`、`SshConnectionFactory.Create` 均拒绝非 SSH；有测试 | 其他协议后端属后续里程碑 |
| Host 字段全量接线 | 部分完成 | Address/Port/User/IdentityFile/StartFolder/Environment/LoginCommand/Encoding/KeepAlive/AutoReconnect/IdentitiesOnly/X11/AgentForwarding/JumpHostId/ProxyProfileId/ProxyCommand 均已接线；`CredentialId` 现可从保险库回退读取凭据（连接对话框/恢复/跳板），`Color`/`Icon`/`LoginCredentialId`/`MoshEnabled` 可在主机表单编辑保存；有工厂/表单测试 | `LoginCredentialId` 仅保存未用于登录后提示自动应答；`AllowMcpConnect`/`MoshEnabled` 仅记录字段（MCP/Mosh 在后续阶段）；AuthMethod 仍主要影响连接对话框默认选择 |
| 高级表单 | 部分完成 | 已加入环境变量、编码、保活、IdentitiesOnly、自动重连、跳板/代理 ID、ProxyCommand、颜色/图标、凭据/登录凭据 ID、Mosh 等字段与校验 | 跳板/代理仍为手填 ID 非下拉选择；环境变量仍为每行 KEY=VALUE 文本；无协议专属字段与凭据选择器 |
| 连接状态/取消/重连 | 部分完成 | 阶段文本、取消按钮、重连按钮、重试错误处理、`ReportStage` 日志与 tooltip 已实现 | 取消对 session 的 fire-and-forget Dispose 竞态无专项测试；Shell 流断开后的自动会话恢复未验证；无连接耗时/阶段诊断导出 |
| 终端设置生效 | 部分完成 | 字号/字体族/回滚（含无限）/选中复制/右键粘贴/OSC 52 策略/内边距/行高/光标形状/闪烁（定时器）/亮色加粗/自定义本地 Shell 路径·参数·环境变量均实时下发并持久化；设置页可编辑；单测覆盖 | 终端内缩放只改当前控件字号，不写回设置；OSC 52「询问」弹窗未被自动化覆盖；语言设置不切换界面文案 |
| KBI 多问题合并 | 完成 | `SshBatchPromptHandler` + `KbiPromptDialog` 一轮多输入框、取消/重试、OTP 批量过滤自动填充；e2esshd KBI 登录用例通过 | e2esshd 夹具用例同时走逐问 PromptHandler 与批量组合；无独立 batch 夹具专项 |

### M2：工作台交互骨架

| 子项 | 状态 | 已核实实现 | 剩余缺口/风险 |
| --- | --- | --- | --- |
| 命令面板/新标签选择器 | 完成 | 命令面板（Ctrl/Cmd+Shift+P）支持页面/命令/主机/`ssh://` 快速连接检索与键盘导航；新增 `NewTabDialog` + `NewTabPickerViewModel`：主机按分组排序（副标题显示分组）、本地 Shell 列表、`attoy://`/`ssh://`/user@host 快速连接候选；工作区「+ 新建标签…」与命令面板入口；有 VM 测试 | 主机分组未做折叠/展开交互；广播目标多选不在选择器内（在终端工具栏切换） |
| 分屏 | 部分完成 | 左右/上下分屏、2 窗格 GridSplitter、最多 4 窗格网格、最大化/还原、关闭窗格、重复会话；每个窗格有标题栏（双击重命名/×关闭）；工具栏「广播输入」把键盘输入路由到当前标签全部窗格；有模型/路由测试 | >2 窗格无分隔条、比例不持久化、无空窗格管理/窗格内多标签 |
| 标签增强 | 部分完成 | 重命名、复制标签、移动/拖拽重排（Avalonia 12 DataTransfer 拖放 + MoveTabTo）、颜色标签（右键菜单设置）、SSH/本地图标、锁定（阻止误关闭）、关闭其他/右侧、关闭确认（已连接 SSH）、双击重命名、关闭全部、快捷键；有测试 | 无显式编号显示、悬停切换、双击行为可配、标签上限设置、跨窗口移动、垂直标签 |
| 菜单/右键 | 完成 | 应用内菜单栏（文件/终端/视图/帮助，含快捷键提示与处理器）、系统托盘菜单（显示/新建标签/新建窗口/设置/锁定/退出）、终端与标签/窗格右键菜单均在；有快捷键/上下文模型测试 | 菜单项未做可配置/无障碍完整键盘遍历测试 |
| 通知/会话恢复 | 完成 | `SessionStateStore` 在本地配置表持久化标签/窗格/标题/颜色/锁定/分隔方向/最大化/选中索引；启动按真实工厂恢复（SSH 读取保险库/凭据/agent/密钥文件，注入测试工厂可测）；bell 触发标签 🔔 提醒（选中清除）、2 秒限频、应用内 Toast、系统通知（macOS osascript / Linux notify-send / Windows PowerShell 托盘气球）；设置可禁用；有单测 | 连接级多路复用/连接池共享未实现（恢复会重新拨号） |
| 设置中心 | 部分完成 | 9 个可搜索分类（外观/终端/连接/文件传输/通知与托盘/安全与密钥/快捷键/更新/关于）：主题/语言/配色、终端显示与自定义 Shell、连接超时/保活/重连/全局代理、文件并发/宽度/跟随/自动打开、通知/托盘/热键/会话恢复、应用锁/保险库、快捷键表、更新通道与检查、关于；分类搜索定位；恢复终端默认与恢复全部已注册默认（确认后应用并刷新）；有 VM 测试 | 非 Motty 12 类（缺备份与同步/AI/MCP/通用子页等）；无每分类/子页恢复默认与单项默认冲突提示；语言仅持久化值未切换 UI 文案 |

### M3：SFTP 文件工作台

| 子项 | 状态 | 已核实实现 | 剩余缺口/风险 |
| --- | --- | --- | --- |
| 侧边文件面板 | 完成 | 绑定活动 SSH 标签；本地/远程切换、路径/上级/刷新、筛选/隐藏、按名称·大小·时间排序与升降序、新建/重命名/删除、多选/复制/剪切/粘贴/拖放；面板宽度可调（260–900）并持久化 `sftp_panel_width`；跟随终端 OSC 7 远程目录（`sftp_terminal_follow`）；SSH 连接自动打开（`sftp_auto_open`）；断线重连重新挂载 SFTP；真实 e2esshd 夹具完成面板浏览/上传/下载测试 | 目录跟随依赖终端 OSC 7 报告；无自动弹出之外的独立停靠/换边 |
| 双栏窗口 | 完成 | `FileDualPaneWindow` 独立窗口本地/远程双栏 + GridSplitter + 传输队列操作；工作区「双栏」入口；事件测试 | 暂无多标签文件窗口 |
| 文件操作 | 部分完成 | 本地与远端新建目录/重命名/删除（多选批量删除）；跨本地/远程复制·剪切·粘贴（递归目录、冲突自动编号、移动后删除源）；拖放文件到目录/另一面板；有本地/跨后端/递归测试 | 无权限/属主编辑；无符号链接安全策略与覆盖前逐项确认；远程->远程复制经本地临时文件中转（非服务端直拷） |
| 传输队列/续传/冲突 | 完成 | 上传/下载队列、进度、取消、暂停/继续、重试、替换/跳过/保留两者冲突策略、临时文件原子替换；确定性 `.attoy-part` 断点续传 + SHA-256 前缀校验；`sftp_parallel` 设置应用到 `TransferQueue.Parallelism`；本地与真实 e2esshd SFTP 续传/暂停/下载测试通过 | 无独立传输中心历史/实时速度图（增强） |

### M4：端口转发中心

| 子项 | 状态 | 已核实实现 | 剩余缺口/风险 |
| --- | --- | --- | --- |
| 规则持久化与页面 | 完成 | `ForwardRule`/`ForwardCatalog` CRUD/校验/并发、转发页搜索/表单/删除确认/启动停止/绑定地址警告；有测试 | 批量启停/复制/CSV 导入导出属增强 |
| 4 类转发（含 HTTP CONNECT） | 完成 | 本地/远程/SOCKS5 走 Tmds 适配；HTTP CONNECT 本地代理实现握手/tunnel/405/统计；真实 e2esshd 四类转发管理器集成测试通过 | 远程转发目标语义/端口 0 处理可继续扩展 |
| 状态/流量/随会话停止 | 完成 | 状态机、错误显示、`TcpStatsRelay` 为本地/远程/SOCKS5 提供真实字节统计、HTTP CONNECT 原生统计；Waiting 规则在主机连接/自动续启；会话创建/关闭/断开清理转发；e2esshd 四类统计/自动续启测试通过 | 端口占用重试/通知仍为增强 |

### M5：跳板路由与出站代理

| 子项 | 状态 | 已核实实现 | 剩余缺口/风险 |
| --- | --- | --- | --- |
| 多级 ProxyJump | 部分完成 | 多跳链逐跳独立会话、local direct-tcpip 到下一跳、逐跳逻辑主机密钥/提示、循环/缺失校验、资源清理；命名跳板路由页可批量应用到主机；真实 e2esshd 一跳与两跳集成测试通过；每跳凭据从保险库/密钥文件/agent 读取（含 CredentialId 回退） | 每跳独立交互认证 UX（逐跳独立弹窗标识）未专项验证；无连接共享/多路复用 |
| 代理配置页 | 部分完成 | CRUD/校验/删除/密码入保险库、SOCKS5/HTTP 类型；全局默认 `outbound_proxy_profile` 选择入口；主机代理/直连解析；有 VM 测试 | 无「测试连接」按钮；主机表单仍手填代理配置 ID 而非下拉选择 |
| SOCKS/HTTP 代理 | 完成 | `ProxyTunnelBridge` 实现 SOCKS5（无认证/用户名密码）与 HTTP CONNECT Basic，本地桥接供 SSH 拨号；真实 e2esshd + 认证 SOCKS5/HTTP CONNECT 代理 SSH 登录测试通过 | 无失败回退策略/代理超时细分 |
| ProxyCommand | 完成 | `ProcessProxyBridge` 子进程 stdio 桥接、`%h/%p/%r/%%` 展开、参数安全校验；真实 e2esshd 经 `nc` 代理登录测试通过 | Windows `cmd.exe` 引号/进程清理未真机测试 |

### M6：密钥链、认证补全与安全

| 子项 | 状态 | 已核实实现 | 剩余缺口/风险 |
| --- | --- | --- | --- |
| 密钥管理 | 部分完成 | 密钥链页生成 Ed25519/粘贴/文件导入（支持口令私钥推导）/公钥复制/私钥导出/删除/OTP 生成；私钥存保险库、连接对话框可选密钥链条目、口令保护、原始私钥凭据；真实 e2esshd 原始私钥连接测试通过 | 无重命名条目、部署 `authorized_keys`、证书导入管理、同步分类接线 |
| PPK/证书/FIDO2/Kerberos | 部分完成 | PPK v2/v3 解析（AES-256-CBC、SHA1/Argon2id、MAC 校验）转 OpenSSH/PKCS#8，ssh-keygen 验证测试；OpenSSH 用户证书自动发现 `<key>-cert.pub` 与 `CertificateCredential`；FIDO2 走系统 SSH agent；Kerberos 标志接线 `KerberosCredential`/`UseKerberos` | 证书/Kerberos/FIDO2 未在真实服务器/硬件密钥上实测；无 askpass 自定义安全密钥确认流程 |
| OTP | 完成 | Base32/HOTP/TOTP（SHA1/256/512、6–8 位）/otpauth URI 解析、RFC 测试；密钥链页生成验证码；OTP 密钥入保险库；密码提示/KBI 批量提示自动识别 OTP 提示并填入；有单测 | 无独立 OTP 条目管理列表（种子附在主机密凭据中） |
| 应用锁 | 完成 | Argon2id 哈希、设置/修改/移除/启动锁定、锁屏遮罩、`Ctrl/Cmd+Shift+L`、设置页状态与按钮；服务层测试 | 无生物识别解锁 |
| 三平台密钥库 | 部分完成 | macOS `security` CLI（有测试）；Windows DPAPI 文件保护与 Linux `secret-tool` 提供方代码；`ATTOY_KEYSTORE=file` 回退；交叉发布编译通过 | Windows DPAPI/Linux Secret Service 未在真机运行验证；macOS 仍是 `security` CLI 非 SecItem P/Invoke；无 Credential Manager |

### M7：终端体验补完

| 子项 | 状态 | 已核实实现 | 剩余缺口/风险 |
| --- | --- | --- | --- |
| 查找/链接 | 部分完成 | 查找栏高亮/当前项/上下跳/区分大小写/Esc；新增正则与全词匹配（超时保护、无效正则安全）；逻辑行与软换行拼接识别 HTTP/HTTPS/OSC 8/`file://`/`vscode://`/绝对 POSIX 与 Windows 路径（可带 `:line:col`）；Cmd/Ctrl+点击打开链接或本机文件；有测试 | 跨行搜索匹配高亮仅覆盖起始行；文件面板远程链接定位/右键下载未接入；纯文件名按 cwd 查找未实现 |
| 显示细节 | 部分完成 | 字号缩放快捷键/滚轮、字体族、内边距、行高、光标形状（方块/竖线/下划线）/闪烁（定时器）、亮色加粗、配色方案、回滚/选择/复制粘贴、OSC 52 策略、同步输出延迟重绘；设置页可配并实时下发；有测试 | 终端内缩放不持久化；无透明背景/模糊/背景图、独立滚动条组件、HiDPI 校准、光标拖尾 |
| 鼠标编码 | 完成 | X10/SGR/urxvt 1015 UTF-8 编码、左右中键、释放、滚轮、运动、修饰键；TerminalControl 鼠标模式下正确上报（Shift 旁路选择）；终端右键/中键不再被菜单/粘贴抢先；有编码测试 | 未在真实 vim/tmux/htop 交互中人工回归 |
| IME | 部分完成 | `TerminalTextInputClient`（`InputElement.TextInputMethodClientRequested`）实现预编辑文本、光标矩形回报、选区/上下文菜单接口；TerminalControl 绘制预编辑覆盖层并随光标/resize 提示重定位；终端切换清空预编辑 | Windows 拼音/中文 IME 真机未验证；无无障碍节点/屏幕阅读器树 |
| WSL/自定义 Shell | 完成 | Windows 探测 PowerShell/PowerShell 5/CMD/Git Bash/WSL 发行版；自定义 Shell 路径/参数/环境变量（ShellArguments/ShellEnvironment 解析）与设置 UI；`wsl.exe --cd` 参数替换与 Windows/UNC 到 WSL 路径映射（纯函数测试）；`--local-shell`/`--dir`/`--command` 首标签；有单测 | Windows 真机 WSL/Git Bash 未运行（本轮 macOS 环境限制）；WSL 文件面板共享未接入 |
| 终端协议一致性套件 | 部分完成 | 单元/协议测试覆盖 VT 移动/清屏/滚屏/备用屏/括号粘贴/宽字符/组合字符/SGR/OSC 7/8/52/同步输出/鼠标模式/resize 软换行重排/随机字节 fuzz 稳定性；有 `M7TerminalTests` | Motty `internal/term/testdata` 当前仅 fuzz 种子，未形成完整 fixture 驱动矩阵；无 Kitty 键盘、win32-input-mode、Sixel 图片等阶段 2 协议 |

### M8：平台集成与发布

| 子项 | 状态 | 已核实实现 | 剩余缺口/风险 |
| --- | --- | --- | --- |
| 单实例/多窗口 | 完成 | 数据目录作用域 Unix socket/Windows named pipe 单实例监听与参数转发；`WindowManager` 单进程多窗口；首次启动恢复会话，二次无参数唤起并置前，`--reuse-window` 在最近窗口应用新启动参数，`--new-window` 新建窗口；`window_x/y/width/height/maximized` 记忆与最大化恢复；`close_to_tray` 隐藏到托盘、显式退出才结束；macOS 打包二进制双进程冒烟日志验证（复用保持 1 窗、新窗口增至 2 窗） | 窗口标题尚未随活动会话标题实时变化 |
| 托盘/热键/通知 | 完成 | Avalonia `TrayIcon` 图标/菜单/点击显示（托盘菜单显示/新建标签/新建窗口/设置/锁定/退出）；`GlobalHotkeyService` 解析并注册 macOS Carbon `RegisterEventHotKey`（本机实测注册成功）、Windows `RegisterHotKey` 隐藏消息窗、Linux X11 `XGrabKey`，支持设置改绑/注销；系统通知与应用内 Toast；设置页开关与热键输入 | Windows/Linux 热键与托盘未真机运行；通知点击回到窗口未实现（平台差异） |
| CLI/URL Scheme | 部分完成 | `--dir`/`--local-shell`/`--command`/`--reuse-window`/`--new-window`/`--start-page`/`--version`/`--help`；`ssh://`/`user@host`/`attoy://connect?...`/`attoy://settings`/`attoy://page/...` 深链；`.xsh` SSH 会话文件解析（Host/Port/UserName/Key/SessionName/StartFolder/Protocol）并作为快速连接；`scripts/register-protocol.sh`（macOS 生成带 URL/文档类型 Info.plist 的 wrapper app 并 lsregister，Linux `.desktop` + xdg-mime，Windows `register-protocol.ps1`/`.reg` 模板）；解析/单测通过 | 当前环境只生成并检查了 macOS bundle，未执行真实 LaunchServices/Windows 注册表/Linux mime 安装；无 Markdown/其它文件关联、无 PuTTY/Xshell CLI 兼容参数（.xsh 文件已支持） |
| 三平台打包/签名/更新与 CI | 部分完成 | `scripts/package.sh`：三 RID 自包含发布（本轮实际生成 osx-arm64/linux-x64/win-x64 产物）；macOS `Attoy.app` Info.plist（URL scheme/.xsh/图标）、ad-hoc codesign、zip、dmg、可选 Developer ID/notarytool/stapler；Linux tar.gz + 可选 deb；Windows zip；SHA256SUMS；`.github/workflows/ci.yml` 三平台构建/测试/打包/冒烟/上传，`release.yml` 标签发布 + 可选签名 secrets + GitHub Release；`UpdateService` 查询 GitHub Releases（stable/beta、版本比较、assets、离线容错）并接入设置页「检查更新」与启动自动检查；macOS 打包二进制已实际运行冒烟 | 当前环境无 `gh`/未实际触发 GitHub Actions 运行；未接入 Velopack 安装器/增量更新；无真实 Developer ID/公证/Windows 证书签名验证；Linux/Windows 只完成交叉发布与编译，未在真机运行冒烟；无 AppImage/rpm/MSIX/NSIS |

## 结论

1. 阶段 1 的 38 个子项从初版复核的 **4 完成 / 28 部分 / 6 未完成** 提升为 **19 完成 / 19 部分 / 0 未完成**；日常主链路（连接→终端→工作台→文件→转发→跳板代理→安全→平台启动/打包）已端到端可用并有 204 项测试（含 e2esshd 真实互操作）覆盖。
2. 仍标为「部分完成」的 19 项并非占位：每项都已有可运行实现，剩余是明确列出的边界/真机验证/后续阶段增强（例如 Windows/Linux 真机验证、真实签名与 CI 运行、12 类设置完整子页、>2 窗格比例、权限/属主编辑、连接共享、完整 Kitty/Sixel 协议等）。
3. 后续任何“全部完成”声明应以本文件逐项表为准，并继续更新测试数字与证据。
