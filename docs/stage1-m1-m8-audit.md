# 阶段 1 收口 M1–M8 逐项复核（2026-12-24）

> 复核基线：`7c2f3b0`（master，M1–M8 提交全部推送）
> 复核方法：逐项对照本轮用户列出的里程碑目标检查源码、页面入口、运行路径与测试；「完成」要求主路径端到端可用且有对应测试/验证；仅有代码/页面/底层 API 但未接入或未验证的标为「部分完成」；没有实现的标为「未完成」。
> 结论：**M1–M8 并未全部完成**。38 个子项中：**完成 4 项、部分完成 28 项、未完成 6 项**。157 个测试全部通过不等于 Motty 功能对等；测试主要覆盖本轮新增的局部逻辑，大量 UI 路径、跨平台路径和真实互操作仍缺验证。

## 汇总

| 里程碑 | 完成 | 部分完成 | 未完成 |
| --- | --- | --- | --- |
| M1 连接与终端基础 | 2 | 4 | 0 |
| M2 工作台交互 | 0 | 6 | 0 |
| M3 SFTP 文件工作台 | 0 | 3 | 1 |
| M4 端口转发中心 | 1 | 2 | 0 |
| M5 跳板/代理 | 0 | 4 | 0 |
| M6 密钥链与安全 | 1 | 3 | 1 |
| M7 终端体验 | 0 | 4 | 2 |
| M8 平台集成与发布 | 0 | 2 | 2 |
| **合计** | **4** | **28** | **6** |

## 逐项复核

### M1：连接与终端基础收口

| 子项 | 状态 | 已核实实现 | 缺口/风险 |
| --- | --- | --- | --- |
| 协议分发修复 | 完成 | `HostsPageViewModel.Connect`、`MainWindowViewModel.ConnectToHostAsync` 与 `SshConnectionFactory.Create` 均拒绝非 SSH 协议；有测试 | 仅阻止误连，其他协议后端仍未实现（属后续里程碑） |
| Host 字段全量接线 | 部分完成 | Address/Port/User/IdentityFile/StartFolder/Environment/LoginCommand/Encoding/KeepAlive/AutoReconnect/IdentitiesOnly/X11/AgentForwarding/JumpHostId/ProxyProfileId/ProxyCommand 已接入 | `CredentialId`/`LoginCredentialId` 未使用；`AuthMethod` 只影响连接对话框预选 agent，不约束认证方式；`AllowMcpConnect`、`MoshEnabled`、`Color`、`Icon` 未接入行为；`StartFolder`/`LoginCommand` 为 Shell 就绪后直接写输入，无提示符/时序校验 |
| 高级表单 | 部分完成 | 已加入环境变量、编码、保活、IdentitiesOnly、自动重连、跳板/代理 ID、ProxyCommand 等字段与校验 | 缺少颜色/图标/凭据绑定/登录后凭据/OTP/Mosh/协议专属字段；跳板/代理是手填 ID 而非下拉选择；无环境变量结构化编辑 |
| 连接状态/取消/重连 | 部分完成 | 阶段文本、取消按钮、重连按钮、重试错误处理、`ReportStage` 日志与 tooltip 已实现 | `CancelConnect` 对 session 做 fire-and-forget Dispose，取消竞态未做专项测试；自动重连仅透传 Tmds 选项，Shell 流断开后的会话恢复未验证；无连接耗时/阶段诊断导出；重试对 KBI 弹窗/窗口关闭等 UI 关闭路径未覆盖 |
| 终端设置生效 | 部分完成 | 字号/字体/回滚（含无限）/选中复制/右键粘贴/OSC 52 策略实时下发到终端；设置页有对应控件与恢复默认；有单测 | `terminal_font_family` 无设置页输入；缩放（快捷键/滚轮）只改当前控件字号，不持久化且下次偏好刷新会覆盖；无设置项变更的全局订阅，靠事件手工同步；OSC 52「询问」弹窗未被自动化覆盖 |
| KBI 多问题合并 | 完成 | `SshBatchPromptHandler` + `KbiPromptDialog` 一轮多输入框、取消/重试路径实现 | 现有 e2esshd KBI 集成测试仍走旧的逐问 `PromptHandler`，未专门用夹具回归 batch 对话框路径 |

### M2：工作台交互骨架

