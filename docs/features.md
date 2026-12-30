# Attoy 当前功能清单

> 快照日期：2026-12-30。只列当前代码已实现的能力与明确未实现边界；2026-12-30 批次 13 深度审计修正了夸大的 S4 状态（详见 `docs/roadmap.md` 批次 13），本轮未改运行时代码。

## 1. 主机、连接与协议

### 已实现
- **主机管理**：列表/搜索/新建/编辑/删除/批量删除/批量移动分组；分组、标签、备注、颜色/图标、协议/端口/用户/认证方式/文件协议（Auto/SFTP/SCP）、私钥路径、起始目录、登录后命令、登录步骤（多行 `expect => send`）、环境变量、保活/重连、编码、跳板/代理/ProxyCommand、X11/agent 转发标志、MCP 连接权限、Mosh 标志、凭据引用。
- **校验与存储**：`HostValidator` 校验长度/控制字符/端口/环境变量/登录步骤等；稳定 `host_` ID（协议|地址|端口|用户派生）；乐观并发更新；`HostCatalog` 持久化到 `config.db`。
- **SSH 连接**（当前唯一远程连接后端）：
  - Tmds.Ssh 0.91.0；密码/加密私钥/SSH agent/Kerberos GSSAPI 标志/多问题 keyboard-interactive/PPK v2/v3/用户证书自动发现/FIDO2（系统 agent）。
  - 主机密钥验证（未知/变更/撤销；拒绝/仅本次/信任并保存），`known_hosts` OpenSSH 格式读写；`accept-new` 仅自动信任新主机。
  - 连接阶段日志/耗时、取消、超时、保活、自动重连（off/on/ask）。
  - 多级 ProxyJump 跳板链（逐跳认证/主机密钥/循环检测）；命名 SOCKS5 / HTTP CONNECT 代理配置；全局默认代理；`ProxyCommand` 子进程桥接；HTTP CONNECT 响应与 SSH banner 同包保留。
  - 登录后多步自动应答：最多 32 步；顺序匹配、大小写不敏感、ANSI 剥离、8192 滚动缓冲、`{password}` 使用登录后凭据（缺失时跳过并报告）；无登录步骤时保留单次密码提示自动应答；诊断仅记录步骤数量。
  - 四类转发：本地、远程、SOCKS5、HTTP CONNECT；规则 CRUD、状态机、真实字节统计、随连接自动续启 Waiting 规则与清理。
- **本地终端**：Porta.Pty（macOS/Linux PTY、Windows ConPTY）本地 Shell；自定义 Shell 路径/参数/环境变量；本地 Bash/Zsh 私有 Shell 集成（OSC 133/OSC 7、私有 rc/ZDOTDIR、bash<4.4 DEBUG trap 回退）与本地 PowerShell 提示符/目录集成。
- **导入主机**：导入解析器 17 个：OpenSSH config、PuTTY、Xshell（含 `.xts` ZIP）、MobaXterm、WinSCP、WindTerm、Electerm、Tabby、Excel、SecureCRT、FinalShell、Xterminal、XPipe、UniTerm、Netcatty、Remote Desktop Manager、mRemoteNG；SSH Config 托管区块双向同步（备份/去重/大写 Host 区块）；Excel 主机目录导出。WindTerm 主密码解锁（PBKDF2-HMAC-SHA3-512 + AES-CBC，纯托管 SHA3-512 实现，兼容无主密码空密钥）、UniTerm `.utm` 加密字段解锁（PBKDF2-HMAC-SHA256 + AES-256-GCM，解密并校验 key/totp 后仅保留登录密码）与 Netcatty CSV 导出解析；所有明文/解锁密码仅在用户确认且保险库已解锁时写入保险库（主机仅存凭据引用），否则只导入主机并丢弃密码；导入警告不包含密码。**当前边界**：导入界面无导入器选择器，仅按文件名/内容自动识别；`DetectImporter` 未覆盖 SecureCRT/FinalShell/Xterminal/XPipe/RDM/mRemoteNG（XML 落入 OpenSSH、YML 落入 Tabby、通用 JSON 落入 Electerm），这 6 类新导入器当前无法从 UI 触发；UniTerm 解锁对话框文案仍写 WindTerm；无旧编码回退；解析器测试为合成样本/直接按 id 调用。
- **其他协议**：`HostProtocol` 枚举含 Telnet/串口/ADB/Mosh/ET/FTP/RDP/VNC/SPICE，但**没有对应连接后端**；尝试连接会提示「协议 ... 的连接后端尚未接入，目前仅支持 SSH」。没有 Mosh/ET/FTP/ADB/X11/SSH 浏览器/本地代理隧道/远程桌面实现。RDP 仅有 `docs/adr/ADR-007-rdp-spike.md` 与 `spikes/rdp-poc/` 的真实 FreeRDP 3.35 TLS+NLA+位图/输入本机 PoC，尚未接入 Attoy 运行时。

