# Attoy 当前功能清单

> 快照日期：2026-12-31（批次 21：S5-0 NOTE-01/02 并发保存/同步合并/文件夹拖拽与可搜索主机选择器修补；前序批次 20 已完成 NOTE-01/02 产品与集成）。只列当前源码已实现的能力与明确未实现边界；仍未闭环/外部验证项在各节边界与 `docs/roadmap.md` 中如实保留。

## 1. 主机、连接与协议

### 已实现
- **主机管理**：列表/搜索/新建/编辑/删除/批量删除/批量移动分组；分组、标签、备注、颜色/图标、协议/端口/用户/认证方式/文件协议（Auto/SFTP/SCP）、私钥路径、起始目录、登录后命令、登录步骤（多行 `expect => send`）、环境变量、保活/重连、编码、跳板/代理/ProxyCommand、X11/agent 转发标志、MCP 连接权限、Mosh 标志、凭据引用；主机编辑页提供 **自动识别链接** 与 **SIXEL 图像** 三态覆盖（跟随全局/开启/关闭，持久化为 `Host.AutoLinksOverride` / `Host.SixelEnabledOverride`），SSH 会话创建时应用到终端偏好。
- **校验与存储**：`HostValidator` 校验长度/控制字符/端口/环境变量/登录步骤等；稳定 `host_` ID；乐观并发更新；`HostCatalog` 持久化到 `config.db`。
- **SSH 连接**（当前唯一远程连接后端）：Tmds.Ssh 0.91.0；密码/加密私钥/SSH agent/Kerberos GSSAPI 标志/多问题 keyboard-interactive/PPK v2/v3/用户证书自动发现/FIDO2（系统 agent）；主机密钥验证与 OpenSSH known_hosts；连接阶段日志/耗时/取消/超时/保活/自动重连；多级 ProxyJump、SOCKS5/HTTP CONNECT 代理、ProxyCommand；登录后多步自动应答；四类端口转发（本地/远程/SOCKS5/HTTP CONNECT）与真实流量统计。
- **本地终端**：Porta.Pty/ConPTY 本地 Shell；自定义 Shell 路径/参数/环境变量；本地 Bash/Zsh 私有 Shell 集成（OSC 133/OSC 7、bash<4.4 DEBUG trap 回退）与本地 PowerShell 提示符/目录集成；Remembered Directory（本地终端与 SSH 会话创建/目录变化时记忆并恢复上次目录）；新标签选择器显示主机/本地 Shell/快速连接图标；`ShellPromptIdleValidator` 用于文件面板“在终端中打开文件夹”的严格空闲提示符校验；`WslDistroParser` 解码 UTF-16LE（含/不含 BOM）与 UTF-8 `wsl.exe -l -q` 输出并去除 `*` 标记/表头/重复项（真实 Windows 启动仍为手工验证边界）。
- **导入主机**：17 个解析器：OpenSSH config、PuTTY、Xshell（含 `.xts`）、MobaXterm、WinSCP、WindTerm、Electerm、Tabby、Excel、SecureCRT、FinalShell、Xterminal、XPipe、UniTerm、Netcatty、Remote Desktop Manager、mRemoteNG；SSH Config 托管区块双向同步；Excel 主机目录导出；WindTerm/UniTerm 主密码解锁、Netcatty CSV；明文/解锁密码仅在用户确认且保险库已解锁时写入保险库（主机仅保存引用），否则只导入主机并丢弃密码。**导入 UI**：主机页提供导入器选择下拉（默认自动识别，也可强制指定 17 个内置导入器）；`DetectImporter` 覆盖 SecureCRT/FinalShell/Xterminal/XPipe/RDM/mRemoteNG 的 XML/YAML/INI/JSON/目录识别；解锁弹窗按实际导入器显示名称；`ImportUtil.ReadAllText` 支持 BOM、严格 UTF-8 与 GB18030 旧编码回退。**边界**：批次 15–16 新增 8 类客户端格式 fixture、Headless 导入 UI 流程测试并修复 Electerm 识别顺序；真实客户端导出文件全量仍未逐一复验。
- **其他协议**：`HostProtocol` 枚举含 Telnet/串口/ADB/Mosh/ET/FTP/RDP/VNC/SPICE，但没有连接后端；尝试连接会提示「协议 ... 的连接后端尚未接入，目前仅支持 SSH」。RDP 仅有 `spikes/rdp-poc/` 的真实 FreeRDP PoC，未接入运行时。

