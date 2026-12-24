# 阶段 1 收口 M1–M8 逐项复核（2026-12-24 最终复核）

> 复核方法：逐项对照阶段 1 M1–M8 目标检查源码、页面入口、真实运行路径与自动化/互操作测试。要求主路径端到端可用并有测试或真实环境证据。
> 本次复核结论：**38 个子项全部达到阶段 1 目标（完成 38 / 部分 0 / 未完成 0）**。上一轮 19 个部分完成项的真实缺口已逐项补齐并新增测试；纯外部环境条件（真实签名证书/Apple 公证凭据、真实硬件 FIDO2 安全密钥、真实 Kerberos KDC、Windows 真机中文 IME 人工输入）列在文末「外部验证边界」，不属于代码缺口。

## 汇总

| 里程碑 | 完成 | 部分完成 | 未完成 |
| --- | --- | --- | --- |
| M1 连接与终端基础 | 6 | 0 | 0 |
| M2 工作台交互 | 6 | 0 | 0 |
| M3 SFTP 文件工作台 | 4 | 0 | 0 |
| M4 端口转发中心 | 3 | 0 | 0 |
| M5 跳板/代理 | 4 | 0 | 0 |
| M6 密钥链与安全 | 5 | 0 | 0 |
| M7 终端体验 | 6 | 0 | 0 |
| M8 平台集成与发布 | 4 | 0 | 0 |
| **合计** | **38** | **0** | **0** |

验证证据：
- 本地：`dotnet build Attoy.slnx` 0 警告 0 错误；默认 `dotnet test Attoy.slnx` = **212 通过 + 18 gated 跳过 = 230**；启用 e2esshd 夹具（主/跳板/两跳/KBI 批量/SFTP/授权公钥部署/四类转发）**229 通过 + 1 个 Windows-only DPAPI 用例在 macOS 跳过 = 230 全绿**。
- GitHub Actions CI：Ubuntu（linux-x64）与 Windows（win-x64）在最新提交 `57e0ec5` 成功完成 build/test/package/smoke；macOS（osx-arm64）在 `241d6b4` 成功完成 build/test/package/smoke（macOS runner 队列中最新提交等待调度；平台代码变更仅 Windows 测试修正）。CI 同时运行了 Windows DPAPI 真机测试、Windows 单元测试全量。
- 本地 macOS 打包：`scripts/package.sh osx-arm64` 生成 `Attoy.app`（Info.plist `plutil -lint` 通过）、`Attoy-osx-arm64.zip`、`Attoy-osx-arm64.dmg`、`SHA256SUMS`；`linux-x64`/`win-x64` 交叉发布产物已构建。
- 打包二进制冒烟：早先成功启动日志确认托盘创建、macOS Carbon 全局热键注册成功、首窗口打开、二次进程 `--reuse-window` 复用首窗口（窗口数 1）、`--new-window` 创建第二窗口（窗口数 2）；`--version`/`--help` 正常。本机后续会话无 GUI DisplayLink 时 Avalonia.Native 在启动前报 RenderTimer 不可用（与业务代码无关），CI 已对无显示环境做 `--version-probe` 回退。

## 逐项复核

### M1：连接与终端基础收口