## 2. 终端与工作区

### 已实现
- **终端引擎**：UTF-8 流式解码；SGR 16/256/真彩与粗体/斜体/下划线/反显等属性；光标移动；清屏/清行；插入/删除行列；滚动区域；备用屏；自动换行与 resize 软换行重排；宽字符/组合字符；括号粘贴；应用光标键；鼠标 X10/SGR/urxvt；焦点上报；DECSCUSR；同步输出延迟；Kitty 键盘基础/CSI-u；OSC 0/2/7/8/52 策略；DA1/DSR；可配置回滚（默认 5000，档位 1000/5000/10000/50000/100000，另可开启无限回滚）。终端回滚有界裁剪。
- **渲染与交互**：Avalonia 自绘 `TerminalControl` 网格；鼠标拖选/双击选词/跨回滚选择/宽字符整体复制/行尾空白裁剪；选择高亮；输入自动回底；复制/粘贴快捷键；多行或含控制字符粘贴审查对话框（可编辑后确认）；右键菜单（含所属命令块折叠/复制命令与输出）；滚轮回看与 Shift+PageUp/Down；终端查找高亮（大小写/整词/正则/跨行）；OSC 8/HTTP/文件路径/`vscode://`/本地与远程相对链接及文件面板定位；自动识别链接可关闭（关闭后仅 OSC 8 链接有效）；字号缩放；11 套内置配色（深/浅外观分别选择）；字体族/字号/内边距/行高/光标形状与闪烁/亮色加粗/背景图与透明度/滚动条设置；连字字体特性（`liga`/`calt`，默认开）、光标拖尾（off/fast/smooth）、预测式 SSH 回显（本地先显示输入，收到远端输出清除）、win32-input-mode、主机编码 `ShellEncoding`（UTF-8/GBK/Shift_JIS 等经 CodePages 编解码）；基础无障碍节点与输入法客户端预编辑/候选位置。
- **标签与工作区**：多标签、新标签选择器、命令面板、标签重命名/颜色/图标/锁定/关闭其他/关闭右侧/拖拽重排/跨窗口移动、最大化窗格、左右/上下分屏、广播输入与广播目标选择、垂直标签栏（同连接目标分组仅显示不合并、自动收起为 36px 并在悬停时展开/折叠、有效宽度不挤压终端）、最大标签数、悬停切换、双击行为、会话状态保存与启动恢复（本地+SSH，支持草稿临时打开）、退出关闭确认、bell 标签提醒/2 秒限频/Toast/系统通知、后台状态圆点；工具栏停靠（8 区域左/右/上/下、拖拽、右键移动/隐藏/恢复/重置、图标字号、终端工具栏左右位置偏好、共享设置持久化与恢复默认）；通用侧边面板（主机/文件/AI/监控/笔记占位/传输中心/会话日志）真实内容承载、左/右侧停靠、宽度调整、独立窗口与回收、跨窗口 Store 变化重载；工作区缺失主机确认（继续/取消、移除缺失条目或保留并跳过，移除时更新模板）。
- **工作区模板**：`Grid/SingleColumn/MainRight/MainBottom/Tabs` 五种真实分屏布局；保存当前布局为模板、打开模板按布局创建会话、拖拽/上移下移排序、随会话恢复。
- **Shell 生产力**：
  - 本地与 SSH Bash/Zsh Shell 集成、本地 PowerShell 提示符/目录集成、SSH PowerShell 探测/回退、WSL 路径映射；RememberedDirectoryStore 与 ShellPromptIdleValidator 仅存在于服务/测试，运行时未接线；本地 Shell 列表无图标；
  - 命令块面板（基于 OSC 133 的命令捕获、折叠/展开、状态、逐块复制）与终端行内命令块（交替底色、行内折叠保留命令行并显示折叠行数徽标、右键复制命令/输出/折叠展开；无 OSC 133 时以本地输入提交与后续输出生成 fallback 命令块但仅入侧栏；备用屏不生成）；回滚裁剪未平移行内块范围、`ClearCommandBlocks` 未清引擎范围；退出码与侧栏一致；
  - 高亮规则（10 条内置 + 自定义正则/颜色/优先级，支持 JSON/旧管道文本导入导出）；当前无拖拽排序/颜色选择器/内置规则开关 UI（`highlight_disabled_builtins` 无写入入口）；
  - 输出触发器（动作枚举/捕获组/冷却/每会话一次/主机分组范围/延迟/StopProcessing 等）；当前 HighlightText/HighlightLine 仅弹 Toast，`VaultParameter` 无消费，`Instant` 无独立语义，HostId/HostGroup/DelayMs 无 UI 编辑；
  - 快捷命令（变量模板、分组、导入导出、多目标经广播目标/排序/快捷键字段；后台执行仅弹一次 Toast，无完成/失败检测，快捷键修改需重启生效）；
  - 输出日志手动开始/停止与轮转；新终端自动输出日志（敏感登录终端永不自动记录），可配置目录（相对路径相对数据目录）、行首时间戳、单文件轮转 MB 与保留轮转文件数；会话日志 SQLite（可选输入采集；类型/状态筛选、搜索、JSON/CSV 导出（可选输入时间线）、保留天数自动清理（0 不清理，默认 5000 条上限）、输入/关闭原因经 `SessionLogRedactor` 脱敏、SSH 正常退出/异常断开与本地退出原因细分）；`.cast` 录制/回放与 `.mottyrec` 解码/拖放文件到终端回放/64 MiB 上限；命令历史上限 5000 与内置命令库补全（SSH 终端行内建议仅渲染灰字无接受按键，独立补全窗口可发送后缀；在线 HTTPS 命令库镜像更新与本地缓存、失败原因状态提示）；
  - 输入兼容性检测对话框；密码提示自动填充候选/审批；身份与自动填充规则；纯本地终端模式；DECSCUSR 仅引擎解析未用于光标渲染；