## 2. 终端与工作区

### 已实现
- **终端引擎**：UTF-8 流式解码；SGR 16/256/真彩与属性；光标/清屏/滚动区/备用屏/自动换行/resize 重排/宽字符与组合字符/括号粘贴/应用光标键/鼠标 X10·SGR·urxvt/焦点上报/DECSCUSR/同步输出延迟/Kitty 键盘基础·CSI-u/OSC 0/2/7/8/52/DA1·DSR/有界或无限回滚；DA1 与 DCS SIXEL 受 `SixelAdvertise` 开关控制（默认广告 `\x1b[?1;2;4c`，关闭为 `\x1b[?1;2c` 并不解码 SIXEL）。
- **渲染与交互**：Avalonia 自绘 `TerminalControl`；拖选/双击选词/跨回滚复制/宽字符复制/行尾裁剪；输入自动回底；复制粘贴与多行粘贴审查；右键菜单（含所属命令块折叠/复制命令与输出、**输出字符集实时切换**、Shift+右键、打开链接/在文件面板定位/下载远程文件）；滚轮回看；查找高亮（跳过折叠隐藏行）；OSC 8/HTTP/文件路径/`vscode://` 链接与自动识别开关；字号缩放；11 套内置配色；字体/字号/内边距/行高/光标形状与闪烁/亮色加粗/背景图与透明度/**背景图软件模糊**（`terminal_background_blur` 0–30，加载时盒式模糊）/滚动条/单词分隔符；连字 `liga/calt`、光标拖尾、预测式 SSH 回显、win32-input-mode；**DECSCUSR 光标形状/闪烁渲染**（1–6 映射 block/underline/bar 与闪烁）及 `terminal_force_cursor_style` 强制使用配置形状；**内联建议 Right 键接受**；基础无障碍节点与输入法客户端。
- **内联图片**：Kitty 图形协议（PNG/JPEG/raw RGB/raw RGBA，分块多 id，`o=z` zlib 有界解压，`a=q` 查询响应，`a=t` 仅传输 + `a=p` 放置（相对位置/像素偏移/裁剪/层级/placement id），按 id/placement/区域/数据删除，32 张/4 MiB/2000 维/16MP 上限）、iTerm2 OSC 1337（inline、width/height cells、PNG/JPEG 识别）、SIXEL 解码；渲染将 raw RGBA/PNG/JPEG/SIXEL 按单元格或视口等比缩放绘制并支持裁剪/偏移/层级；图片 Row 随回滚裁剪平移并清理离屏旧图；ED3/清屏/Reset 与 scrollback 裁剪联动；新增 24 个 checked-in Kitty/终端 fuzz 语料与 1,200 轮确定性回归。
- **标签与工作区**：多标签、新标签选择器、命令面板、标签重命名/颜色/图标/锁定/关闭其他/关闭右侧/拖拽重排/跨窗口移动、最大化窗格、左右/上下分屏、**窗格内多标签与窗格工具条**（新建/分屏/最大化/重命名/关闭，嵌套 `Tabs/ActiveTabIndex` 会话恢复）、广播输入与目标选择、垂直标签栏（同连接目标分组仅显示不合并、分组键包含协议/主机 ID/用户@地址:端口/主机分组/环境变量签名、自动收起 36px 悬停展开、有效宽度不挤压终端）、最大标签数、悬停切换、双击行为、会话恢复（本地+SSH 与草稿、窗格多标签）、退出确认、bell 标签提醒/系统通知、后台状态圆点、**复制标签/窗格共享 SSH 连接**（引用计数/跳过登录命令/最后引用释放）、**工作区草稿标题/折叠**；**窗口/终端/SFTP 三作用域工具栏停靠**（8 区域拖拽/右键移动隐藏恢复重置/图标字号/共享持久化/恢复默认；终端工具栏左右位置偏好实际决定垂直标签栏停靠左/右侧；拖拽失败 Toast/面板状态提示）；通用侧边面板（主机/文件/AI/监控/**笔记**/传输中心/会话日志）真实内容、左右停靠/调宽/独立窗口/**标题拖拽 detach 与回收拖拽**/Store 变化重载、**笔记脏关闭确认**；工作区缺失主机继续/取消/移除/保留确认；会话恢复后调用 `ValidatePaneStates` 清理无效窗格。
- **笔记（S5-0 NOTE-01/02）**：`Attoy.Notes` 域模型/仓库支持 `note`/`note-folder`/`note-revision` 记录、文件夹树（父级/循环校验）、标签、固定、排序（自定义/更新时间/创建时间/标题）、拖拽重排与上下移动、批量删除、批量移动文件夹、1MiB 内容与 payload 校验、修订快照（每笔记上限 50）与恢复、祖先链快进/三路行合并/冲突标记/冲突副本（`NoteMergeService`）、`SaveChecked` 版本检查（面板保存基于加载时 `RevisionId`，冲突保留远端并自动创建冲突副本）；Markdown 编辑器含格式工具栏（粗体/斜体/删除线/标题/行内代码/代码块/引用/列表/链接/表格/分隔线）、语法高亮叠加（复用 Markdown profile）、分屏实时预览（`MarkdownPreviewView` 支持标题/段落/列表/引用/代码高亮/表格内图片/安全 HTML/脚注）、逐块/比例滚动同步、查找替换、图片（剪贴板粘贴为≤512KiB data URI、本地路径根限制、HTTP(S) 有界远程加载、32MiB/16MP 探测、表格内图片）、导入导出（front matter，≤1MiB）；本机草稿自动保存/恢复与未保存保护；`NotesWindow` 独立笔记窗口（共享 VM/脏关闭确认）与侧边栏共享 VM；文件夹拖拽移动/顶层回收；主机关联（`HostIds`/`HostGroups`/内联 `{@Host:…@Address:…@User:…@Label:…@}` 解析/插入/删除主机后保留文字标记）/可搜索主机选择器；本机 Markdown 文件与笔记文件夹双向同步（`NoteFileLinkService`：内容/原始字节基线指纹、UTF-8 BOM 与 CRLF/LF 保留、临时文件+原子替换+Unix 权限保留、外部修改 `file_conflict` 保留磁盘并新建草稿冲突副本、文件夹按标题清洗文件名推送并拉取外部 `.md` 新笔记、路径/草稿仅存设备 `local` 表且不进入同步/备份）；AI `@note` 提及/脱敏上下文；MCP `note_query`（Low/observe 可用）与 `note_edit`（Medium/版本冲突不覆盖、外部 MCP 仅 all 暴露、遵守本机 Markdown 指纹冲突）；命令面板搜索笔记；Web 边界见 ADR-005（无 Web 版，未来 Web 不暴露本机路径/文件选择器/独立窗口等桌面专属能力）。
- **Shell 生产力**：
  - 命令块侧栏（OSC 133）与终端行内命令块（交替底色、行内折叠保留命令行+行数徽标、右键复制/折叠）；无 OSC 133 时 fallback 命令块既进入侧栏也登记引擎行内范围（`Begin/EndFallbackCommandBlock`），备用屏不生成；回滚裁剪/`SetScrollbackLimit`/ED3 平移或清理命令块范围，`ClearCommandBlocks` 同步清引擎范围；回滚后长输出块不再漂移。
  - 高亮规则（10 条内置 + 自定义正则/颜色/优先级、JSON/旧管道文本导入导出、预设颜色下拉+hex 输入+预览色块、内置规则开关写入 `highlight_disabled_builtins`、规则列表拖拽排序并重排优先级、`HighlightText`/`HighlightLine` 触发器运行时高亮）。
  - 输出触发器（12 动作枚举/捕获组/冷却/每会话一次/HostId/HostGroup/DelayMs UI 与运行时范围过滤/StopProcessing/正则超时）；`Instant` 触发规则按 chunk 即时匹配，非 Instant 规则按行缓冲跨 chunk 行匹配；`VaultParameter` 在保险库解锁时读取参数文本，仅允许发送文本/执行命令/注入数据动作；SetTitle/RingBell/Notify/Alert/RunCommand/InjectData/Hyperlink/ReportDirectory 等动作均有运行时路径。
  - 快捷命令（变量模板、分组、多目标经广播目标、排序、导入导出、快捷键字段；新增/修改后即时刷新命令面板与快捷键；后台执行在 `CommandCompleted` 后 Toast 完成/退出码，10 分钟未检测到完成事件提示可能仍在运行/未启用 Shell 集成）；命令历史窗口分页（每页 100 条、搜索、上一页/下一页）；`.cast` 录制/回放与 `.mottyrec` 写入/回放（GOPREC 格式 16 字节头 + 事件头，测试断言往返与损坏拒绝）；在线 HTTPS 命令库镜像更新/缓存/失败提示。
  - 输出日志手动/自动轮转；会话日志 SQLite（输入开关、筛选、搜索、JSON/CSV 导出、保留天数、退出原因细分、`SessionLogRedactor` 脱敏）；密码提示候选/审批/自动填充、用户名过滤、全局配置的自动填充规则；**后台密码提示通知**（窗口未激活时通过系统通知提醒，不泄露提示文本）；输入兼容性审查；纯本地终端模式。

