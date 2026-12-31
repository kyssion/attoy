# Attoy 待办清单（TODO）

> 快照：2026-12-31（批次 18 后 + `docs/roadmap.md` S9 整理）。
> 口径：`[ ]` 表示源码/证据尚未闭环，不得因“已有测试”或“文档已写”勾选；完成时必须写入实际命令、结果与提交证据。
> 当前事实源：功能边界见 [`docs/features.md`](docs/features.md)，阶段与差距矩阵见 [`docs/roadmap.md`](docs/roadmap.md)，构建/测试基线见 [`docs/testing.md`](docs/testing.md)。
> 本文件只列出**尚未完成或不能在本机验证**的事项；已完成项不要在此重复勾选。

## 0. 当前验证基线（供后续批次对照）

- `dotnet build Attoy.slnx --nologo`：0 警告 0 错误。
- 默认测试：**636 通过 + 33 跳过 = 669**（31 个 e2esshd gated + 1 个 Windows DPAPI + 1 个 Windows `.cmd/.bat` CLI shim）。
- e2esshd 夹具测试：**667 通过 + 2 跳过 = 669**（Windows DPAPI + Windows CLI shim 跳过）；`tools/e2esshd go test ./...` 通过。
- i18n：三语各 **4,034 key**；`python3 scripts/i18n-audit.py` 仅余 **59 处 / 43 个唯一**非 UI 逻辑/协议/检测中文字面量。
- 已完成但仍有外部边界的 S4 项：PLAT-04 代码拆分、组合根/调度器、i18n 代码迁移、ADR/文档/安全、RDP spike、WB-01/02/03/04/06、TERM-02/03/06/07、FILE-01/02/03/04、AI-01、IMP-01、SEC-03（各自细节见 `docs/roadmap.md`）。

---

## 1. S9 外部验证线路 TODO（对应 `docs/roadmap.md` 3.9 EXT-01–EXT-07）

这些是批次 18 后仍受外部环境/人工限制的事项，**不能标为完全完成**；S9 与 S4–S8 代码批次并行，发布前必须关闭或有明确签署的已知差异。

### EXT-01 Windows 真机与 Windows CI 验证
- [ ] PowerShell 7（`pwsh.exe`）与 Windows PowerShell 5.1 启动、OSC 133 `C/D`、退出码、OSC 7 目录报告、PSReadLine 可用/不可用回退。
- [ ] ConPTY 下 win32-input-mode（`CSI ? 9001 h`）按键上报、IME 拼音候选/预编辑/光标位置、Ctrl+C/V 与右键粘贴策略。
- [ ] WSL 发行版探测（`wsl.exe -l -q` 真实 UTF-16LE/UTF-8 输出）、多发行版/无发行版、`WSL · <distro>` 启动、路径映射 `C:\ ↔ /mnt/c/`、`\\wsl.localhost\...`、`--cd`。
- [ ] Remembered Directory（本地/SSH 重启后恢复目录）、本地 Shell 图标/名称、Git Bash 参数与 bash<4.4 DEBUG trap 回退。
- [ ] 本地/远程 SSH：Windows OpenSSH Server 或局域网 Linux 主机；主机密钥确认；SFTP/SCP 文件后端；`.attoy-part` 续传与原子替换；远程保存失败分类与“重试保存”；跳板/ProxyCommand/端口转发在 Windows 的路径、引号与进程行为。
- [ ] 终端渲染：字体/连字、光标拖尾、滚动条宽度、背景图透明度/模糊、SIXEL 广告/主机覆盖、粘贴审查、查找、超链接、远程文件下载。
- [ ] 打包/平台：`scripts/package.sh win-x64` 自包含产物启动、`ATTOY_DATA_DIR`/便携目录、单实例、托盘、全局热键、系统通知、协议注册脚本、Windows 签名（若提供证书）与 Inno Setup 安装/升级/卸载。
- [ ] Windows CI 默认套件实际运行结果：`RealCliInteropTests.Windows_cmd_scripted_cli_shims_run_all_seven_adapters` 与 `Windows_dpapi_store_round_trips_when_available` 在 Windows runner 上通过并留证据（当前 macOS 跳过）；Windows CI 因 e2esshd 依赖 Unix PTY 不跑夹具，需确认 `docs/windows-validation.md` 手工清单覆盖。