- **命令/菜单/快捷键**：命令注册表、可自定义快捷键、应用菜单栏、侧栏显隐与排序、Toast 位置六种、深浅/跟随系统主题、语言选择（简体中文/繁體中文/English）。

### 未实现 / 边界
- 真实/脚本化 Windows PowerShell/Git Bash/WSL 验证清单未落地（仅人工声明）；SSH PowerShell 仅提供脚本化集成启动与回退。
- 内联图片（Kitty/iTerm2/SIXEL）目前仅基础解码与上限：无 Sixel 广告开关/每主机覆盖、无缩放（Kitty rgb/rgba 不渲染只显示占位符）、Kitty 删除无 id 匹配、图片 Row 不随回滚裁剪清理/平移；无协议 fixture/内存测试。
- ZMODEM/TRZSZ/XMODEM/YMODEM 流传输未实现；Kitty 键盘扩展/fuzz 语料未完整扩展；终端字符集选择仍依赖主机 `Encoding` 字段与内置 CodePages，未做实时切换 UI；完整无障碍（Automation 全角色/高对比/缩放/键盘导航）留 S8。
- `.mottyrec` 仅支持解码/回放，不写入 `.mottyrec`（录制写 `.cast`）；命令历史分页与在线命令库命令的模型选择未做。
- 工具栏拖拽失败仅静默结束（布局保存错误在 controller `LastError`），未做显式恢复提示；终端工具栏“左右位置”目前仅持久化偏好，未改变终端内部控件布局；高亮优先级拖拽/颜色选择器/旧格式兼容与触发器更细动作仍按 S4 边界保留。
- 侧边面板“笔记”仍为占位；AI 面板/传输中心已可真实承载但独立窗口内回收通过按钮完成（无拖拽手势/关闭确认）；工具栏停靠仅终端工作区（窗口/SFTP 工具栏未纳入），终端工具栏左右位置仅偏好；`PinyinSearch` 仅硬编码约 100 字，设置搜索只显示“已定位”不滚动聚焦、单项恢复无 UI、管理面板/更新日志缺失；`startup_hosts`/`show_terminal_rtt`/`window_title_follow_session` 无设置页 UI；系统通知不可点击聚焦（仅应用内 Toast）；`RememberedDirectory`/`ShellPromptIdleValidator` 未接线；高亮内置开关/触发器高亮/保险库参数/Instant/主机范围等未闭环。

## 3. 安全与凭据

### 已实现
- **保险库**：`vault.json` AES-256-GCM（随机 256 位数据密钥）；Argon2id 主密码包裹/解锁/修改/移除；原子写入权限 0600；系统密钥库：macOS SecItem（直接 Security.framework P/Invoke）、Windows DPAPI（CryptProtectData）、Linux `secret-tool`、文件回退；`ATTOY_KEYSTORE=file` 可强制文件密钥库。
- **应用锁**：独立 Argon2id 校验、锁屏遮罩、`Ctrl/Cmd+Shift+L`。
- **密钥链页**：Ed25519 生成、口令私钥导入（OpenSSH/PPK v2/v3）、导出、复制、重命名、证书查看、显示私钥、OTP 生成、部署 `authorized_keys`、连接时选择密钥链凭据。
- **OTP 与身份**：TOTP/HOTP 生成与连接提示自动填入；身份管理（名称/用户名/密码入保险库）；自动填充规则（提示/正则/范围/优先级/免确认/每会话首次确认）；密码提示候选列表。
- **known_hosts 与主机密钥**：解析/匹配/写入（普通/通配/否定/哈希/`@revoked`/`@cert-authority` 行保留）、已知主机页搜索/精确删除、`accept-new`。
- **隐私/诊断**：应用日志轮转与脱敏（私钥块、URL 凭据、password/token/secret 赋值、Bearer）；崩溃日志；脱敏诊断包导出；会话日志输入开关；本地会话日志/命令历史/传输记录清理入口。
- **登录后自动化**：主配置登录步骤 UI 与 `Host.LoginSteps`（见上节）；密码仅存保险库/内存，诊断不泄露。