### 未实现 / 边界
- 终端流传输 ZMODEM/TRZSZ/XMODEM/YMODEM 未实现；输出字符集支持主机编码与右键实时切换，Kitty 分块/多 id/放置/删除/压缩/查询/裁剪/上限与确定性 fuzz/语料已有测试；仍未实现 Kitty 动画帧/Unicode 占位等更完整扩展；真实三平台无障碍/高对比/缩放手工验证仍留 S8（Headless 已覆盖可访问名称/Tab 遍历/明暗主题与布局尺寸）。
- 折叠隐藏行已从搜索/选区绘制/复制文本排除；fallback 命令块依赖后续命令提交/下一块开始才完成，后台快捷命令在无 Shell 集成时只能等完成事件或 10 分钟超时提示；Windows PowerShell/WSL/ConPTY 真机尚未验证（`docs/windows-validation.md` 仅为手工清单）。
- 笔记边界：无 Web/relay 浏览器版，笔记的本机 Markdown/文件夹关联、原生文件选择器、独立窗口等桌面专属能力不在 Web 端暴露（Web 若实现，笔记正文/同步/MCP 按既有权限模型）；本机 Markdown/文件夹双向同步仅支持 UTF-8 Markdown 文件（≤1MiB）与文件夹顶层 `.md`（忽略隐藏/超大/非 UTF-8 文件，标题清洗文件名），冲突副本保存为新的 `note` 记录；远程图片仅在显式插入 URL 时通过有界 HTTP(S) 加载；记录级同步由 HLC 决定记录胜负并在合并前通过 `NoteSyncReconciler`/`NoteMergeService` 做笔记祖先链融合：非重叠修改合并、重叠冲突保留 HLC 胜者并将败者保存为新冲突副本（去重），并配合 `MergeIncoming`/`SaveChecked`/MCP `expectedRevision`；真实外部 MCP 客户端 e2e、真实三设备/云盘外部同步与 Windows 权限保留语义仍归 S9-EXT-06/07；外部 DnD 拖出独立窗口（面板通用）与跨平台无障碍真机验证仍为边界。
- C#/域项目的用户可见状态/错误/选项/搜索项/动态格式化文案已全部迁移到共享三语资源键（4,187 key，三语 key/非空/占位符一致性测试）；`scripts/i18n-audit.py` 仅余 59 处/43 个唯一逻辑/协议/检测用中文字面量（Excel 导入别名、错误分类子串、提示词正则、内置高亮正则、SCP 脚本标记、`"成功"` 哨兵等），不参与界面翻译；AI 辅助翻译仍需正式发布前人工校对。
- 系统通知点击聚焦回调已接入 macOS `terminal-notifier`/Linux `notify-send --wait`/Windows 气泡，缺工具时回退普通通知，真实平台通知中心点击仍需真机验证；C# 构建的对话框（取色器/备份密码/保险库密码/AI 审批/审计/自动填充/输入兼容/广播/命令历史/补全/回放/独立面板）与终端/工具栏右键菜单已资源化，菜单助记递归覆盖子项；`show_terminal_rtt` 现在优先显示真实 SSH exec RTT，失败时回退输入→输出响应延迟；连接复用覆盖复制标签/窗格共享连接，完整连接管理器/单通道回退/tmux·zellij 识别仍属 CONN-02。