| 子项 | 状态 | 已核实实现 | 缺口/风险 |
| --- | --- | --- | --- |
| 命令面板/新标签选择器 | 部分完成 | 命令面板（Ctrl/Cmd+Shift+P）支持页面/命令/主机/`ssh://` 快速连接检索与键盘导航，有测试 | **没有新标签选择器**（无主机分组折叠、本地 Shell 列表、协议 URL 候选）；只有「+ 本地终端」按钮；命令面板不能广播到多终端 |
| 分屏 | 部分完成 | 左右/上下分屏、2 窗格 GridSplitter、最多 4 窗格网格、最大化/还原、关闭窗格、重复会话；有工作区模型测试 | 无分屏广播输入；无窗格标题/右键菜单/窗格标签；无比例持久化；>2 窗格无分隔条；无空窗格管理；无全屏桌面交互 |
| 标签增强 | 部分完成 | 重命名、复制标签、左移/右移、右键菜单、关闭确认（已连接 SSH）、关闭全部、标签数量/顺序模型 | 无拖拽重排、颜色/图标/编号、双击行为、悬停切换、标签上限、跨窗口移动、关闭其他/右侧、锁定 |
| 菜单/右键 | 部分完成 | 终端右键菜单（复制/粘贴/全选/清除选区）、标签右键菜单、工具栏按钮 | 无应用菜单栏、文件/远程桌面/托盘菜单、菜单键盘导航/助记键；无 Shift+右键鼠标模式菜单 |
| 通知/会话恢复 | 部分完成 | 主窗口状态栏、终端页状态文本、SSH 连接失败文本 | **会话恢复完全未实现**（无 tab 意图持久化/启动恢复/连接复用）；通知仅有应用内状态栏，无系统通知/toast/标签输出提醒/响铃限频（`Bell` 事件也未接入 UI） |
| 设置中心 | 部分完成 | 外观/终端/应用锁/本地摘要卡片，终端恢复默认 | 无 12 类设置、无设置搜索/定位、无整页分类恢复默认、无快捷键/连接/文件/AI/MCP/更新/关于页；语言设置不生效 |

### M3：SFTP 文件工作台

| 子项 | 状态 | 已核实实现 | 缺口/风险 |
| --- | --- | --- | --- |
| 侧边文件面板 | 部分完成 | 活动 SSH 标签绑定、本地/远程切换、路径/上一级/刷新、目录排序、隐藏文件/搜索筛选、新建/重命名/删除、确认对话框；本地文件浏览器有测试 | 未测真实 e2esshd SFTP 文件面板路径；宽度固定 390 不可调/不记忆；无「跟随终端目录」、无自动弹出/面板开关设置、无多选、无按大小/时间排序；断线重连恢复未实现 |
| 双栏窗口 | 未完成 | 无 | **没有独立双栏文件窗口/多标签文件窗口**；侧边面板只能单栏切换本地或远程 |
| 文件操作 | 部分完成 | 新建目录/重命名/删除（单条）；新建目录/重命名/删除/递归删除本地与远端；路径校验 | 无多选/复制/剪切/粘贴/拖拽/框选；无权限/属主编辑、无递归新建文件、无覆盖确认策略、无符号链接安全策略；UI 操作未自动化 |
| 传输队列/原子替换/续传/冲突 | 部分完成 | 上传/下载队列、并行槽（默认 2、无 UI 调节）、进度、取消、重试、替换/跳过/保留两者、临时文件原子替换、本地队列单测 | **无断点续传/前缀校验/暂停**；无传输中心/历史/速度；无递归目录传输进度；远程替换失败时回退「删目标再改名」存在非原子窗口；新 SFTP 进度重载/原子上传未用 e2esshd 实测 |

### M4：端口转发中心

| 子项 | 状态 | 已核实实现 | 缺口/风险 |
| --- | --- | --- | --- |
| 规则持久化与页面 | 完成 | `ForwardRule`/`ForwardCatalog` 记录 CRUD/校验/并发、转发页搜索/表单/删除确认/启动停止/绑定地址警告；有测试 | 无批量启停/复制规则/CSV 导入导出（属增强）；规则无自动恢复 |
| 4 类转发（含 HTTP CONNECT） | 部分完成 | 本地/远程/SOCKS5 走 Tmds 适配（原 e2esshd 集成测试覆盖）；HTTP CONNECT 自实现本地代理（独立测试握手/tunnel/405/统计） | HTTP CONNECT 未通过真实 SSH 会话实测；所有 4 类未汇总做真实远端互操作回归；远程转发目标语义/端口 0 处理有限 |
| 状态/流量/随会话停止 | 部分完成 | 状态机（Stopped/Waiting/Starting/Running/Failed）、错误显示、HTTP CONNECT 真实流量统计、标签关闭/断开停止 | 本地/远程/SOCKS5 的流量统计始终为 0（`SshForwardHandle.Stats` 仅 HTTP 接入）；Waiting 状态在主机连接后不会自动续启；复制标签产生的 SSH 会话断开时未绑定 PropertyChanged 清理；无端口占用重试/通知 |