### 未实现 / 边界
- 不执行 `@cert-authority` 证书实际校验；无证书 retrust UI/主机密钥算法选择器；known_hosts 导入/同步类别、SSH config StrictHostKeyChecking 映射未实现；无自定义 agent socket、默认密钥自动发现策略、agent 转发实际通道。
- 登录步骤不支持等待时长/条件分支/OTP 生成/正则；未与一次性 OTP/自动填充规则联动。
- 无 Touch ID/Windows Hello；应用锁不覆盖所有独立窗口场景；隐私掩码开关（`privacy_mask`）与掩码函数存在，但 `HostListItem` 构造未传入 `privacyMask` 且设置切换不刷新，UI 实际不生效（待修复）；诊断包无导出前敏感项审核 UI；最近错误仅在设置页显示最近 10 条文本；日志保留期只在启动时清理，无手动清理应用日志入口；保险库高级条目管理与自动填充规则导入导出等长尾功能未完整实现。
- `@cert-authority`、FIDO2 真机、Kerberos KDC、Windows 真机 IME 等外部验证未在仓库内完成。

## 4. 文件工作台与传输

### 已实现
- **面板与浏览器**：侧边本地/远程文件面板；独立双栏多标签窗口（共用传输队列、活动传输关闭确认、复制标签重挂载等）；前进/后退历史；路径输入与面包屑切换；懒加载目录树（仅目录、双击跳转）；筛选/隐藏文件/排序（名称/大小/时间，升降序）；大目录虚拟滚动；错误详情复制；递归子目录查找（20 万项/32 层/5000 匹配上限）；位置书签（内置位置 + 自定义本地/远程配对，本地/记录化存储、云同步/加密备份、旧数据迁移）；按主机过滤；跟随终端目录/面板跟随终端。
- **文件操作**：新建文件/目录；重命名冲突确认与覆盖（本地/SFTP/SCP 一致；目录目标/目录覆盖拒绝；直接后端空操作规则）；普通删除首错即停；强制删除（逐项继续、忽略已不存在、失败项保留选中并列出路径/原因）；复制/剪切/粘贴/拖放与冲突策略（KeepBoth/Skip/Replace）；不可复制/移动符号链接保护；跨本地/远程复制（经由本地中转）；权限修改（Unix 本地/SFTP）；属主修改（SFTP）；属性窗口与递归文件夹大小；跨平台文件名校验（空名/`.`/`..`/控制字符/非法字符 `< > : " / \ | ? *`/末尾空格点/Windows 保留名/255 字符）；本机文件管理器系统显示（Finder `open -R`/Explorer `/select,`/Linux `xdg-open`）；本地文件/目录拖出到系统文件管理器（DataTransfer 文件项；远程条目需先另存/下载）。
- **压缩/解压**：本地与服务器端 tar.gz/zip；压缩包内条目校验/zip-slip 与符号链接防护；缺远端 tar/gzip/zip 工具时报错不自动安装；解压到新目录并校验目标不存在。
- **传输队列**：上传/下载并发槽（1–4）；进度/速度/ETA/已传字节/百分比；暂停/继续/取消/重试；原子 `.attoy-part` 临时文件与 SHA-256 前缀校验续传（SFTP/本地；SCP 显式不支持续传）；文件夹递归扫描/传输（最多 100,000 文件、128 层、跳过符号链接、聚合进度）；tar.gz 文件夹压缩上传与远端解压，缺 tar/gzip 自动逐文件回退；传输历史本地保存（最多 500 条、独立历史页、搜索/状态筛选、定位本地/远程、移除/清空、CSV/JSON 当前视图导出、失败项单条与批量重试）；失败 Toast/系统通知；修改时间保留设置（默认开；本地/SFTP 读写，SCP 跳过；失败不使传输失败，状态追加提示）；保留/自动归档下载目录（按服务器地址/日期）；固定下载目录；单个远程文件「另存为」并强制覆盖确认后替换；任务级冲突策略覆盖。
- **sudo 提权（受限）**：文件面板输入 sudo 密码（掩码对话框，仅内存、不落盘/日志/配置）后切换远程后端；固定命令列目录/读取下载/创建目录/新建空文件/删除（拒绝根目录）/重命名（冲突/覆盖校验）；横幅与退出提权恢复原 SFTP/SCP；密码校验失败/无目录权限即提示失败。