### EXT-02 三平台无障碍/高对比/缩放/交互真机验证
- [ ] Windows/macOS/Linux 屏幕阅读器（NVDA/VoiceOver/Orca）解析 Automation 全角色/状态/名称/值；Tab/Shift+Tab/方向键/焦点顺序逐控件检查；高对比主题、100%/200%/多 DPI 缩放、窄窗口/多显示器。
- [ ] 真实系统通知中心点击回调聚焦（macOS `terminal-notifier`、Linux `notify-send --wait`、Windows 通知气泡）；无外部通知工具回退普通通知的提示行为。
- [ ] 三平台真机 IME 验证（Windows 拼音、macOS、Linux）；全应用逐控件快捷键/焦点顺序穷举；跨窗口拖拽工具栏（WB-01）；真实右键菜单点击路径与真实 SSH 密码提示自动填充/失败重选（TERM-06）。
- [ ] 应用内 Headless 已覆盖：全部页面/设置分类可见可访问名称、页面级 Tab 遍历、明暗主题与 900×600/1180×760 帧；**不等于**真机辅助技术/逐控件穷举，需补手工验证记录。

### EXT-03 其余第三方 CLI 与真实云端点互调
- [ ] `claude`（claude-code）、`codex`、`pi`、`qoder`（qodercli）、`codebuddy`、`antigravity`（agy）在真实安装环境完成：发现/指定路径、认证状态探测、登录终端隔离、模型探测、Ask/Agent、事件流解析、短期 MCP 工具桥、异常/超时/清理/凭据不泄露；本机仅 `opencode v2.5.1` 已与本地 loopback mock 验证。
- [ ] 真实第三方 AI 云端点（OpenAI-compatible/Anthropic 等）网络请求与错误分类；当前自动化只验证本地 loopback mock / 脚本化进程。
- [ ] 真实 Windows 脚本化 CLI 进程（`.cmd/.bat` shim）在 Windows CI/真机的实际通过结果；本机 macOS 仅编译并跳过。

### EXT-04 i18n 母语人工校对
- [ ] en / zh-CN / zh-TW 各 4,034 key 的母语人工审校：术语一致性、长度（按钮/菜单/窄面板截断）、语气、占位符顺序/复数/标点、zh-TW 台湾用语；机器/代理翻译仅完成 key/非空/占位符自动化校验。
- [ ] 记录人工校对版本与范围；校对前不把“翻译质量”标为完全验收。

### EXT-05 CI 夹具与跨平台视觉稳定性观察
- [ ] macOS/Linux CI 的 e2esshd 夹具与 `tools/e2esshd go test ./...` 持续稳定；记录首次完整 CI 运行结果。
- [ ] Windows CI 默认套件结果（含 Windows-only 测试）与手工清单边界确认；跨平台视觉签名基线（`tests/Attoy.Tests/VisualBaselines/*.png|txt`，已统一 Headless Inter 字体）在 macOS/Linux/Windows CI 的抗锯齿/字体差异下稳定；必要时按平台维护基线或调整阈值。

### EXT-06 真实外部服务/协议/设备互操作
- [ ] SSH/认证：真实 OpenSSH 主机密钥/`@cert-authority`/retrust/算法选择器/自定义 agent/agent 转发/登录自动菜单（CONN-01）；e2esshd 与真实 OpenSSH 互操作。
- [ ] 文件/终端：真实 sudo fixture e2e（FILE-05）；真实网络中断/权限/空间异常保存与重试、Windows 原子替换语义真机复验（FILE-04）。
- [ ] 服务器工具：真实 Docker/Podman/nerdctl/containerd/crictl/CRI-O、真实 Windows/WSL 资源采集与进程/远程日志/批量安全工具（SRV-01–06）。
- [ ] 协议/远程桌面：真实 mosh-server 1.4、TigerVNC/RealVNC 或 fixture、真实 Windows/xrdp、SPICE（QEMU 5930）、FTP/ADB/串口设备、外置 X server/X11、Chromium SSH 浏览器/本地代理、真实外部 MCP 客户端 e2e（AI-04）、三平台安装升级/签名/公证实际凭据验证（PLAT-01）、Touch ID/Windows Hello 硬件（SEC-01）。
- [ ] Web/平台：真实浏览器/容器（linux/amd64+arm64）冒烟与安全测试（PLAT-03）；三平台系统代理/WSL 文件集成/托盘/通知点击/文件管理器集成真机验证（PLAT-02）。