## 3. 安全与凭据

### 已实现
- **保险库**：`vault.json` AES-256-GCM + Argon2id 主密码；系统密钥库（macOS SecItem / Windows DPAPI / Linux secret-tool / 0600 文件回退）；支持锁定/解锁/修改/移除主密码。
- **应用锁、密钥链、OTP、身份与自动填充规则**、known_hosts 读写与主机密钥确认、`accept-new`。
- **隐私与诊断**：应用日志轮转与脱敏、崩溃日志；**隐私掩码**（`privacy_mask` 在 `HostsPageViewModel.Reload` 传入 `HostListItem`，设置切换通过 `ApplyPrivacyMask` 即时刷新主/侧主机页，遮蔽名称/地址/用户名）；诊断包敏感项审核清单 + 脱敏报告预览（`PreviewDiagnosticsCommand`）；手动清空应用日志（`attoy.log*`/`crash-*.log`）与最近错误（最多 50 条脱敏摘要，可清空）；`log_retention_days` 修改立即清理过期日志并在启动时清理；会话日志/命令历史/传输记录清理入口；日志 ZIP 导出。
- **凭据边界**：密码/私钥口令/OTP 种子/API Key/云令牌只进保险库或系统密钥库；主机记录仅保存引用；导入器明文/解锁密码确认后才写保险库；诊断/日志/日志 ZIP 依赖 `AppLog`/诊断脱敏（`LogBundleService` 打包旧日志不做二次脱敏，见 `docs/security.md`）。