### 未实现 / 边界
- 远程文件直接拖出（当前仅本地路径可拖出）；活动传输队列跨重启恢复；容器内文件；压缩包精细进度/压缩包覆盖合并策略；**sudo 模式不支持上传文件内容、压缩/解压、权限/属主修改、续传、修改时间保留、归档**，仅适配标准 Unix `sudo -S` 与 POSIX 工具，未做真实 sudo 端到端测试（fixture 无 sudo）。
- 容器/Docker/Podman/containerd/CRI-O 文件与终端不实现；FTP/ADB 文件面板不实现；反向目录同步/Remembered Directory/WSL 文件映射不完整；框选（marquee）多选未实现；「另存为」仅单文件，不支持文件夹/多选批量。
- 文件面板双栏子标签锁定/关闭其他/右侧/拖到对侧目录/状态恢复等长尾未全部实现；SCP 后端不支持续传与属主修改；sudo 上传/权限残项见上。

## 5. 内置编辑器

### 已实现
- **工作区与模型**：`EditorWorkspaceWindow` 多标签模型化编辑窗口（每个 `FileBrowserView` 复用）；多选文本批量打开、重复文件聚焦已打开标签、脏标签标题 `文件名 *`/窗口摘要、关闭脏标签确认、关闭释放外部编辑监视；本地/远程后端加载保存；文件预览上限默认 20 MB，可在设置→文件传输调整为 0–10240 MB（0 不限制，对之后打开的文件生效）；二进制/超大只读提示；本地保存保留 Unix 文件权限；保存前哈希冲突检测与强制覆盖；15 种编码检测/手动重解码/严格往返校验/BOM 与换行风格保留；加载后检测文件缩进风格（Tab 或 1–8 空格，默认 4 空格）并用于 Tab/Shift+Tab 与自动缩进文本（状态栏显示 Tab / N 空格）；本地编辑符号链接时写入链接目标并保留链接本身与目标文件权限；保存失败时保留草稿并暴露 `CanRetrySave`/`SaveRecoveryHint` 与「重试保存」按钮（远程断线可恢复后重试），只读/断线/失效状态清晰提示。
- **编辑**：查找替换（大小写/整词/正则/正则捕获替换/全部替换/匹配数、替换前预览）；行复制/删除/上移/下移/按扩展名切换 `//`、`#`、`--` 注释；跳转行；自动换行；Tab/Shift+Tab 缩进；括号/引号成对输入、跳过自动补全闭合符、退格删除空配对、Enter 自动缩进（括号内拆行、JSON 冒号缩进）；状态栏行列/选区/括号匹配（嵌套、字符串与注释跳过、未匹配提示）；行号槽与当前行高亮（关闭自动换行时显示，虚拟化可见行）；代码折叠支持花括号、region、块注释、YAML/TOML 缩进折叠，折叠 gutter 显示 ▾/▸ 且可逐行点击（折叠时只读占位保留）；工具栏折叠/全部折叠/展开全部；JSON 完整格式化；XML 完整格式化（2 空格缩进，保留注释/命名空间前缀/属性引号/实体拼写/CDATA/空行/混合内容与 `xml:space="preserve"`，声明中的非 UTF-8 编码原样保留）；C/C#/JS/TS/Go/Rust/Kotlin/Swift/CSS 等花括号语言缩进格式化；TOML/YAML/CSS/SQL 格式化（SQL 引号/块注释/括号校验、关键字大写、SELECT/FROM/WHERE/JOIN/GROUP BY/ORDER BY 等换行、AND/OR 缩进续行、字符串不破坏）；Ctrl/Cmd+Shift+F 格式化快捷键；冲突标记（`<<<<<<< / ======= / >>>>>>>`）检测与工具栏「左/右/双」合并按钮（保留左侧/右侧/双方并支持撤销脏状态）。
- **预览与外部编辑**：编辑器支持语言检测/手选、语法高亮叠加层与大文件降级、YAML/TOML/CSS/SQL 格式化、注释/region/缩进折叠；与磁盘 Myers 行级 diff（512 KiB/20000 行上限、虚拟化差异窗口）；外部编辑器（system/vscode/zed/自定义命令、私有临时副本、300ms 静默变化监视、哈希冲突校验写回）；Markdown 分栏预览（标题/段落/列表/任务列表 ☐☑/引用/代码块/分隔线/行内粗斜体·代码·链接/脚注引用与底部脚注、表头与列对齐渲染、独立及行内/列表/引用/表格内图片经当前本地/远程后端加载及 16MP/32MiB 校验、alt/title 说明、受限 HTML 安全渲染、围栏代码块多语言词法高亮、可选中文本/复制全文、预览查找与内存替换（关闭时写回编辑器）、按比例滚动同步）；只读图片预览（PNG/JPEG/GIF/BMP，1600 万像素/32 MiB）。