### EXT-07 真实外部样本与异常样本复验
- [ ] IMP-01：真实客户端导出样本（SecureCRT/FinalShell/Xterminal/XPipe/UniTerm/Netcatty/RDM/mRemoteNG/Tabby/WindTerm/Xshell 等）全量导入复验；当前为合成 fixture。
- [ ] 真实外部 MCP/网络/同步服务与三设备同步收敛（SYNC-01 CNB 契约、SYNC-02 三设备收敛+墓碑、覆盖恢复安全副本）+ 真实客户端异常/取消/断线路径；真实平台通知/菜单/SSH 密码提示等交互复验。

## 2. S4 仍保留的非外部边界（代码/产品完整度）

这些是 S4 表内已按任务定义完成或部分完成，但若按“完整产品/完整协议”标准仍有缺口：

- [ ] **TERM-05 / TERM-03：Kitty 更完整协议扩展**：动画帧、Unicode 占位符等未实现；当前完成 PNG/JPEG/raw RGB/RGBA、分块多 id、`o=z` zlib、`a=q`、`a=t`/`a=p` 放置、相对位置/像素偏移/裁剪/层级/placement id、按 placement/区域/数据删除、24 个 checked-in fuzz 语料 + 1,200 轮确定性 fuzz；仍无逐像素截图断言。
- [ ] **FILE-02：SQL/CSS 完整解析器**：当前是轻量词法安全格式化器，不是完整 SQL AST/CSS parser；若要求完整语法树/语义格式化需单独立项。
- [ ] **FILE-03：Markdown 高级布局**：源行高仍为估算，复杂同线嵌套/表格/有序列表编号未完整布局，HTML 块只覆盖常见标签子集，预览替换在关闭时写回而非直接写盘。
- [ ] **可选增强**：逐像素视觉回归/截图断言、更多 Kitty/终端协议模糊语料、更多跨平台真实进程/网络异常夹具（需对应环境）。

---

## 3. S5：笔记、服务器工具与数据闭环（全部未完成）

### S5-0 笔记系统
- [ ] **NOTE-01**：在现有 `Attoy.Notes`（记录型 CRUD/标签/置顶/校验/1MiB 上限/同步映射/导航页与侧边面板共享 VM/搜索/脏关闭确认）基础上补齐：文件夹树、排序/拖拽/批量删除、修订版本/祖先链合并/冲突副本、Markdown 编辑器/预览/分屏/图片/查找替换/导入导出、独立笔记窗口与恢复测试。
- [ ] **NOTE-02**：关联主机/分组/内联主机标记/主机选择器；关联本机 Markdown/文件夹双向同步（基线指纹/BOM/换行/原子替换/外部修改 `file_conflict` 保留磁盘/草稿冲突副本/本机路径不同步）；AI `@` 笔记提及与上下文；MCP `note_query`/`note_edit` 版本校验；接入同步/备份/搜索；Web 边界说明。
- [ ] **S5-0 验收**：笔记 CRUD/文件夹/标签/版本合并/冲突副本/导入导出/链接文件冲突/同步/AI/MCP e2e；大笔记边界与未保存恢复测试。