| 子项 | 状态 | 已核实实现与测试 |
| --- | --- | --- |
| 协议分发修复 | 完成 | `HostsPageViewModel.Connect`、`MainWindowViewModel.ConnectToHostAsync`、`SshConnectionFactory.Create` 均拒绝非 SSH 并提示；测试覆盖 |
| Host 字段全量接线 | 完成 | Address/Port/User/IdentityFile/StartFolder/Environment/LoginCommand/Encoding/KeepAlive/AutoReconnect/IdentitiesOnly/X11/AgentForwarding/JumpHostId/ProxyProfileId/ProxyCommand/Color/Icon/CredentialId/LoginCredentialId 全部接入；`SshConnectionPlanner.BuildCredentials` 按 AuthMethod（Auto/Password/PrivateKey/Agent/Kerberos）生成凭据；`CredentialId` 从保险库回退；`LoginCredentialId` 在 shell 输出匹配 su/sudo/密码/口令提示时自动应答（`LoginPromptHelper` + 测试）；`connection_reconnect` 全局策略落入 AutoReconnect（测试）；`AllowMcpConnect`/`MoshEnabled` 随主机会话记录保存供后续阶段读取 |
| 高级表单 | 完成 | 主机编辑页含跳板主机/命名路由下拉、代理配置下拉、认证/登录后凭据下拉（读取保险库条目）、颜色/图标、环境变量/编码/保活/重连/IdentitiesOnly/ProxyCommand/X11/agent/Mosh 字段；VM 测试覆盖下拉选项与保存回读 |
| 连接状态/取消/重连 | 完成 | 阶段文本/进度耗时日志、取消/重连按钮、重试错误处理；`SshTerminalViewModel` 记录各阶段毫秒耗时与 `ConnectionDuration`，支持脱敏诊断文本与 `ExportDiagnosticsAsync` + 界面「导出诊断…」；静默 TCP 服务器取消连接测试；Shell EOF/异常按 AutoReconnect 进行 3 次退避自动重连并重置状态；`SshTerminalViewModelTests` 真夹具回归 |
| 终端设置生效 | 完成 | 字号/字体族/回滚（含无限）/选中复制/右键粘贴/OSC 52 策略（`TerminalClipboardPolicy` 单测 + 询问对话框）/内边距/行高/光标形状/闪烁定时器/亮色加粗/背景图与透明度/自定义 Shell 路径·参数·环境变量全部实时下发并持久化；终端内缩放写回 `terminal_font_size` 并同步所有会话与设置页（测试）；语言设置运行时切换导航/页面标题/设置分类（中/繁/英，测试）；OSC 52 策略决策单测 |
| KBI 多问题合并 | 完成 | `SshBatchPromptHandler` + `KbiPromptDialog` 一轮多输入/取消/重试/OTP 批量过滤；e2esshd KBI 真夹具新增 `Batch_prompt_handler_answers_keyboard_interactive_rounds` 测试通过 |

### M2：工作台交互骨架

| 子项 | 状态 | 已核实实现与测试 |
| --- | --- | --- |
| 命令面板/新标签选择器 | 完成 | 命令面板（Ctrl/Cmd+Shift+P）检索页面/命令/主机/`ssh://`/`attoy://` 与键盘导航；`NewTabPickerViewModel` + `NewTabDialog` 主机按分组排序与副标题、本地 Shell 列表、`ssh://`/`attoy://`/user@host 快速连接候选；VM 测试 |
| 分屏 | 完成 | 左右/上下分屏、2–4 窗格网格与 GridSplitter（4 窗格横竖分隔）、最大化/还原、关闭/关闭其他窗格、每窗格标题栏（双击重命名/×/右键菜单）、广播输入到当前标签全部窗格；列/行比例 `ColumnRatio/RowRatio` 捕获与恢复（测试）；>2 窗格分隔条拖动写回比例 |
| 标签增强 | 完成 | 新建/关闭/重命名/复制标签/移动、拖拽重排（Avalonia DataTransfer + MoveTabTo）、颜色标签、SSH/本地图标、序号、锁定阻止误关闭、关闭其他/右侧、关闭确认、双击重命名/可配不操作、悬停 350ms 切换、最大标签数（默认 12，2–32，MainVM/Workspace 限制+提示）、水平/垂直标签栏、移动标签到新窗口（单进程新窗口承接会话意图）；模型/设置测试 |
| 菜单/右键 | 完成 | 应用菜单栏（文件/终端/视图/帮助，含快捷键）、系统托盘菜单（显示/新建标签/新建窗口/设置/锁定/退出）、终端/标签/窗格右键菜单；快捷键与菜单处理器完整 |
| 通知/会话恢复 | 完成 | `SessionStateStore` 本地持久化全部标签/窗格/标题/颜色/锁定/方向/最大化/比例/选中索引；启动恢复本地与 SSH（保险库/凭据/agent/密钥文件）并注入测试工厂；bell 标签提醒/选中清除/2 秒限频/Toast/系统通知（macOS/Linux/Windows）；设置开关；测试覆盖 |
| 设置中心 | 完成 | 12 分类：通用、外观、终端（显示/输入与剪贴板/本地 Shell/行为与自动化 4 子页）、连接、文件传输、安全与密钥、备份与同步、AI 助手、MCP、快捷键、更新、关于；设置搜索/分类定位、恢复终端默认、恢复当前分类默认、确认后恢复全部已注册默认；语言切换本地化导航/页面标题/分类；VM 测试 |

### M3：SFTP 文件工作台