### 未实现 / 边界
- 冲突合并仅针对 Git 冲突标记（不解析三方基线自动合并）；与磁盘 diff 仍为手动「与磁盘比较」，无实时防抖自动 diff/自动合并；SQL/CSS 为轻量格式化器，非完整语法解析器（CSS 直接替换引号/注释内符号）。语法高亮是可见行叠加而非增量词法：视口外块注释/多行字符串状态会从首行重置，Markdown 映射为纯文本，无编辑器高亮自动化测试。
- Markdown 预览的替换只更新预览窗口内存文档并在关闭时写回编辑器（不直接写磁盘）；HTML 块仅按行内文本渲染（无块布局样式）；滚动同步仍按比例映射为主（无逐块锚点）；
- 原子替换语义未统一（本地 File.Move 覆盖 vs SFTP 覆盖时 rename 失败先删目标再重命名）；`BuildReplaceAllPreview` 仅服务/测试无 UI 入口；图片仅按钮缩放（无拖拽平移，靠滚动条）；远程保存失败统一提示“连接可能已断开”不区分权限等原因；15 编码更深自动检测有限；缩进风格按文件自动检测（无缩进线索时默认 4 空格，不提供手动强制设置）。

## 6. AI 助手与 MCP

### 已实现
- **服务商**：OpenAI 兼容/Anthropic HTTP 客户端（Anthropic Messages、OpenAI Chat Completions/工具调用、模型列表、多模态图片附件）；服务商可选推理档位（默认/关闭/最低/低/中/高/超高/最高，HTTP 与支持的 CLI 均可保存）：OpenAI 兼容发送 `reasoning_effort`，Anthropic 启用 `thinking` 预算并自动为输出预留 token；响应解析 `reasoning_content`/`reasoning`/`thinking` 块；11 个内置预设（Claude/OpenAI/Gemini/DeepSeek/Kimi/Qwen/Zhipu/MiniMax/OpenCode/Ollama/Infistar）；API Key 入保险库；模型刷新（HTTP 模型列表；本机 CLI 动态探测见下）；默认模型/手动模型（注意：刷新模型成功后若当前模型不在返回列表会被首个模型覆盖，导致手动模型丢失）；AI 服务商记录 CRUD；主机/终端上下文上限 `ai_max_hosts`（1–64，设置页可编辑并接入 `@` 提及与多连接上下文）。
- **助手**：Ask/Agent 模式；Inbox/Interject 与按会话撤销审批的命令仅在 ViewModel/测试中，当前 `AiAssistantView.axaml` 无入口按钮；无 hooks，运行状态仅状态栏文本；风险分级与审批门（编辑参数/仅本次/本次会话允许/全部允许策略）；上下文脱敏与预算；取消/30 分钟超时；会话历史持久化/重命名/复制/删除、会话搜索（标题/消息内容）、基于用户或助手单条消息创建新会话分支（保留前缀消息与种子历史）；思考过程折叠展示并随会话本地持久化；每条消息支持复制整条消息文本；文本/图片附件与限额；Office Open XML 附件（docx/xlsx/pptx，≤8 MiB，受限 zip/XML 读取提取文本，超长截断 12000 字；旧版 doc/xls/ppt 明确拒绝）；多终端 `@` 提及；本机自定义指令（≤256 字符，附加到 Ask/Agent 系统消息前脱敏）；联网搜索/网页读取（每请求首次审批）；AI 审计日志（30 天保留、有界、脱敏导出、本地查看）；附件「上传到 SSH 主机…」按钮：先填远程目录并确认，附件以 8 MiB/4 文件上限经当前已连接 SSH 的 SFTP/SCP 原子上传，默认不覆盖已有同名文件，模型只见临时 ID/文件名/大小，取消任意对话框即停止，临时本地文件在 finally 清理。
- **工具（20 个）**：`terminal_exec`、`terminal_start`、`terminal_poll`、`terminal_stop`、`host_query`、`host_edit`、`settings_search`、`settings_set`、`forward_list`、`forward_create`、`forward_update`、`forward_remove`、`sftp_list`、`sftp_read`、`sftp_write`、`sftp_delete`、`sftp_upload`、`sftp_download`、`web_search`、`web_fetch`。SFTP 上传/下载受本机授权根目录限制；终端工具受 `allowShell` 等策略约束。
- **本机 CLI**：7 种适配器（`claude-code`、`codex`、`opencode`、`pi`、`qoder`、`codebuddy`、`antigravity`）自动发现/自定义路径/隔离运行目录/Ask 运行与 Agent 短期回环 MCP 工具桥；认证探测；Claude/CodeBuddy/Qoder 第三方插件失败关闭探测；OpenCode v1/v2 兼容探测与外部 MCP 枚举/禁用；模型刷新动态探测（`opencode models`、`qoder --list-models`、`claude-code`/`codebuddy` stream-json `initialize`、`pi` RPC `get_available_models`、`codex app-server` JSON-RPC `model/list`、`antigravity models --output-format json`，隔离临时目录/有界超时/拒绝泄漏秘密，失败回退推荐列表；当前刷新会覆盖不在返回列表中的手动模型、Codex none/minimal 档位不可达；仅 fake runner/解析与 Planner 单测，无真实 CLI 互调验证）；CLI 推理档位（Claude Code/CodeBuddy `--effort`、Codex `-c model_reasoning_effort`）；登录终端关闭后自动刷新认证状态并 Toast 提示；敏感登录终端不进入日志/AI 上下文/录制/会话恢复。
- **MCP**：
  - HTTP（应用内）：默认关闭，默认 `127.0.0.1:17890`，Bearer token，`Mcp-Session-Id` 会话，命名令牌存储，非回环监听需显式允许与命名令牌，访问级别 `observe`（仅 Low 风险工具可见/可调）、`ask`（审批门）、`all`（Critical 仍确认），审计写入 AI 审计日志；
  - stdio：`attoy mcp-serve`（独立无窗口服务，支持 `--data-dir`/`--access observe|ask|all`/`--allow-shell` 参数）；`attoy mcp-bridge --url <url> --token <token>`（或用 `ATTOY_MCP_TOKEN`）HTTP↔stdio 桥接；
  - 15 个客户端配置预设（Claude Code/Cursor/CodeBuddy/ZCode/TRAE/VS Code/Windsurf/Codex/DeepSeek Harness/OpenCode/Cherry Studio/Qoder/WorkBuddy/Pi/Antigravity）生成配置片段；外部 MCP 过滤 `web_search`/`web_fetch`，暴露 18 个工具（桌面 AI 与 CLI Agent 临时工具桥使用全部 20 个）。