### S5-1 服务器监控与远程工具
- [ ] **SRV-01 监控（剩余）**：本地 macOS/Linux/Windows/WSL 采样、远程 Windows、主机信息、GPU（NVIDIA/AMD/ARM）、CPU 核心/磁盘/挂载点、sudo 采样、面板宽度/位置/默认打开、多主机并行、历史持久化。
- [ ] **SRV-02 仪表盘**：多主机卡片/曲线/采样间隔/保留期/自定义面板/批量启停/主机选择器；内存/历史存储上限与虚拟化绘制。
- [ ] **SRV-03 进程（剩余）**：端口列、容器归属、完整命令行/环境变量按需读取、批量动作、Windows 远程进程、采集时间、权限/大小限制详情。
- [ ] **SRV-04 容器**：Docker/Podman/nerdctl/containerd/crictl/CRI-O 探测与上下文/Compose 分组、列表/生命周期/详情/日志/top/usage/镜像/卷/网络/exec 新标签（bash/sh/ash 或自定义）、复制 ID/名称、引擎路径复用、容器文件面板（依赖 FILE-06）。
- [ ] **SRV-05 远程日志/工具窗口（剩余）**：日志跟随（路径/glob 上限/64KiB 行/2MiB/5000 行/取消/不注入终端）、主机信息、每会话独立可移动缩放工具窗口/重复聚焦/关闭取消/会话关闭联动。
- [ ] **SRV-06 批量安全操作**：多主机并发/取消/超时/部分失败汇总/sudo/固定命令参数校验/注入测试/审计。
- [ ] **S5-1 验收**：本地/远程 Linux/Windows/WSL 夹具（可用平台）；monitor 采样/重试/取消；容器 mock/真实 Docker；日志大文件与取消；批量部分失败/注入防护；远程工具窗口 headless UI。

### S5-2 同步、备份与迁移
- [ ] **SYNC-01 CNB**：CNB 仓库/文件条件写实现（参考 Motty `internal/cloudsync`/`internal/gitsmart` 行为，不照搬 Go 代码）；设置项/字段/测试连接/不安全 HTTP 开关/契约测试/错误分类；文档更新。
- [ ] **SYNC-02（剩余）**：`known_hosts` 同步范围与合并规则/测试；远端覆盖恢复（确认、`.before-restore`、恢复后重载页面）；同步冲突/失败报告 UI；共享设置/工具栏记录白名单；Motty 数据导入扩展（triggers/forwards/settings/AI providers/notes 等，只读、预览/跳过报告）；`.mottybak` 兼容评估结论；凭据/密钥同步安全决策文档。
- [ ] **IMP-02（剩余）**：AI 服务商导入（cc-switch/magpie 格式）、`.xresources` 配色导入、JMS/xshell/xftp/外部启动器参数、Markdown/目录关联、Excel 密码列/加密导出边界；URL Scheme 注册脚本更新。
- [ ] **S5-2 验收**：三设备同步收敛 + 墓碑；CNB 契约测试；覆盖恢复安全副本；导入器 fixture/不泄露密码；配置文件同步不覆盖设备项。

### S5-3 AI/MCP 工具闭环与文件收尾
- [ ] **AI-03（第一批）**：会话工具（`list_sessions`/`terminal_open`/`terminal_duplicate`/`session_reconnect`/`session_close`/`terminal_read`/`terminal_send`/`terminal_exec_many`/`terminal_sudo_exec`/`terminal_shell_open`/`terminal_shell_send`/`tool_output_read`）；传输工具（`sftp_stat`/`sftp_checksum`/`transfer_status`/`transfer_cancel`，复用现有 SFTP/SCP 与并发限制）；`forward_start`/`forward_stop`；`host_resources`/`host_activity`；笔记工具（随 NOTE）；输出分页/structuredContent/超时/会话归属与测试。
- [ ] **AI-04 MCP（剩余）**：`mcp-serve` 参数（`--host`/`--allow-tool`/`--transfer-root`/`--allow-sudo`/`--sudo-nopasswd`/`--http-client`/`--revoke-http-client`）；按令牌主机+工具范围与权限降级；输出缓存/会话隔离/404 -32001/bridge 重连；按主机授权 UI、活动审计、审计不可用 fail-closed、应用锁/关闭窗口联动、全部允许风险确认；真实外部 MCP 客户端端到端测试。
- [ ] **FILE-05（剩余）**：传输队列跨重启恢复；压缩进度/覆盖合并策略；sudo 全操作（上传/归档/权限/属主/续传/时间）与真实 sudo fixture e2e；SCP 属主/校验和/压缩/旧版兼容；双栏子标签管理/状态恢复/框选/批量另存为/显示列设置；子目录搜索独立连接与结果操作。
- [ ] **TERM-04**：ZMODEM/TRZSZ/XMODEM/YMODEM 解析与文件传输、进度/取消/安全路径/不覆盖/拖拽集成、协议互操作测试；串口控制器可用后接入 CONN-04 测试。
- [ ] **FILE-06（容器部分）**：容器文件面板（依赖 SRV-04），浏览/上传/下载/重命名/删除走固定容器命令/参数校验。
- [ ] **S5-3 验收**：真实 MCP 客户端完成会话/终端/传输/转发/笔记工具与审批拒绝路径；MCP 权限/会话隔离/审计测试；sudo/压缩/队列/双栏/ZMODEM 测试；性能基线扩展（大文件/SFTP）。