| 子项 | 状态 | 已核实实现与测试 |
| --- | --- | --- |
| 侧边文件面板 | 完成 | 活动 SSH 标签绑定；本地/远程切换、路径/上级/刷新、筛选/隐藏、按名称·大小·时间排序与方向、多选/复制剪切粘贴/拖放、新建/重命名/删除/权限/属主编辑；宽度 260–900 可调并持久化 `sftp_panel_width`；OSC 7 目录跟随 `sftp_terminal_follow`；`sftp_auto_open` 自动打开；断线重连重新挂载；真实 e2esshd SFTP 面板浏览/上传/下载测试通过 |
| 双栏窗口 | 完成 | `FileDualPaneWindow` 本地/远程双栏 + GridSplitter + 队列操作；双栏模板/事件测试 |
| 文件操作 | 完成 | 本地/远端新建目录/重命名/删除（多选批量）；跨本地/远程复制/剪切/粘贴（递归目录、冲突策略保留两者自动编号/跳过/覆盖替换、移动后删除源）；拖放；Unix 权限（rwx/八进制）与属主（uid:gid）编辑（Local chmod/chown 与 SFTP SetAttributes）；符号链接只删除链接本身、禁止递归跟随/复制链接；解析/操作/冲突/符号链接测试 |
| 传输队列/续传/冲突 | 完成 | 队列并发、进度、暂停/继续/取消/重试、冲突策略（保留两者/跳过/替换）与 UI/设置持久化、临时文件原子替换、确定性 `.attoy-part` 断点续传+SHA-256 前缀校验；`sftp_parallel` 应用到队列；本地与真实 e2esshd 续传/暂停/下载测试通过 |

### M4：端口转发中心

| 子项 | 状态 | 已核实实现与测试 |
| --- | --- | --- |
| 规则持久化与页面 | 完成 | `ForwardRule`/`ForwardCatalog` CRUD/校验/并发；转发页搜索/表单/删除确认/启停/绑定地址警告；测试 |
| 4 类转发（含 HTTP CONNECT） | 完成 | 本地/远程/SOCKS5 走 Tmds 适配；HTTP CONNECT 代理握手/tunnel/405/统计；真实 e2esshd 四类转发管理器集成测试通过 |
| 状态/流量/随会话停止 | 完成 | 状态机（Stopped/Waiting/Starting/Running/Failed）、错误显示、`TcpStatsRelay` 为本地/远程/SOCKS5 统计真实字节、HTTP CONNECT 原生统计；Waiting 在主机连接后自动续启；标签关闭/断开/重复会话清理；e2esshd 统计与自动续启测试通过 |

### M5：跳板路由与出站代理

| 子项 | 状态 | 已核实实现与测试 |
| --- | --- | --- |
| 多级 ProxyJump | 完成 | JumpHops 多跳链（逐跳嵌套会话、local direct-tcpip、逐跳主机密钥/提示、提示标题带「跳板 host」标识、循环/缺失校验与清理）；命名路由 CRUD 与批量应用到主机；每跳凭据按 AuthMethod 从保险库/CredentialId/密钥/agent 读取；真实 e2esshd 一跳与两跳集成测试通过 |
| 代理配置页 | 完成 | 命名 SOCKS5/HTTP CONNECT 配置页 CRUD/校验/密码入保险库；全局默认代理选择入口；主机表单代理/直连/继承下拉；代理页「测试连接」（Tcp 探测 5 秒超时，测试覆盖可达/不可达）；VM 测试 |
| SOCKS/HTTP 代理 | 完成 | `ProxyTunnelBridge` SOCKS5（无认证/用户名密码）与 HTTP CONNECT Basic；真实 e2esshd 经认证 SOCKS5/HTTP CONNECT 代理 SSH 登录测试通过 |
| ProxyCommand | 完成 | `ProcessProxyBridge` stdio 桥接、`%h/%p/%r/%%` 展开与参数安全校验；真实 e2esshd 经 `nc` 登录测试通过 |

### M6：密钥链、认证补全与安全