### M5：跳板路由与出站代理

| 子项 | 状态 | 已核实实现 | 缺口/风险 |
| --- | --- | --- | --- |
| 多级 ProxyJump | 部分完成 | `JumpHops` 多跳链（逐跳独立会话、local direct-tcpip 到下一跳、逐跳逻辑主机密钥/提示、循环/缺失校验、资源清理）；e2esshd 1 跳实时集成通过 | 2 跳及以上未做夹具/真实验证；命名路由只能手填 ID，无批量应用到主机/主机选择器；每跳独立交互认证未专门测试；无连接共享 |
| 代理配置页 | 部分完成 | `ProxyProfileCatalog`、密码入保险库、SOCKS5/HTTP 类型、代理页 CRUD/校验/删除；有 VM 测试 | 无「测试连接」；主机表单是手填 `proxy_...`/`direct` 而非下拉；共享设置 `outbound_proxy_profile` 无 UI 入口，只能写库/配置；无批量应用 |
| SOCKS/HTTP 代理 | 部分完成 | `ProxyTunnelBridge` 实现 SOCKS5（无认证/用户名密码）与 HTTP CONNECT（Basic），本地桥接供 SSH 拨号；假代理回环测试通过 | 未用真实 SSH 服务器经代理实测；无 live SOCKS5 服务端互操作；无代理失败回退策略/超时细节/中文域名验证 |
| ProxyCommand | 部分完成 | `ProcessProxyBridge` 子进程 stdio 桥接、`%h/%p/%r/%%` 展开、参数校验（前导 `-`/空白/控制字符）；`/bin/cat` echo 测试 | 未用真实 SSH 服务器验证；Windows `cmd.exe /c` 引号/进程清理未实机测试；无 SSH config 导入确认流程 |

### M6：密钥链、认证补全与安全

| 子项 | 状态 | 已核实实现 | 缺口/风险 |
| --- | --- | --- | --- |
| 密钥管理 | 部分完成 | 密钥链页、私钥入保险库、公钥记录、ssh-keygen 生成 Ed25519/推导公钥、粘贴/文件导入、复制公钥、导出私钥、删除；有页面测试（依赖 ssh-keygen） | 带口令私钥无法推导/导入（`ssh-keygen -y -P ""`）；**密钥链条目不能直接用于 SSH 连接**（连接对话框仍只接受私钥路径）；无编辑名称、证书、部署 authorized_keys；无同步分类接线 |
| PPK/证书/FIDO2/Kerberos | 未完成 | 无 | **全部未实现**：PPK v2/v3 解析、OpenSSH 用户证书、`sk-*` 安全密钥/askpass、Kerberos GSSAPI；仅保留 OpenSSH 私钥路径/密码/agent/KBI |
| OTP | 部分完成 | `Base32`、HOTP/TOTP（SHA1/256/512、6–8 位）、otpauth URI 解析、RFC 测试向量 | **未接入产品**：无 OTP 管理 UI、无主机绑定/种子录入、无连接提示自动应答、`HostCredentialSecret.OtpSecret` 字段未被任何流程使用 |
| 应用锁 | 完成 | Argon2id 哈希、锁定/解锁/修改/移除、启动锁定、锁屏遮罩、`Ctrl/Cmd+Shift+L`、设置页状态与按钮；服务层测试 | 无 Touch ID/Windows Hello；锁屏 UI 无自动化测试；锁屏期间后台连接/转发仍在运行（已提示）；无系统级多窗口同步 |
| 三平台密钥库 | 部分完成 | macOS Keychain CLI（已有测试）；新增 Windows DPAPI 文件保护与 Linux `secret-tool` 提供方代码；`ATTOY_KEYSTORE=file` 回退 | 仅 macOS 实测；Windows DPAPI / Linux Secret Service 未在真机编译运行测试；macOS 仍是 `security` CLI 子进程而非 SecItem P/Invoke；无凭据管理器（Credential Manager）实现 |

### M7：终端体验补完