---

## 4. S6：连接协议与安全扩展（全部未完成）

### S6-0 SSH、连接复用与网络
- [ ] **CONN-01（剩余）**：CA 证书校验（`@cert-authority`）、未知证书确认/retrust UI、主机密钥算法选择器、StrictHostKeyChecking 映射；自定义 agent socket/默认密钥发现/`IdentitiesOnly`/agent 转发实际通道/SetEnv；登录后堡垒机自动菜单（等待、TOTP 逐位、正则、手动接管、失败重试、测试连接含 OTP）；与 Tmds.Ssh 能力核对/必要 adapter 扩展与 e2esshd 集成测试。
- [ ] **CONN-02**：在已实现的复制标签/窗格 `ISshSession` 共享引用计数基础上，补单通道/断开回退、tmux/zellij 标签识别/恢复、完整会话管理器 UI 与冲突处理。
- [ ] **CONN-11（剩余）**：转发自动启动选项/复制规则/主机删除保护/IPv6/端口冲突策略/`no_proxy`/本地终端代理/系统代理跟随/连接历史与错误分类/诊断导出；转发状态事件与 MCP 联动。
- [ ] **SEC-02（剩余）**：保险库条目管理（查看/编辑/复制/分组/搜索/旧格式迁移/便携仅主密码策略）、OTP 主机绑定/复制/参数、自动填充规则排序/导入导出/每会话状态/规则测试。
- [ ] **S6-0 验收**：CA/retrust/算法/agent 转发/login 步骤/e2esshd 与真实 OpenSSH 互操作；连接复制/共享/回退测试；代理/转发/网络错误分类测试；保险库/OTP/自动填充安全测试。

### S6-1 设备与文件协议
- [ ] **CONN-03 Telnet**：选项协商、自动登录提示（用户名/密码等按边界）、`telnet://`、明文警告、MCP 设备控制台语义；loopback 测试服务器。
- [ ] **CONN-04 串口**：端口枚举/线路参数/数据位校验停止位流控/毫秒时间戳/自动日志/X-YMODEM 联动；跨平台串口层或库选型与测试。
- [ ] **CONN-05 ADB**：`adb` 路径发现、设备检测/无线 connect、`adb shell`、临时 env 脚本清理、失败回退、近似文件列表、流式上传下载、MCP 终端语义。
- [ ] **CONN-06 FTP/FTPS**：显式 TLS 默认、隐式 FTPS、拒绝降级、明文警告、被动模式、独立会话、接入文件面板/双栏/队列/属性；FileZilla 导入；loopback FTP/FTPS 服务测试。
- [ ] **FILE-06（FTP/ADB）**：FTP/ADB 文件面板与传输复用现有 `IFileBackend`/传输队列，明确近似属性与失败边界。
- [ ] **S6-1 验收**：每个协议有真实或 loopback fixture 连接/终端/文件/断开/错误测试；明文警告/拒绝降级/临时清理/超时/取消；主界面协议选择/新建主机/测试连接可用；文档边界。