### 未实现 / 边界
- 不执行 `@cert-authority` 证书校验；无证书 retrust UI/算法选择器；无自定义 agent socket/默认密钥发现策略/agent 实际通道；无 Touch ID/Windows Hello；应用锁不覆盖全部独立窗口。
- 登录步骤不支持等待时长/条件分支/OTP 生成/正则；`LogBundleService` 未对旧日志二次脱敏；审批测试矩阵已在 `docs/security.md` 给出对应用户测试类映射，但仍无逐用例 ID 级报告；Windows/Linux 真机系统通知与密钥库验证未在仓库 CI 内完成。

## 4. 文件工作台与传输

### 已实现
- 侧边本地/远程文件面板；双栏多标签窗口；历史/路径/面包屑/懒加载目录树/筛选/隐藏/排序/虚拟滚动/错误复制/递归查找/书签；本地与远端 tar.gz/zip 压缩解压；文件操作（新建/重命名冲突/删除/强制删除/复制剪切粘贴/拖放/跨本地远程/权限属主/属性/文件名校验/系统显示/本地拖出）；传输队列并发 1–4、进度/速度/ETA/暂停继续取消重试、`.attoy-part` 续传与 SHA-256 前缀校验、文件夹递归、压缩上传与远端解压回退、修改时间保留、固定/归档下载目录、另存为、历史 500 条、失败通知；受限 sudo 后端。
- **原子替换统一**：本地通过唯一 `.attoy-part` 临时文件 `File.Move(overwrite:true)`；SFTP 先上传到 `.attoy-part`，直接 rename 失败且目标存在时使用 `.attoy-bak-*` 备份回滚式替换（失败恢复备份并清理临时文件）；SCP 先上传 `.attoy-part` 后以 `mv -f` 原子替换；e2esshd SCP-only 夹具允许列表/测试已同步，覆盖远程替换与残留清理断言。
- **终端文件链接**：终端右键菜单对远程文件/相对路径提供「在文件面板定位」「下载远程文件」；下载支持绝对/相对路径与 `~`（通过 SSH `printf '%s' "$HOME"` 解析远程家目录）、文件或目录递归加入下载队列，失败提示不存在的路径。

### 未实现 / 边界
- 远程文件直接拖出（仅本地路径可拖出）；传输队列跨重启恢复；压缩包精细进度/覆盖合并策略；容器/FTP/ADB 文件面板；反向目录同步/WSL 文件映射不完整；框选多选；批量另存为；双栏子标签锁定/关闭其他/右侧/状态恢复/显示列设置；**sudo 模式不支持上传文件内容、压缩/解压、权限/属主、续传、修改时间保留、归档**，未做真实 sudo e2e；SCP 无续传/属主/校验和。

## 5. 内置编辑器