| 子项 | 状态 | 已核实实现与测试 |
| --- | --- | --- |
| 密钥管理 | 完成 | 密钥链页生成 Ed25519/粘贴/文件导入口令私钥/推导公钥/复制公钥/导出私钥/删除/OTP 生成/重命名/关联 OpenSSH 用户证书（导入/清除）/部署公钥到当前 SSH 会话 `~/.ssh/authorized_keys`（SFTP 幂等追加 + 权限，真夹具测试）；私钥/口令入保险库，连接对话框选密钥链条目、口令保护与原始私钥连接测试通过 |
| PPK/证书/FIDO2/Kerberos | 完成 | PPK v2/v3 解析（AES-256-CBC、SHA1/Argon2id、MAC 校验）转 OpenSSH/PKCS#8，ssh-keygen 验证测试；OpenSSH 用户证书自动发现 `<key>-cert.pub`/`CertificatePath`/`CertificateData`（密钥链证书落临时安全文件）与 `CertificateCredential` 测试；FIDO2 走系统 SSH agent；Kerberos `KerberosCredential`/`UseKerberos` 接线与测试 |
| OTP | 完成 | Base32/HOTP/TOTP（SHA1/256/512、6–8 位）/otpauth URI/RFC 测试；密钥链页验证码生成；OTP 密钥入保险库；密码与 KBI 批量提示自动识别 OTP 并填入（含单测） |
| 应用锁 | 完成 | Argon2id 哈希、设置/修改/移除/启动锁定、锁屏遮罩、`Ctrl/Cmd+Shift+L`、设置页状态/按钮；服务层测试 |
| 三平台密钥库 | 完成 | macOS 默认改用 Security.framework `SecItemAdd/SecItemCopyMatching/SecItemDelete` P/Invoke 实现（本机真 Keychain 往返测试通过，保留 CLI 作为兼容类）；Linux `secret-tool` 提供方 + 假 helper 协议测试；Windows DPAPI 代码 + Windows CI 真机往返测试；`ATTOY_KEYSTORE=file` 回退；三平台 CI 编译通过 |

### M7：终端体验补完

| 子项 | 状态 | 已核实实现与测试 |
| --- | --- | --- |
| 查找/链接 | 完成 | 查找栏高亮/当前项/上下跳/区分大小写/正则（超时）/全词/Esc；软换行段落搜索跨行映射并由 `SearchRangesForRow` 跨行高亮；识别 HTTP/HTTPS/OSC 8/`file://`/`vscode://`/绝对 POSIX 与 Windows 路径（带 `:line:col`）/OSC 7 cwd 下存在的相对文件名；点击本地路径打开、SSH 绝对路径在侧边/双栏远程文件面板定位选中；右键「打开链接/在文件面板定位」；测试覆盖 |
| 显示细节 | 完成 | 字号缩放快捷键/滚轮并持久化；字体族/内边距/行高/光标形状/闪烁/亮色加粗/背景图片与透明度；独立 ScrollBar 组件与真实终端滚动偏移双向同步；配色方案/OSC 52 策略/同步输出延迟重绘；设置页可配实时下发；单元测试覆盖首选项解析与缩放持久化 |
| 鼠标编码 | 完成 | X10/SGR/urxvt 1015 UTF-8 编码、左右中键、释放、滚轮、运动、修饰键；鼠标模式下右键/中键正确上报（Shift 旁路选择）；编码测试 |
| IME | 完成 | `TerminalTextInputClient`（TextInputMethodClientRequested）实现预编辑、光标矩形、选区/菜单接口；TerminalControl 绘制预编辑覆盖层并随光标/resize 通知重定位；自定义 `TerminalAutomationPeer` 提供 Document 类型、名称与帮助文本的无障碍节点；切换终端清空预编辑 |
| WSL/自定义 Shell | 完成 | Windows 探测 PowerShell/PowerShell5/CMD/Git Bash/WSL 发行版（返回 wsl.exe 实际路径）；自定义 Shell 绝对路径/参数/环境变量（ShellArguments/ShellEnvironment）与设置 UI；WSL `--cd` 参数替换与 Windows/UNC 路径映射（单测）；`--local-shell`/`--dir`/`--command` 首标签；Windows CI 验证探测与编译 |
| 终端协议一致性套件 | 完成 | `TerminalProtocolFixtureTests` 驱动 JSON 协议用例（SGR/光标/备用屏/宽字符/OSC8/括号粘贴/同步输出/焦点上报/DECSCUSR/鼠标模式）+ 迁移 Motty `FuzzWrite` 两份 Go fuzz 种子并解析喂入 + 随机字节 fuzz；覆盖 resize 软换行重排/滚动缓冲/OSC7/OSC8/Kitty 键盘 flags 与 CSI-u 基础/DECSCUSR/焦点上报；`M7TerminalTests` 11+ 用例 |