### S6-2 高级通道与长尾评估
- [ ] **CONN-07 Mosh**：SSH bootstrap/mosh-server 握手、UDP 传输、SSP 预测、locale、关闭清理、无 SFTP/转发/监控边界提示；真实 mosh-server 1.4 loopback 验证。
- [ ] **CONN-09 X11（外置）**：SSH X11 通道请求、会话 cookie 校验替换、X11 服务端自动/仅外置探测、失败降级与主机选项；外置 X server 联调或 headless 验证；内置 X 服务端排 S8。
- [ ] **CONN-10 SSH 浏览器/本地代理**：Chromium 家族探测/临时 profile/SOCKS5 隧道/清理；本地 HTTP 代理反向暴露到远端回环/环境变量与 Docker 配置恢复/自动停止/MCP `local_proxy_*` 工具；UI 面板与安全边界。
- [ ] **AI-03（第二批）**：`rzsz_upload`/`rzsz_download`/`rzsz_status`、`local_proxy_status/start/stop/test` 工具与审批/可见终端限制/超时。
- [ ] **CONN-08 评估**：ET `etterminal` 协议与真实服务器评估报告；如投入可控则实现，否则记录有据差异与替代方案（在 S8 决策）。
- [ ] **CONN-12（剩余）**：主机管理细节（标签筛选 chips、批量编辑、隐私掩码、按协议筛选、排序/最近使用、连接共享设置、密码列导入边界）。
- [ ] **S6-2 验收**：Mosh/SSH 浏览器/本地代理/X11 外置各自有真实/loopback 验证与失败路径；本地代理恢复命令与 Docker 配置测试；MCP 工具接入；性能/安全测试。

---

## 5. S7：远程桌面（DESK-01 spike 已完成，其余未完成）

- [ ] **DESK-02 统一框架**：桌面会话接口/标签模型/缩放适应·100%·平移/全屏浮动栏停靠/焦点捕获释放/只读/纯画面/剪贴板同步策略/文件与图片接收确认/RTT 状态/重连/证书存储/SSH 隧道/隐藏标签停流/IME/指针滚轮键盘/剪贴板反转与安全提示。
- [ ] **DESK-03 VNC**：RFB 3.3/3.7/3.8、None/VNC Auth/RealVNC RA2（RSA-AES）、Raw/CopyRect/RRE/Hextile/ZRLE、扩展桌面尺寸/显示器选择、文本剪贴板、只读、SSH 隧道、证书 pin、`vnc://`、真实服务互操作（TigerVNC/RealVNC 或 fixture）与边界文档。
- [ ] **DESK-04 RDP**：按 ADR-007/spike 结论实现完整 RDP 能力（TLS/NLA/CredSSP/证书 pin、图形管线/编码/解码、显示大小/DPI/多显示器、剪贴板文本/图片/文件接收确认、音频/麦克风、RDPDR 共享文件夹、Mac 键位映射、Alternate shell、`rdp://` 参数 shell/width/height/resolution/size、连接结束/服务器登出不自动重连、SSH 隧道、质量/带宽设置）；真实 Windows/xrdp 互操作与模糊/恢复测试。
- [ ] **DESK-07**：主机编辑器桌面字段（质量/缩放/音频/共享文件夹/Alternate shell/只读/剪贴板/分辨率）；URL scheme（`rdp://`/`rdp+ssh://`/`vnc://`/`vnc+ssh://`/JMS 如适用）与协议注册；桌面证书记录/备份/同步边界。
- [ ] **DESK-05 SPICE**：QEMU 5930/TLS 证书 pin、QXL 显示解码（QUIC/LZ/GLZ/LZ4/JPEG）、指针/键盘/光标、剪贴板/resize（vdagent）、ticket 密码、SSH 隧道、`spice:` 条目与边界；真实/loopback 验证。
- [ ] **DESK-06 桌面 AI/MCP**：`desktop_screenshot`/`desktop_act`（千分比坐标、动作序列、按键释放、停止/超时、风险审批、外部 MCP 屏幕共享同意）、与 UI 浮层/Host 授权集成测试。
- [ ] **AI-03（desktop 部分）**：工具注册/审批/审计/输出边界；与统一框架/会话生命周期一致。

---

## 6. S8：平台发布、Web 与终验（未完成）