### 未实现 / 边界
- 笔记/桌面/本地代理/容器等域没有 MCP 工具（`note_*`/`desktop_*`/`local_proxy_*` 未注册）；MCP 只暴露上述 20/18 个工具。
- Web/relay 版 MCP 不提供（无 Web 版）；OpenCode v2 全局插件隔离受上游限制；第三方 CLI 的认证/权限变化由 CLI 自身决定，AI 服务商预设只提供默认 Endpoint/模型，需有效 API Key 并自行验证服务可用性；本机 CLI 推理档位仅对支持的适配器映射为命令行参数，思考过程解析未覆盖所有 CLI 原生输出；Office 附件仅提取常见正文/单元格/幻灯片文本，不解析嵌入对象/宏/公式/样式，旧版二进制格式不支持。

## 7. 备份与同步

### 已实现
- **加密备份 `.attoybak`**：AES-256-GCM + Argon2id；支持导出/导入/预览；包含全部 records（保留 HLC stamp/墓碑）、可选 `known_hosts` 与配色方案；设置页导出不包含 `local` 表（API 的 `IncludeLocal` 默认关闭，开启时排除 `session_state`），导入也只恢复 records 与文件；不包含 `vault.json`/系统密钥库；恢复前写 `.before-restore`；密码错误/篡改/版本/截断校验失败不改数据。
- **记录级同步**：
  - 14 类范围：设置（共享）、主机、快捷命令、高亮、输出触发器、跳板路由、转发、代理配置、工作区模板、密钥链（仅元数据/公钥）、身份与自动填充规则、AI 服务商、笔记/笔记文件夹、文件书签/位置配置；可逐类开关；
  - 本机不同步：device-setting、session_state/窗口/最近目录、命令历史、会话日志、传输记录、AI 审计、vault/系统密钥库、私钥/口令/OTP 种子/API Key/代理密码/云 token、云同步配置本身、本机路径；端口转发监听地址差异不覆盖；
  - 同步后端 6 个：WebDAV、S3 兼容存储、GitHub Gist、Gitee、Gitea/Forgejo、GitLab；同一时间配置一个后端；WebDAV/S3 etag/条件写、HTTPS 不降级、重定向安全；同步包客户端加密；跨进程锁与失败分类；启动/变更后防抖/手动/自动同步；
  - 设置页备份与同步 UI：导出/导入密码对话框、恢复确认、后端配置/测试/立即同步、范围勾选、保险库凭据、Motty 数据目录导入。
- **Motty 导入**：只读解析 Motty `config.db` 主机、快捷命令、高亮规则，合并 `known_hosts`，复制配色方案到数据目录。

### 未实现 / 边界
- CNB 同步后端未实现；Motty `.mottybak`/vault/全部记录类型导入未实现；备份导入不恢复 `local` 值；笔记/笔记文件夹仅有同步范围映射，笔记 UI 未产品化（隐藏占位页）；`known_hosts` 记录级同步未加入（仅备份可选包含文件）；同步冲突只做记录级 HLC 合并，无字段级自动合并。