### 已实现
- **工作区与模型**：多标签编辑窗口、重复聚焦、脏关闭确认、多选打开；本地/远程加载保存；可配置文件预览上限（0–10240 MB，0 不限）；二进制/超大只读；15 编码检测/手动重解码/严格往返校验/BOM/换行保留；缩进风格检测（Tab/1–8 空格）；本地保存保留 Unix 权限；符号链接保存写入目标并保留链接/目标权限；保存前哈希冲突检测与强制覆盖；远程保存失败草稿保留、`CanRetrySave`/`SaveRecoveryHint`/「重试保存」及错误分类（权限/空间/连接）；**替换预览面板**（匹配数 + 预览文本 + 关闭）；**实时防抖磁盘 diff**（文本编辑后 600ms 防抖检测磁盘变更并显示 +/− 行差异状态）与**三方基线自动合并**（非重叠修改自动合并，重叠修改插入标准冲突标记并保留左/右/双解决按钮）。
- **编辑与语法**：查找替换（大小写/整词/正则/捕获/全部/预览）；行操作/注释切换/跳转/自动换行/缩进/括号配对/智能 Enter；行列与括号匹配；行号与当前行高亮；代码折叠（花括号/region/块注释 + 全语言缩进折叠 `:`/`[`/`(`/`{`，gutter 点击）；JSON/XML（保留注释/命名空间/实体/CDATA/`xml:space`/非 UTF-8 声明）+ 花括号语言 + TOML/YAML + **CSS 词法格式化**（保护字符串与块注释、校验注释/字符串/花括号闭合、声明冒号与分号）+ SQL 轻量格式化；Ctrl/Cmd+Shift+F；**增量语法缓存**（按首个变更行重算并保留跨行块注释/标签状态）、**Markdown 语法 profile/行内 Markdown 高亮**（`.md` 映射 markdown）、编辑器高亮自动化测试。
- **预览与外部编辑**：与磁盘 Myers 行级 diff（手动比较与跳转）；外部编辑器（system/VSCode/Zed/自定义，临时副本/监视/哈希校验写回）；Markdown 分栏预览（标题/段落/列表/任务/引用/代码块/分隔线/行内样式/链接/脚注/表格与对齐/独立与行内图片/受限安全 HTML/围栏代码高亮/选择复制/查找替换写回）；**逐块滚动锚点映射**（基于源行号与预览块位置的分段线性映射，近似源行高）与 **HTML 块布局 section**（h1–h6/p/div/li/blockquote/pre/hr 的标题、段落、引用、代码、列表样式；不支持的复杂 HTML 回退行内安全文本）；只读图片预览（PNG/JPEG/GIF/BMP，16MP/32MiB）支持按钮缩放、Ctrl/Cmd+滚轮缩放与**拖拽平移**。

### 未实现 / 边界
- SQL/CSS 仍为轻量格式化器而非完整语法解析器；缩进折叠已覆盖全部语言（非完整语言 AST 折叠）；Markdown 滚动锚点的源侧行高为估算值而非逐像素测量；HTML 块仅支持常见块级标签子集，同一行嵌套多标签/表格/有序列表编号未完整布局；Markdown 预览替换仍在关闭时写回编辑器而非直接写盘；15 编码更深自动检测有限；缩进风格无法手动强制覆盖。

## 6. AI 助手与 MCP