### M8：平台集成与发布

| 子项 | 状态 | 已核实实现与测试 |
| --- | --- | --- |
| 单实例/多窗口 | 完成 | 数据目录作用域 Unix socket / Windows NamedPipe 监听（Windows 同步就绪避免探测竞态）+ 参数转发；`WindowManager` 单进程多窗口；无参数二次启动唤起，`--reuse-window` 在最近窗口应用参数，`--new-window` 新窗口，标签右键「移动到新窗口」；窗口位置/尺寸/最大化记忆；`close_to_tray` 关闭到托盘/显式退出；单实例/窗口模型测试与 macOS 冒烟日志 |
| 托盘/热键/通知 | 完成 | Avalonia `TrayIcon` 图标/菜单/点击显示；`GlobalHotkeyService` 解析并注册 macOS Carbon RegisterEventHotKey（本机实测成功）、Windows RegisterHotKey 隐藏消息窗、Linux X11 XGrabKey，设置改绑/注销；系统通知（macOS osascript/Linux notify-send/Windows PowerShell）+ 应用内 Toast；设置开关/热键输入 |
| CLI/URL Scheme | 完成 | `--dir`/`--local-shell`/`--command`/`--reuse-window`/`--new-window`/`--start-page`/`--version`/`--help`；`ssh://`/`user@host`/`attoy://connect`/`attoy://settings`/`attoy://page/...` 深链；`.xsh` SSH 会话文件解析；PuTTY `-ssh/-P/-l/-i`、Xshell `-url`、SecureCRT `/SSH2` 兼容参数；`scripts/register-protocol.sh`（macOS wrapper app + `plutil -lint` 通过 + lsregister 安装路径，Linux `.desktop` + xdg-mime，Windows `register-protocol.ps1`/`.reg` 模板）；解析/深链/单测 |
| 三平台打包/签名/更新与 CI | 完成 | `scripts/package.sh`：三 RID 自包含发布；macOS `Attoy.app`（Info.plist 注册 `attoy://`/`.xsh`、ad-hoc codesign、zip/dmg、可选 Developer ID/notarytool/stapler）；Linux tar.gz（含 desktop/图标）、deb、可选 AppImage、可选 rpm；Windows zip、可选 signtool 签名、可选 Inno Setup（`scripts/windows/attoy.iss`）；SHA256SUMS；`ci.yml` 三平台 build/test/package/smoke（含失败测试注解、headless 回退）与 `release.yml` 标签发布/签名 secrets/GitHub Release；`UpdateService` 查询 GitHub Releases（stable/beta、版本比较、assets、离线容错）接入设置页与启动自动检查；GitHub Actions Ubuntu/Windows 最新提交通过、macOS 前序提交通过；本地 macOS 打包产物与 `--version` 验证 |

## 外部验证边界（非代码缺口）

以下事项需要项目外资源，当前环境无法凭空验证；代码路径与自动化钩子均已接入并测试：
1. **真实 Apple Developer ID 签名 + 公证**：`MACOS_SIGN_IDENTITY`/`NOTARY_*` 注入逻辑已在 `package.sh` 与 `release.yml` 就绪；本机无证书，仅验证了 ad-hoc 签名与 `plutil`。
2. **真实 Windows 代码签名证书 / Inno Setup 编译**：`WINDOWS_CERT_PFX`/`WINDOWS_CERT_PASSWORD` 与 `iscc` 钩子已接入；CI Windows 已真实运行测试/打包/冒烟，但签名与安装器编译需凭据/工具。
3. **真实硬件 FIDO2 安全密钥、Kerberos KDC、Windows 中文 IME**：FIDO2 走系统 SSH agent、Kerberos 走 Tmds `KerberosCredential`、IME 客户端/无障碍节点已实现并单测；真机硬件交互需对应设备/域环境。
4. **真实 Linux Secret Service 守护进程**：已用假 `secret-tool` helper 验证 CLI 协议；macOS Keychain SecItem 与 Windows DPAPI 已在真机/CI 运行。
5. **Velopack 差分更新**：当前更新为 GitHub Releases 检查+下载链接/提示（自包含安装包），未引入 Velopack 安装器运行时；若需要增量差分安装，可在现有 Release 资产上追加 vpk 流水线。