- [ ] **PLAT-01（剩余）**：Apple 签名/公证、Windows 签名、Inno Setup 实编、Linux deb/rpm/AppImage 产物稳定；Homebrew cask/Scoop 清单；Velopack 或自更新器原地/差分升级与便携版数据保留；更新管理/更新日志/版本说明；三平台安装/升级/卸载/冒烟回归；CI 发布 secrets 与产物校验。
- [ ] **SEC-01**：Touch ID/Windows Hello 解锁/失败回退/全窗口应用锁覆盖/独立窗口锁状态。
- [ ] **PLAT-02（剩余）**：WSL 完整文件集成/路径映射、系统代理跟随/本地终端代理、三平台真机 IME 验证（含 Windows 拼音、macOS、Linux）、Wayland/X11/托盘/通知点击聚焦/文件管理器集成细节。
- [ ] **CONN-08 ET**：按 S6 评估结论实现或记录有据差异/替代方案。
- [ ] **CONN-09（内置 X 服务端）**：核心/SHAPE/RENDER/XKEYBOARD/EWMH/XIM 与窗口呈现；按资源与真实需求评审后实施。
- [ ] **WB-07（完整无障碍）/PLAT-04（剩余）**：Automation 全角色/状态/高对比/缩放/键盘导航三平台真机验证；i18n 用户可见文案迁移与三语一致/占位符自动化已完成（4,034 key），母语人工校对仍为发布前边界；性能/内存/启动/终端/SFTP/转发/远程桌面基准扩展；Kitty/协议 fuzz 语料已扩至 24 个 checked-in + 1,200 轮，仍可继续扩展；Windows CI 夹具受 Unix PTY 限制，保留明确手工清单。
- [ ] **PLAT-03**：ASP.NET Core relay（静态页面 + WebSocket/HTTP 会话代理 + `/sync` 同步 relay/数据目录）；浏览器前端（先 SSH 终端 + SFTP 文件 + 监控/AI 最小闭环）；`MOTTY_PASSWORD`/`MOTTY_SECURE_COOKIES`/TLS 反代/登录会话安全/容器 `/data` 卷；Docker linux/amd64+arm64；Web 能力边界文档（不含本机文件功能/桌面专属功能/MCP 限制等）；真实浏览器/容器冒烟与安全测试。
- [ ] **全量回归**：默认/夹具/三平台 CI/打包冒烟；性能基线对比；安全威胁模型/审批绕过/MCP/桌面/同步/备份；文档与路线图全部勾选与证据；无占位页/假按钮/死设置；发布候选与发布说明。

---

## 7. 建议推进顺序

1. **先补外部验证基础设施**：Windows 真机/CI 清单落实（`.cmd/.bat` shim 与 DPAPI 实际通过、`docs/windows-validation.md` 勾选）、三平台无障碍/高对比/缩放/通知手工验证、人工翻译校对；这些不需要新增架构但阻塞“完全完成”判定。
2. **真实第三方 CLI 互调**：优先安装并验证本机可用的 6 个 CLI（若不可安装，明确记录为外部边界，不用脚本化测试冒充真实互调）。
3. **S5 高价值闭环**：NOTE-01/02 → SRV-01/03/04/05 → SYNC-02/CNB/IMP-02 → AI-03/04 → FILE-05/TERM-04。
4. **S6 协议扩展**：先 CONN-01/02/11、Telnet/串口/ADB/FTP、Mosh/外部 X11/本地代理；ET 评估与 CONN-12 收尾。
5. **S7 远程桌面**：先 DESK-02 统一框架与 VNC，再 RDP 生产后端/互操作、SPICE、DESK-06/07/AI-03 桌面工具。
6. **S8 发布/Web**：PLAT-01 签名安装升级、SEC-01/PLAT-02 平台长尾、PLAT-03 Web/relay/Docker、全量回归与发布候选。

## 8. 完成判定（DoD）提醒

- 不把脚本化 mock、Headless、模型单测直接写成“真实平台/真实 CLI/真机已验证”。
- 每个勾选项必须附：代码入口、测试命令与结果（默认/夹具/平台）、手动验证记录或 CI 链接；涉及凭据/网络/远程命令继续保持固定文本、参数校验、超时/取消、审批/审计与不泄露秘密。
- 完成后同步更新 `docs/roadmap.md` 勾选、`docs/features.md` 能力与边界、`README.md`/`docs/architecture.md`/`docs/testing.md` 快照（如指标变化），并在 `docs/roadmap.md` 第 6 节追加批次记录。