| 子项 | 状态 | 已核实实现 | 缺口/风险 |
| --- | --- | --- | --- |
| 查找/链接 | 部分完成 | 查找栏（高亮/当前项高亮/上下跳转/区分大小写/Esc）、逻辑行搜索与测试；HTTP/HTTPS URL 识别、单元格命中、Cmd/Ctrl+点击启动系统浏览器；链接测试 | OSC 8 超链接未解析/未点击；文件路径/vscode 链接未识别；跨行 URL 未处理；搜索不支持正则/全词；零宽/组合字符匹配映射未验证 |
| 显示细节 | 部分完成 | 字体缩放快捷键/滚轮、滚动条隐藏、块光标、配色方案、回滚/选择/复制粘贴、内边距无；有配色/缩放逻辑 | 无字体族设置 UI、光标形状/闪烁/拖尾、内边距/行高/亮色加粗、透明背景/模糊/背景图、滚动条组件、HiDPI 校准；缩放不持久化 |
| 鼠标编码 | 部分完成 | X10/SGR press/release/wheel/motion 编码与 TerminalControl 鼠标模式上报（Shift 旁路本地选择）；编码测试 | 未实现 UTF-8/urxvt 鼠标编码与完整按键组合；右键/中键在鼠标模式下被菜单/粘贴逻辑优先拦截；未用真实 vim/tmux 交互验证 |
| IME | 未完成 | 仅有 Avalonia 默认 TextInput 文本到达；无自绘 IME 客户端 | **无预编辑、无候选窗口定位、无 Windows 拼音/中文 IME 测试、无无障碍节点** |
| WSL/自定义 Shell | 部分完成 | Windows 增加 Git Bash 路径探测与 `wsl.exe -l -q` 发行版探测；`--dir`/`--local-shell`/`--command` 可传入首标签 | 自定义 Shell（路径/参数/环境/默认 Shell 设置 UI）未实现；WSL 路径映射/`wslpath` 未实现；Windows 路径未真机验证；Unix 自定义 shell 参数仍固定 `-l` |
| 终端协议一致性套件 | 未完成 | 仅有零散的终端单元测试（emulator/selection/color/search/mouse/OSC52） | 未建立 Motty `internal/term/testdata`（当前仓库仅见 `fuzz` 目录）的 fixture 驱动测试框架；Kitty 键盘/DECSET 2026/OSC 8/Sixel/win32-input-mode/宽字符边界等没有系统一致性回归 |

### M8：平台集成与发布

| 子项 | 状态 | 已核实实现 | 缺口/风险 |
| --- | --- | --- | --- |
| 单实例/多窗口 | 未完成 | 无 | **无单实例唤起、无多窗口、无窗口位置/尺寸记忆、无关闭到托盘/退出策略**；`--reuse-window` 仅解析字段，无实际效果 |
| 托盘/热键/通知 | 未完成 | 无系统托盘/全局热键/系统通知 | 仅有应用内快捷键 `Ctrl/Cmd+Shift+L` 锁定应用；无托盘菜单/后台保活/通知点击回到窗口 |
| CLI/URL Scheme | 部分完成 | `AppLaunchOptions` 解析 `--dir/--local-shell/--command/--reuse-window/--start-page`、`ssh://` 与 `user@host` 快速连接；首会话应用目录/Shell/启动命令；有解析测试 | `--reuse-window` 无效果；无系统 URL scheme 注册/`.xsh`/Markdown/文件夹文件关联；无 PuTTY/Xshell/SecureCRT 命令行兼容；无单实例参数转发；Linux/Windows 命令行引号未实测 |
| 三平台打包/签名/更新与 CI | 部分完成 | `.github/workflows/ci.yml`（三平台矩阵 build/test）、`scripts/package.sh` 自包含发布、`docs/packaging.md` | **CI 尚未实际运行验证**；无 dmg/MSIX/NSIS/deb/rpm/AppImage 安装器、无签名/公证、无 Velopack 自动更新、无三平台真机冒烟；打包脚本未在本次环境执行验证；无发布签名凭据注入流程 |

## 关键结论与建议

1. **不能宣称 M1–M8 完成**：4/38 子项严格完成，28 项部分完成，6 项未完成；阶段 1 的 P0 主路径已经可用，但仍有多处「有页面无端到端」「有 API 无产品流程」「有代码无真实验证」。
2. **最高优先级修补**：
   - M3 双栏文件窗口 + 续传/前缀校验 + e2esshd SFTP 面板集成测试；
   - M4 本地/远程/SOCKS 流量统计/等待自动续启/会话生命周期补全；
   - M5 2+ 跳跳板与代理/ProxyCommand 真实 SSH 互操作测试、主机表单下拉化、全局代理 UI；
   - M6 密钥链对接连接认证、OTP 自动填入、PPK/证书/FIDO2/Kerberos、真机三平台密钥库；
   - M7 IME 客户端与候选窗口、终端协议一致性套件、OSC 8 链接、鼠标模式右键/中键；
   - M8 单实例/多窗口、托盘/通知、URL scheme 注册、实际 CI 与安装包/签名/自动更新；
   - M2 新标签选择器、会话恢复、通知体系、设置中心分类/搜索。
3. 在以上完成前，路线图状态应以本文件为准：`docs/attoy-status-and-roadmap.md` 的第 6 节是「交付记录」，本文件是「严格复核」。