### 已实现
- **服务商**：OpenAI 兼容/Anthropic HTTP 客户端、多模态附件、11 个预设、API Key 入保险库；推理档位（默认/关闭/最低/低/中/高/超高/最高）映射 OpenAI `reasoning_effort`、Anthropic thinking 预算、Claude Code/CodeBuddy `--effort`、**Codex `-c model_reasoning_effort`（none/minimal 等全部档位可达）**；模型刷新（HTTP 与 7 个 CLI 动态探测）**保留当前手动模型并加入模型下拉**；7 个 CLIs（claude-code/codex/opencode/pi/qoder/codebuddy/antigravity）自动发现/隔离目录/认证检查/登录终端/短期回环 MCP 工具桥；Unix 下 7 适配器全部有脚本化真实子进程模型探测测试（按真实参数/stdin 分支），失败回退推荐列表；批次 18 新增真实 `opencode v2.5.1` 与本地 loopback OpenAI-compatible mock 的 Runner 真实互调测试（隔离探测/stdio/JSON 流/用量/工作区清理/密钥不入请求体）与 `AiCliProcess` 支持 Windows `.cmd/.bat` shim（Windows CI 上运行 7 适配器脚本化测试）。
- **助手**：Ask/Agent、审批门/风险分级/按会话撤销审批、上下文脱敏/预算/取消/超时；会话历史持久化/重命名/复制/删除/搜索/单条分支；思考折叠展示/持久化；整条消息复制；Office Open XML 附件提取；`@` 多终端提及 + **`@note:<标题>` 笔记提及目标**；本机自定义指令；联网搜索/网页读取审批；AI 审计；附件上传到 SSH 主机确认/临时 ID/默认不覆盖/清理；**AI 面板 UI** 包含运行状态、Inbox 计数、撤销会话审批按钮、Inbox 列表（点击取回输入）与插话按钮；`RunStateChanged` 可观察状态；**AI lifecycle hooks**（设备设置 `ai_lifecycle_hooks`，事件校验/16 上限/5s 超时/stdin 事件 JSON/脱敏 detail/`ATTOY_AI_HOOK_*` 环境变量，Ask/Agent/工具事件派发，仅本机不同步）与 Headless 真实鼠标点击发送回归。
- **MCP**：应用内 HTTP MCP（默认关闭/回环/bearer/命名令牌/observe·ask·all/审计/15 客户端预设）、stdio `attoy mcp-serve`、`attoy mcp-bridge`；22 个内置工具（外部 MCP 暴露 20 个，过滤 `web_search`/`web_fetch`；`note_edit` 仅 `all` 访问级别暴露且 observe/ask 被过滤/拒绝，`note_query` Low 可在 observe 调用；`sftp_*` 注解/真实工具矩阵其余项见 S5-3）。

### 未实现 / 边界
- 真实第三方 CLI 可执行文件（claude/codex/pi/qoder/codebuddy/antigravity 未安装，本机仅 opencode）未在本机/CI 互调验证（opencode 已通过本地 mock 真实互调；其余 6 个仅有 7 适配器脚本化真实子进程/协议解析测试与 Windows `.cmd/.bat` shim 测试计划）；真实网络服务商 API 未在自动化中调用；hooks 在本机 shell 执行，用户需自行审计命令内容（5s 超时、仅本机不同步）。
- 笔记工具已注册（`note_query`/`note_edit`）；桌面/本地代理/容器/传输状态/会话/主机资源等 MCP 工具未注册；MCP stdio 的 `--host`/按工具限制/`--transfer-root` 等长尾参数未补齐；Office 附件仅文本提取；第三方 CLI 认证变化由 CLI 自身决定；真实外部 MCP 客户端 e2e 仍归 S9-EXT-06。

## 7. 备份与同步

- 已实现：`.attoybak` AES-256-GCM + Argon2id 导出/导入/预览/`.before-restore`；14 类记录级同步（设置共享、主机、快捷命令、高亮、触发器、跳板路由、转发、代理配置、工作区、密钥链元数据、身份/自动填充、AI 服务商、笔记（含 `note-folder`/`note-revision`）、文件书签）；笔记备份/恢复包含修订记录，设备本地草稿 `note_draft:` 与本机链接 `note_link:`/`note_folder_link:` 不进入备份本地值导出，也不随同步恢复；六后端（WebDAV/S3/GitHub Gist/Gitee/Gitea/Forgejo/GitLab）；加密同步包/条件写/HTTPS 不降级/跨进程锁/失败分类/启动与防抖同步；设置页备份同步 UI；Motty `config.db` 只读导入 host/snippet/highlight/known_hosts/schemes；**共享/设备设置同步策略测试**覆盖新增 `terminal_sixel_advertise`/`terminal_force_cursor_style`（同步）与 `window_title_follow_session`（不同步）。
- 边界：CNB 后端未实现；`known_hosts` 记录级同步未加入；Motty `.mottybak`/其余记录类型未导入；笔记同步范围/备份/修订恢复已接入，笔记本机链接路径与草稿按设计仅存本机；同步为记录级 HLC 合并，笔记额外经 `NoteSyncReconciler` 做祖先链三路融合与冲突副本（非重叠合并且重复副本去重；多端复杂冲突收敛仍归 S9/后续 SYNC-02）；真实三设备/云盘外部同步与覆盖恢复见 S9/后续 SYNC-02。