## 8. 监控与远程进程

### 已实现
- 远程监控：SSH Linux 固定脚本资源采样（CPU/内存/Swap/磁盘/网络/负载/运行时间/可选 NVIDIA GPU 字段）；监控台页面（间隔、历史、错误/状态）；终端侧边监控面板（随活动 SSH 会话）。
- 远程进程：列表/搜索/排序/详情/信号（TERM/KILL）/renice 固定命令与有界解析；独立进程工具窗口；关闭取消查询；危险操作确认。

### 未实现 / 边界
- 本地/Windows/WSL 监控、AMD/ARM GPU 完整探测、sudo 提权采样、面板宽度/位置持久化/默认打开、多主机并行；多主机仪表盘与曲线历史；容器归属、端口列、完整命令行/环境变量按需读取、批量操作、Windows 远程进程；远程日志跟随与主机信息面板；批量安全工具窗口。

## 9. 导入、互操作与平台

### 已实现
- 主机导入器 17 个（解析器）：OpenSSH config、PuTTY、Xshell（含 `.xts`）、MobaXterm、WinSCP、WindTerm、Electerm、Tabby、Excel、SecureCRT、FinalShell、Xterminal、XPipe、UniTerm、Netcatty、Remote Desktop Manager、mRemoteNG；SSH Config 双向同步（托管区块/备份）；Excel 导出；WindTerm/UniTerm 主密码解锁与 Netcatty 明文密码确认导入；**UI 仅自动识别文件名/内容，SecureCRT/FinalShell/Xterminal/XPipe/RDM/mRemoteNG 未在 `DetectImporter` 覆盖，界面无法触发**。
- 快捷命令/高亮/触发器导入导出；URL Scheme（`attoy://connect`、`attoy://ssh/...`、`attoy://settings`、`attoy://page/...`）与 `.xsh` 文件解析；三平台协议注册脚本。
- 单实例 IPC/多窗口/`--reuse-window`/`--new-window`/窗口状态记忆/关闭托盘/托盘菜单/三平台全局热键/系统通知；自包含 RID 打包（osx-arm64、osx-x64、linux-x64、linux-arm64、win-x64，由脚本按平台解析）；GitHub Releases 更新检查（stable/beta、自动检查、手动检查）。
- CI：GitHub Actions 三平台 build/test/package/冒烟；release workflow 发布产物与 SHA256。

### 未实现 / 边界
- 真实 Apple 签名/公证、Windows 签名、Homebrew/Scoop、Velopack 差分/原地升级；Inno Setup 制作仅在存在 `iscc` 时执行且需外部环境；Linux AppImage/rpm 需对应工具且不保证生成。
- Touch ID / Windows Hello、系统代理跟随、WSL 完整文件集成、三平台真机 IME 验证；Web/relay 浏览器版；FileZilla 导入（随 FTP）与 Excel 密码列/加密文件导入；MCP/CLI 插件隔离的更深边界。

## 10. 页面、设置与运行环境

- **导航页**：主机、终端、工作区、监控台、会话日志、密钥链、跳板路由、代理配置、端口转发、已知主机、快捷命令、设置（12 个真实页面）；笔记为隐藏占位。
- **设置分类**：通用、外观、终端（含显示/输入/本地 Shell/自动化子页；自动化含输出日志自动开关/目录/时间戳/轮转大小/保留数与会话日志保留天数）、连接、文件传输（含文件预览上限 0–10240 MB）、安全与密钥、备份与同步、AI 助手（含本机自定义指令 ≤256 字符与服务商推理档位）、MCP、快捷键、更新、关于；130 项已注册设置（31 共享/99 设备）。设置页支持分类搜索/设置项索引/恢复默认当前分类或全部；没有单独的设置导出 UI（设置记录随加密备份/云同步保存）。
- **主题与语言**：跟随系统/浅色/深色；终端深浅配色选择；主题编辑器（新建/复制/保存/应用/删除/重置/`.xresources` 导入、200+ 配色）但无实时预览/最大化，hover/pressed/tab 颜色仅存模型未应用，`theme_background_blur`/`terminal_background_blur`/`theme_animations` 保存后无运行效果；简体中文/繁體中文/English 资源覆盖 785 个 key，44 个 AXAML 中 39 个含文案视图的 941 个中文属性已资源化并通过 `{loc:Loc}` 绑定（无 Headless 断言绑定刷新）；ViewModel/Service 动态状态/错误消息仍有约 2,102 个唯一中文字面量 fallback（详见 `docs/i18n-inventory.md`）。
- **数据目录**：`ATTOY_DATA_DIR` 优先；可执行文件旁可写 `attoy-data/` 便携目录；否则平台默认目录。