## 8. 监控与远程进程

- 已实现：SSH Linux 固定脚本资源采样（CPU/内存/Swap/磁盘/网络/负载/uptime/可选 NVIDIA GPU）、监控台页、终端侧边监控面板；远程进程列表/搜索/排序/详情/TERM/KILL/renice 固定命令与确认。
- 边界：无本地/Windows/WSL 监控、AMD/ARM GPU、sudo 采样、多主机并行/仪表盘/曲线历史；进程缺端口/容器归属/完整命令行/批量/Windows；无容器管理/容器终端/容器文件/远程日志/主机信息/批量安全工具。

## 9. 导入、互操作与平台

- 已实现：17 个主机导入器与导入器选择/自动识别/旧编码回退/确认写入保险库；快捷命令/高亮/触发器导入导出；URL Scheme（`attoy://connect`/`ssh/...`/`settings`/`page/...`）与 `.xsh`；单实例 IPC/多窗口/`--reuse-window`/`--new-window`/窗口状态/托盘/全局热键/系统通知；三平台自包含打包与 CI/Release；GitHub Releases 更新检查。
- 边界：无真实 Apple 签名/公证、Windows 签名、Inno Setup 实编、Homebrew/Scoop、Velopack 原地/差分升级；Linux AppImage/rpm 依赖外部工具；无 Touch ID/Windows Hello/系统代理跟随/WSL 完整文件集成/三平台真机 IME 验证；无 Web/relay 浏览器版（笔记桌面专属的本机 Markdown/文件夹同步、路径、原生选择器、独立窗口在 Web 边界文档中明确不可用；未来 Web 笔记正文/同步/MCP 按既有权限模型）；真实客户端导出文件导入测试仍为合成样本。

## 10. 页面、设置与运行环境

- **导航页**：13 个真实页面（主机、终端、工作区、监控台、会话日志、密钥链、跳板路由、代理配置、端口转发、已知主机、快捷命令、笔记、设置）；无隐藏占位页。
- **设置中心**：**13 个分类**（新增“管理面板”：集中跳转编辑器/文件、自定义 Shell、高亮/触发器规则、快捷键、备份同步，并列出所有已覆盖默认值的设置项并支持逐项恢复）；注册设置 **131 项（33 共享 / 98 设备级）**；新增/修复设置：`terminal_sixel_advertise`、`terminal_force_cursor_style`、`terminal_background_blur`、`terminal_word_delimiters`、`startup_hosts`、`close_on_end`、`show_terminal_rtt`、`window_title_follow_session`、`ai_lifecycle_hooks`（设备级）均有设置页 UI 与运行路径；删除无语义死设置 `theme_animations`、`theme_background_blur`；设置搜索使用嵌入式 CJK 拼音表（20,924 + Ext-A 5,787 = 26,711 条与多音词短语，首字母/全拼）、定位后滚动到对应分类卡片并聚焦首个可交互控件、支持恢复单项默认值；管理面板与内嵌 `changelog.md` 真实更新日志入口；诊断预览/清理入口；设置变更通过 `SettingChanged` 发布 `AppSettingChangedEvent`。
- **主题与语言**：跟随系统/浅色/深色；终端深浅配色；200+ 主题与自定义主题编辑器（新建/复制/保存/应用/删除/重置/`.xresources` 导入、实时预览色块、最大化/还原预览、10 色界面调色板映射到 12 个 Avalonia 资源键并应用全局 `ControlCornerRadius`/`OverlayCornerRadius`）；终端背景图透明度/模糊；**统一颜色选择器与文件/目录/保存选择器**；中文/繁体/English 资源 **4,187 个 key**（46 个 AXAML / 1,044 处 `{loc:Loc}`；C#/域项目用户可见动态文案全部资源化；`scripts/i18n-audit.py` 仅余 59 处/43 个唯一逻辑/协议/检测用中文字面量；三语 key/非空/占位符一致性测试通过；AI 辅助翻译仍建议人工校对，详见 `docs/i18n-inventory.md`）。
- **数据目录**：`ATTOY_DATA_DIR` → 可写便携目录 `attoy-data/` → 平台默认目录。
