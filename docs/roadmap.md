# Attoy 现状分析、Motty 对标与实施路线图

> 版本：v1.5（2026-12-31 批次 21 / S5-0 并发与交互修补后）
> Attoy 基线：`4ee49b1`（2026-12-27 初始基线）；当前状态以 2026-12-31 工作树/最近提交为准
> Motty 基线：`283281b3`（Motty `0.5.5` 后 2 个提交，Go 1.26 + Viva）
> 用途：描述当前系统真实状态，给出与 Motty 0.5.5 的能力差距矩阵，并按可执行批次安排后续阶段。
> 配套文档：[`features.md`](features.md)（当前功能与边界）、[`architecture.md`](architecture.md)（模块职责）、[`testing.md`](testing.md)（验证基线）、[`packaging.md`](packaging.md)（发布）、[`adr/README.md`](adr/README.md)（已实现契约）。

---

## 0. 执行摘要

### 0.1 结论

Attoy 已经不是早期垂直切片，而是一个**可日常使用的跨平台 SSH 工作台**：SSH 认证/跳板/代理/四类转发、自绘终端、SFTP/SCP 文件面板与传输队列、内置编辑器、密钥链/OTP/自动填充/保险库、工作区模板、记录级同步与加密备份、AI Ask/Agent + 审批门、HTTP/stdio MCP、Linux 远程监控/进程、17 个客户端导入器、三平台 CI/打包均已打通；S5-0 笔记产品（NOTE-01/02）已补齐文件夹树/修订合并/冲突副本/Markdown 编辑器/本机 Markdown 与文件夹双向同步/主机关联/AI 提及/MCP 工具；构建 0 警告，默认测试 648 通过（681 总数，33 项外部/夹具跳过）。

但与 Motty 0.5.5 相比，仍有**完整的 4 大能力域缺口**和若干高频体验收口项：

1. **笔记产品**已补齐 S5-0（NOTE-01/02 代码/自动化完成；真实外部 MCP 客户端 e2e 与三设备外部同步环境仍归 S9）；
2. **远程桌面**：VNC / RDP / SPICE、统一桌面框架与桌面 AI 工具完全空白；
3. **非 SSH 连接协议与终端内通道**：Telnet、串口、ADB、FTP/FTPS、Mosh、ET 仅有枚举/字段；X11 转发、SSH 浏览器、本地代理隧道、容器终端/文件均未实现；
4. **服务器工具长尾**：监控仅 Linux SSH 资源与进程最小闭环；缺少本地/Windows/WSL 监控、多主机仪表盘、容器生命周期与文件、远程日志、主机信息、批量安全工具；
5. **AI/MCP 与同步/迁移的深度**：AI 工具现有 22 个（外部 MCP 20 个，其中 `note_edit` 仅 all 暴露），缺少会话/多主机/持久 Shell/sudo/输出分页/传输状态/桌面/本地代理等 Motty 工具；MCP stdio 缺少 `--host`/`--allow-tool` 等按客户端限制；同步缺 CNB 后端、`known_hosts` 同步与更多 Motty 记录导入。

此外，工作台定制（工具栏停靠、通用侧边面板/独立窗口、主题编辑器与 200+ 配色）、终端高级能力（内联图片、ZMODEM/TRZSZ/XMODEM/YMODEM、连字/光标拖尾/win32-input-mode/字符集、SSH PowerShell 与完整触发器）、编辑器（语法高亮、更多格式化）、文件工作台（sudo 全操作、队列恢复、压缩进度、框选/显示列）以及平台发布（真实签名/公证、安装器、包管理器、原地更新、Web/relay 浏览器版）仍未补齐。

### 0.2 关键数字（本轮实测）

| 指标 | 结果 |
| --- | --- |
| 构建 | `dotnet build Attoy.slnx --nologo`：**0 警告 0 错误**（`TreatWarningsAsErrors=true`） |
| 默认测试 | `dotnet test Attoy.slnx --no-build`：**648 通过 + 33 跳过 = 681**（跳过为 31 个 e2esshd gated 测试、1 个 Windows DPAPI 测试与 1 个 Windows scripted CLI 测试） |
| 夹具测试 | 679 通过 + 2 跳过（Windows DPAPI + Windows scripted CLI）= 681；`go test ./...` 通过；见 [`testing.md`](testing.md) |
| 代码规模 | `src` 80,315 行 + `tests` 28,968 行 = **109,283 行**（C# + AXAML，482 个文件，不含 bin/obj；`spikes/rdp-poc` 不计入） |
| 工程规模 | 13 个源码项目（含 `Attoy.Notes`）+ 1 个测试项目；118 个测试源码文件（含 AssemblyInfo）；681 个 `[TestMethod]` |
| 界面与设置 | 13 个可见真实页面（含笔记，无隐藏占位）；131 项设置（33 共享 / 98 设备级）；13 个设置分类；4,187 个三语 key；46 个 AXAML / 1,044 处 `{loc:Loc}` |
| Motty 对照规模 | 86 个 `internal` 包；`workbench` 1,130 个 Go 文件（782 个非测试）；`internal` 非测试 Go 约 53.4 万行、测试约 22.5 万行；`go test` 约 5,511 个测试函数 |
| Motty 基线提交 | `283281b3`（版本 `0.5.5`，v0.5.5 后 2 个修复提交） |

### 0.3 建议路线（摘要）

按“**先高频闭环与工程收口，再数据/服务端能力，再连接协议与远程桌面，最后平台发布/Web 终验**”推进：

| 阶段 | 主题 | 相对窗口 | 核心功能 |
| --- | --- | --- | --- |
| **S4** | 基础与高频体验收口 | W1–W10 | 工作台定制/主题、终端生产力（Shell 集成、行内命令块、内联图片、触发器/高亮/日志/补全）、编辑器语法高亮/Markdown/健壮性、AI 助手产品化、CLI 模型/隔离、首批导入器、隐私/安全文档与工程基线 |
| **S5** | 笔记、服务器工具与数据闭环 | W9–W18 | 笔记库与集成、监控/多主机仪表盘/进程/容器/日志/批量工具、CNB 与同步备份收尾、Motty 导入扩展、AI/MCP 工具矩阵第一批（会话/终端/传输/转发/笔记/主机资源）、文件收尾与 ZMODEM 系列 |
| **S6** | 连接协议与安全扩展 | W17–W28 | SSH 认证/CA/agent 转发/连接复用、Telnet、串口、ADB、FTP/FTPS、Mosh、ET、X11 外置转发、SSH 浏览器、本地代理隧道、端口转发收尾、保险库/OTP/自动填充管理、FTP/ADB/容器文件整合 |
| **S7** | 远程桌面 | Spike W8–W10；实现 W22–W38 | RDP 路线 spike、统一桌面框架、VNC、RDP、SPICE、远程桌面链接/证书/SSH 隧道、桌面 AI/MCP 工具 |
| **S8** | 平台发布、Web 与终验 | W34+ | 签名/公证/安装器/包管理器/更新管理、生物识别/系统代理/WSL/无障碍终验、内置 X11/ET 等长尾、Web/relay + Docker、全量性能/安全/回归验收 |
| **S9（并行）** | 外部验证与人工验收线路 | 贯穿 S4–S8 | 真实 Windows/WSL/PowerShell/ConPTY/IME；三平台无障碍/高对比/缩放/通知点击/逐控件焦点快捷键；其余第三方 CLI 与真实云端点；i18n 母语人工校对；真实外部服务/协议/设备互操作；CI 夹具与视觉稳定性观察 |

> 窗口按“2 名主力开发 + 0.5–1 名测试/工程”并行估算（S5/S6、S6/S7、S7/S8 有重叠批次）；若只有 1 名开发串行推进，整体日历约延长 1.5–2 倍。人周估算见第 5.1 节，时间仅作计划参考，不是承诺。

### 0.4 状态标记与已完成基线

**标记约定**：`[x]` / ✅ = 已完成（有代码/测试/文档证据）；`[ ]` / ⬜ = 未完成（完成后改为 `[x]` 并附证据）。2026-12-29 按深度审计复核修正批次 11 中夸大勾选项（见批次 12；S4-0 i18n C# 动态文案仍保留未勾选）。

> **当前状态阅读说明（批次 21 + S5-0 补丁）**：第 1、2、3 节为当前状态（已按批次 21 实测更新）；第 6 节是历史执行日志，早期批次（尤其批次 1–14）及批次 19/20 的“未闭环/未实现/现状”仅代表当时快照，不代表当前状态，当前请以第 3 节勾选与批次 21 记录为准。第 3.3–3.7 节只记录代码实现与自动化验收；受真实 Windows/三平台/其余第三方 CLI/人工翻译校对等外部环境限制的验证统一移入 **3.9 S9 外部验证与人工验收线路**；全部 S5–S8 未完成代码项与外部验证项另见 [`TODO.md`](../TODO.md)。

**已完成基线（截至 `4ee49b1`）**：

- [x] ✅ 配置与存储底座：SQLite `config.db`（records/local/meta、WAL、HLC、墓碑、合并、快照、`.before-restore`、`OpenShared`）、131 项设置（33 共享 / 98 设备级）、多窗口数据共享。
- [x] ✅ 安全与凭据：AES-256-GCM + Argon2id 保险库、三平台系统密钥库与文件回退、应用锁、密钥链/OTP/身份/自动填充、known_hosts/`accept-new`、登录后多步 expect/send、日志/诊断脱敏。
- [x] ✅ SSH 与网络：密码/私钥/agent/Kerberos 标志/多问 KBI/PPK/用户证书/FIDO2、多级跳板、SOCKS5/HTTP CONNECT 代理、ProxyCommand、四类端口转发（状态/流量/Waiting 续启）、连接日志/超时/保活/重连。
- [x] ✅ 终端与工作区：自绘 VT 终端核心与交互、查找/链接（自动识别链接可关闭，OSC 8 保留）/粘贴审查/11 套配色、多标签/分屏/广播/竖排侧栏/命令面板/自定义快捷键/会话恢复、五种工作区布局模板与保存/排序/恢复、单实例/多窗口/托盘/全局热键/通知/更新检查。
- [x] ✅ Shell 生产力：本地/SSH Bash/Zsh 私有 Shell 集成（含 bash<4.4 DEBUG trap）、本地 PowerShell 提示符/目录、命令块侧栏、高亮规则/基础触发器/快捷命令变量模板、输出日志（手动/自动/目录/时间戳/轮转大小/保留数/敏感跳过）、会话日志、`.cast` 录制回放、命令历史/补全、输入兼容审查、密码提示自动填充。
- [x] ✅ 文件工作台：SFTP/SCP 面板与双栏多标签、队列/续传/暂停/重试/并发槽/修改时间保留、压缩上传回退、递归文件夹传输、传输历史（搜索/筛选/导出/批量重试）、位置书签同步、权限/属主/属性/强制删除/冲突覆盖/文件名校验/系统显示/本地拖出/受限 sudo。
- [x] ✅ 内置编辑器（基础能力）：多标签工作区、15 编码/往返校验、查找替换、行操作/跳转/自动换行/缩进/括号配对/智能 Enter、行列与括号匹配、行号/当前行高亮、代码折叠、JSON/XML/花括号格式化、按文件检测 Tab/空格缩进、Myers diff、外部编辑器、Markdown 分栏预览（含任务列表/脚注/行内与表格图片/安全 HTML/代码高亮/查找与复制全文）、只读图片预览、保存前哈希冲突、可配置文件预览上限（默认 20MB，0 不限制）、本地保存保留 Unix 权限与符号链接（语法高亮等高级项见 FILE-01–04）。
- [x] ✅ 备份与同步：`.attoybak` 加密备份/恢复、14 类记录级同步（含笔记/文件夹/修订记录）、HLC/墓碑/客户端加密、跨进程锁/失败分类、WebDAV/S3/Gist/Gitee/Gitea/GitLab 六后端、设置页 UI、Motty `config.db` 只读导入（host/snippet/highlight/known_hosts/schemes）；笔记本地路径/草稿仅存设备本地表且不进入同步/备份。
- [x] ✅ 笔记系统（S5-0 NOTE-01/02）：见 3.4 S5-0 与第 6 节批次 19/20；域模型/仓库/修订与祖先链合并/冲突副本、文件夹树/标签/固定/排序/拖拽/批量删除、Markdown 编辑/预览分屏/工具栏/语法高亮/滚动同步/图片/查找替换/导入导出、主机关联/内联标记/本机 Markdown·文件夹双向同步、AI 提及与 MCP `note_query`/`note_edit` 版本校验。
- [x] ✅ AI 与 MCP：11 个 AI 预设、OpenAI 兼容/Anthropic 客户端、Ask/Agent/审批门/风险分级/脱敏/取消/会话历史（搜索/基于单条消息继续分支）/`@` 多终端/本机自定义指令（≤256）/Office 附件文本提取/联网工具/审计、22 个工具、服务商推理档位与思考过程展示/持久化、整条消息复制、7 个 CLI 适配器（发现/隔离/认证检查/登录终端/MCP 工具桥/兼容探测）、HTTP MCP + `mcp-serve` + `mcp-bridge` + 命名令牌/访问级别/15 客户端预设。
- [x] ✅ 监控与远程进程：SSH Linux 资源采样、监控台页、终端侧边监控、进程列表/详情/信号/renice 固定命令与确认。
- [x] ✅ 导入、互操作与平台：17 个主机导入器（OpenSSH/PuTTY/Xshell+`.xts`/MobaXterm/WinSCP/WindTerm/Electerm/Tabby/Excel/SecureCRT/FinalShell/Xterminal/XPipe/UniTerm/Netcatty/RDM/mRemoteNG）、SSH Config 双向同步、快捷命令/高亮/触发器导入导出、`attoy://`/`ssh://`/`.xsh`/CLI 参数、协议注册脚本、三平台自包含打包与 CI/Release、GitHub Releases 更新检查。
- [x] ✅ 工程验证：`dotnet build Attoy.slnx` 0 警告 0 错误；默认测试 648 通过 + 33 跳过 = 681；`Localization` 三语资源键一致性测试（4,187 个 key，全部 XAML 视图资源化）；Headless UI 冒烟（窗口/导航/设置/命令面板/真实 PNG 视觉基线/主题调色板/设置定位/诊断预览/首窗口与内存指标）；3 条核心性能基线（终端吞吐/SQLite 提交/MainWindow 构造）及新增本地传输/替换/流吞吐基线；ADR-001/002/003/007 与当前状态文档已落地；RDP 真实 FreeRDP TLS+NLA+位图/输入 PoC（`spikes/rdp-poc`）通过。

> 说明：S4–S8 代码/自动化线路中已完成的基线/前置子项用 `- [x] ✅` 标出，尚未完成的代码差距保持 `- [ ] ⬜`；受真实环境/人工限制的验证见 3.9 S9（EXT-01–EXT-07），必须在 S9 单独关闭后才可写“已通过真机/外部验收”。完成整项后改为 `- [x] ✅` 并在第 6 节记录证据。

---

## 1. 当前系统现状

### 1.1 验证基线（2026-12-31 批次 21，本机 macOS arm64）

```sh
export PATH="$HOME/.dotnet:$PATH"
dotnet build Attoy.slnx --nologo
# -> 成功，0 个警告，0 个错误

dotnet test Attoy.slnx --no-build --nologo
# -> 通过: 648，跳过: 33，总计: 681，约 21s

# 启用 e2esshd 夹具
set -a; source artifacts/ssh-fixture.env; set +a
dotnet test Attoy.slnx --no-build --nologo
# -> 通过: 679，跳过: 2，总计: 681
```

e2esshd 夹具本轮已复验：`679 通过 + 2 跳过 = 681`（Windows DPAPI + Windows scripted CLI 跳过）；Go 夹具 `go test ./...` 通过；RDP spike PoC `./spikes/rdp-poc/run-poc.sh` 输出 `POC_OK`。详细命令与边界见 [`testing.md`](testing.md) 与 ADR-007。

### 1.2 架构与模块职责

| 项目 | 当前行数（C# + AXAML） | 职责 |
| --- | ---: | --- |
| `src/Attoy.App` | 55,357 | Avalonia 12 桌面应用：13 页面（含真实笔记）、自绘终端、文件面板/双栏/编辑器、转发/跳板/代理/密钥链/已知主机/监控/工作区/快捷命令/会话日志/设置、AI 助手/审批/hooks/工具/审计、MCP 宿主、托盘/热键/多窗口/更新/诊断 |
| `src/Attoy.Notes` | 1,170 | 笔记域模型/校验/仓库/修订与祖先链三路合并/冲突副本、本地草稿与链接状态、内联主机标记与主机关联（`Note`/`NoteFolder`/`NoteRevision`/`NoteValidator`/`NoteMergeService`/`NoteRepository`/`NoteLocalStateStore`） |
| `src/Attoy.Core` | 4,835 | 记录/设置注册表、主机/转发/跳板/代理/快捷命令/工作区/高亮/触发器/身份/自动填充/命令历史/日志模型与 Catalog；JSON 补丁；数据目录解析 |
| `src/Attoy.Protocols.Ssh` | 2,822 | Tmds.Ssh 0.91.0 适配：会话、known_hosts、PPK、SFTP/SCP、四类转发、ProxyCommand、代理隧道、exec、Shell 集成启动器、流量统计 |
| `src/Attoy.Terminal` | 2,738 | 自绘 VT/xterm 解析核心、输入编码、搜索/选区、配色方案、高亮、输入兼容性检查/可关闭自动链接识别 |
| `src/Attoy.Sync` | 2,237 | `.attoybak` 加密备份/恢复；记录级同步引擎（含 `NoteSyncReconciler` 笔记祖先链融合/冲突副本）；WebDAV/S3/GitHub Gist/Gitee/Gitea/GitLab 六后端；Motty 数据只读导入 |
| `src/Attoy.Import` | 3,079 | 17 个主机导入器（OpenSSH/PuTTY/Xshell/MobaXterm/WinSCP/WindTerm/Electerm/Tabby/Excel/SecureCRT/FinalShell/Xterminal/XPipe/UniTerm/Netcatty/RDM/mRemoteNG）、旧编码回退与 SSH Config 同步 |
| `src/Attoy.Infrastructure` | 1,103 | SQLite `config.db`（records/local/meta、WAL、HLC、墓碑、合并、快照、恢复副本、`OpenShared`）与 `session-log.db`（筛选/保留期清理） |
| `src/Attoy.Security` | 1,056 | AES-256-GCM 保险库、Argon2id 主密码、应用锁、macOS SecItem / Windows DPAPI / Linux secret-tool / 文件密钥库 |
| `src/Attoy.Ai` | 3,720 | 服务商/模型/Catalog/HTTP 客户端、11 个预设、附件（文本/图片/Office Open XML 文本提取）、7 个本机 CLI 适配器与事件解析、风险分级、审批门、上下文脱敏、兼容性探测 |
| `src/Attoy.Remote` | 888 | 远程资源固定脚本采样与有界解码、进程固定命令/解析 |
| `src/Attoy.Mcp` | 887 | MCP JSON-RPC 2.0 会话、HTTP 服务、stdio 服务、桥接、命名令牌与访问级别、15 个客户端配置预设 |
| `src/Attoy.Protocols.Local` | 423 | Porta.Pty/ConPTY 本地 Shell、Shell 探测、本地 Bash/Zsh/PowerShell 集成钩子 |
| `tests/Attoy.Tests` | 28,968 | MSTest 4 单元/VM/Headless UI/PNG 视觉基线/性能/吞吐/夹具 gated 测试 |

当前合计：`src` 80,315 行 + `tests` 28,968 行 = **109,283 行**（482 个 C#/AXAML 文件，不含 `bin`/`obj`；`spikes/rdp-poc` Go/C PoC 不计入）。

### 1.3 已打通的端到端能力（按域，✅ 已完成）

- ✅ **配置与存储**：`config.db` 记录库（HLC、90 天墓碑、字段级 patch/合并、乐观并发、快照、`.before-restore`、跨进程 `OpenShared`）、131 项设置（33 共享/98 设备，类型/范围/枚举校验、共享/设备语义）、真实 `NoteRepository` 记录存储、多窗口数据共享。
- ✅ **安全与凭据**：AES-256-GCM + Argon2id 保险库、三平台系统密钥库与文件回退、应用锁、密钥链（Ed25519/导入导出/OTP/部署 `authorized_keys`）、TOTP/HOTP、身份与自动填充规则、密码提示候选、known_hosts 读写（含通配/否定/哈希/`@revoked`/`@cert-authority` 行保留）、`accept-new`、日志/诊断脱敏。
- ✅ **SSH 与连接**：密码/加密私钥/agent/Kerberos 标志/多问 keyboard-interactive/PPK v2-v3/用户证书自动发现/FIDO2（系统 agent）；多级跳板链；命名 SOCKS5/HTTP CONNECT 代理与全局默认代理；`ProxyCommand`；四类端口转发（状态机、真实流量、Waiting 续启、会话清理）；登录后多步 expect/send；连接阶段日志/耗时/取消/超时/保活/重连。
- ✅ **终端与工作区**：自绘 VT（SGR 16/256/真彩、备用屏、有界/无限回滚、宽/组合字符、重新布局、括号粘贴、鼠标 X10/SGR/urxvt、焦点上报、Kitty 键盘基础/CSI-u、OSC 0/2/7/8/52、DECSCUSR、同步输出延迟）；选择/复制/粘贴审查/查找高亮/链接（自动识别 HTTP/HTTPS/文件路径，可在设置中关闭并保留 OSC 8）/字号/11 套配色/字体/背景图/透明度；多标签、分屏、广播、竖排标签、命令面板、可自定义快捷键、会话恢复、Toast/通知/托盘/全局热键/多窗口/单实例；工作区五种真实布局模板、保存当前布局、排序与恢复。
- ✅ **Shell 生产力**：本地/SSH Bash/Zsh 私有 Shell 集成（含 bash<4.4 DEBUG trap）、本地 PowerShell 提示符/目录集成；命令块侧栏（OSC 133）；高亮规则（10 内置 + 自定义）；输出触发器（基础动作/捕获组/冷却/每会话一次）；快捷命令（变量模板/分组/导入导出）；输出日志手动开关与轮转 + 自动输出日志（目录/行首时间戳/单文件 MB 轮转/保留文件数，敏感登录终端不自动记录）；会话日志 SQLite（可选输入、类型/状态筛选、JSON/CSV 导出含可选输入、保留天数清理）；`.cast` 录制/回放；命令历史（5000）与内置命令补全；输入兼容性审查；密码提示自动填充。
- ✅ **文件工作台**：侧边本地/远程文件面板、双栏多标签、前进/后退、面包屑/路径输入、懒加载目录树、筛选/隐藏/排序/大目录虚拟滚动、递归子目录查找（20 万项/32 层/5000 匹配）、位置书签（记录级同步/备份）；新建/重命名冲突/普通与强制删除/复制剪切粘贴/拖放/跨本地远程/权限属主/属性与文件夹大小/平台文件名校验/本机文件管理器显示/本地拖出；本地与远端 tar.gz/zip 压缩解压（zip-slip 防护）；传输队列并发 1-4、进度/速度/ETA/暂停/续传（`.attoy-part` + SHA-256 前缀校验）/取消/重试、文件夹递归（100k/128 层）、压缩上传回退、修改时间保留、固定/归档下载目录、另存为、传输历史 500 条（搜索/筛选/导出 CSV·JSON/批量重试/失败定位）；受限 sudo 后端。
- ✅ **内置编辑器**：多标签工作区（复用窗口/脏标签确认/外部编辑监视）、15 编码检测/往返校验/BOM/换行保留、查找替换（大小写/整词/正则/捕获/全部）、行操作/注释切换/跳转行/自动换行/缩进/成对输入/智能 Enter/行列与括号匹配、行号与当前行高亮、花括号代码折叠、JSON/XML（保留注释/命名空间/实体/CDATA/`xml:space`）/花括号语言格式化、按文件检测 Tab/空格缩进、Myers 磁盘 diff、外部编辑器（system/VSCode/Zed/自定义）、Markdown 分栏预览（任务列表 ☐☑/脚注/表格/独立与行内及表格图片/受限安全 HTML/代码高亮/查找/复制全文/滚动同步）、只读图片预览（16MP/32MiB）、可配置文件预览上限（默认 20MB，0 不限制）/本地保存保留 Unix 权限与符号链接/保存前哈希冲突。
- ✅ **备份与同步**：`.attoybak` AES-256-GCM + Argon2id 导出/预览/导入/恢复副本；14 类记录级同步范围（含预留笔记）、HLC 合并、墓碑、客户端加密同步包、跨进程锁、失败分类、启动/防抖/手动同步；WebDAV/S3/GitHub Gist/Gitee/Gitea/GitLab 六后端（HTTPS 不降级、ETag/条件写、重定向安全）；设置页备份/同步/范围/后端 UI；Motty `config.db` 只读导入（host/snippet/highlight + known_hosts/schemes）。
- ✅ **AI 与 MCP**：11 个 AI 预设、OpenAI 兼容/Anthropic 客户端、模型列表/多模态附件、Office Open XML（docx/xlsx/pptx）文本提取与 zip/XML 安全限额；Ask/Agent、审批门与风险分级、上下文脱敏/预算/取消/30 分钟超时、会话历史（新建/重命名/复制/删除/搜索/基于单条消息继续分支）、思考过程折叠展示与本地持久化、整条消息复制、多终端 `@` 提及、本机自定义指令（≤256 字符，附加到 Ask/Agent 系统消息前脱敏）、联网搜索/网页读取（每请求首次审批）、AI 审计（30 天/2000 条/脱敏导出）；20 个工具；7 个本机 CLI 适配器（发现/指定路径/隔离运行/认证检查/登录终端/短期 MCP 工具桥/第三方插件与 OpenCode 兼容探测）；HTTP MCP（默认关闭/回环/bearer/命名令牌/observe-ask-all/审计/15 客户端预设）、stdio `attoy mcp-serve`、`attoy mcp-bridge`。
- ✅ **监控与远程进程**：SSH Linux 资源采样（CPU/内存/Swap/磁盘/网络/负载/uptime/可选 NVIDIA GPU）、监控台页、终端侧边监控；进程列表/搜索/排序/详情/TERM-KILL/renice 固定命令与窗口确认。
- ✅ **导入、互操作与平台**：17 个导入解析器 + 主机页导入器选择器/自动识别/旧编码回退/解锁密码/确认后仅写保险库 + 8 类客户端 fixture 与 Headless 导入 UI；SSH Config 双向同步；Excel 主机目录导出；快捷命令/高亮/触发器导入导出；`attoy://`/`ssh://`/`.xsh`/CLI 参数；单实例/多窗口/`--reuse-window`/窗口状态记忆/托盘/全局热键/系统通知点击回调/URL 协议注册；三平台自包含打包与 GitHub Actions CI/Release；GitHub Releases 更新检查。

### 1.4 明确边界与未实现（证据：`docs/features.md`）

| 领域 | 未实现 / 边界 |
| --- | --- |
| 连接协议 | `HostProtocol` 枚举含 Telnet/Serial/Adb/Mosh/Et/Ftp/Rdp/Vnc/Spice，但非 SSH 连接会明确报「后端尚未接入」；无 X11 通道、SSH 浏览器、本地代理隧道、容器/ET/Mosh 等；复制标签/窗格共享 SSH 连接已实现，但完整连接管理器/单通道回退/tmux·zellij 识别仍缺（CONN-02） |
| 认证与安全 | `@cert-authority` 不实际校验；无 retrust/算法选择器；无自定义 agent socket、默认密钥发现策略、agent 转发实际通道；登录步骤不支持等待/OTP/正则；无 Touch ID/Windows Hello；应用锁不覆盖全部独立窗口；隐私掩码/诊断审核预览/日志清理/AI hooks 校验与脱敏已生效；日志 ZIP 不对旧日志二次脱敏；系统通知点击聚焦回调已接入（macOS terminal-notifier / Linux notify-send --wait / Windows 气泡，缺工具回退普通通知），真实平台通知中心点击仍需真机验证 |
| 终端 | 无 ZMODEM/TRZSZ/XMODEM/YMODEM；完整无障碍（三平台高对比/缩放/逐控件键盘导航）未做；Windows PowerShell/WSL/ConPTY/IME 仅手工清单未执行；输出字符集支持主机编码与右键实时切换；Kitty 分块/多 id/放置/删除/上限与确定性 fuzz 已有测试，更大 Kitty 扩展/语料仍为边界；折叠隐藏行已排除搜索/选区/复制；`show_terminal_rtt` 优先真实 SSH exec RTT、失败回退输入→输出响应延迟；连接复用仅覆盖复制标签/窗格 |
| 编辑器/文件 | SQL/CSS 仍为轻量词法安全格式化器（非完整解析器）；全语言缩进折叠已覆盖（非 AST 折叠）；Markdown 滚动锚点为估算源行高、HTML 块仅常见标签子集/有序列表编号未完整布局、替换关闭时写回；传输队列不跨重启；压缩无精细进度/合并策略；sudo 不支持上传/压缩/权限/属主/续传/时间；容器/FTP/ADB 文件未实现；反向目录同步/WSL 文件映射不完整；无双栏子标签锁定/右侧/跨栏拖放/框选/批量另存为/显示列设置 |
| AI/MCP | 真实第三方 CLI 互调（claude/codex/pi/qoder/codebuddy/antigravity 未安装；仅脚本化真实子进程测试与 7 适配器解析）与真实云端点未验证；AI lifecycle hooks 已实现（设备级 JSON 校验/5s 超时/stdin 脱敏/环境变量/Ask·Agent·工具事件）；`note_query`/`note_edit` 已注册（`note_edit` 外部 MCP 仅 all 暴露，版本冲突不覆盖，遵守本机指纹）；缺桌面/本地代理/rzsz/会话/终端/传输/主机资源 MCP 工具矩阵；MCP stdio 缺 `--host`/`--allow-tool`/`--transfer-root`/`--allow-sudo` 等；无按客户端主机/工具范围；思考过程解析未覆盖所有 CLI 原生输出 |
| 同步/导入 | 无 CNB 后端；无 `known_hosts` 同步范围；无远端覆盖恢复 UI/冲突报告；Motty 导入仅 host/snippet/highlight/known_hosts/schemes，不支持 `.mottybak`、triggers/forwards/settings/AI 等；导入器选择/自动识别/旧编码回退/Headless 已接入，8 类 fixture 通过，但真实客户端导出样本全量未逐一复验；FileZilla 导入随 FTP；无 AI 服务商导入；`.xresources` 仅主题导入 |
| 监控/远程工具 | 仅 SSH Linux 资源与进程最小闭环；后台任务面板（摘要/最近历史/取消全部）已接入监控台；无本地/Windows/WSL 监控、AMD/ARM GPU、sudo 采样、多主机并行/仪表盘/曲线历史；进程缺端口/容器归属/完整命令行与环境变量/批量/Windows；无容器管理/容器终端/容器文件/远程日志/主机信息/批量安全工具 |
| 笔记/远程桌面 | 笔记 NOTE-01/02 已实现（文件夹树/标签/固定/排序/拖拽/搜索/批量删除、修订版本/祖先链三路合并/冲突副本、Markdown 编辑/预览分屏/工具栏/语法高亮/滚动同步/图片/查找替换/导入导出、草稿与独立窗口、主机关联/内联标记/选择器、本机 Markdown/文件夹双向同步（BOM/换行/原子替换/`file_conflict` 冲突副本/路径仅本机）、AI `@` 提及、MCP `note_query`/`note_edit` 版本校验、同步/备份/搜索接入；真实外部 MCP 客户端 e2e 与真实三设备外部同步环境见 S9）；VNC/RDP/SPICE 与统一桌面框架完全空白（RDP 仅有 `spikes/rdp-poc` 真实 FreeRDP TLS+NLA+位图/输入本机 PoC，ADR-007 已评审）；笔记 Web 端边界见 features/ADR-005（无 Web 版，本机路径/选择器/独立窗口等桌面专属能力不暴露） |
| 平台/发布 | 无真实 Apple 签名/公证、Windows 签名与 Inno 实编、Homebrew/Scoop、原地/差分更新；无 Web/relay 浏览器版与 Docker 镜像；无 Touch ID/Hello、系统代理跟随、WSL 完整文件集成、三平台真机 IME 验证；窗口/终端/SFTP 工具栏三作用域已停靠、侧边面板有拖拽独立/回收与关闭确认、窗格内多标签/工具条/草稿标题折叠已实现；三平台无障碍真机与 Windows CI 夹具仍缺 |

> 外部环境验证项（真实 Windows、三平台无障碍/高对比/缩放、其余第三方 CLI、人工翻译校对、真实外部服务/协议/设备互操作、CI 稳定性）统一见 **3.9 S9 外部验证与人工验收线路**与 [`TODO.md`](../TODO.md)；下表相关文字只描述代码现状与差异，不把外部验证误记为已完成。

### 1.5 工程与产品问题（含证据）

| 问题 | 证据 | 影响 | 行动 |
| --- | --- | --- | --- |
| 主 VM 规模已受控 | `MainWindowViewModel.cs` 1,562 行 + partial/4 个协调器（触发器/通知/终端动作/工作区模板）；`SettingsPageViewModel` 主文件 1,716 行 + 9 个设置分类子 VM（含 `AutomationSettingsViewModel`）与 `SettingsOptionCatalog`/`SettingsSearchService`；`FileBrowserViewModel` 568 行 + `FileBrowserModels`/`FileBrowserOperationCoordinator`；`TerminalWorkspaceViewModel` 811 行 + `TerminalWorkspaceTabCoordinator` | 已把设置/窗口/工作区/文件操作职责拆出，主文件可维护 | 新域继续独立项目/协调器（如 Notes/Desktop/Protocols.*）；避免重新堆积到主 VM |
| 基础设施 | `AppServiceFactory` 组合根（`CreateCore` 返回 `AppServicesCore`，失败释放 store）；`AppEventBus` 发布设置/数据/会话/任务事件，`AppBackgroundTasks` 为有界并发/优先级队列调度器（活动/排队快照/进度/按 id 或名称取消/历史/错误/queued-running-completed-failed 事件），监控台/状态栏任务中心展示运行中/排队/最近任务并支持按任务/全部取消；显式工厂无第三方 DI 容器 | 后台任务调度/取消/事件/UI 已统一；无大框架依赖 | 新后台任务必须经调度器注册并发布事件；保持显式组合根 |
| i18n 仍有边界 | 46 个 AXAML 中 40 个含文案视图/对话框共 1,044 处 `{loc:Loc}` 绑定，三语各 4,187 key（key/非空/占位符一致；Headless 覆盖菜单/导航/笔记按钮/设置分类及选项/主题语言刷新）；共享 `Attoy.Core.I18n` 覆盖 App 与域项目用户可见动态文案；`scripts/i18n-audit.py` 仅余 59 处/43 个唯一逻辑/协议/检测用中文字面量（非 UI） | XAML/动态状态/错误/选项已三语可用；AI 辅助翻译仍建议正式发布前母语人工校对 | 新改 UI 必须资源化；`scripts/i18n-audit.py` 与资源一致性测试防回退（`docs/i18n-inventory.md`） |
| 设置与实现一致性 | 131 项设置（33 共享/98 设备）、13 分类；本批新增设备级 `ai_lifecycle_hooks`，并保持 `terminal_sixel_advertise`/`terminal_force_cursor_style`/`terminal_background_blur`/`terminal_word_delimiters`/`startup_hosts`/`close_on_end`/`show_terminal_rtt`/`window_title_follow_session` 的 UI/运行/测试闭环 | 用户误以为功能存在/无法调优 | 新设置必须带运行路径、设置页/搜索与自动化测试 |
| 占位/承诺不一致 | 已无隐藏笔记占位页，13 个页面均为真实页面；笔记同步范围标签为真实“笔记”；本批文档已同步当前状态，第 6 节历史记录已加阅读说明 | 文档/UI 与能力边界需持续同步 | S4-0 规范：未实现入口不暴露；每批更新 `features.md`/本路线图勾选状态 |
| 测试形态 | 681 个 `[TestMethod]`、默认 648 通过/33 跳过、夹具 679 通过/2 跳过；批次 21 新增面板 RevisionId 冲突保存/冲突副本/远程删除保留草稿、文件夹移动/顶层回收、主机搜索过滤、同步三路合并/冲突副本/跨设备收敛测试；批次 19/20 新增笔记域/修订合并/冲突副本/文件与文件夹双向同步/主机关联/AI 提及/MCP 版本校验/同步备份与 Headless 分屏/独立窗口测试；批次 18 新增真实 opencode 本地 mock 互调、Windows `.cmd/.bat` shim 测试计划、Kitty 24 语料+1,200 轮 fuzz、Headless 全页面/设置分类可访问名称/Tab 遍历/三语选项刷新与明暗/尺寸帧、后台调度器/任务中心、命令快捷键注册表测试；Windows CI 不跑 e2esshd（Unix PTY 限制，保留默认套件+Windows-only 测试），视觉基线粗粒度 PNG+签名已统一 Inter 字体，真实平台通知/无障碍/IME 未真机验证 | 真实平台差异仍需人工/CI 观察 | 继续扩 Headless/协议/视觉基线；`docs/windows-validation.md` 保留明确手工清单；CI 视觉签名持续观察 |
| 远程工具安全模式 | 远程采样/进程使用固定脚本/命令、参数校验；AI hooks 仅本机设备级且 5s 超时/脱敏 detail；通知回调不携带 terminal 内容；文档已记录 | 新增容器/批量/日志功能若引入自由拼接会有注入风险 | 所有远程命令继续固定文本/参数校验/超时/取消/审计；安全测试覆盖 |
| 发布未闭环 | 仅更新检查，无真实签名/公证/原地升级；安装器依赖外部工具 | 无法正式广泛分发 | S8-0 完成签名/安装/更新/包管理器与三平台回归 |

---

## 2. 与 Motty 0.5.5 对比

### 2.1 Motty 能力面（对照基线）

- **连接协议**：SSH（含 CA 校验、重信任/算法选择、自定义 agent、agent 转发、硬件安全密钥、堡垒机自动菜单）、Telnet、串口、ADB、FTP/FTPS、Mosh、ET、VNC/RDP/SPICE 远程桌面、X11 转发（内置 + 外置）、SSH 浏览器、本地代理隧道、容器终端/Docker/Podman/containerd/CRI-O 工具与容器文件。
- **终端**：完整 VT/Kitty/win32-input-mode/连字/光标拖尾/同步更新/字符集、200+ 配色与自定义主题编辑器、内联图片（Kitty/iTerm2/SIXEL）、ZMODEM/TRZSZ/XMODEM/YMODEM、行内命令块/折叠、高亮规则管理/导入导出、12 类输出触发器（含本机命令/高亮/超链接/注入/停止处理）、自动输出日志轮转、会话日志查询/导出、`.mottyrec`、命令补全内联建议与在线命令库、快捷命令多目标/快捷键/后台执行、密码提示辅助、终端预测、链接监视/选区操作/启动状态、Shell 集成 + 反向目录同步 + Remembered Directory + WSL。
- **文件/编辑器**：SFTP/SCP 多选/队列/原子替换/续传/压缩解压/sudo、容器/FTP/ADB 文件、后台独立连接渐进搜索、完整编辑器（语法高亮/折叠/格式化/XML/TOML/YAML/diff/二进制防护/图片缩放/外部编辑/15 编码/大文件设置）、Markdown 预览/行内图片/表格/查找替换、传输中心与历史、可显示权限/属主/组列、框选、多选另存为、双栏子标签管理。
- **服务器工具**：本地/Windows/WSL/远程 Linux 资源监控、GPU（NVIDIA/AMD/ARM）、多主机仪表盘与曲线、进程（端口/容器归属/命令行/环境变量/批量/Windows 远程）、容器（Docker/Podman/nerdctl/containerd/crictl/CRI-O、Compose、生命周期、日志、exec、容器文件）、远程日志跟随、主机信息、批量安全工具。
- **AI/MCP/笔记**：Ask/Agent、CLI 7 适配器（登录、模型刷新、隔离）、自定义指令、推理档位、多连接上下文上限、附件 Office 文本提取、上传到 SSH 主机、会话搜索/单条继续/inbox、MCP HTTP/stdio/bridge（按客户端 `--host`/`--allow-tool`/`--transfer-root`/`--allow-sudo`、输出分页、缓存、会话归属、审计）、大量工具（会话/终端/sudo/持久 Shell/SFTP 完整/transfer/rzsz/转发启停/本地代理/笔记/桌面/主机资源/活动）、笔记库（文件夹/标签/固定/修订合并/Markdown 预览/主机关联/链接本机 Markdown/同步/AI/MCP）。
- **同步/导入/平台**：`.mottybak`、WebDAV/S3/Gist/Gitee/Gitea/GitLab/CNB 七后端、记录级同步范围（含 known_hosts、可选密码/密钥、笔记）、远端覆盖恢复、更多客户端导入来源（SecureCRT/FinalShell/Xterminal/XPipe/UniTerm/Netcatty/RDM/mRemoteNG/FileZilla 等，含 Xshell `.xts`、UniTerm 密码、WindTerm/Tabby 解锁）、AI 服务商导入、`.xresources`、JMS/xshell/xftp/rdp/vnc 等 URL Scheme、签名/公证/安装器/Homebrew/Scoop/Velopack 原地更新、Web 浏览器版 Docker + relay、系统代理、WSL、三平台 IME 验证。

### 2.2 差距矩阵

> 状态说明：下表中的差距均为 Motty 已有而 Attoy 尚未实现或明确有限的能力；优先级 P0=数据/安全/高频阻塞，P1=高频体验或差异化，P2=进阶/长尾，P3=可延后或先做决策。
> 阶段列表示计划落地阶段；同一 ID 跨阶段时在阶段详情中拆分交付。涉及真实 Windows/三平台真机、其余第三方 CLI、真实云端点、人工翻译校对、真实外部服务/设备的验证统一见 3.9 S9。

#### A. 工作台、主题与窗口（WB）

| ID | 缺口与现状 | 优先级 | 阶段 |
| --- | --- | --- | --- |
| WB-01 | 工具栏停靠与自定义：窗口/终端/SFTP 三作用域停靠模型/8 区域/右键移动隐藏恢复/重置/图标字号/终端工具栏左右位置/共享持久化已实现；拖拽失败 Toast/面板提示；窗口头部与 SFTP 面板真实工具栏渲染/拖拽/点击已接入并测试；跨窗口拖拽验证见 S9-EXT-02 | P1 | S4（代码完成；外部验证见 S9） |
| WB-02 | 通用侧边工具面板/独立窗口：7 面板真实内容（含完整 NOTE-01/02 笔记、独立笔记窗口、脏关闭确认）、左右停靠/宽度/独立窗口/标题拖拽 detach/回收拖拽/Store 重载已实现；多窗口托盘保活仍属后续 | P1 | S4（基础 + NOTE 产品已完成） |
| WB-03 | 垂直标签聚合/自动收起/分组键/窗格内多标签/窗格工具条/嵌套会话恢复/草稿标题折叠/缺失主机处理/`ValidatePaneStates` 已实现并测试 | P1 | S4（已完成） |
| WB-04 | 主题与外观完整化：主题编辑器/实时预览色块/最大化/10 色 UI 调色板资源/Logo/字体/字号/圆角/跟随终端配色/背景图模糊/200+ 配色/`.xresources` 导入/共享与设备同步策略已实现（预览为主题编辑器内色块而非整应用实时换肤） | P1 | S4（已完成，有边界） |
| WB-05 | 命令面板/新标签选择器/拼音检索：20,924 基本区 + 5,787 Ext-A 共 26,711 条拼音与多音词短语、主机/快捷命令/工作区统一检索、协议 URL 快速连接已实现 | P2 | S4（已完成） |
| WB-06 | 会话生命周期/状态：启动主机/结束策略/断线末帧/状态灯/托盘/窗口标题/纯本地 AI/连接复用（复制标签·窗格共享 `ISshSession` 引用计数）/真实 exec RTT/通知点击聚焦回调已实现；真实平台通知中心点击见 S9-EXT-02，完整 CONN-02 见 S6 | P2 | S4（代码完成；外部验证见 S9） |
| WB-07 | 交互与无障碍：统一 `ColorPickerDialog`/`AppFileDialogService`（27 处选择器迁移）、递归菜单助记、Tab 循环焦点、导航/侧栏/工具栏/Tab Automation 名称与 Headless 断言已实现；完整三平台高对比/缩放/逐控件焦点验证见 S9-EXT-02 | P2 | S4/S9（代码/自动化完成；真机见 S9） |
| WB-08 | 设置中心收尾：管理面板/单项默认恢复/搜索定位滚动聚焦/更新日志/导出日志与保留策略已实现；分类子 VM 拆分仅 MCP/BackupSync 完成，其余仍为 partial（见 PLAT-04） | P2 | S4（功能已实现，架构子项见 PLAT-04） |

#### B. 终端与 Shell 生产力（TERM）

| ID | 缺口与现状 | 优先级 | 阶段 |
| --- | --- | --- | --- |
| TERM-01 | Shell 集成：Bash/Zsh 私有集成、PowerShell 提示符/SSH 探测回退、WSL 路径映射/发行版输出解析、Remembered Directory、严格空闲提示、终端中打开文件夹已实现；真实 Windows PowerShell/ConPTY/WSL 发行版启动验证见 S9-EXT-01 | P1 | S4（实现完成；Windows 真机验证见 S9） |
| TERM-02 | 行内命令块：交替底色/折叠保留命令行+行数徽标/右键复制/搜索与选区复制排除折叠隐藏行/fallback 范围与回滚·ED3 清理已实现并测试 | P1 | S4（已完成） |
| TERM-03 | 内联图片：Kitty/iTerm2/SIXEL 解码/分块多 id/缩放/删除/回滚清理、Sixel 广告与主机三态覆盖已实现；无像素级截图边界 | P1 | S4（已完成，有验证边界） |
| TERM-04 | 终端流传输：ZMODEM 自动接管、TRZSZ、XMODEM/YMODEM 手动态、进度/取消、文件名纯化/路径校验/不覆盖已有文件 | P1 | S5 |
| TERM-05 | 渲染与协议：连字/拖尾/滚动条/win32-input-mode/预测回显/DECSCUSR/强制光标/输出字符集右键实时切换/Kitty 分块多 id 与确定性 fuzz 已实现；更大 Kitty 扩展/语料仍为边界 | P1 | S4（已完成，有边界） |
| TERM-06 | 高亮/触发器/链接/选区/密码/启动状态：高亮拖拽排序、颜色选择器、内置规则开关、旧格式兼容、JSON/txt 导入；触发器全部动作（Run Command/Notify/Alert/Ring/Set Title/Highlight Text/Highlight Line/Hyperlink/Inject Data/Report Directory/Stop Processing）、主机/组范围、Instant/延迟/捕获组/参数入保险库/正则超时；自动识别链接开关、文件链接右键下载、单词分隔符、选区复制/粘贴、Shift+右键、密码提示键盘/后台/失败重选/用户名过滤、启动状态灯 | P1 | S4 |
| TERM-07 | 日志/历史/录制/补全：会话日志异常退出细分/脱敏、`.mottyrec`/拖放打开/大小限制/状态提示、内联灰字建议/命令库在线更新/完整历史分页、快捷命令多目标/单条快捷键/拖拽排序/后台执行（自动输出日志设置/目录/时间戳/轮转大小/保留数、会话日志筛选/导出/保留期已完成） | P1 | S4 |

#### C. 主机、SSH、协议与网络（CONN）

| ID | 缺口与现状 | 优先级 | 阶段 |
| --- | --- | --- | --- |
| CONN-01 | SSH 认证与安全收尾：`@cert-authority` 实际校验/未知证书确认/retrust UI/算法选择器/`StrictHostKeyChecking` 映射；自定义 agent socket（1Password/Bitwarden/Windows 命名管道）、默认密钥发现策略、`IdentitiesOnly` 与 agent 匹配、agent 转发实际通道（默认关）、SetEnv；登录/堡垒机自动菜单步骤（等待提示词、TOTP/OTP 逐位输入、正则、手动接管、失败重试）；测试连接含 OTP | P1 | S6 |
| CONN-02 | 连接共享/会话复用：多标签/分屏/复制标签复用底层 SSH、复制标签跳过登录步骤与登录命令、单通道服务器回退语义、tmux/zellij 会话识别与恢复 | P2 | S6 |
| CONN-03 | Telnet：选项协商（回显/抑制 go-ahead/终端类型/窗口大小/二进制）、自动登录应答、`telnet://`、明文警告、MCP 设备控制台语义 | P2 | S6 |
| CONN-04 | 串口：端口枚举、数据位/校验/停止位/流控、毫秒时间戳、自动日志、X/YMODEM 联动 | P2 | S6 |
| CONN-05 | ADB：`adb` 路径探测（PATH/ANDROID_HOME）、设备检测/无线连接、`adb shell`、临时脚本注入与清理、近似文件列表、流式上传下载 | P2 | S6 |
| CONN-06 | FTP/FTPS：显式 TLS 默认、隐式 FTPS、拒绝静默降级、明文警告、被动模式、独立会话、复用文件面板、FileZilla 站点导入 | P2 | S6 |
| CONN-07 | Mosh：SSH bootstrap、`mosh-server` 密钥/端口、UDP 会话、SSP 预测、locale 探测、退出 shutdown、不静默回退、无 SFTP/转发/监控边界提示 | P2 | S6 |
| CONN-08 | ET：`etterminal`/`etserver` 握手、重连保留会话；先做真实环境评估与维护成本决策 | P3 | S8 |
| CONN-09 | X11 转发：SSH X11 通道请求、每会话伪/真 cookie 校验替换、外置 X 服务端（XQuartz/VcXsrv/Xorg）先行、失败降级与主机选项；内置 X 服务端（核心/SHAPE/RENDER/XKEYBOARD/EWMH/XIM）后置 | P2（内置 P3） | S6（内置 S8） |
| CONN-10 | SSH 浏览器与本地代理隧道：Chromium 家族探测/临时 profile/SOCKS5 隧道/清理；本机 HTTP 代理反向暴露到远端回环、shell 与 Docker 环境配置/恢复命令、自动停止、MCP 控制 | P2 | S6 |
| CONN-11 | 端口转发/网络收尾：标记转发在启动时自动启动、复制规则、主机删除引用保护、IPv6/端口冲突策略、`no_proxy`/本地终端代理/系统代理跟随、连接历史与错误分类/诊断、转发状态事件共享 | P2 | S6 |
| CONN-12 | 主机管理细节：标签筛选 chips、批量编辑、隐私掩码、按协议筛选、主机排序/最近使用、连接共享设置、Excel 密码列/加密导出边界 | P3 | S6 |

#### D. 文件工作台与编辑器（FILE）

| ID | 缺口与现状 | 优先级 | 阶段 |
| --- | --- | --- | --- |
| FILE-01 | 编辑器语法高亮：自动/手选语言、状态栏语言选择、增量词法高亮与虚拟化、常用语言（C/C++/C#/JS/TS/Go/Rust/Python/Java/Kotlin/Swift/CSS/HTML/XML/JSON/YAML/TOML/SQL/Markdown/Shell 等）与大文件降级；当前完全无语法高亮 | P1 | S4 |
| FILE-02 | 代码折叠与格式化增强：折叠 gutter 图标/逐行点击/region/注释/缩进折叠、TOML/YAML/CSS/SQL 等深格式化、格式化快捷键、diff 实时防抖/双向冲突合并（XML 格式化与保留语义已完成）；当前折叠为整块占位、其余语言格式化与实时合并未完成 | P1 | S4 |
| FILE-03 | Markdown 预览增强：预览内替换、滚动同步逐块锚点、更多 HTML 块布局（任务列表、脚注、行内/表格图片、受限安全 HTML、代码高亮、选择/复制全文、预览查找已完成；预览为只读弹窗） | P1 | S4 |
| FILE-04 | 编辑器健壮性：原子替换语义统一、只读/断线/失效处理、大文件替换预览、图片缩放/平移、二进制/SQLite 等明确拒绝提示（本地保存权限、符号链接保留、可配置预览上限与文件缩进风格检测已完成） | P1 | S4 |
| FILE-05 | 传输与文件操作收尾：队列跨重启恢复、压缩包进度/覆盖合并策略、sudo 全操作（上传/压缩解压/权限/属主/续传/修改时间）与真实 sudo e2e、SCP 属主/校验和/压缩/旧版兼容、双栏子标签锁定/关闭其他/右侧/拖到对侧/状态恢复、框选多选、批量/文件夹另存为、显示列设置（权限/属主/组）、子目录搜索结果独立操作 | P2 | S5 |
| FILE-06 | 文件来源整合：容器文件面板（依赖 SRV-04）、FTP/ADB 文件面板（依赖 CONN-05/06）、反向目录同步/Remembered Directory/WSL 文件映射联动（依赖 TERM-01） | P2 | S5/S6 |

#### E. 远程桌面（DESK）

| ID | 缺口与现状 | 优先级 | 阶段 |
| --- | --- | --- | --- |
| DESK-01 | RDP 技术路线 spike：FreeRDP C ABI 嵌入 vs 原生/部分自研的许可、包体、三平台构建、TLS/NLA/CredSSP、RDPGFX/AVC420/AVC444、剪贴板/音频/RDPDR/多显示器/SSH 隧道、性能与维护成本对比；产出 ADR 与最小 PoC | P1（前置） | S7（W8–W10 启动） |
| DESK-02 | 统一远程桌面框架：桌面标签/窗格、适应/100% 缩放、全屏浮动栏与停靠、焦点捕获/释放 `Ctrl+Alt+G`/`Ctrl+Alt+Enter`、只读/纯画面、剪贴板文本/图片/文件接收确认、RTT 状态、断线保留末帧与重连、证书固定、SSH 隧道、隐藏标签停止拉流、IME/指针/滚轮/键盘 | P1 | S7 |
| DESK-03 | VNC 后端：RFB 3.3/3.7/3.8、安全类型 None/VNC Auth/RealVNC RA2（RSA-AES）、编码 Raw/CopyRect/RRE/Hextile/ZRLE、桌面尺寸变化/显示器选择、文本剪贴板、只读模式、SSH 隧道、证书 pin、`vnc://`、真实服务互操作与边界文档 | P1 | S7 |
| DESK-04 | RDP 后端：TLS/NLA/CredSSP/NTLMv2/SPNEGO/MIC、证书固定/变更、图形更新（RDPGFX/ClearCodec/RemoteFX/AVC420/AVC444 按 spike 边界）、fast-path/bitmap、显示通道 resize/DPI/多显示器、剪贴板/图片/文件接收、音频/麦克风、RDPDR 共享文件夹、键盘映射、Alternate shell、`rdp://` 参数（shell/width/height/resolution/size）、连接结束与重连策略、SSH 隧道、质量/带宽设置 | P1 | S7 |
| DESK-05 | SPICE 后端：QEMU 5930/TLS 证书 pin、QXL 显示（QUIC/LZ/GLZ/LZ4/JPEG）、指针/键盘/光标形状、剪贴板/resize（vdagent）、ticket 密码、SSH 隧道、`spice:` pin 与边界 | P2 | S7/S8 |
| DESK-06 | 桌面 AI/MCP 工具：`desktop_screenshot`/`desktop_act`（千分比坐标、1–12 步动作、按键释放、停止/超时、风险审批、外部 MCP 屏幕共享同意） | P2 | S7 |
| DESK-07 | 远程桌面链接与集成：`rdp://`、`vnc://`、`rdp+ssh://`、`vnc+ssh://`、JMS（如适用）、参数解析；主机编辑器桌面字段（质量/缩放/音频/共享文件夹/Alternate shell/只读/剪贴板）；远程桌面证书记录与备份/同步边界 | P2 | S7 |

#### F. 服务器监控与远程工具（SRV）

| ID | 缺口与现状 | 优先级 | 阶段 |
| --- | --- | --- | --- |
| SRV-01 | 监控补齐：本地 macOS/Linux/Windows/WSL、远程 Windows、主机信息、GPU（NVIDIA/AMD/ARM）、CPU 核心/磁盘/挂载点、sudo 采样、面板宽度/位置/默认打开/多主机并行、采集历史持久化 | P1 | S5 |
| SRV-02 | 多主机仪表盘：主机卡片、CPU/内存/网络曲线、采样间隔/保留期/历史存储、自定义面板、批量启停/选择器 | P1 | S5 |
| SRV-03 | 进程工具补齐：端口列、容器归属、完整命令行/环境变量按需读取、批量操作、Windows 远程进程、采集时间、权限/大小限制详情 | P1 | S5 |
| SRV-04 | 容器管理：Docker/Podman/nerdctl/containerd/crictl/CRI-O 探测、context/Compose 分组、列表/生命周期/详情/日志/top/usage/镜像/卷/网络/exec 新标签（bash/sh/ash 或自定义）、复制 ID/名称、引擎路径复用、容器文件面板 | P1 | S5 |
| SRV-05 | 远程日志与工具窗口：日志跟随（路径/glob 上限、64KiB 行、2MiB 缓冲/5000 行、取消、不向终端注入内容）、主机信息面板（OS/内核/CPU/内存/磁盘/网络/uptime/包管理）、每会话独立可移动缩放工具窗口/重复聚焦/关闭取消/会话关闭联动 | P1 | S5 |
| SRV-06 | 批量安全工具：多主机并发命令/进程/容器操作、取消/超时/部分失败汇总、sudo 选项、固定命令与参数校验/注入测试/审计 | P2 | S5 |

#### G. AI 助手与 MCP（AI）

| ID | 缺口与现状 | 优先级 | 阶段 |
| --- | --- | --- | --- |
| AI-01 | AI 助手产品化：主机数量上限与多连接上下文选择、`@` 笔记提及、上传到 SSH 主机（模型仅见文件名/大小/临时 ID，确认后经 SFTP/SCP，默认不覆盖，取消即停）、运行中 inbox/interject、运行状态/hooks、Ask→Agent 切换审批、按会话撤销批准（自定义指令、Office 附件文本提取、HTTP 推理档位/思考展示、整条消息复制、会话搜索与基于单条消息继续已完成） | P1 | S4 |
| AI-02 | CLI 适配器产品化：CLI 模型列表动态刷新/默认与手动模型/推理档位、Pi/Antigravity 私有目录隔离与 Codex 资源拒绝等 fail-closed 探测、CLI 认证状态与登录终端细节完善、外部网关环境继承（已有登录/检查/7 适配器/工具桥基础上补齐）；真实 opencode 本地 mock 互调与 Windows `.cmd/.bat` shim 代码已完成，其余真实 CLI/云端点互调见 S9-EXT-03 | P1 | S4（实现完成；真实 CLI 互调见 S9） |
| AI-03 | 工具矩阵补齐：`list_sessions`/`terminal_open`/`terminal_duplicate`/`session_reconnect`/`session_close`/`terminal_read`/`terminal_send`/`terminal_exec_many`/`terminal_sudo_exec`/`terminal_shell_open`/`terminal_shell_send`/`tool_output_read`、`sftp_stat`/`sftp_checksum`/`transfer_status`/`transfer_cancel`、`rzsz_*`、`forward_start`/`forward_stop`、`host_resources`/`host_activity`、`local_proxy_*`、`desktop_*`；`note_query`/`note_edit` 已完成（批次 20，含版本校验与 `note_edit` 仅 all）；输出分页/structuredContent/截断/超时/会话归属 | P1 | S5/S6/S7 |
| AI-04 | MCP 服务器收尾：`mcp-serve --host`（唯一匹配、启动锁定、撤销即时生效）、`--allow-tool`、`--transfer-root`、`--allow-sudo`/`--sudo-nopasswd`、`--http-client` 签发独立令牌/`--revoke-http-client`、按令牌主机+工具范围、有效权限取较低级、Ask 审批、输出缓存与会话隔离（4MiB/10min/16MiB、404 -32001、bridge 重连）、按主机授权界面、最近 30 天活动审计、审计不可用 fail-closed、应用锁/关闭最后窗口结束终端、全部允许风险确认与持续警告 | P1 | S5 |

#### H. 笔记系统（NOTE）

| ID | 缺口与现状 | 优先级 | 阶段 |
| --- | --- | --- | --- |
| NOTE-01 | 笔记核心（批次 19 完成，批次 21 修补）：文件夹树/文件夹拖拽移动/标签/固定/排序/笔记拖拽/搜索/批量删除；修订版本与祖先链三路合并/冲突副本；面板保存基于加载时 `RevisionId` 使用 `SaveChecked`，冲突保留远端并创建草稿冲突副本；Markdown 编辑/预览分屏/格式工具栏/语法高亮/滚动同步/图片（粘贴/本地/远程/表格内）/查找替换/导入导出（≤1MiB）；草稿自动保存与恢复、未保存保护；独立笔记窗口/侧边栏 | P1 | S5（已完成） |
| NOTE-02 | 笔记集成（批次 20 完成，批次 21 修补）：关联主机/分组/内联主机标记/可搜索主机选择器；关联本机 Markdown/文件夹双向同步（基线指纹/BOM/换行/原子替换/外部修改 `file_conflict` 保留磁盘/草稿冲突副本，本机路径不同步）；AI `@` 提及与上下文；MCP `note_query`/`note_edit`（版本冲突，外部仅 all 暴露）；接入同步/备份/搜索（同步路径经 `NoteSyncReconciler` 做祖先链合并/冲突副本）；Web 端能力边界文档；真实外部 MCP 客户端 e2e 仍归 S9-EXT-06 | P1 | S5（已完成；外部 e2e 见 S9） |

#### I. 备份、同步与导入互操作（SYNC/IMP）

| ID | 缺口与现状 | 优先级 | 阶段 |
| --- | --- | --- | --- |
| SYNC-01 | CNB 同步后端：仓库/文件条件写、字段与 UI、HTTPS 默认与显式不安全 HTTP 开关、契约测试与文档（当前 6 后端单活，缺 CNB） | P1 | S5 |
| SYNC-02 | 同步/备份收尾：`known_hosts` 同步范围、从远端覆盖恢复（确认 + `.before-restore` + 冲突/失败报告）、同步配置/工具栏共享记录白名单、Motty 数据导入扩展到 triggers/forwards/settings/AI providers/notes 等、`.mottybak` 兼容评估；可选凭据/密钥同步范围的明确安全决策（默认不塞入同步包） | P2 | S5 |
| IMP-01 | 导入器补齐：SecureCRT、FinalShell、Xterminal、XPipe、UniTerm、Netcatty、Remote Desktop Manager、mRemoteNG（8 类），Xshell `.xts`，UniTerm 加密导出密码，Electerm/Netcatty 明文密码确认导入，WindTerm/Tabby 主密码解锁，FileZilla（随 FTP），跳过/警告报告与编码歧义；真实客户端导出样本复验见 S9-EXT-07 | P1 | S4（实现完成；真实样本见 S9） |
| IMP-02 | 互操作与协议注册：AI 服务商导入（cc-switch/magpie）、`.xresources` 配色导入、JMS/xshell/xftp 等 URL scheme 与外部启动器参数（PuTTY/Xshell/SecureCRT）、Markdown/目录关联、Excel 密码列/加密导出边界 | P2 | S5/S6 |

#### J. 安全、隐私与平台发布（SEC/PLAT）

| ID | 缺口与现状 | 优先级 | 阶段 |
| --- | --- | --- | --- |
| SEC-01 | 生物识别与锁屏：Touch ID / Windows Hello 解锁（取消/失败回退主密码）、应用锁覆盖全部独立窗口/托盘恢复/多窗口 | P2 | S8 |
| SEC-02 | 保险库/OTP/自动填充管理收尾：条目浏览/编辑/复制/分组/搜索/旧格式迁移、便携版仅主密码策略；OTP 主机绑定/复制/参数展示；自动填充规则排序/导入导出/每会话确认状态/规则测试 | P2 | S6 |
| SEC-03 | 隐私与安全工程：隐私掩码开关、诊断包敏感项审核/最近错误中心、日志保留/清理策略、正式威胁模型/安全边界文档、AI/MCP 审批绕过测试矩阵、依赖许可/SBOM | P1 | S4 |
| PLAT-01 | 发布闭环：Apple Developer ID 签名/公证、Windows 签名、Inno Setup 实编、deb/rpm/AppImage 稳定产物、Homebrew cask/Scoop、Velopack 或自更新差分/原地升级（含便携版策略）、更新管理与更新日志/版本说明、三平台安装/升级/卸载回归；真实凭据/三平台安装升级验证见 S9-EXT-06 | P2 | S8（外部结果见 S9） |
| PLAT-02 | 平台集成收尾：WSL 完整文件集成、系统代理跟随/本地终端代理、文件管理器/外部编辑器集成细节、Linux Wayland/X11、托盘/通知交互与版本会话提示；三平台真机 IME 验证见 S9-EXT-02 | P2 | S8（实现）+ S9（真机验证） |
| PLAT-03 | Web/relay 浏览器版：ASP.NET Core relay + WebSocket/HTTP 会话代理 + 同步 relay + 浏览器前端 + Docker（linux/amd64+arm64、`/data` 卷、`MOTTY_PASSWORD`/`MOTTY_SECURE_COOKIES`/TLS 反代、登录安全、Web 能力边界文档）；先最小 SSH 终端+文件闭环，再扩监控/AI | P3 | S8 |
| PLAT-04 | 工程质量横切：主 VM 继续拆分、组合根/后台任务/事件总线、i18n 全量资源化（en/zh-CN/zh-TW）、Headless UI/视觉基线扩展、性能/内存/启动/SFTP/转发基准、fuzz/协议夹具、Windows CI 夹具/平台回归、文档与能力矩阵状态维护 | P0（横切） | S4–S8 |

### 2.3 高杠杆缺口排序与依赖

1. **先补高频体验与工程基线**：S4 的工作台/主题、终端生产力、编辑器语法高亮、AI 产品化与 CLI 细节、隐私/安全文档与架构拆分，用户感知强且不依赖新协议。
2. **笔记/服务器工具/AI-MCP/同步收尾**：S5 复用现有编辑器、记录同步、SSH 执行与固定命令安全模式，形成“工作台 + 知识库 + 服务器工具 + 外部 agent”的完整闭环；容器文件与后续 FTP/ADB/桌面工具都按接口接入。
3. **协议扩展按风险和复用排序**：S6 先做 Telnet/串口/ADB/FTP/SSH 认证/连接复用/本地代理，再评估 Mosh/ET；X11 外置先行，内置 X 服务端风险高后置。
4. **远程桌面独立高风险**：RDP spike 必须在 S4/S5 期间提前启动（W8–W10），不阻塞主线；按 spike 决定 FreeRDP 嵌入或自研/子集路径，再决定 S7 硬承诺。VNC 可先建立统一桌面框架。
5. **Web/relay、内置 X11、签名发布放在 S8**：等桌面核心、协议与数据闭环稳定后再做，避免过早引入 Web 安全与发布运维复杂度。

### 2.4 风险与待决策清单

| 风险/决策 | 选项 | 建议 | 截止 |
| --- | --- | --- | --- |
| RDP 实现路径 | FreeRDP C ABI 嵌入 / 纯 .NET 协议子集 / 混合 | S7-0 spike 量化许可、包体、三平台构建、NLA/CredSSP、RDPGFX/H.264/AVC444、音频/rdpdr/多屏/SSH 隧道、内存与维护成本；先 PoC 再承诺 | W10 |
| 远程桌面功能边界 | 全量对齐 / 定义明确边界 | 与 Motty 一样写边界文档（不支持打印机/智能卡/USB、部分编解码/显示器场景等），按真实服务器互操作验收 | S7 启动 |
| 同步凭据/密钥 | 永不同步 / 显式可选 | 默认保持不把密码/私钥/OTP/API Key 放入云同步包；如提供，仅作为本机显式开启的单独范围并复用加密与风险确认 | S5 前 |
| X11 内置服务端 | 先外置 / 直接内置 | 外置先交付（CONN-09），内置 X 服务端作为 S8 可选项，避免拖慢 S6 | S6 前 |
| ET/Mosh 投入 | 全部实现 / 先评估 | Mosh 优先；ET 在真实环境与维护成本评估后决定是否实现或记录有据差异 | S6 中 |
| Web 端技术路线 | ASP.NET Core + 原生/Blazor/React / 复用桌面同步 | S8-0 先定协议与安全边界；Web 仅实现有限能力并明确文档，不承诺本机文件/桌面独有功能 | S8 启动 |
| 签名/公证/Store 凭据 | 自签/CI 注入/人工 | 仓库只放脚本与 docs，凭据走 CI secrets/真机；无凭据时产物明确标未签名 | S8 前 |
| 测试与平台不对称 | Windows 夹具/WSL/明确边界 | 评估 Windows runner 启 OpenSSH/WSL 夹具；不可行则列出手工验证清单并在 CI 增强 Headless/单元回归 | S4 初 |

---

## 3. 路线图总览

### 3.1 规划原则与完成定义（DoD）

> 勾选规则：已完成的基线/前置子项使用 `- [x] ✅`；未完成项使用 `- [ ] ⬜`。完成一项后改为 `- [x] ✅`，同步更新阶段总览、出口门与第 6 节执行记录（提交/测试/边界）。

- **垂直闭环**：每个任务必须交付“用户可见入口 + 真实后端 + 明确边界 + 自动化测试 + 文档状态”；未实现前不暴露假按钮/占位页。
- **安全默认**：凭据只入保险库/系统密钥库；远程命令使用固定文本/参数校验/超时/取消/审计；HTTP MCP 默认关闭、回环、token；同步/备份客户端加密；新增入口必须有脱敏与威胁模型更新。
- **可验证**：单测 + VM/Headless UI + 协议/夹具集成；关键特性带真实或 loopback 互操作；性能基线不退化；新增远程/协议能力必须包含 fuzz/边界用例。
- **可维护**：新域独立项目或子模块；主 VM 不新增无边界代码；新 UI 全部接入 en/zh-CN/zh-TW 资源键与 Automation 名称。
- **文档同步**：每批更新 `README.md`、`docs/architecture.md`、`docs/features.md`、`docs/testing.md`，本路线图勾选状态与证据；跨模块契约写 ADR。

### 3.2 阶段总览

| 阶段 | 主题 | 相对窗口 | 估算人周 | 主要 gap ID | 出口标志 |
| --- | --- | --- | ---: | --- | --- |
| **S4** | 基础与高频体验收口 | W1–W10 | 22–27 | WB-01–08、TERM-01/02/03/05/06/07、FILE-01–04、AI-01/02、IMP-01、SEC-03、PLAT-04（首批） | 工作台/主题/终端/编辑器/AI 高频主路径收口；导入器补齐；首份威胁模型/ADR；Headless/性能基线扩展 |
| **S5** | 笔记、服务器工具与数据闭环 | W9–W18 | 19–24 | NOTE-01/02、SRV-01–06、SYNC-01/02、AI-03（笔记/终端/传输/主机资源部分）、AI-04、FILE-05/06（容器）、TERM-04、IMP-02 | 笔记产品可用并进入同步/AI/MCP；多主机仪表盘/容器/日志/批量工具；CNB 后端；MCP 按客户端限制与工具闭环 |
| **S6** | 连接协议与安全扩展 | W17–W28 | 16–20 | CONN-01–07/09/10/11/12、FILE-06（FTP/ADB）、SEC-02、AI-03（本地代理/rzsz 部分） | SSH 认证/agent/连接复用收口；Telnet/串口/ADB/FTP 文件面板；Mosh；X11 外置；SSH 浏览器/本地代理 |
| **S7** | 远程桌面 | Spike W8–W10；实现 W22–W38 | 23–32 | DESK-01–07、AI-03（desktop 部分）、DESK 相关 URL/证书 | RDP spike 结论落地；统一框架 + VNC/RDP/SPICE 可用；真实服务器互操作；桌面 AI/MCP 工具与边界文档 |
| **S8** | 平台发布、Web 与终验 | W34+ | 20–30 | PLAT-01–04、SEC-01、CONN-08、CONN-09（内置）、WB-07（完整无障碍）、长尾 | 三平台签名安装/升级发布候选；Web relay/Docker；ET/内置 X11 等有结论；全量回归/性能/安全/文档收口 |
| **S9（并行）** | 外部验证与人工验收线路 | 贯穿 S4–S8 | 不计入代码人周 | EXT-01–EXT-07（真实 Windows/三平台/第三方 CLI/人工翻译/外部服务协议/CI 稳定性） | 发布前所有外部验证/人工校对项有真实环境记录或由发布负责人签字接受的明确差异；阻塞释放以 `TODO.md` 勾选为准 |

> **S4–S8 与 S9 的边界**：S4–S8 任务行以代码实现、自动化测试/loopback/mock 验证为出口；凡是必须依赖真实 Windows/三平台真机、其余第三方 CLI、真实云端点、人工翻译校对、真实外部服务器/设备/浏览器/凭据的验证，统一登记在 3.9 S9（EXT-01–EXT-07），未完成前不得在阶段勾选中宣称通过。

### 3.3 S4：基础与高频体验收口（W1–W10）

**目标**：在不引入新协议大风险的前提下，把最常用的工作台/终端/编辑器/AI 体验补齐，完成工程与安全基线，启动 RDP spike。

#### S4-0 工程与安全基线（W1–W2，约 3–4 人周，与功能批并行）
- [x] ✅ **已完成前置（PLAT-04 部分）**：`MainWindowViewModel` 已拆 `Theme`/Toast partial 与 `SessionLogCoordinator`；`SettingsPageViewModel` 已拆 `Ai`/`Automation`/`BackupSync`/`Mcp` partial；`Localization` 三语资源键框架与 key 一致性测试已落地。
- [x] ✅ **PLAT-04（首批）/架构拆分（剩余）**：批次 17–18 完成——全部 9 个设置分类子 VM（`Mcp`/`BackupSync`/`CommandCatalog`/`Manage`/`About`/`General`/`Theme`/`Ai`/`Automation`）与 `SettingsOptionCatalog`/`SettingsSearchService` 已抽出，`SettingsPageViewModel` 主文件 1,716 行；`MainWindowViewModel` 主文件 1,562 行并拆出触发器/通知/终端动作/工作区模板 4 个协调器；`TerminalWorkspaceViewModel` 811 行 + `TerminalWorkspaceTabCoordinator` 321 行；`FileBrowserViewModel` 568 行 + `FileBrowserModels`/`FileBrowserOperationCoordinator`；`AppServiceFactory.CreateCore` 组合根保留（无第三方 DI 容器，显式工厂为架构选择）；范围外为性能基准扩展等 S8 收口与外部真机/无障碍验证（见 S9）。
- [x] ✅ **已完成前置（事件/后台任务基础）**：`ConfigStore.Changed` 事件、`AiBackgroundTasks` 与 `SessionLogCoordinator` 已存在。
- [x] ✅ **组合根/后台任务/事件**：`AppServiceFactory.CreateCore` 统一组装全部 Catalog/服务图（`AppServices` 仅持有，兼容构造函数委托工厂，`OpenDirectory` 失败释放 store）；`AppEventBus` 发布设置/数据/会话 opened·closed/任务事件；`AppBackgroundTasks` 批次 18 升级为有界并发/优先级队列调度器（`MaxConcurrency`、活动/排队快照、`ReportProgress`、按 id/名称取消、耗时/历史/错误与 queued/running/completed/failed 事件）；监控台与主窗口状态栏任务中心展示运行中/排队/最近任务，支持打开监控、取消全部与按任务取消；更新/同步/会话恢复经调度器；测试覆盖队列优先级、进度、按 id 取消、事件序列与任务中心 UI。无第三方 DI 容器为明确架构选择。
- [x] ✅ **已完成前置（i18n 框架）**：嵌入式 `en`/`zh-CN`/`zh-TW` 资源文件与三语 key 一致性测试已建立，新文案已接入框架。
- [x] ✅ **i18n 清扫（XAML 视图/对话框）**：仓库共 46 个 AXAML，其中 40 个含界面文案的视图/对话框（1,044 处 `{loc:Loc}` 绑定）已资源化为 **4,187 个三语 key**（批次 21 新增同步冲突/保存冲突/文件夹移动/主机搜索 6 个 key；批次 19/20 新增笔记/工具栏/主机/链接/MCP 工具等 147 个 key；批次 15 新增笔记/取色器/工作区草稿/工具栏/面板/监控任务/编码/SSH 状态等 97 个 key），`LocalizationManager` 实时切换；三语一致/资源规模/无缺失 key 校验通过，批次 15–20 持续新增 Headless 语言切换后 XAML 按钮/菜单/页面标题刷新断言；`docs/i18n-inventory.md` 已更新。
- [x] ✅ **i18n 清扫（C# 动态文案）**：批次 18 将共享本地化实现下沉到 `Attoy.Core.I18n.Localization`（App 保留兼容门面），用户可见动态状态/错误/选项/搜索/对话框文案覆盖 App 与 Core/Import/Sync/Mcp/Ai/Remote/Security/Terminal/Protocols/Notes；三语资源各 **4,187 key**（key 一致、无空值、占位符一致，测试校验）；46 个 AXAML / 1,044 处 `{loc:Loc}`，AXAML 无中文字面量；语言切换重建设置选项/分类/快捷键与主题/预设/搜索目录；`scripts/i18n-audit.py` 仅余 59 处/43 个唯一逻辑/协议/检测用中文字面量（Excel 别名、错误分类子串、提示词/高亮正则、SCP 脚本哨兵等，非 UI）；en/zh-TW 为 AI 辅助翻译，已完成占位符/非空自动化校验；母语人工校对见 S9-EXT-04。
- [x] ✅ **已完成前置（测试/性能基线）**：Avalonia.Headless UI 冒烟（窗口/导航/设置/命令面板/截图帧）与 3 条性能基线（终端吞吐/SQLite 提交/MainWindow 构造）已存在。
- [x] ✅ **测试与性能基线（自动化收口，保留外部真机边界）**：Headless 测试 Builder 统一嵌入 Inter 字体并重生成三页 PNG/16×10 签名基线；新增真实 opencode v2.5.1 + 本地 loopback mock 的 Runner 互调测试、Windows `.cmd/.bat` 7 适配器 shim 测试（Windows CI）、全页面/设置分类可访问名称与 Tab 遍历/明暗主题/900×600·1180×760 帧/三语实时选项刷新回归、命令注册表快捷键唯一/可解析测试、24 个 checked-in Kitty fuzz 语料、1,200 轮确定性终端+Kitty fuzz；CI macOS/Linux 增加 `go test ./...`；外部验证边界统一见 S9（Windows CI 夹具限制/视觉基线稳定性/Windows 真机）。
- [x] ✅ **已完成前置（ADR/文档）**：ADR-001 `.attoybak`、ADR-002 同步范围、ADR-003 MCP 访问模型以及 `features.md`/`architecture.md`/`testing.md`/`packaging.md` 当前态文档已落地。
- [x] ✅ **已完成（ADR/死设置清理）**：ADR-004 远程桌面/协议后端框架（含 RDP spike 计划）、ADR-005 笔记数据模型与同步合并、ADR-006 协议后端抽象与固定命令安全模式已创建；未接线的 `terminal_ligatures_off` 设置已移除。
- [x] ✅ **ADR/文档/安全**：`docs/security.md`、`docs/sbom.md`、ADR-004/005/006/007/README 已更新；批次 14 删除 `theme_animations`/`theme_background_blur`，接线 `terminal_background_blur`/`terminal_sixel_advertise`/`terminal_force_cursor_style`/`terminal_word_delimiters`/`highlight_disabled_builtins`/`remembered_directories`/`AutoLinksOverride`/`SixelEnabledOverride`/`TriggerAction.VaultParameter`；`security.md` 隐私掩码/诊断审核/日志清理描述与代码一致；ADR README 明确区分已实现契约与规划 ADR。
- [x] ✅ **RDP spike 启动**：已完成 ADR-007 评估矩阵/候选库比较与 macOS arm64 真实 FreeRDP 3.35 TLS+NLA（直接 NTLMv2）+GDI 位图+输入 PoC（`POC_OK`）；SPNEGO/Kerberos、RDPGFX/AVC444、证书 pin/SSH 隧道/剪贴板/音频/RDPDR/多显示器、真实 Windows/xrdp 与三平台构建仅列为 S7 后续计划，未验证。

**S4-0 验收**：构建 0 警告；默认测试与夹具测试全绿（当前 648+33=681 / 夹具 679+2=681，以 `docs/testing.md` 为准）；Headless/真实 PNG 视觉与首窗口/内存基线进入测试；跨平台视觉稳定性观察见 S9-EXT-05；ADR 评审记录入库；无新增占位入口/死设置。

**S4 深度审计结论（历史：2026-12-30 批次 13/14/15）**：批次 13 确认当时 27 项中仅 RDP spike 可确认完成；批次 14/15 修复并测试了大部分代码/UI/自动化缺口；批次 16–18 进一步闭环了设置子 VM、主窗口/工作区/文件协调器、i18n、Kitty/CLI/调度器与无障碍回归。**当前 S4 代码/自动化出口门见上文勾选与 `docs/features.md`；外部真机/第三方 CLI/人工翻译等验证统一见 3.9 S9。**

#### S4-1 工作台与主题（W3–W6，约 5–6 人周）
- [x] ✅ **WB-01 工具栏停靠**：终端工作区 + 窗口头部 + SFTP 面板三作用域共享 `ToolbarDockController` 8 区域模型/持久化/隐藏/恢复默认；窗口工具栏真实渲染/拖拽/右键区域菜单/执行（新建标签/本地终端/新窗口/设置/切换主题），SFTP 面板工具栏真实渲染/点击（刷新/上传/下载/sudo/本地/远程）/拖拽/右键菜单；拖拽失败通过 `ToolbarError`→Toast 与面板 `StatusMessage` 提示；新增作用域持久化/执行/错误/Headless 渲染点击测试。
- [x] ✅ **已完成前置（WB-02 部分）**：文件面板/终端侧边监控、AI 助手窗口、传输中心、双栏文件窗口、远程进程窗口与编辑器多标签窗口已存在；侧栏显隐/排序与宽度记忆可持久化。
- [x] ✅ **WB-02 侧边面板/独立窗口**：7 面板真实内容（笔记面板接入完整 NOTE-01/02 产品并支持独立 `NotesWindow`；导航页与侧边面板共享同一 VM）；关闭笔记面板/独立窗口有未保存更改时确认并可放弃；侧边栏标题拖拽向外触发独立窗口，独立窗口标题栏拖拽/拖出窗口触发回收（`PanelDragGestures` 阈值逻辑测试）；左右停靠/调宽/独立/回收/Store 变化重载与 Headless 独立窗口回收/笔记分屏测试通过。
- [x] ✅ **已完成前置（WB-03 部分）**：五种工作区布局模板、保存当前布局、拖拽/上下移排序、草稿打开与随会话恢复、竖排标签栏已落地。
- [x] ✅ **WB-03 垂直标签与工作区细节**：垂直聚合/自动收起/命令校验/缺失主机处理/`ValidatePaneStates`/分组键保持；窗格内多标签 `TerminalPaneViewModel.Sessions` + 窗格标签条 + 窗格工具条（新建/左右·上下分屏/最大化/重命名/关闭），`DuplicatePaneSession`/`ClosePaneSession`/`SelectPaneSession` 全路径，会话状态 `SessionPaneState.Tabs/ActiveTabIndex` 嵌套捕获/恢复（`MainWindowViewModel.ApplySessionStateAsync` 与 Headless/VM 测试）；草稿临时工作区标题与折叠 UI/测试通过。
- [x] ✅ **已完成前置（WB-04 部分）**：深浅/跟随系统主题、11 套内置终端配色（深浅独立）、字体/字号/内边距/行高/光标形状与闪烁/亮色加粗/背景图与透明度/滚动条/Toast 位置等基础外观已落地。
- [x] ✅ **WB-04 主题与外观**：主题模型/200+ 生成主题/编辑器新建复制保存应用删除重置/`.xresources` 导入/Logo 颜色尺寸/界面字体字号/跟随终端配色已接线；批次 14 完成实时预览色块与最大化/还原预览、`UiThemePalette` 10 色映射到 12 个 Avalonia 资源键（含 hover/pressed/tab active/inactive）、全局 `ControlCornerRadius`/`OverlayCornerRadius`、`terminal_background_blur` 盒式模糊运行时效果；删除死设置 `theme_animations`/`theme_background_blur`；新增共享/设备同步策略、预览/模糊与 Headless 调色板资源测试。
- [x] ✅ **已完成前置（WB-05/07/08 部分）**：命令面板、可自定义快捷键、应用菜单栏、侧栏显隐/排序、Toast 六位置、设置分类搜索与恢复默认、纯本地模式入口已落地。
- [x] ✅ **WB-05/WB-07/WB-08 命令、交互与设置**：命令面板/协议 URL 快速解析/递归菜单助记/Shift+右键/导出日志/完整 CJK 拼音（26,711 条含 Ext-A 与多音词）/设置搜索定位恢复与管理面板/统一颜色与文件选择器/主窗口与设置页 Tab 循环焦点/全页面与设置分类可见可访问名称/页面级 Tab 遍历/命令注册表快捷键解析与唯一性/语言切换可见文本与设置选项刷新已实现并有 Headless 断言；外部真机无障碍/高对比/缩放/逐控件焦点快捷键验证见 S9-EXT-02（Headless 覆盖不等同于真机辅助技术验证）。
- [x] ✅ **已完成前置（WB-06 部分）**：多标签/分屏/恢复、会话状态保存、自动重连 off/on/ask、退出关闭确认、托盘/全局热键/系统通知、多窗口/单实例/`--reuse-window`、纯本地模式已落地。
- [x] ✅ **WB-06 会话生命周期细节**：会话结束策略/断线末帧/状态灯/托盘/窗口标题/纯本地 AI 入口、`startup_hosts`/`close_on_end`/`window_title_follow_session`；批次 15 实现复制标签/窗格 `+` 复用已连接 `ISshSession`（引用计数、克隆跳过启动/登录命令、Subtitle 复用标识、最后一个引用关闭才释放；e2esshd 实测原会话保持连接）；`show_terminal_rtt` 新增真实 SSH exec `true` 往返 RTT 采样（15s 周期、可注入探测、`RTT N ms` 与响应延迟区分）；系统通知点击聚焦回调接入 macOS `terminal-notifier`/Linux `notify-send --wait`/Windows 通知气泡（缺外部通知工具时回退普通通知；Headless 点击回调测试）；真实平台通知中心点击验证见 S9-EXT-02。

**S4-1 验收**：拖拽停靠/面板独立窗口/主题编辑器/垂直聚合有 Headless 或 VM 回归；重启后布局/主题/面板状态恢复；设置项全部有真实读写路径；文档更新。

#### S4-2 终端生产力（W4–W8，约 6–7 人周）
- [x] ✅ **已完成前置（TERM-01 部分）**：本地/SSH Bash/Zsh 私有 Shell 集成（OSC 133/OSC 7、bash<4.4 DEBUG trap 回退）、本地 PowerShell 提示符/目录集成、终端跟随文件面板/面板跟随终端开关已落地。
- [x] ✅ **TERM-01 Shell 集成（实现完成；Windows 真机验证见 S9）**：PowerShell OSC 133 C/D 脚本、SSH PowerShell 探测/回退、WSL 路径双向映射、远程文件面板“在终端中打开文件夹”、Remembered Directory、严格空闲提示、本地 Shell 图标已接线；批次 18 新增 `WslDistroParser` 解码 UTF-16LE（含/不含 BOM）与 UTF-8 `wsl.exe -l -q` 输出（去表头/`*`/重复/控制字符）并加单测；真实 Windows PowerShell/ConPTY/WSL 发行版启动验证见 S9-EXT-01（`docs/windows-validation.md`）。
- [x] ✅ **已完成前置（TERM-02 部分）**：基于 OSC 133 的命令块捕获、侧栏折叠/展开/状态/逐块复制与命令历史联动已落地。
- [x] ✅ **TERM-02 行内命令块**：OSC 133 交替底色/行内折叠保留命令行+行数徽标/右键折叠·复制/备用屏无 fallback；批次 14 修复 fallback 范围与回滚/ED3/清空联动；批次 15 `TerminalSearch.FindMatches` 支持隐藏行回调并在折叠块边界断段，`TerminalControl` 搜索/选区绘制/复制文本跳过折叠隐藏行，折叠切换时刷新搜索；新增隐藏行搜索/选区/复制测试。
- [x] ✅ **TERM-03 内联图片**：Kitty/iTerm2/SIXEL 解码与 32 张/4 MiB/2000 维/16MP 上限；批次 14 增加 SIXEL 广告开关（DA1 `;4` 与 DCS 门控）与主机三态覆盖、Kitty raw RGB/RGBA 转 RGBA 并实际渲染、iTerm2 width/height cells、ComputeInlineImageSize 单元格/视口等比缩放、Kitty 按 id/大写 D 删除、图片 Row 随回滚平移清理与 ED3/Reset 联动；新增协议解码/缩放/删除/回滚清理测试（渲染在控件内以逻辑+渲染函数验证，未做逐像素图像对比）。
- [x] ✅ **已完成前置（TERM-05 部分）**：UTF-8 流式解码、SGR 16/256/真彩与属性、备用屏、有界/无限回滚、宽字符/组合字符、resize 软换行重排、鼠标 X10/SGR/urxvt、焦点上报、DECSCUSR、同步输出延迟、Kitty 键盘基础/CSI-u、OSC 0/2/7/8/52、DA1/DSR、协议 fixture/模糊语料已落地。
- [x] ✅ **TERM-05 渲染/协议（扩展子集边界）**：连字/光标拖尾/滚动条宽度/win32-input-mode/预测回显/SIXEL 广告/DECSCUSR 1–6 与强制形状/输出字符集右键实时切换已接线；批次 18 Kitty 图形新增 `o=z` zlib 有界解压（超 4MiB 失败关闭）、`a=q` 查询响应、`a=t` 仅传输 + `a=p` 放置（相对位置/像素偏移/裁剪/层级/placement id）、按 placement/区域/数据删除、源裁剪渲染、分块多 id 与 1,200 轮确定性 fuzz + 24 个 checked-in 语料；仍保留边界：Kitty 动画帧/Unicode 占位等更完整扩展未实现，无逐像素截图对比。
- [x] ✅ **已完成前置（TERM-06 部分）**：10 条内置 + 自定义高亮规则、基础输出触发器（捕获组/冷却/每会话一次）、HTTP/OSC 8/文件路径/`vscode://` 链接识别、自动识别链接开关（关闭后仅 OSC 8 可点击）、密码提示候选/身份与自动填充规则、基础追踪反馈已落地。
- [x] ✅ **TERM-06 高亮/触发器/交互**：高亮拖拽排序并重排优先级、预设颜色下拉+hex+预览色块、内置规则开关写入 `highlight_disabled_builtins`；触发器 12 动作/主机与分组范围/延迟/保险库参数/Instant 分离语义（chunk 即时 vs 行缓冲）均有运行时与 UI（HighlightText/HighlightLine 真实高亮，VaultParameter 仅允许发送/执行/注入动作并运行时读保险库）；主机编辑页 AutoLinks/SIXEL 三态覆盖、终端右键下载远程文件（文件/目录与 `~` 解析）、单词分隔符设置、后台密码提示通知已接线；新增 VM/运行时/Headless 测试。
- [x] ✅ **已完成前置（TERM-07 部分）**：手动输出日志开始/停止与轮转、自动输出日志（新终端自动记录、敏感跳过、目录可相对数据目录、行首时间戳、单文件 MB 轮转、保留轮转文件数、重名唯一文件名）、SQLite 会话日志（可选输入、类型/状态筛选、搜索、JSON/CSV 导出含可选输入、保留天数清理、启动应用保留期）、`.cast` 录制/回放、5000 条命令历史与内置命令补全、快捷命令变量模板/分组/导入导出已落地。
- [x] ✅ **TERM-07 日志/历史/录制/补全**：会话日志原因细分/脱敏、`.mottyrec` 解码与 64MiB 上限、HTTPS 命令库镜像/缓存/失败提示、快捷命令排序/多目标/快捷键字段；批次 14 完成内联灰字建议 Right 键接受、后台快捷命令监听 `CommandCompleted`/退出码 Toast 与 10 分钟超时说明、快捷命令增改即时刷新命令注册表、命令历史每页 100 条上一页/下一页、`.mottyrec` GOPREC 写入并与 `AsciicastPlayer` 往返测试；SSH 在线补全建议仍需 Shell 集成/命令历史数据（无数据时不显示）。

**S4-2 验收**：真实 bash/zsh/PowerShell（可用的平台）会话集成不污染用户 rc；命令块行内/折叠/复制测试；内联图片协议 fixture 不破坏吞吐；日志/触发/补全边界测试；性能基线不退化。

#### S4-3 编辑器与 AI 产品化（W5–W9，约 6–7 人周）
- [x] ✅ **FILE-01 语法高亮**：语言注册表/自动手选/状态栏选择/可见行叠加渲染/大文件降级；批次 14 新增 `IncrementalSyntaxCache`（按首个变更行增量重算并保留跨行块注释/标签状态）、Markdown 语法 profile 与行内 Markdown 高亮、`.md`→markdown 映射与编辑器高亮自动化测试（轻量词法扫描而非完整语法解析）。
- [x] ✅ **已完成前置（FILE-02 部分）**：花括号块代码折叠（嵌套/占位只读/展开折叠全折叠）、JSON 完整格式化、XML 完整格式化（保留注释/命名空间/实体拼写/属性引号/CDATA/空行/混合内容/`xml:space="preserve"`/非 UTF-8 声明）、C/C#/JS/TS/Go/Rust/Kotlin/Swift/CSS 等花括号语言缩进格式化、Myers 磁盘 diff 与跳转行已落地。
- [x] ✅ **FILE-02 折叠/格式化/diff**：折叠 gutter/花括号·region·块注释、TOML/YAML/SQL 轻量词法安全格式化（SQL 仍非完整解析器，保留有据边界）、CSS 词法安全格式化、格式化快捷键、冲突标记合并、600ms 防抖磁盘 diff、行级三方基线自动合并；批次 15 `FindIndentFoldRanges` 扩展 `:`/`[`/`(`/`{` 块并新增 `FindAllFoldRanges`，编辑器 gutter/折叠命令统一覆盖 Python/CSS/SQL 等全部语言；新增多语言折叠测试。
- [x] ✅ **已完成前置（FILE-03 部分）**：Markdown 分栏预览（标题/段落/列表/任务列表 ☐☑/引用/代码块/分隔线/行内样式/链接/脚注引用与底部脚注/表头与列对齐/独立图片块异步加载与 alt-title/滚动同步）、行内与列表/引用/表格图片加载缓存及尺寸上限、受限安全 HTML（危险标签内容移除、事件属性忽略、主动 URL 拒绝、实体解码）、围栏代码块多语言词法高亮、预览可选中文本/复制全文、预览查找（大小写模式/计数/上一下一个/当前匹配高亮与滚动）已落地，预览摘要统计任务/脚注/图片数量。
- [x] ✅ **FILE-03 Markdown 预览**：查找/替换写回、任务/脚注/图片/安全 HTML/代码高亮/复制全文；批次 14 增加基于源行号的逐块滚动锚点近似映射（`MapByAnchors`）与 HTML 块常见标签 section 布局（h1–h6/p/div/li/blockquote/pre/hr，含代码块/引用/列表/分隔线样式）；新增解析/锚点测试（边界：源行高近似、复杂内嵌/表格/有序列表编号未完整布局）。
- [x] ✅ **已完成前置（FILE-04 部分）**：15 编码检测/BOM/换行/往返校验、保存前哈希冲突检测与强制覆盖、二进制/超大只读提示、外部编辑器哈希校验、只读图片预览（16MP/32MiB）、可配置文件预览上限（`file_preview_limit_mb` 默认 20MB/0 不限制）、本地保存保留 Unix 权限、按文件检测 Tab/空格缩进并用于 Tab/自动缩进、本地符号链接保存保留链接并写入目标/保留目标权限已落地。
- [x] ✅ **FILE-04 编辑器健壮性**：远程保存失败重试/草稿提示、只读/超大/二进制/SQLite/PDF 拒绝、符号链接与权限保留、图片按钮缩放；批次 14 增加替换预览面板、图片拖拽平移与 Ctrl/Cmd+滚轮缩放、远程保存错误分类（权限/空间/连接）、本地/SFTP/SCP 原子替换统一（SFTP `.attoy-bak` 回滚、SCP `.attoy-part`+`mv -f`，e2esshd SCP-only 夹具允许列表/测试同步）及测试。
- [x] ✅ **已完成前置（AI-01 部分）**：Ask/Agent、审批门/风险分级、上下文脱敏/预算、会话历史（重命名/复制/删除/按标题或消息内容搜索/基于用户或助手单条消息创建新会话分支）、多终端 `@` 提及、文本/图片附件基础、Office Open XML（docx/xlsx/pptx）文本提取（≤8 MiB / zip 与 XML 安全限额 / 旧版格式拒绝 / 12000 字截断）、本机自定义指令（≤256 字符，设置页/搜索/Ask+Agent 系统消息前脱敏）、HTTP 服务商推理档位（OpenAI `reasoning_effort`/Anthropic `thinking` 预算）、思考过程折叠展示与本地持久化、整条消息复制、联网搜索/网页读取与每请求首次审批、AI 审计已落地。
- [x] ✅ **AI-01 AI 助手**：上传 SSH 确认/临时 ID/不覆盖/清理、`@note`/`@note:<标题>`、`ai_max_hosts`、Ask→Agent、审批门/撤销、运行状态/Inbox/插话/撤销审批按钮均接线；批次 15 新增 `AiHookDispatcher` 与本机设备设置 `ai_lifecycle_hooks`（JSON `{event,command,enabled}`，事件校验/数量上限 16/命令长度与控制字符校验，Shell 5 秒超时，stdin 事件 JSON + 脱敏 detail + `ATTOY_AI_HOOK_*` 环境变量，仅本机不同步，设置页校验/保存/搜索；Ask/Agent/工具事件派发；真实子进程与 Runner 测试）；Headless AI 面板真实鼠标点击发送回归。
- [x] ✅ **已完成前置（AI-02 部分）**：7 个本机 CLI 适配器、自动发现/指定路径、隔离运行目录、认证状态检查、敏感登录终端、短期回环 MCP 工具桥、第三方插件/OpenCode v1/v2 与外部 MCP 探测已落地。
- [x] ✅ **AI-02 CLI 适配器（实现完成；真实 CLI/云端点互调见 S9）**：7 个适配器（claude-code/codex/opencode/pi/qoder/codebuddy/antigravity）均有 Unix 脚本化真实子进程模型探测测试；模型保留/Codex 档位/Planner 断言通过；批次 18 新增真实 `opencode v2.5.1` 通过 Attoy Runner 对本地 loopback OpenAI-compatible mock 的完整探测/stdio/JSON 流/用量/清理互调测试，以及 `AiCliProcess` Windows `.cmd/.bat` shim 启动 + Windows 7 适配器脚本化测试（Windows CI 运行，macOS 跳过）；其余 6 个第三方 CLI 真实互调、真实云端点与 Windows shim 实际通过结果见 S9-EXT-03。
- [x] ✅ **已完成前置（IMP-01 部分）**：9 类导入器（OpenSSH config/PuTTY/Xshell/MobaXterm/WinSCP/WindTerm/Electerm/Tabby/Excel）、SSH Config 托管区块双向同步、Excel 主机目录导出已落地。
- [x] ✅ **IMP-01 首批导入器**：17 个解析器（含 8 类新增、Xshell `.xts`、WindTerm/UniTerm 加密、Netcatty CSV）；主机页导入器选择器（自动/强制）、`DetectImporter` 覆盖 SecureCRT/FinalShell/Xterminal/XPipe/RDM/mRemoteNG，并修复 Electerm 因含 JSON `host`/`ssh` 字段被误判为 FinalShell 的识别顺序问题；解锁弹窗按实际导入器显示名称、`ImportUtil.ReadAllText` 严格 UTF-8 + GB18030 回退、明文密码确认后仅入保险库；批次 15 新增 8 类客户端格式 fixture 文件、识别/导入与 Headless 导入 UI 列表刷新测试；真实客户端导出样本全量复验见 S9-EXT-07。

**S4-3 验收**：编辑器语法高亮/折叠/格式化/Markdown/健壮性 headless/单元测试；AI 新流程有 VM/审批/脱敏测试；导入器有 fixture 与密码不泄露断言；文档边界更新（批次 14 后仍保留真实外部客户端/第三方 CLI 与 hooks 边界）。

#### S4-4 安全/隐私与文档（W6–W10，约 2–3 人周，可与 S4-3 并行）
- [x] ✅ **已完成前置（SEC-03 部分）**：应用日志轮转与脱敏、崩溃日志、诊断包导出、会话日志输入开关、清理入口、AI/MCP 审批门/审计、MCP 回环/bearer/命名令牌与 ADR-003 访问模型已落地。
- [x] ✅ **SEC-03**：`privacy_mask` 开关在 HostsPageViewModel.Reload 传入 `HostListItem` 并由 MainWindow.ApplyPrivacyMask 在启动/设置切换刷新主/侧主机页（真实列表测试）；诊断包敏感项审核清单 + 脱敏报告预览 UI；手动清理应用日志按钮；`log_retention_days` 修改即时清理过期日志；最近错误保留/显示最近 50 条并可清空；`docs/security.md` 隐私掩码/日志/诊断描述与代码一致，审批矩阵按测试类映射；审计仍有边界：日志 ZIP 不对旧日志二次脱敏、审批矩阵非逐用例 ID 报告。
- [x] ✅ **已完成前置（横切文档）**：`features.md`/`architecture.md`/`testing.md`/`packaging.md`/`README.md` 已按 2026-12-27 基线更新；本路线图已建立状态勾选与证据规则。
- [x] ✅ **横切收尾（批次 18 已同步；持续维护）**：批次 13–18 均按真实运行路径/UI 入口/测试证据同步 `README.md`、`docs/features.md`、`docs/security.md`、`docs/testing.md`、`docs/i18n-inventory.md`、`docs/architecture.md`、`docs/windows-validation.md` 与路线图；新增 `scripts/i18n-audit.py` 防回退；后续批次继续执行，禁止把模型/服务单测直接标为端到端完成。

**S4 出口门**：默认 + 夹具测试全绿；新增 Headless/性能基线稳定；工作台/终端/编辑器/AI 高频 gap 代码/自动化完成；首批导入器与隐私/威胁模型/ADR 入库；S5 的 Notes/SRV 接口契约冻结。真实 Windows/三平台/第三方 CLI/人工翻译校对等外部验证在 3.9 S9 单独闭环，不混入本阶段代码勾选，但发布前必须关闭。

### 3.4 S5：笔记、服务器工具与数据闭环（W9–W18）

**目标**：把 Attoy 从“终端工作台”扩展为包含知识库、服务器工具、云同步和外部 agent 完整闭环的工作台。

#### S5-0 笔记系统（W9–W13，约 5–6 人周）
- [x] ✅ **已完成前置（NOTE-01 部分）**：`note`/`note-folder` 记录常量、同步范围映射与隐藏导航占位已预留。
- [x] ✅ **NOTE-01**（批次 19）：`Attoy.Notes` 扩展 `NoteRevision`/`NoteMergeService`/`NoteLocalStateStore`/`NoteHostLinkParser` 与修订记录（上限 50/笔记）、1MiB 内容与记录 payload 校验、祖先链三路合并/快进/冲突副本、预算内 LCS 三方合并；`NotesPanelViewModel`/`NotesPanelView` 补齐文件夹树/标签过滤/固定/排序/拖拽与上下移动/批量删除/修订恢复、Markdown 格式工具栏/语法高亮叠加/分屏预览/滚动同步/查找替换/本地·远程·粘贴 data URI 图片（表格内图片渲染）/导入导出 front matter（≤1MiB）、本机草稿自动保存与恢复、`NotesWindow` 独立窗口与侧边栏共享 VM；`NoteImageService`/`NoteMarkdownEditing`/`NoteMarkdownCodec` 与 Headless 分屏/独立窗口回归。
- [x] ✅ **NOTE-02**（批次 20）：主机关联（`HostIds`/`HostGroups`/内联 `{@Host:…@Address:…@User:…@Label:…@}` 解析/插入/失效保留/主机选择器）；`NoteFileLinkService` 本机 Markdown 与文件夹双向同步（归一化/原始字节基线指纹、UTF-8 BOM/CRLF 保留、临时文件+原子替换+Unix 权限保留、外部修改 `file_conflict` 保留磁盘并新建草稿冲突副本、缺失自动重建、文件夹新 `.md` 导入/标题文件名清洗）；本机路径/草稿仅存 `local` 表且在备份本地值导出中排除；AI `@note` 提及/脱敏上下文；MCP `note_query`（Low，observe 可用）与 `note_edit`（版本校验 `expectedRevision`、仅 all 暴露、遵守本机文件指纹冲突）注册并接入工具目录；同步范围映射 `note-revision` → `Notes`，备份恢复修订、搜索接入命令面板；Web 边界写入 ADR-005/features（无 Web 版，桌面专属本机链接/选择器/独立窗口不暴露）。批次 21 补充：面板保存走 `SaveChecked` 并生成冲突副本；`SyncService` 接入 `NoteSyncReconciler`（非重叠合并、冲突副本去重）；文件夹拖拽移动/顶层回收与可搜索主机选择器已接入。
- [x] ✅ **验收**：新增 `S5Batch19NotesCoreTests`（4）、`S5Batch20NotesIntegrationTests`（5）、`S5Batch19NotesHeadlessTests`（1）：CRUD/文件夹树/标签/固定/排序/批量删除/重排、修订/快进/三路合并/冲突副本/上限、Markdown 编解码与 1MiB、工具栏/查找替换/图片/预览/滚动同步/草稿恢复/主机选择器/内联标记、本机文件 BOM/CRLF/权限/原子/`file_conflict`/冲突副本、文件夹双向同步/本地路径不入同步备份、AI 上下文、MCP 版本冲突与访问级别、同步/备份/搜索与 Headless 分屏/独立窗口/关闭保护；真实外部 MCP 客户端 e2e 与真实三设备外部同步按 S9-EXT-06/07 保留。

#### S5-1 服务器监控与远程工具（W10–W15，约 6–8 人周）
- [x] ✅ **已完成前置（SRV-01 部分）**：SSH Linux 固定脚本资源采样（CPU/内存/Swap/磁盘/网络/负载/运行时间/可选 NVIDIA GPU 字段）、监控台间隔/历史/错误状态、终端侧边监控面板已落地。
- [ ] ⬜ **SRV-01 监控（剩余）**：本地 macOS/Linux/Windows/WSL 采样、远程 Windows、主机信息、GPU（NVIDIA/AMD/ARM）、CPU 核心/磁盘/挂载点、sudo 采样、面板宽度/位置/默认打开、多主机并行、历史持久化。
- [ ] ⬜ **SRV-02 仪表盘**：多主机卡片/曲线/采样间隔/保留期/自定义面板/批量启停/主机选择器；内存/历史存储上限与虚拟化绘制。
- [x] ✅ **已完成前置（SRV-03 部分）**：进程列表/搜索/排序/详情、TERM/KILL 信号、renice、关闭取消、危险操作确认与固定命令解析已落地。
- [ ] ⬜ **SRV-03 进程（剩余）**：端口列、容器归属、完整命令行/环境变量按需读取、批量动作、Windows 远程进程、采集时间、权限/大小限制详情。
- [ ] ⬜ **SRV-04 容器**：Docker/Podman/nerdctl/containerd/crictl/CRI-O 探测与上下文/Compose 分组、列表/生命周期/详情/日志/top/usage/镜像/卷/网络/exec 新标签（bash/sh/ash 或自定义）、复制 ID/名称、引擎路径复用、容器文件面板（依赖 FILE-06）。
- [x] ✅ **已完成前置（SRV-05 部分）**：远程进程独立工具窗口、会话关闭取消查询与固定命令安全模式已落地。
- [ ] ⬜ **SRV-05 远程日志/工具窗口（剩余）**：日志跟随（路径/glob 上限/64KiB 行/2MiB/5000 行/取消/不注入终端）、主机信息、每会话独立可移动缩放工具窗口/重复聚焦/关闭取消/会话关闭联动。
- [ ] ⬜ **SRV-06 批量安全操作**：多主机并发/取消/超时/部分失败汇总/sudo/固定命令参数校验/注入测试/审计。
- [ ] ⬜ **验收**：本地/远程 Linux/Windows/WSL 夹具（可用平台）；monitor 采样/重试/取消；容器 mock/真实 Docker；日志大文件与取消；批量部分失败/注入防护；远程工具窗口 headless UI。

#### S5-2 同步、备份与迁移（W12–W16，约 3–4 人周）
- [ ] ⬜ **SYNC-01 CNB**：CNB 仓库/文件条件写实现（参考 Motty `internal/cloudsync`/`internal/gitsmart` 行为，不照搬 Go 代码）；设置项/字段/测试连接/不安全 HTTP 开关/契约测试/错误分类；文档更新。
- [x] ✅ **已完成前置（SYNC-02 部分）**：`.attoybak` 导出/导入/预览/恢复副本、14 类记录级同步与 HLC/墓碑合并、六后端单活、跨进程锁/失败分类、Motty 只读导入（host/snippet/highlight/known_hosts/schemes）已落地。
- [ ] ⬜ **SYNC-02（剩余）**：`known_hosts` 同步范围与合并规则/测试；远端覆盖恢复（确认、`.before-restore`、恢复后重载页面）；同步冲突/失败报告 UI；共享设置/工具栏记录白名单；Motty 数据导入扩展（triggers/forwards/settings/AI providers/notes 等，只读、预览/跳过报告）；`.mottybak` 兼容评估结论；凭据/密钥同步安全决策文档。
- [x] ✅ **已完成前置（IMP-02 部分）**：快捷命令/高亮/触发器导入导出、Excel 主机目录导出、`attoy://`/`ssh://`/`.xsh`/CLI 外部启动与协议注册脚本已落地。
- [ ] ⬜ **IMP-02（剩余）**：AI 服务商导入（cc-switch/magpie 格式）、`.xresources` 配色导入、JMS/xshell/xftp/外部启动器参数、Markdown/目录关联、Excel 密码列/加密导出边界；URL Scheme 注册脚本更新。
- [ ] ⬜ **验收**：三设备同步收敛 + 墓碑；CNB 契约测试；覆盖恢复安全副本；导入器 fixture/不泄露密码；配置文件同步不覆盖设备项。

#### S5-3 AI/MCP 工具闭环与文件收尾（W13–W18，约 5–6 人周）
- [ ] ⬜ **AI-03（第一批）**：会话工具（`list_sessions`/`terminal_open`/`terminal_duplicate`/`session_reconnect`/`session_close`/`terminal_read`/`terminal_send`/`terminal_exec_many`/`terminal_sudo_exec`/`terminal_shell_open`/`terminal_shell_send`/`tool_output_read`）；传输工具（`sftp_stat`/`sftp_checksum`/`transfer_status`/`transfer_cancel`，复用现有 SFTP/SCP 与并发限制）；`forward_start`/`forward_stop`；`host_resources`/`host_activity`；`note_query`/`note_edit` 已完成（批次 20）；输出分页/structuredContent/超时/会话归属与测试。
- [x] ✅ **已完成前置（AI-04 部分）**：HTTP MCP 默认关闭/回环/bearer/`Mcp-Session-Id`、命名令牌与 observe/ask/all 访问级别、15 客户端预设、`attoy mcp-serve`（--data-dir/--access/--allow-shell）、`attoy mcp-bridge`、30 天审计保留/导出、按主机 AllowMcpConnect 基础授权已落地。
- [ ] ⬜ **AI-04 MCP（剩余）**：`mcp-serve` 参数（`--host`/`--allow-tool`/`--transfer-root`/`--allow-sudo`/`--sudo-nopasswd`/`--http-client`/`--revoke-http-client`）；按令牌主机+工具范围与权限降级；输出缓存/会话隔离/404 -32001/bridge 重连；按主机授权 UI、活动审计、审计不可用 fail-closed、应用锁/关闭窗口联动、全部允许风险确认；真实外部 MCP 客户端端到端测试。
- [x] ✅ **已完成前置（FILE-05 部分）**：SFTP/SCP 双栏多标签/共享队列/暂停继续/重试/`.attoy-part` 续传/SHA-256 前缀校验/属性/权限属主/强制删除/压缩解压/传输历史/递归搜索/受限 sudo 已落地。
- [ ] ⬜ **FILE-05（剩余）**：传输队列跨重启恢复；压缩进度/覆盖合并策略；sudo 全操作（上传/归档/权限/属主/续传/时间）与真实 sudo fixture e2e；SCP 属主/校验和/压缩/旧版兼容；双栏子标签管理/状态恢复/框选/批量另存为/显示列设置；子目录搜索独立连接与结果操作。
- [ ] ⬜ **TERM-04**：ZMODEM/TRZSZ/XMODEM/YMODEM 解析与文件传输、进度/取消/安全路径/不覆盖/拖拽集成、协议互操作测试；串口控制器可用后接入 CONN-04 测试。
- [ ] ⬜ **FILE-06（容器部分）**：容器文件面板（依赖 SRV-04），浏览/上传/下载/重命名/删除走固定容器命令/参数校验。
- [ ] ⬜ **验收**：真实 MCP 客户端完成会话/终端/传输/转发/笔记工具与审批拒绝路径；MCP 权限/会话隔离/审计测试；sudo/压缩/队列/双栏/ZMODEM 测试；性能基线扩展（大文件/SFTP）。

**S5 出口门**：笔记页恢复可见且 e2e/同步/AI/MCP 完整；服务器工具覆盖监控/仪表盘/进程/容器/日志/批量；CNB + 覆盖恢复 + 导入扩展完成；MCP 工具与权限矩阵按阶段完成；文件/终端流传输收尾；文档/测试同步。

### 3.5 S6：连接协议与安全扩展（W17–W28）

**目标**：补齐 SSH 认证与连接复用长尾，交付设备/文件协议、X11/浏览器/本地代理，并收口保险库/OTP/自动填充管理。

#### S6-0 SSH、连接复用与网络（W17–W21，约 5–6 人周）
- [x] ✅ **已完成前置（CONN-01 部分）**：密码/私钥/agent/Kerberos 标志/多问 KBI/PPK v2-v3/用户证书自动发现/FIDO2（系统 agent）、主机密钥未知/变更/撤销确认、known_hosts 读写与 `accept-new`、连接阶段日志/超时/保活/重连、登录后多步 expect/send 已落地。
- [ ] ⬜ **CONN-01（剩余）**：CA 证书校验（`@cert-authority`）、未知证书确认/retrust UI、主机密钥算法选择器、StrictHostKeyChecking 映射；自定义 agent socket/默认密钥发现/`IdentitiesOnly`/agent 转发实际通道/SetEnv；登录后堡垒机自动菜单（等待、TOTP 逐位、正则、手动接管、失败重试、测试连接含 OTP）；与 Tmds.Ssh 能力核对/必要 adapter 扩展与 e2esshd 集成测试。
- [ ] ⬜ **CONN-02**：部分完成——批次 15 实现 `ISshSession` 共享引用计数：复制标签/窗格 `+` 复用已连接底层连接、跳过启动/登录命令、Subtitle 复用标识、最后一个引用关闭才释放（e2esshd 实测原会话保持连接）；未闭环：单通道/断开回退、tmux/zellij 标签识别/恢复、完整会话管理器 UI 与冲突处理。
- [x] ✅ **已完成前置（CONN-11 部分）**：跳板路由、命名 SOCKS5/HTTP CONNECT 代理、`ProxyCommand`、四类转发规则 CRUD/状态机/真实流量统计/Waiting 随连接续启/会话清理已落地。
- [ ] ⬜ **CONN-11（剩余）**：转发自动启动选项/复制规则/主机删除保护/IPv6/端口冲突策略/`no_proxy`/本地终端代理/系统代理跟随/连接历史与错误分类/诊断导出；转发状态事件与 MCP 联动。
- [x] ✅ **已完成前置（SEC-02 部分）**：保险库主密码/系统密钥库/应用锁、密钥链生成导入导出/证书/显示私钥/OTP/部署 `authorized_keys`、身份管理、自动填充规则基础、密码提示候选/OTP 自动填入已落地。
- [ ] ⬜ **SEC-02（剩余）**：保险库条目管理（查看/编辑/复制/分组/搜索/旧格式迁移/便携仅主密码策略）、OTP 主机绑定/复制/参数、自动填充规则排序/导入导出/每会话状态/规则测试。
- [ ] ⬜ **验收**：CA/retrust/算法/agent 转发/login 步骤/e2esshd 与真实 OpenSSH 互操作；连接复制/共享/回退测试；代理/转发/网络错误分类测试；保险库/OTP/自动填充安全测试。

#### S6-1 设备与文件协议（W19–W25，约 6–8 人周）
- [ ] ⬜ **CONN-03 Telnet**：选项协商、自动登录提示（用户名/密码等按边界）、`telnet://`、明文警告、MCP 设备控制台语义；loopback 测试服务器。
- [ ] ⬜ **CONN-04 串口**：端口枚举/线路参数/数据位校验停止位流控/毫秒时间戳/自动日志/X-YMODEM 联动；跨平台串口层或库选型与测试。
- [ ] ⬜ **CONN-05 ADB**：`adb` 路径发现、设备检测/无线 connect、`adb shell`、临时 env 脚本清理、失败回退、近似文件列表、流式上传下载、MCP 终端语义。
- [ ] ⬜ **CONN-06 FTP/FTPS**：显式 TLS 默认、隐式 FTPS、拒绝降级、明文警告、被动模式、独立会话、接入文件面板/双栏/队列/属性；FileZilla 导入；loopback FTP/FTPS 服务测试。
- [ ] ⬜ **FILE-06（FTP/ADB）**：FTP/ADB 文件面板与传输复用现有 `IFileBackend`/传输队列，明确近似属性与失败边界。
- [ ] ⬜ **验收**：每个协议有真实或 loopback fixture 连接/终端/文件/断开/错误测试；明文警告/拒绝降级/临时清理/超时/取消；主界面协议选择/新建主机/测试连接可用；文档边界。

#### S6-2 高级通道与长尾评估（W22–W28，约 5–6 人周）
- [ ] ⬜ **CONN-07 Mosh**：SSH bootstrap/mosh-server 握手、UDP 传输、SSP 预测、locale、关闭清理、无 SFTP/转发/监控边界提示；真实 mosh-server 1.4 loopback 验证。
- [ ] ⬜ **CONN-09 X11（外置）**：SSH X11 通道请求、会话 cookie 校验替换、X11 服务端自动/仅外置探测、失败降级与主机选项；外置 X server 联调或 headless 验证；内置 X 服务端排 S8。
- [ ] ⬜ **CONN-10 SSH 浏览器/本地代理**：Chromium 家族探测/临时 profile/SOCKS5 隧道/清理；本地 HTTP 代理反向暴露到远端回环/环境变量与 Docker 配置恢复/自动停止/MCP `local_proxy_*` 工具；UI 面板与安全边界。
- [ ] ⬜ **AI-03（第二批）**：`rzsz_upload`/`rzsz_download`/`rzsz_status`、`local_proxy_status/start/stop/test` 工具与审批/可见终端限制/超时。
- [ ] ⬜ **CONN-08 评估**：ET `etterminal` 协议与真实服务器评估报告；如投入可控则实现，否则记录有据差异与替代方案（在 S8 决策）。
- [x] ✅ **已完成前置（CONN-12 部分）**：主机列表/搜索/新建编辑删除/批量删除/批量移动分组/分组/标签/备注/颜色图标/协议端口用户认证字段/SSH Config 同步/工作区模板引用已落地。
- [ ] ⬜ **CONN-12（剩余）**：主机管理细节（标签筛选 chips、批量编辑、隐私掩码、按协议筛选、排序/最近使用、连接共享设置、密码列导入边界）。
- [ ] ⬜ **验收**：Mosh/SSH 浏览器/本地代理/X11 外置各自有真实/loopback 验证与失败路径；本地代理恢复命令与 Docker 配置测试；MCP 工具接入；性能/安全测试。

**S6 出口门**：SSH 认证/agent/连接复用/转发收尾；Telnet/串口/ADB/FTP/FTPS 可用且文件面板打通；Mosh/本地代理/SSH 浏览器/X11 外置可用；ET 有决策；保险库/OTP/自动填充管理收口；文档与测试更新。

### 3.6 S7：远程桌面（Spike W8–W10；实现 W22–W38，可并行）

**目标**：交付统一远程桌面框架与 VNC/RDP/SPICE，覆盖证书固定、SSH 隧道、剪贴板/文件接收、音频/共享文件夹/多显示器按边界，并接入 AI/MCP。

#### S7-0 RDP 路线 spike（W8–W10，约 2–3 人周）
- [x] ✅ **DESK-01**：完成 FreeRDP 3.35 vs 纯自研/商业 SDK 许可与路线评估（ADR-007）；`spikes/rdp-poc/` 本地真实 PoC 已通过（FreeRDP C API TLS 1.2 + CredSSP/NLA 直接 NTLMv2 + CredSSP public-key binding + MCS/GCC + `STATUS_VALID_CLIENT` + GDI 位图像素 + 键盘/鼠标输入 PDU 捕获）；仍未验证 SPNEGO/Kerberos、RDPGFX/AVC444、证书 pin/SSH 隧道/剪贴板/音频/RDPDR/多显示器、真实 Windows/xrdp 与三平台打包（列为 S7-0/DESK-04 后续）。

#### S7-1 框架与 VNC（W22–W28，约 6–8 人周）
- [ ] ⬜ **DESK-02 统一框架**：桌面会话接口/标签模型/缩放适应·100%·平移/全屏浮动栏停靠/焦点捕获释放/只读/纯画面/剪贴板同步策略/文件与图片接收确认/RTT 状态/重连/证书存储/SSH 隧道/隐藏标签停流/IME/指针滚轮键盘/剪贴板反转与安全提示。
- [ ] ⬜ **DESK-03 VNC**：RFB 3.3/3.7/3.8、None/VNC Auth/RealVNC RA2（RSA-AES）、Raw/CopyRect/RRE/Hextile/ZRLE、扩展桌面尺寸/显示器选择、文本剪贴板、只读、SSH 隧道、证书 pin、`vnc://`、真实服务互操作（TigerVNC/RealVNC 或 fixture）与边界文档。

#### S7-2 RDP（W24–W36，约 10–14 人周）
- [ ] ⬜ **DESK-04**：按 spike 结论实现完整 RDP 能力（TLS/NLA/CredSSP/证书 pin、图形管线/编码/解码、显示大小/DPI/多显示器、剪贴板文本/图片/文件接收确认、音频/麦克风、RDPDR 共享文件夹、Mac 键位映射、Alternate shell、`rdp://` 参数 shell/width/height/resolution/size、连接结束/服务器登出不自动重连、SSH 隧道、质量/带宽设置）；真实 Windows/xrdp 互操作与模糊/恢复测试。
- [ ] ⬜ **DESK-07**：主机编辑器桌面字段（质量/缩放/音频/共享文件夹/Alternate shell/只读/剪贴板/分辨率）；URL scheme（`rdp://`/`rdp+ssh://`/`vnc://`/`vnc+ssh://`/JMS 如适用）与协议注册；桌面证书记录/备份/同步边界。

#### S7-3 SPICE 与 AI 桌面工具（W30–W38，约 5–7 人周）
- [ ] ⬜ **DESK-05 SPICE**：QEMU 5930/TLS 证书 pin、QXL 显示解码（QUIC/LZ/GLZ/LZ4/JPEG）、指针/键盘/光标、剪贴板/resize（vdagent）、ticket 密码、SSH 隧道、`spice:` 条目与边界；真实/loopback 验证。
- [ ] ⬜ **DESK-06 桌面 AI/MCP**：`desktop_screenshot`/`desktop_act`（千分比坐标、动作序列、按键释放、停止/超时、风险审批、外部 MCP 屏幕共享同意）、与 UI 浮层/Host 授权集成测试。
- [ ] ⬜ **AI-03（desktop 部分）**：工具注册/审批/审计/输出边界；与统一框架/会话生命周期一致。

#### S7 出口门
- RDP spike ADR 评审通过；统一框架 + VNC + RDP 核心通过真实服务器互操作（至少覆盖 NLA、图形、输入、剪贴板、SSH 隧道）；SPICE/桌面工具完成或按边界交付；证书固定/只读/剪贴板/文件确认/焦点键盘安全测试；性能/隐藏标签不拉流/断线恢复测试；边界文档写入 `features.md`。

### 3.7 S8：平台发布、Web 与终验（W34+）

**目标**：完成正式发布能力、Web/relay 浏览器版、平台特性和长尾收口，达成“所有 gap 关闭或有据差异”。

#### S8-0 发布闭环（约 3–5 人周）
- [x] ✅ **已完成前置（PLAT-01 部分）**：三平台自包含打包脚本/RID 产物与 SHA256、GitHub Actions CI/Release、`attoy://`/`.xsh` 协议注册脚本、GitHub Releases 更新检查（stable/beta/自动检查/手动检查）、便携数据目录解析已落地。
- [ ] ⬜ **PLAT-01（剩余）**：Apple 签名/公证、Windows 签名、Inno Setup 实编、Linux deb/rpm/AppImage 产物稳定；Homebrew cask/Scoop 清单；Velopack 或自更新器原地/差分升级与便携版数据保留；更新管理/更新日志/版本说明；三平台安装/升级/卸载/冒烟回归；CI 发布 secrets 与产物校验。真实凭据/三平台安装升级验证在 3.9 S9-EXT-06 登记外部结果。

#### S8-1 平台与安全长尾（约 5–7 人周）
- [ ] ⬜ **SEC-01**：Touch ID/Windows Hello 解锁/失败回退/全窗口应用锁覆盖/独立窗口锁状态。
- [x] ✅ **已完成前置（PLAT-02 部分）**：单实例/多窗口/窗口状态记忆/关闭到托盘/托盘菜单/三平台全局热键/系统通知/URL Scheme/`.xsh`/外部启动参数（`--dir`/`--local-shell`/`--command`/`--reuse-window`）已落地。
- [ ] ⬜ **PLAT-02（剩余）**：WSL 完整文件集成/路径映射、系统代理跟随/本地终端代理、Wayland/X11/托盘/通知点击聚焦/文件管理器集成细节；三平台真机 IME（Windows 拼音、macOS、Linux）验证见 S9-EXT-02。
- [ ] ⬜ **CONN-08 ET**：按 S6 评估结论实现或记录有据差异/替代方案。
- [ ] ⬜ **CONN-09（内置 X 服务端）**：核心/SHAPE/RENDER/XKEYBOARD/EWMH/XIM 与窗口呈现；按资源与真实需求评审后实施。
- [x] ✅ **已完成前置（WB-07/PLAT-04 部分）**：基础无障碍节点与输入法预编辑/候选位置、三语资源框架与 key 一致性测试、Headless UI 冒烟、3 条性能基线、协议 fixture 与模糊语料基础已落地。
- [ ] ⬜ **PLAT-04（剩余内部收口）**：性能/内存/启动/终端/SFTP/转发/远程桌面基准扩展；Kitty/协议 fuzz 语料继续扩展（当前 24 个 checked-in + 1,200 轮）；真实三平台无障碍/高对比/缩放/键盘导航、母语人工校对、Windows 手工清单与 CI 夹具限制见 3.9 S9（EXT-02/EXT-04/EXT-05）。

#### S8-2 Web/relay 与 Docker（约 10–15 人周，可与 S8-0/1 并行）
- [ ] ⬜ **PLAT-03**：ASP.NET Core relay（静态页面 + WebSocket/HTTP 会话代理 + `/sync` 同步 relay/数据目录）；浏览器前端（先 SSH 终端 + SFTP 文件 + 监控/AI 最小闭环）；`MOTTY_PASSWORD`/`MOTTY_SECURE_COOKIES`/TLS 反代/登录会话安全/容器 `/data` 卷；Docker linux/amd64+arm64；Web 能力边界文档（不含本机文件功能/桌面专属功能/MCP 限制等）；真实浏览器/容器冒烟与安全测试。

#### S8-3 终验与收口（约 2–3 人周）
- [ ] 全量回归：默认/夹具/三平台 CI/打包冒烟；性能基线对比；安全威胁模型/审批绕过/MCP/桌面/同步/备份；文档与路线图全部勾选与证据；无占位页/假按钮/死设置；发布候选与发布说明。

**S8 出口门**：三平台签名安装包与原地升级验证；Web/Docker 最小闭环可用且边界文档完整；所有 gap 矩阵行状态为完成或有 ADR 记录的有据差异；性能/安全/无障碍/国际化终验通过；`docs/features.md` 与 README 快照更新。

### 3.8 并行工程轨（贯穿 S4–S8）

| 工程轨 | 内容 | 门禁 |
| --- | --- | --- |
| 质量与测试 | 每任务单测 + VM/Headless + 集成/fixture；终端/协议/解析器 fuzz；gated 稳定性；Headless 视觉回归；性能基准扩展 | 每批默认+夹具全绿；新协议/解析器必须有 fuzz/边界；失败测试注释/日志保留 |
| 架构与文档 | VM 拆分、组合根/后台任务/事件总线、新域独立项目、ADR、能力矩阵/路线图状态、README/features/architecture/testing 同步 | 新域先定 ADR/接口；PR/提交写明 gap ID、测试命令、边界；未实现入口不暴露 |
| i18n/无障碍 | 资源键 en/zh-CN/zh-TW、硬编码清理、Automation 名称/焦点/键盘/高对比/缩放 | 新改 UI 100% 资源化 + Automation；真实三平台无障碍/人工校对按 S9 验收 |
| 安全与隐私 | 威胁模型、凭据/备份/同步加密、MCP/AI 审批绕过测试、远程命令固定文本、诊断/日志脱敏、SBOM/许可 | 每个凭据/网络/工具入口安全评审；默认最小权限；审计 fail-closed |
| 发布与平台 | 自包含包/签名/CI/更新/包管理器/真机验证 | 每阶段产出自包含包并冒烟；真实平台/签名/安装/升级验证按 S9 登记 |

### 3.9 S9：外部验证与人工验收线路（并行轨，不计入 S4–S8 代码人周）

> 目的：把受**真实 Windows/三平台/其余第三方 CLI/母语人工翻译校对/真实外部服务与设备/CI 观察**限制的事项从代码批次中单独列出，避免把自动化 mock/Headless 测试误记成真机或外部验收。
> 规则：S9 项不得用脚本化 mock、Headless、单测直接勾选；完成后记录真实设备/OS/CLI 版本、命令/日志、截图或 CI 链接。S9 不阻塞 S4–S8 的代码开发，但**发布前必须全部关闭或有发布负责人签字接受的明确差异**；未关闭项同步保留在 [`TODO.md`](../TODO.md)。

- [ ] ⬜ **EXT-01 Windows 真机与 Windows CI 验证**
  - 按 [`docs/windows-validation.md`](windows-validation.md) 在真实 Windows 10/11 主机执行并记录：PowerShell 7/5.1 与 OSC 133/7、PSReadLine 回退、Git Bash bash<4.4 trap、WSL 发行版探测/路径映射/启动、ConPTY win32-input-mode、IME 拼音候选/预编辑/光标、Ctrl+V/右键粘贴策略。
  - 本地/远程 Windows OpenSSH：主机密钥确认、SFTP/SCP、`.attoy-part` 续传与原子替换、远程保存失败/重试、ProxyCommand/跳板/端口转发在 Windows 的路径与引号行为。
  - `scripts/package.sh win-x64` 自包含产物启动、`ATTOY_DATA_DIR`/便携目录、单实例/托盘/全局热键/系统通知、协议注册、Windows 签名（若提供证书）与 Inno Setup 安装/升级/卸载（S8 范围）。
  - Windows CI 默认套件实际结果：`RealCliInteropTests.Windows_cmd_scripted_cli_shims_run_all_seven_adapters`、`Windows_dpapi_store_round_trips_when_available`（当前 macOS 跳过）通过并留存日志；Windows CI 因 e2esshd 依赖 Unix PTY 不跑夹具，需确认手工清单覆盖。
- [ ] ⬜ **EXT-02 三平台无障碍/高对比/缩放/交互真机验证**
  - Windows/macOS/Linux 屏幕阅读器（NVDA/VoiceOver/Orca）检查 Automation 全角色/状态/名称/值；Tab/Shift+Tab/方向键/焦点顺序逐控件检查；高对比主题、100%/200%/多 DPI 缩放、窄窗口/多显示器。
  - 真实系统通知中心点击回调聚焦（macOS `terminal-notifier`、Linux `notify-send --wait`、Windows 通知气泡）与无外部工具回退行为；三平台真机 IME 验证（Windows 拼音、macOS、Linux）。
  - 全应用逐控件快捷键/焦点顺序穷举（补足 Headless 页面级 Tab 遍历与命令注册表唯一性测试）；WB-01 跨窗口拖拽工具栏；TERM-06 真实右键菜单点击与真实 SSH 密码提示自动填充/失败重选。
- [ ] ⬜ **EXT-03 其余第三方 CLI 与真实云端点互调**
  - 真实安装并互调 `claude`（claude-code）、`codex`、`pi`、`qoder`（qodercli）、`codebuddy`、`antigravity`（agy）：发现/指定路径、认证状态探测、登录终端隔离、模型探测、Ask/Agent、事件流解析、短期 MCP 工具桥、异常/超时/工作区清理/凭据不泄露；本机仅 `opencode v2.5.1` 已与本地 loopback mock 验证。
  - 真实第三方 AI 云端点（OpenAI-compatible/Anthropic 等）网络请求、错误分类、审批/工具调用；当前自动化仅本地 loopback mock/脚本化进程。
  - 真实 Windows `.cmd/.bat` CLI 进程（7 适配器脚本化）在 Windows CI/真机的通过证据（见 EXT-01）。
- [ ] ⬜ **EXT-04 i18n 母语人工校对**
  - en / zh-CN / zh-TW 各 4,187 key 的母语人工审校：术语一致性、按钮/菜单/窄面板长度截断、语气、占位符顺序/复数/标点、zh-TW 台湾用语；记录校对版本、范围、审校人/日期与未关闭问题。
  - 机器/代理翻译已完成 key 一致/非空/占位符自动化校验；校对前不把“翻译质量”标为完全验收。
- [ ] ⬜ **EXT-05 CI 夹具与跨平台视觉稳定性观察**
  - macOS/Linux CI 的 `tools/e2esshd go test ./...` 与 e2esshd 夹具 gated 测试持续稳定，记录完整 CI 运行证据；Windows CI 的默认套件结果（含 Windows-only 测试）与手工清单边界确认。
  - `tests/Attoy.Tests/VisualBaselines/*.png|txt`（统一 Headless Inter 字体）在 macOS/Linux/Windows CI 的抗锯齿/字体差异下稳定；必要时按平台维护基线或调整阈值。
- [ ] ⬜ **EXT-06 真实外部服务/协议/设备互操作**
  - SSH/认证：真实 OpenSSH 主机密钥/`@cert-authority`/retrust/算法选择器/自定义 agent/agent 转发/登录自动菜单（S6 CONN-01）；e2esshd 与真实 OpenSSH 互操作。
  - 文件/终端：真实 sudo fixture e2e（FILE-05）；真实网络中断/权限/空间异常保存与重试、Windows 原子替换语义真机复验（FILE-04）。
  - 服务器工具：真实 Docker/Podman/nerdctl/containerd/crictl/CRI-O、真实 Windows/WSL 资源采集与进程/远程日志/批量安全工具（SRV-01–06）。
  - 协议/远程桌面：真实 mosh-server 1.4、TigerVNC/RealVNC 或 fixture、真实 Windows/xrdp、SPICE（QEMU 5930）、FTP/ADB/串口设备、外置 X server/X11、Chromium SSH 浏览器/本地代理、真实外部 MCP 客户端 e2e（AI-04，含 `note_query`/`note_edit` 版本冲突/观察模式/拒绝路径与真实客户端连接）、三平台安装升级/签名/公证实际凭据验证（PLAT-01）、Touch ID/Windows Hello 硬件（SEC-01）。
  - Web/平台：真实浏览器/容器（linux/amd64+arm64）冒烟与安全测试（PLAT-03）；三平台系统代理/WSL 文件集成/托盘/通知点击/文件管理器集成真机验证（PLAT-02）。
- [ ] ⬜ **EXT-07 真实外部样本与异常样本复验**
  - IMP-01：真实客户端导出样本（SecureCRT/FinalShell/Xterminal/XPipe/UniTerm/Netcatty/RDM/mRemoteNG/Tabby/WindTerm/Xshell 等）全量导入复验与密码不泄露检查；当前为合成 fixture。
  - 真实外部 MCP/网络/同步服务与三设备同步收敛（SYNC-01 CNB 契约、SYNC-02 三设备收敛+墓碑、覆盖恢复安全副本；含笔记/文件夹/修订记录收敛但本机链接路径/草稿不随同步恢复）+ 真实客户端异常/取消/断线路径；真实云盘/OneDrive 等外部同步目录的本机 Markdown 双向同步行为（当前以临时目录夹具验证）。

**S9 出口门**：EXT-01～EXT-07 全部有真实环境记录/CI 链接/人工审校记录，或明确记录为“发布接受的已知差异”；未关闭项必须在 `TODO.md` 保留 `[ ]`，发布说明不得宣称已通过。

---

## 4. 立即启动清单（未来两周）

按优先级可直接开工：

1. 将本路线图加入 [`docs/README.md`](README.md) 索引；确认 `features.md` 为当前状态唯一事实源，路线图只做计划/勾选。
2. 复跑基线并记录：`dotnet build Attoy.slnx --nologo`、默认测试 575/29/604、夹具测试；把结果写入 `testing.md`。
3. 冻结 3 份 ADR：ADR-004 远程桌面/协议后端（含 S7-0 RDP spike 提纲）、ADR-005 笔记模型与同步合并、ADR-006 协议后端抽象/固定命令安全模式；同步更新 `adr/README.md`。
4. 启动 S4-0 架构拆分：先拆 `MainWindowViewModel`（Navigation/Commands/SessionLifecycle/Dialog 协调）与 `SettingsPageViewModel` 分类子 VM，保持 604 测试全绿。
5. ✅ 已完成首批：移除未接线的 `terminal_ligatures_off`；新增 `file_preview_limit_mb`（设置页/搜索/编辑器路径/测试）并保留本地保存权限；后续继续执行“新设置必须带运行路径与测试”检查清单。
6. 启动 S4-3 FILE-01 语法高亮最小闭环：语言检测/状态栏选择/虚拟化行渲染/C#/JSON/XML/Markdown 测试；与现有折叠/行号/当前行高亮兼容。
7. 启动 S4-1 WB-04 主题编辑器数据模型与 Headless 预览原型（界面色 + ANSI 16 色 + 保存/应用/重置）。
8. 启动 S4-2 TERM-01 的 PowerShell C/D 边界与 SSH PowerShell 集成设计；同时建立 Windows/真机验证清单。
9. 启动 S7-0 RDP spike：收集 FreeRDP C ABI/许可/三平台构建资料，搭最小 PoC 分支/原型，W10 前产出结论。
10. 在 S4-0 完成 Headless 视觉基线/性能基线首批扩展（启动、编辑大文件、SFTP 小文件/转发吞吐/内存），并把 S5 笔记/服务器工具接口契约评审排入日程。

---

## 5. 工作量、验收与维护

### 5.1 工作量估算假设

- 按 2 名主力开发 + 0.5–1 名测试/工程并行估算（与路线图时间窗口一致）；若只有 1 名开发串行推进，总日历约延长 1.5–2 倍。
- 人周为相对估算，含测试/文档/评审，不含外部签名/公证等待、第三方协议库问题与真机采购等待；S9 外部验证/人工校对线路为并行轨，不计入 S4–S8 代码人周，发布前关闭。
- 每阶段可按实际代码复核裁剪/重排；S4–S8 合计约 100–133 人周（含 RDP spike）。

| 阶段 | 相对人周 | 主要不确定性 |
| --- | ---: | --- |
| S4 | 22–27 | 主题/停靠/编辑器语法高亮/导入器工作量；i18n 清扫范围 |
| S5 | 19–24 | 笔记完整度、容器/Windows 监控、CNB 协议、MCP 权限矩阵 |
| S6 | 16–20 | 串口/ADB/FTP 跨平台库与夹具、X11/SSH 浏览器、登录自动菜单 |
| S7 | 23–32 | RDP 路线（FreeRDP 嵌入 vs 自研）、真实服务器互操作、SPICE 解码 |
| S8 | 20–30 | Web/relay 前端与安全、签名/公证外部凭据、内置 X11/无障碍 |

### 5.2 验收口径与文档维护

- **单任务 DoD**：用户入口可见且真实可用（无占位/假按钮）；后端/远程命令满足固定文本/参数校验/超时/取消/权限/审计；单测 + VM/Headless + 必要集成/fixture 通过；不泄露秘密到日志/诊断/审计/备份/同步；新增/改 UI 有 en/zh-CN/zh-TW 资源键与无障碍名称；性能不退化；`features.md`/`architecture.md`/`testing.md`/本路线图状态与证据更新。
- **阶段门禁**：每阶段结束跑 `dotnet build`（0 警告）、默认测试、夹具测试（macOS/Linux）、相关打包冒烟；更新 `README.md` 快照数字；在路线图对应任务勾选并给出提交/测试证据。
- **状态管理**：本文件是滚动计划；已完成任务改为 `[x]` 并在阶段末尾附“完成记录（日期/提交/测试/边界）”；需求变化时同步更新对应 gap ID 与阶段，不在未评审情况下删除已承诺能力。
- **与 `features.md` 的关系**：`features.md` 只描述当前已实现与明确边界；本文件中的未完成项不得出现在 `features.md` 的“已实现”，完成后再迁移记录。

### 5.3 参考与源码锚点

| 领域 | Attoy 锚点 | Motty 对照 |
| --- | --- | --- |
| 入口/服务组装 | `src/Attoy.App/Program.cs`、`Services/AppServices.cs`、`ViewModels/MainWindowViewModel.cs` | `cmd/motty`、`internal/workbench` |
| 终端/Shell | `src/Attoy.Terminal/TerminalEmulator.cs`、`Controls/TerminalControl.cs`、`Protocols.Local/ShellIntegration.cs`、`Protocols.Ssh/RemoteShellIntegration.cs`、`ViewModels/TerminalWorkspaceViewModel.cs` | `internal/term`、`internal/workbench/terminal*.go`、`internal/zmodem`、`trzsz`、`xymodem`、`internal/localshell` |
| 主机/SSH/协议 | `src/Attoy.Protocols.Ssh/TmdsSshSession.cs`、`Protocols.Ssh/ScpClient.cs`、`Core/Hosts/HostModels.cs`、`Services/SshConnectionFactory.cs` | `internal/sshconn`、`sftpclient`、`scpclient`、`telnet`、`serial`、`adb`、`mosh`、`et`、`ftpclient`、`x11` |
| 文件/编辑器 | `ViewModels/FilePanelViewModel.cs`、`FileBrowserViewModel.cs`、`FileEditorViewModel.cs`、`Services/FileBackends.cs`、`EditorTextOperations.cs`、`TextFileCodec.cs` | `internal/workbench/sftp*.go`、`editor.go`、`file_*.go`、`internal/filecontent` |
| 安全/同步 | `src/Attoy.Security/VaultStore.cs`、`AppLockService.cs`、`App/Services/SudoFileBackend.cs`、`src/Attoy.Sync/*`、`src/Attoy.Infrastructure/Storage/ConfigStore.cs` | `internal/vault`、`autofill`、`otp`、`backup`、`cloudsync`、`webdav`、`s3`、`gist`、`repofile`、`gitsmart` |
| AI/MCP | `src/Attoy.Ai/*`、`App/Services/Ai*.cs`、`src/Attoy.Mcp/*`、`App/Services/McpServerHost.cs`、`McpCli.cs` | `internal/ai/*`、`internal/workbench/agent_*.go`、`ai_mcp_*.go` |
| 监控/远程工具 | `src/Attoy.Remote/*`、`ViewModels/RemoteStatsViewModel.cs`、`RemoteProcessesViewModel.cs` | `internal/remotestats`、`remotetools`、`monitoring`、`workbench/remote_*.go` |
| 笔记/远程桌面/平台 | 当前无实现（规划新增 `src/Attoy.Notes`、`src/Attoy.Desktop` 或等价模块）；平台脚本 `scripts/package.sh`、`.github/workflows` | `internal/workbench/notes*.go`、`internal/desktop`、`internal/rfb`、`internal/rdpcore`、`internal/spice`、`internal/websession`、`web/`、`docker/` |
| Motty 参考文档 | — | `README.zh-CN.md`、`docs/*.md`、`website/content/docs/**/*.zh.mdx`、`docs/releases/0.5.x.md` |

---

## 6. 执行记录

> 在每阶段完成后追加：日期、提交、完成项、测试命令与结果、遗留边界/有据差异。

### 2026-12-27 基线审计（未开始实现）

- 审计基线与差距矩阵建立；`dotnet build` 0 警告、默认测试 512 通过/29 跳过/541 总计（夹具 540 通过/1 跳过/541）；代码规模 80,014 行；`features.md` 与 Motty 0.5.5 对照完成。
- 已按 2026-12-27 基线代码/文档/测试证据添加勾选标记：0.4 已完成基线 12 项 + 阶段内已完成前置子项，均使用 `- [x] ✅`；S4–S8 尚未完成的差距项保持 `- [ ] ⬜`。
- 待开始：S4-0 剩余工程基线、S4-1 工作台/主题、S4-2 终端生产力、S4-3 编辑器/AI/导入、S4-4 安全文档、S7-0 RDP spike。

### 2026-12-27 开发批次 1（S4-0 文档/死设置清理 + S4-3 FILE-04 部分）

- 新增 ADR-004（远程桌面协议后端框架与 RDP spike 计划）、ADR-005（笔记模型/版本合并/同步）、ADR-006（协议后端抽象与固定命令安全模式），更新 `docs/adr/README.md` 状态为“规划”。
- 清理未接线设置 `terminal_ligatures_off`；新增共享设置 `file_preview_limit_mb`（Integer 0–10240，默认 20MB，0 不限），设置页“文件传输”可编辑、参与搜索/分类恢复默认，并接入 `MainWindowViewModel` 文件面板与 `EditorWorkspaceViewModel` 加载路径。
- 编辑器本地保存保留 Unix 文件权限（0600 等）；新增 `tests/Attoy.Tests/App/S40EditorPreviewLimitTests.cs` 5 项测试。
- 验证：`dotnet build Attoy.slnx` 0 警告 0 错误；默认测试 508 通过/29 跳过/537；e2esshd 夹具 536 通过/1 跳过/537；同步更新 `README.md`/`docs/architecture.md`/`docs/features.md`/`docs/testing.md` 快照数字。
- 未改动 S4-0 剩余架构拆分/威胁模型/SBOM 与 S4-1/S4-2 等后续任务。

### 2026-12-27 开发批次 2（S4-3 AI-01 自定义指令 + S4-2 TERM-06 自动识别链接开关）

- 新增设备设置 `ai_custom_instructions`（String，默认空，本机保存，最多 256 字符）：
  - 设置页「AI 助手」增加输入框/状态（拒绝超长与控制字符，trim 后保存）；
  - AI 设置搜索加入「AI 自定义指令」；
  - `AiAssistantViewModel.BuildRequestMessages` / `BuildAgentRequestMessages` 在系统消息中附加自定义指令（发送前经 `AiContextSanitizer` 脱敏，截断至 256 字符）。
- 新增共享设置 `terminal_auto_links`（Boolean，默认 true）：
  - 设置页「终端 → 输入与剪贴板」增加开关并在搜索索引中可定位；
  - `TerminalPreferences.FromSettings` → `TerminalPageView` → `TerminalControl.AutoDetectLinks` → `TerminalSearch.FindLinkAt`；
  - 关闭后 HTTP/HTTPS/文件路径等自动识别链接不可点击，但 OSC 8 链接仍有效；可在终端分类恢复默认；
  - 同步更新终端分类关键词。
- 新增 `tests/Attoy.Tests/App/S41AiAndTerminalSettingsTests.cs` 4 项测试；设置总数更新为 94 项（23 共享 / 71 设备级）。
- 验证：`dotnet build Attoy.slnx` 0 警告 0 错误；默认测试 512 通过/29 跳过/541；e2esshd 夹具 540 通过/1 跳过/541；同步更新各文档快照数字。

### 2026-12-27 开发批次 3（S4-3 FILE-02 XML 格式化 + FILE-04 缩进风格检测）

- `EditorTextOperations` 新增 `DetectIndentUnit`（优先 Tab；空格取最常见前导宽度 1–8，默认 4 空格）；`FileEditorViewModel` 加载/重解码时检测并暴露 `IndentUnit`/`IndentStyleLabel`，Tab/Shift+Tab 与 Enter 自动缩进沿用文件风格。
- `EditorTextOperations.TryFormatXml` 使用原始 token 保留式格式化：2 空格缩进，保留注释/命名空间前缀/属性引号/实体拼写/CDATA/空行/混合内容/`xml:space="preserve"`/非 UTF-8 XML 声明，拒绝非法 XML 且不修改原文；`FileEditorViewModel` 支持 `.xml/.xaml/.svg/.csproj/...` 路由到 XML 格式化与只读保护。
- 新增 `tests/Attoy.Tests/App/S42EditorIndentAndXmlTests.cs` 6 项测试；调整既有 JSON 自动缩进测试按文件 2 空格缩进预期（从固定 4 空格改为沿用文件风格）。
- 验证：`dotnet build Attoy.slnx` 0 警告 0 错误；默认测试 518 通过/29 跳过/547；e2esshd 夹具 546 通过/1 跳过/547；同步更新各文档快照数字。

### 2026-12-27 开发批次 4（S4-3 AI-01 Office 附件提取 + FILE-04 符号链接保存）

- `AiAttachmentLoader` 支持 `.docx` / `.xlsx` / `.pptx` Office Open XML 文本提取：
  - 文档段落/制表符/换行、工作簿共享字符串/内联字符串/数值/布尔/多工作表顺序、演示文稿按数字顺序幻灯片；
  - 压缩包 ≤8 MiB、单条目 ≤16 MiB、解压总量 ≤32 MiB、条目数 ≤2000；XML 禁 DTD/外部解析；
  - 提取文本截断 12000 字；旧版 `.doc/.xls/.ppt` 明确拒绝；损坏/缺内容返回可读错误；
  - AI 附件项标注「Office 文档」，界面说明同步更新。
- `FileEditorViewModel` 本地保存遇到符号链接时解析最终目标、写入目标文件并保留链接本身与目标 Unix 权限；本地后端仍使用临时 partial + 覆盖重命名。
- 新增 `tests/Attoy.Tests/Ai/S43OfficeAttachmentAndSymlinkTests.cs` 5 项测试。
- 验证：`dotnet build Attoy.slnx` 0 警告 0 错误；默认测试 523 通过/29 跳过/552；e2esshd 夹具 551 通过/1 跳过/552；同步更新各文档快照数字。

### 2026-12-27 开发批次 5（S4-2 TERM-07 自动输出日志设置）

- 新增 5 项设备设置：`output_log_auto`（默认关）、`output_log_directory`（空/相对数据目录/绝对路径）、`output_log_timestamp`、`output_log_max_mb`（1–1024，默认 4）、`output_log_keep_files`（1–32，默认 4）。
- 新增 `OutputLogFilePlanner`：解析日志目录（校验控制字符/长度）、生成唯一 `terminal-yyyyMMdd-HHmmss[-N].log` 文件名；`TerminalOutputLogger` 支持自定义轮转保留数和时间戳。
- `MainWindowViewModel`：新会话自动启动输出日志（敏感登录终端跳过），手动命令面板开关与自动日志共用配置；`TerminalSessionViewModel.StartOutputLogging` 支持大小/时间戳/保留数参数。
- 设置页「终端 → 行为与自动化」新增自动日志开关/目录/时间戳/轮转大小/保留数，搜索与分类恢复默认接入。
- 新增 `tests/Attoy.Tests/App/S44OutputLogSettingsTests.cs` 4 项测试；设置总数更新为 99 项（23 共享 / 76 设备级）。
- 验证：`dotnet build Attoy.slnx` 0 警告 0 错误；默认测试 527 通过/29 跳过/556；e2esshd 夹具 555 通过/1 跳过/556；同步更新各文档快照数字。

### 2026-12-27 开发批次 6（S4-2 TERM-07 会话日志筛选/导出/保留期）

- `SessionLogStore.Query` 支持类型（SSH/本地）、状态（已结束/进行中）与搜索组合过滤；新增 `PruneOlderThan` 按启动时间删除旧会话及输入。
- 新增设备设置 `session_log_retention_days`（0–3650，默认 0=不自动清理）；`SessionLogCoordinator` 初始化时按保留期清理旧日志；设置页终端自动化可配置并参与搜索/恢复默认。
- 新增 `SessionLogExport`：CSV（RFC 风格引号转义）与 JSON（可选包含输入时间线）。
- 会话日志页新增类型/状态筛选、导出 JSON/CSV 按钮、包含输入时间线勾选与文件选择器；导出/清理状态提示。
- 新增 `tests/Attoy.Tests/App/S45SessionLogFilterExportRetentionTests.cs` 5 项测试；设置总数更新为 100 项（23 共享 / 77 设备级）。
- 验证：`dotnet build Attoy.slnx` 0 警告 0 错误；默认测试 532 通过/29 跳过/561；e2esshd 夹具 560 通过/1 跳过/561；同步更新各文档快照数字。

### 2026-12-27 开发批次 7（S4-3 FILE-03 Markdown 任务列表与脚注）

- `MarkdownParser` 支持任务列表项（`- [ ]` / `- [x]` / `- [X]`，嵌套/有序/普通列表兼容）与脚注定义 `[^id]: ...`（含缩进续行、重复定义合并、定义不污染段落）；行内 `[^id]` 解析为 FootnoteId 引用。
- 新增 `MarkdownFootnote`/`MarkdownFootnotes` 块；预览窗口渲染任务列表 ☐/☑（已完成绿色标记）与底部脚注列表，脚注引用高亮显示；`MarkdownPreviewViewModel` 增加 TaskCount/FootnoteCount 与摘要统计。
- 新增 `tests/Attoy.Tests/App/S46MarkdownTaskAndFootnoteTests.cs` 3 项测试。
- 验证：`dotnet build Attoy.slnx` 0 警告 0 错误；默认测试 535 通过/29 跳过/564；e2esshd 夹具 563 通过/1 跳过/564；同步更新各文档快照数字。

### 2026-12-27 开发批次 8（S4-3 AI-01 会话搜索与基于消息继续）

- AI 助手新增会话搜索框，按标题/消息内容（不区分大小写）过滤会话列表，搜索无结果提示；清空恢复全部，不会清空当前消息。
- 消息列表新增「基于此继续」按钮（仅用户/助手消息），`ContinueFromMessage` 创建新会话分支：保留该消息及此前显示消息、种子 Ask/Agent 历史、标题 `继续：<内容摘要>`、清除当前搜索并持久化；非用户/助手消息拒绝并提示。
- 新增 `tests/Attoy.Tests/Ai/S47AiConversationSearchAndContinueTests.cs` 2 项测试。
- 验证：`dotnet build Attoy.slnx` 0 警告 0 错误；默认测试 537 通过/29 跳过/566；e2esshd 夹具 565 通过/1 跳过/566；同步更新各文档快照数字。

### 2026-12-27 开发批次 9（S4-3 AI-01 推理档位/思考展示 + 复制整条消息）

- `AiProvider` 新增 `ReasoningEffort`（`none/minimal/low/medium/high/xhigh/max` 或空默认），`AiProviderValidator` 规范化/校验，设置页 AI 服务商编辑增加「推理档位」下拉（默认/关闭/最低/低/中/高/超高/最高），新建/切换/应用预设/保存均同步。
- `HttpAiProviderClient`：OpenAI 兼容请求发送 `reasoning_effort`；Anthropic 请求启用 `thinking` 预算（minimal 1024 / low 2048 / medium 4096 / high 8192 / xhigh 16384 / max 32768），当输出上限不足时自动为思考预留并扩展 `max_tokens`；解析 OpenAI `reasoning_content`/`reasoning`（字符串/对象/数组）与 Anthropic `thinking` 块；Ask 与 Agent 最终响应均可携带并展示思考过程。
- AI 助手消息记录 `Reasoning`，消息列表折叠展示「思考过程」，随本地会话历史保存/重载并随单条消息继续分支保留；每条消息新增「复制」按钮复制正文，`AiChatMessageView.CopyText`。
- 新增 `tests/Attoy.Tests/Ai/S48AiReasoningAndCopyTests.cs` 6 项测试；本机 CLI 适配器推理档位/思考展示仍为边界（见 features.md）。
- 验证：`dotnet build Attoy.slnx` 0 警告 0 错误；默认测试 543 通过/29 跳过/572；e2esshd 夹具 571 通过/1 跳过/572；同步更新各文档快照数字（`src` 59,694 行 + `tests` 22,820 行 = 82,514 行，测试源码文件 98 个，`[TestMethod]` 572 个）。

### 2026-12-28 开发批次 10（S4-3 FILE-03 Markdown 预览增强）

- 新增 `MarkdownHtmlSanitizer`：受限解析安全 HTML 标签（`b/strong/i/em/code/a/img/br` 与块标签换行），移除 `script/style/iframe/svg/...` 等危险标签及内容，忽略 `on*` 事件属性，拒绝 `javascript:`/`data:`/`vbscript:`/`file:` 链接与带 scheme 的图片 URL，解码 HTML 实体；`MarkdownParser` 支持 HTML 块 (`MarkdownHtmlBlock`) 与段落/列表/引用/表格内行内 HTML 与行内图片。
- 新增 `CodeSyntaxHighlighter`：C/C#/JS/TS/Go/Rust/Java/Kotlin/Swift/Python/Shell/SQL/CSS/YAML/TOML/JSON/XML·HTML 语言别名规范化与逐行词法高亮（关键字/字符串/注释/数字/类型/标签/属性，跨行块注释状态保持），未知语言降级为纯文本；Markdown 围栏代码块渲染彩色 token。
- 新增 `MarkdownBlockText` 与 `MarkdownSearch`：为预览查找/复制提供与渲染顺序一致的可搜索分段和纯文本导出；`MarkdownPreviewViewModel` 增加 `SearchQuery`/`SearchCaseSensitive`/`SearchMatchCount`/`SearchStatus`/`NextMatchCommand`/`PreviousMatchCommand`/`BuildPlainText()`，图片计数包含独立、行内、表格与 HTML 图片。
- `MarkdownPreviewWindow`：渲染行内/列表/引用/表格内图片（异步加载+缓存+独立/行内/表格尺寸上限与错误提示），代码块高亮，改为可选中 `SelectableTextBlock`，新增「复制全文」按钮与查找栏（区分大小写、上一个/下一个、匹配状态、当前匹配高亮并自动滚动定位）。
- 新增 `tests/Attoy.Tests/App/S49MarkdownPreviewEnhancementsTests.cs` 6 项测试（含 Headless 窗口渲染冒烟）；预览仍为只读弹窗，不提供替换编辑与逐块滚动锚点。
- 验证：`dotnet build Attoy.slnx` 0 警告 0 错误；默认测试 549 通过/29 跳过/578；e2esshd 夹具 577 通过/1 跳过/578；同步更新各文档快照数字（`src` 60,972 行 + `tests` 23,093 行 = 84,065 行，测试源码文件 99 个，`[TestMethod]` 578 个）。


### 2026-12-29 开发批次 11（S4 剩余 27 项整体收口）

- S4-0：`NavigationController`、`AppEventBus`、`AppBackgroundTasks` 与 MainWindow 导航/会话/对话框 partial 拆分；设置页新增主题/外观/功能 partial；i18n 资源键扩展与盘点（`docs/i18n-inventory.md`）；Headless 三页面基线 + 4 组性能基线；`docs/security.md`、`docs/sbom.md`、最近错误中心/日志保留/日志 ZIP 导出/隐私掩码；ADR-007 RDP spike 结论与 `RdpSpikeProbe`。
- S4-1：工具栏停靠布局（移动/隐藏/显示/重置/持久化）、通用侧边面板状态（开合/换边/宽度/独立/回收/共享持久化）、垂直标签同目标聚合/折叠、主题编辑器（界面颜色+ANSI 16 色、200+ 内置/生成配色、`.xresources` 导入、保存/应用/删除/重置）、外观字体/字号/圆角/动画/Logo/模糊/跟随终端配色；命令面板拼音首字母/全拼、最近连接、协议 URL 快速连接、设置搜索定位/单项恢复/默认覆盖提示/管理入口/版本说明/日志导出；会话生命周期（启动主机、结束策略、断线末帧叠加与 Enter 重连、终端延迟/状态灯、通知点击聚焦、托盘版本/会话数、窗口标题、纯本地 AI 入口）。
- S4-2：PowerShell C/D 边界与 SSH PowerShell 集成、WSL 路径双向映射、Remembered Directory、严格空闲提示校验、内联补全/在线命令库镜像失败提示；内部命令块范围/交替底色/折叠与复制已有侧栏联动；终端内联图片 Kitty/iTerm2/SIXEL 解码与内存/尺寸上限；连字/光标拖尾/滚动条宽度/预测回显/win32-input-mode/字符集偏好；触发器新动作/范围/延迟/停止处理；`.mottyrec` 解码与 64MiB 上限、快捷命令排序/后台通知/多目标发送。
- S4-3：编辑器语言目录/自动手选语言/可视行语法高亮叠加层/大文件降级；注释/region/缩进折叠与 YAML/TOML/CSS/SQL 格式化；冲突标记合并工具；Markdown 预览替换写回与查找选择；原子上传语义（SCP 也走临时文件+重命名）、保存失败重试/草稿保留、SQLite/PDF 等明确拒绝、大文件替换预览、图片缩放；AI `@` 笔记上下文、主机数量上限设置、上传到 SSH 主机服务、输入队列/插话、运行状态/撤销会话审批、CLI 模型目录解析；8 类新导入器 + Xshell `.xts`（SecureCRT/FinalShell/Xterminal/XPipe/UniTerm/Netcatty/RDM/mRemoteNG）。
- S4-4：安全/隐私文档、SBOM/依赖清单、隐私掩码、日志保留清理、最近错误中心、审批测试矩阵说明；快照同步为 575 通过 + 29 跳过 = 604，e2esshd 夹具 603 通过 + 1 跳过 = 604，130 项设置（31 共享 / 99 设备），`src` 65,980 + `tests` 24,217 = 90,197 行。

### 2026-12-29 开发批次 12（深度审计缺口闭环修正）

- 审计修正：承认批次 11 将多项“模型/服务存在”误报为 UI/端到端闭环；本批逐项补齐并用 VM/Headless/互操作测试验证，未闭环 C# i18n 动态文案明确保持未勾选。
- i18n：`LocalizationManager` + `LocExtension` 支持 `{loc:Loc key}` 实时切换；全部 39 个 AXAML/941 个中文属性/743 个唯一文案资源化，三语资源 785 key（en/zh-TW 为 MyMemory 机器翻译，占位符对齐/空值检查，待人工校对）；`docs/i18n-inventory.md` 更新真实边界；`S4AuditClosureTests` 覆盖资源规模与运行时切换。
- TERM：命令块保留命令行行内折叠/行数徽标、右键折叠/复制命令/复制输出（OSC 列表与引擎范围对齐，fallback 本地块不进入行内索引，备用屏不生成）；预测式 SSH 回显、连字 `liga/calt`、光标拖尾、滚动条宽度、win32-input-mode 接线；会话日志正常/异常退出原因细分与 `SessionLogRedactor` 脱敏；`.mottyrec` 拖放终端回放；SSH 内联灰字补全 + HTTPS 命令库更新/本地缓存/失败状态 UI；设置页新增命令库地址与更新按钮。
- WB：工具栏 8 区域真实渲染/拖拽、右键区域移动/隐藏/恢复/重置、图标字号与终端工具栏位置偏好持久化；通用侧边面板真实承载（新增 `SidePanelHost`/`DetachedPanelWindow`、提取 `AiAssistantView`/`TransferCenterView`）、左右停靠/宽度/独立/回收/Store 变化重载；垂直标签自动收起 36px 悬停展开；工作区缺失主机继续/取消 + 移除缺失条目/保留跳过确认。
- AI：附件「上传到 SSH 主机…」按钮 + 远程目录/确认/取消即停 UI + SFTP/SCP 原子上传默认不覆盖（模型仅见临时 ID/名称/大小）；`ai_max_hosts` 设置接入；`AiCliModelService` 对 7 个 CLI 做真实动态模型探测（opencode/qoder/Claude·CodeBuddy stream-json/Pi RPC/Codex app-server/Antigravity JSON，临时目录/超时/秘密不泄漏/失败回退且不覆盖手动模型）；Claude Code/CodeBuddy/Codex CLI 推理档位参数；登录终端关闭后自动刷新认证状态。
- FILE：折叠 gutter ▾/▸ 逐行点击 + region/注释/缩进折叠；SQL 词法安全格式化（引号/块注释/括号校验、关键字大写、子句换行、AND/OR 缩进）与 CSS 格式化；Ctrl/Cmd+Shift+F 格式化快捷键；Git 冲突标记左/右/双合并按钮；编辑器远程保存失败草稿提示 + `CanRetrySave`/`SaveRecoveryHint` + 重试保存按钮（VM/后端失败后重试测试）。
- IMP：WindTerm 主密码解锁（托管 SHA3-512 HMAC PBKDF2 + AES-CBC，Motty 独立测试向量通过，错误密码/空主密码/oneKey/身份路径）与 UniTerm `.utm` 加密字段（PBKDF2-SHA256 + AES-256-GCM，Motty 独立向量、错误密码拒绝、key/totp 校验）；Netcatty CSV 解析（组/协议/明文密码候选）；确认后密码经回调仅写入保险库并设置凭据引用（未确认/锁定只导入主机），无密码进入主机记录/警告。
- RDP：新增 `spikes/rdp-poc/`（FreeRDP 3.35 C 客户端 + MIT 派生本地脚本化 RDP 服务器，README/CSV 改动说明/许可保留）；`./spikes/rdp-poc/run-poc.sh` 实测通过：TLS+NLA 凭据验证（`alice/alice-secret`）、GDI 位图像素、键盘 scancode 0x1E 与鼠标输入 PDU；ADR-007 更新；仍是 PoC，未接入应用运行时。
- 验证：`dotnet build Attoy.slnx --nologo` 0 警告 0 错误；默认测试 **583 通过 + 29 跳过 = 612**；e2esshd 夹具 **611 通过 + 1 跳过 = 612**；RDP PoC `POC_OK`；130 项设置（31 共享/99 设备）；`src` 68,957 + `tests` 24,647 = 93,604 行（432 文件；105 测试源码文件 + AssemblyInfo，612 个 `[TestMethod]`）。
- 明确剩余边界：C# 动态状态/错误消息中文 fallback 未全部迁移（S4-0 i18n 剩余项保持 `[ ]`）；机器翻译 en/zh-TW 待校；SQL/CSS 为轻量格式化器、冲突合并仅冲突标记（无实时防抖/三方自动合并）；终端工具栏左右位置仅持久化偏好；RDP 仅本机 PoC，生产后端/真实 Windows/xrdp/RDPGFX/证书 pin/SSH 隧道等仍属 S7。

### 2026-12-30 审计批次 13（S4 27 项深度复核，仅文档修正）

- 本批只做审计与文档状态纠偏，不改运行时代码；对 27 项逐条核对源码、UI 绑定、运行时调用路径与测试，确认“测试全绿”不等于“用户可见闭环”。结论：仅 RDP spike 启动为真实完成；XAML i18n 子项真实完成但 C# 动态文案未完成；其余 25 项存在不同程度未闭环/缺陷/夸大。
- 关键假完成/未接线证据（按任务）：
  - **SEC-03 隐私掩码**：`HostsPageViewModel.Reload` 构造 `new HostListItem(host)` 未传 `privacyMask`（`src/Attoy.App/ViewModels/HostsPageViewModel.cs:792`），`SettingsResetAll` 处理也不调用 `SetPrivacyMask`（`MainWindowViewModel.cs:142-153`），开关打开后列表仍显示明文地址/用户名/名称；`docs/security.md` 的“可遮蔽主机列表”声明与代码不符。
  - **TERM-03 内联图片**：`TerminalImageProtocols.cs` 仅有基础解码与上限；全仓库无 Sixel 广告开关/主机覆盖字段；渲染按像素原尺寸（Kitty rgb/rgba 仅占位符），Kitty 删除仅移除 `CellsWide==0` 且无 id 匹配，回滚裁剪不平移/清理图片 Row。
  - **TERM-05 DECSCUSR**：引擎解析 `CursorStyle`，但 `TerminalControl` 渲染只用偏好 `_cursorShape`，从未读取 `term.CursorStyle`；无强制光标样式。
  - **TERM-06 高亮/触发器/链接**：高亮无拖拽排序/颜色选择器/内置开关 UI（`highlight_disabled_builtins` 无写入者）；`TriggerActionKind.HighlightText/HighlightLine` 只弹 Toast，`VaultParameter` 无消费，`Instant` 无独立语义，Host/Group/Delay 无 UI；`AutoLinksOverride` 无主机编辑入口；文件/路径链接无右键下载；单词分隔符无设置 UI。
  - **TERM-07 补全/后台**：内联灰字仅渲染、无 Tab/右键接受路径；后台快捷命令 Toast 宣称完成/失败通知但无实现；快捷命令快捷键仅构造时 `RegisterCommands()` 注册，运行中修改不生效。
  - **WB-04 主题**：`theme_background_blur`/`theme_animations` 无运行时消费；`terminal_background_blur` 仅进 `TerminalPreferences.BackgroundBlur`，`TerminalPageView`/`TerminalControl` 不应用；`UiThemePalette` 的 hover/pressed/tab 色未写入资源（仅 6 个 brush key）；无预览/最大化。
  - **WB-06**：`startup_hosts`/`show_terminal_rtt`/`window_title_follow_session` 等设置无设置页 UI；无连接复用入口；系统通知不可点击聚焦；延迟为输入→输出而非 RTT。
  - **TERM-01**：`RememberedDirectoryStore` 与 `ShellPromptIdleValidator` 仅测试使用；无 Windows 验证清单；本地 Shell 无图标。
  - **TERM-02**：回滚裁剪（`TerminalEmulator.cs:651`）不平移 `_commandBlockRanges`（`:1234`），`ClearCommandBlocks` 不清引擎范围，fallback 只入侧栏。
  - **FILE-01/02/03/04**：语法高亮仅对可见行重新分词（块注释跨视口状态重置）、Markdown 映射 plain；无实时 diff/三方合并；Markdown 滚动仍比例同步、HTML 块仅行内文本；大文件替换预览无 UI、图片无拖拽平移、原子替换语义不一致。
  - **AI-01/02**：`Interject`/`RevokeSessionApprovals` 无 XAML 入口；刷新 CLI/HTTP 模型会覆盖不在返回列表中的手动模型（`SettingsPageViewModel.Ai.cs:372-373/404-405`）；`AddCliReasoningEffort` 提前 return 使 Codex none/minimal 不可达；无真实 CLI 互调验证。
  - **IMP-01**：导入 UI 无导入器选择器，`DetectImporter` 未识别 SecureCRT/FinalShell/Xterminal/XPipe/RDM/mRemoteNG（XML→openssh、YML→tabby、通用 JSON→electerm），6 类新导入器 UI 不可达；UniTerm 解锁弹窗文案误写 WindTerm。
  - **S4-0 基线与架构**：`S4BaselinesTests` 的三页“视觉基线”只是 `1180x760` 尺寸文本；性能计时无首窗口/SFTP/转发/内存；Headless 未覆盖新对话框/快捷键/焦点；`MainWindowViewModel` 仍 2,165 行、`FileBrowserViewModel`/`TerminalWorkspaceViewModel` 未抽服务、`SettingsPageViewModel` 仅 partial 拆分；`AppBackgroundTasks` 仅用于 session-restore 且无审计/UI 调度；`AppSettingChangedEvent` 未发布。
  - **WB-01/02/03/05/07/08**：工具栏停靠仅终端工作区（无窗口/SFTP 工具栏）；侧边笔记占位、无关闭确认/拖拽；窗格内多标签/窗格工具条未实现；拼音表硬编码约 100 字；设置搜索仅显示文案不聚焦、单项恢复无 UI、管理面板/更新日志缺失。
- 文档修正：将 `docs/roadmap.md` S4 上述条目由 `[x]` 改为 `[ ]` 并写明已完成部分与剩余边界；更新 `docs/features.md`、`docs/security.md`、`docs/testing.md`、`docs/i18n-inventory.md` 的虚假/过期声明；C# 动态中文字面量按脚本重计为 2,102 个唯一值。
- 验证：本批仅改文档，未改运行时代码；已有构建与测试基线仍为 `0 警告 0 错误`、默认 **583 通过 + 29 跳过 = 612**、e2esshd 夹具 **611 通过 + 1 跳过 = 612**，但这些通过结果不能证明上述未接线/缺陷项已完成。

### 2026-12-30 开发批次 14（S4 审计缺口实现修复与测试补强）

- 工作台/主题：删除死设置 `theme_animations`/`theme_background_blur`，新增 `terminal_sixel_advertise`/`terminal_force_cursor_style`（共享）并接线 `terminal_background_blur`/`terminal_word_delimiters`/`startup_hosts`/`close_on_end`/`show_terminal_rtt`/`window_title_follow_session` 设置页与运行路径；主题编辑器实时预览色块/最大化、10 色 `UiThemePalette` 映射到 12 个资源键并应用全局圆角；新增 `ImageBlur` 可分离盒式模糊并用于终端背景图；终端工具栏左右位置偏好实际决定垂直标签栏停靠侧；新增管理面板（快捷入口+覆盖设置逐项恢复）、完整 CJK 拼音表（20,924 条）、设置定位滚动聚焦与单项恢复、内嵌 `changelog.md` 更新日志；修复 `SettingsPageViewModel` 初始不加载高亮/触发器规则与两个新面板文案资源化。
- 终端：SIXEL 广告开关/主机覆盖与 DCS/DA1 门控；Kitty raw RGB/RGBA 渲染、iTerm2 cells 解析、按 id/大写 D 删除、图片回滚平移清理；`TerminalControl.ComputeInlineImageSize` 单元格/视口缩放；DECSCUSR 渲染与强制光标；背景模糊/单词分隔符/内联建议 Right 键接受；命令块 fallback 进入引擎范围、回滚/ED3/SetScrollbackLimit 平移、`ClearCommandBlocks` 清引擎范围；触发器 Instant/行缓冲拆分、VaultParameter 校验与运行时保险库读取、HighlightText/HighlightLine 真实高亮、主机/分组/延迟/保险库参数 UI、高亮拖拽排序/内置开关/颜色预览；后台密码提示通知；Remembered Directory/严格空闲提示运行时接线与本地 Shell 图标；命令历史分页、`.mottyrec` 写入/回放往返、后台快捷命令完成/超时检测与快捷命令快捷键即时刷新。
- 编辑器/文件：增量语法缓存与跨视口块注释状态、Markdown profile/行内高亮、CSS 词法安全格式化；实时防抖磁盘 diff（600ms）+ 行级三方基线自动合并；替换预览 UI、远程保存错误分类、图片拖拽平移/滚轮缩放；Markdown 块起始源行与逐块锚点映射、HTML section 块布局；本地/SFTP/SCP 原子替换统一（SFTP 回滚备份、SCP `mv -f` 与 e2esshd 夹具允许列表更新）；终端远程文件链接右键下载与 `~` 解析。
- AI/导入/安全：AI 面板 RunState/Inbox/插话/撤销会话审批按钮、`@note` 提及目标、模型刷新保留手动模型、Codex none/minimal 档位与 Unix 脚本化真实子进程探测测试；导入器选择器/自动识别扩展/旧编码 GB18030 回退/解锁弹窗名称；隐私掩码真实列表刷新、诊断审核清单+脱敏预览、应用日志手动清理、日志保留即时清理、最近错误 50 条+清空；后台任务历史/耗时/错误记录、更新/同步接入注册表、`AppSettingChangedEvent` 发布；真实 PNG 视觉基线 + 16×10 灰度签名、首窗口渲染/内存指标、主题调色板/设置定位/诊断预览 Headless 测试；三语资源 835 key；共享/设备设置同步策略测试。
- 验证：`dotnet build Attoy.slnx --nologo` **0 警告 0 错误**；默认测试 **594 通过 + 29 跳过 = 623**；e2esshd 夹具 **622 通过 + 1 跳过 = 623**（Go 夹具 `go test ./...` 通过）；130 项设置（33 共享/97 设备）；`src` 71,553 + `tests` 25,610 = **97,163 行**（436 个 C#/AXAML 文件；106 测试源码 + AssemblyInfo；623 个 `[TestMethod]`）。
- 明确剩余边界（保持未勾选/未声明完成）：C# 动态中文字面量（约 2,817 唯一值）与机器翻译校对；Windows/WSL/PowerShell/ConPTY/IME 真机验证（`docs/windows-validation.md` 未执行）；真实第三方 CLI 与真实云端点互调；AI lifecycle hooks；窗口/SFTP 工具栏停靠；侧边面板关闭确认/拖拽手势；窗格内多标签/窗格工具条、草稿标题折叠；ZMODEM/TRZSZ/XMODEM/YMODEM 系列；字符集实时切换 UI；折叠行选区/搜索坐标；SFTP/转发吞吐基准与新对话框/快捷键完整 Headless 交互回归；ZMODEM 等 S5/S6 功能与发布签名未实现。


### 2026-12-30 开发批次 15（审计剩余部分项继续收口）

- 工程/组合根：新增 `AppServiceFactory` 组合根（`AppServices.OpenDirectory` 委托，创建/失败清理测试）；`AppEventBus` 新增 `AppTaskChangedEvent` 并由 `AppServices` 订阅 `AppBackgroundTasks.Changed` 发布，会话 opened/closed、设置、数据事件继续统一；监控台新增后台任务摘要/最近 8 条历史/错误/取消全部运行中任务 UI 与 VM 测试；新增 `Attoy.Notes` 域项目（模型/校验/仓库/测试）并加入解决方案/项目引用。
- 工作台：`ToolbarDockController` 扩展 `terminal/window/sftp` 三作用域，窗口头部与 SFTP 面板真实工具栏渲染/拖拽/右键区域菜单/隐藏/恢复默认/执行，失败经 `ToolbarError`→Toast 与面板状态提示；笔记侧边/导航页共享真实 VM（新建/编辑/标签/置顶/新建/搜索/删除/未保存状态/关闭确认），侧边栏标题向外拖拽 detach 与独立窗口拖拽/拖出 redock 阈值逻辑抽取 `PanelDragGestures`（Headless 独立窗口回收/侧边拖拽测试）；窗格内多标签 `TerminalPaneViewModel.Sessions`/`ActiveSession` + 窗格标签条/工具条（复制/分屏/最大化/重命名/关闭），会话状态 `SessionPaneState.Tabs/ActiveTabIndex` 嵌套捕获/恢复，`MainWindowViewModel.ApplySessionStateAsync` 与 `RestoreTab` 多窗格会话恢复测试；草稿工作区标题/折叠 UI。
- 终端/编辑器：命令块折叠隐藏行从搜索/选区绘制/复制文本排除，搜索在折叠边界断段并在折叠切换后刷新；`ShellEncoding` 支持名/`TryForName`/GBK 规范名，终端右键“输出字符集”实时切换 SSH 输出编码并测试；`FindIndentFoldRanges` 支持 `:`/`[`/`(`/`{` 块并新增 `FindAllFoldRanges`，编辑器所有语言统一缩进折叠；拼音表追加 CJK Ext-A 5,787 条（共 26,711 行）并新增多音词短语（重庆/银行/音乐/成长/重要/角色等）。
- 会话/通知/AI：复制标签/窗格复用 `ISshSession`（引用计数/跳过登录命令/最后引用释放/复用 Subtitle），e2esshd 夹具实测原会话保持连接；`show_terminal_rtt` 新增真实 SSH exec `true` 往返 RTT 采样与可注入探测、`RTT N ms` 标签；通知点击聚焦回调接入 macOS `terminal-notifier`/Linux `notify-send --wait`/Windows 气泡，缺工具回退普通通知，新增回调聚焦 Headless 测试；`AiHookDispatcher` + 设备设置 `ai_lifecycle_hooks`（事件/命令校验、16 上限、5s 超时、stdin JSON、脱敏、环境变量、设置页保存/搜索、Ask/Agent/工具事件派发、真实子进程与 Runner 测试）；Headless AI 面板真实鼠标点击发送回归。
- 交互/导入/测试：统一 `ColorPickerDialog`（预设/hex/预览/校验）与 `AppFileDialogService` 并迁移全部 27 处文件/目录/保存选择器；主窗口/设置页 Tab 循环焦点、菜单助记、导航/侧栏/窗口/SFTP/Tab 按钮 Automation 名称；Electerm 识别顺序修复（避免被 JSON `host`/`ssh` 误判 FinalShell）；新增 8 类客户端格式 fixture、识别/导入/Headless 导入 UI 行刷新测试；7 个 CLI 适配器全部脚本化真实子进程模型探测测试；e2esshd 夹具新增 SFTP 512KiB 上传/下载吞吐与本地转发吞吐基准（日志输出 MB/s，阈值 0.1/0.05 MiB/s）；i18n 三语 key 扩至 932 并资源化本批新增 UI 文案，Headless 断言语言切换后按钮/菜单/页面标题刷新。
- 验证：`dotnet build Attoy.slnx --nologo` **0 警告 0 错误**；默认测试 **616 通过 + 32 跳过 = 648**；e2esshd 夹具 **647 通过 + 1 跳过 = 648**（`go test ./...` 通过）；131 项设置（33 共享/98 设备）；三语资源各 **932 key**；`src` 73,451 + `tests` 26,744 = **100,195 行**（453 个 C#/AXAML 文件；343 源码文件 + 110 测试文件；13 个源码项目；648 个 `[TestMethod]`）；40 个 AXAML 视图/对话框 995 处 `{loc:Loc}` 绑定。
- 明确剩余边界（保持 `[ ]`/如实记录）：架构仍为 partial/服务混合而非完整分类子 VM；C# 动态中文字面量（App 约 2,304 个唯一值，全部 `src` 约 2,918 个）未全量迁移、en/zh-TW 机器翻译待人工校对；Windows/WSL/PowerShell/ConPTY/IME 真机清单未执行；真实第三方 CLI（除本机 opencode 外未安装）互调与 Windows 脚本化进程未验证；三平台无障碍/高对比/缩放真机、全应用逐控件焦点/快捷键穷举、Windows CI e2esshd 夹具与视觉签名 CI 稳定性未完成；SQL 仍为轻量词法安全格式化器；Kitty 扩展/更大 fuzz 语料未扩展；真实平台通知中心点击依赖系统通知工具需真机验证；NOTE-01/02 完整笔记产品、CONN-02 完整连接管理器、TERM-04 ZMODEM 等 S5/S6/S7/S8 项未实现。


### 2026-12-30 开发批次 16（剩余审核项再收口与文档交叉校验）

- 架构：`SettingsOptionCatalog` 抽出设置静态选项/分类/快捷键清单；新增真实分类子 VM `McpSettingsViewModel` 与 `BackupSyncSettingsViewModel`（原 `SettingsPageViewModel.Mcp/BackupSync` partial 移除，XAML 绑定与测试迁移到子 VM；设置 partial 从 10 → 8）；新增 `FileBrowserOperationService`（强制删除/复制/唯一目标路径，`FileBrowserViewModel` 1,133 → 1,035 行）；仍待完成：剩余设置 partial 子 VM 化、MainWindow/TerminalWorkspace 进一步拆分。
- 组合根/事件：`AppBackgroundTasks.ActiveTaskName` 与 `AppTaskChangedEvent` 在任务启动时发布 `running`（名称正确）、完成/取消发布对应状态；后台任务测试覆盖启动/完成/取消事件序列与取消全部；`AppServiceFactory` 与监控台任务 UI 维持。
- i18n/对话框：C# 构建的对话框/菜单/工具条（TerminalControl 右键菜单、TerminalReplayWindow、AiAuditWindow、AutofillPromptWindow、InputCompatibilityDialog、AiApprovalWindow、DetachedPanelWindow、BroadcastTargetsWindow、CommandCompletionWindow、CommandHistoryWindow、BackupPasswordDialog、VaultPasswordDialog、MarkdownPreviewWindow 空态、ConfirmDialog 默认按钮、TerminalWorkspaceView 工具栏右键）全部接入三语 key；三语资源各 1,046 key；`MainWindow.ApplyMenuMnemonics` 改为递归覆盖子菜单；Headless 新增菜单全子项助记、主窗口各页面可见按钮可访问名称检查、快捷键打开命令面板并聚焦搜索框/Esc 关闭、设置页可见文本语言切换刷新断言（原笔记/按钮/标题刷新保留）。
- 终端/测试：修复 Kitty 分块后续块未带 `f=` 时把格式重置为 png 的真实缺陷（仅字段存在时更新格式/尺寸/列行）；新增 `S4Batch16ClosureTests` 4 项：Kitty 多 id 分块/放置/小写 d 按 id 删除/大写 D 清空/RGB 尺寸不匹配/base64/尺寸上限/未知格式测试，终端+Kitty 确定性 fuzz 种子与随机输入不抛异常（160 轮含 resize/回滚上限），后台任务事件 running/completed/canceled 序列，以及 MCP/BackupSync 子 VM 与 `SettingsOptionCatalog` 断言。
- 文档：路线图 0.1/0.2、1.1–1.5 当前状态与 2.2 差距矩阵同步到批次 16 实测，第 6 节历史记录加阅读说明（早期批次描述仅代表当时快照）；`README.md`/`features.md`/`testing.md`/`i18n-inventory.md`/`architecture.md` 同步更新。
- 验证：`dotnet build Attoy.slnx --nologo` **0 警告 0 错误**；默认测试 **621 通过 + 32 跳过 = 653**；e2esshd 夹具 **652 通过 + 1 跳过 = 653**（`go test ./...` 通过）；13 个源码项目；131 项设置（33 共享/98 设备）；三语资源各 **1,046 key**；`src` 73,608 + `tests` 26,958 = **100,566 行**（456 个 C#/AXAML 文件；345 源码文件 + 111 测试文件；653 个 `[TestMethod]`）。
- 仍保留边界（不伪造完成）：PLAT-04 剩余设置 partial 子 VM 化与主窗口/工作区压缩；C# 动态中文字面量约 2,304（App）/2,918（全部 src）未全量迁移与机器翻译校对；Windows/WSL/PowerShell/ConPTY/IME 真机未验证；真实第三方 CLI（除本机 opencode 外未安装）互调与 Windows 脚本化进程未验证；真实平台通知中心点击、三平台无障碍/高对比/缩放真机、全应用逐控件焦点/快捷键穷举、Windows CI e2esshd 夹具与视觉签名 CI 稳定性未完成；SQL 仍为轻量格式化器；Kitty 更大扩展/语料未扩展；NOTE-01/02 完整笔记产品、CONN-02 完整连接管理器、TERM-04 ZMODEM 等 S5/S6/S7/S8 项未实现。


### 2026-12-30 开发批次 17（剩余架构/组合根/任务 UI 继续收口）

- 架构：新增设置分类子 VM `CommandCatalogSettingsViewModel`、`ManageSettingsViewModel`、`AboutSettingsViewModel`、`GeneralSettingsViewModel`、`ThemeSettingsViewModel`、`AiSettingsViewModel`；`SettingsPageViewModel` 从 8 个 partial 降至 2 个文件（主文件 1,713 行 + Automation partial 504 行 = 2,217 行），设置 XAML/测试迁移到子 VM；仅剩 `Automation` 分类未子 VM 化。
- 组合根/任务 UI：`AppServices` 内部 Catalog 创建全部移入 `AppServiceFactory.CreateCore`（返回 `AppServicesCore`），公开构造函数委托工厂；新增 `BackgroundTaskCenterViewModel`，主窗口状态栏展示全局后台任务摘要/任务入口/取消全部，`AppBackgroundTasks.ActiveTaskName`/`running→completed/canceled` 事件与监控台任务面板保留；三语新增 tasks.* 4 key（1,050）。
- 测试：新增 `S4Batch17ClosureTests`（8 个设置子 VM 装配、全局后台任务中心状态/取消/打开监控、`AppServiceFactory` 完整服务图与任务事件）；更新 Theme/AI/General/About/Manage/CommandCatalog 相关测试到子 VM。
- 验证：构建 0 警告 0 错误；默认 624 通过 + 32 跳过 = 656；e2esshd 夹具 655 通过 + 1 跳过 = 656（Go 测试通过）；13 项目；131 设置（33/98）；1,050 三语 key；`src` 74,075 + `tests` 27,051 = 101,126 行（458 文件；112 测试文件；656 个 `[TestMethod]`）。
- 仍保留边界：仅剩 Automation 设置分类未子 VM 化；MainWindowViewModel/TerminalWorkspace 仍需拆分；C# 动态 i18n 约 2,304/2,918 未迁移；Windows/WSL/真实第三方 CLI/真机通知/无障碍/Windows CI 等外部验证边界同批次 16。

### 2026-12-31 开发批次 18（架构拆分、领域 i18n、Kitty/CLI/调度器与无障碍回归收口）

- 架构：新增 `AutomationSettingsViewModel`（高亮/触发器/身份/自动填充分类子 VM），移除 `SettingsPageViewModel.Automation.cs` partial，全部 9 个设置分类均有独立子 VM；`SettingsPageViewModel` 主文件 1,716 行、`MainWindowViewModel` 主文件 1,562 行，新增 `MainWindowTriggerCoordinator`/`MainWindowNotificationCoordinator`/`MainWindowTerminalActionCoordinator`/`MainWindowWorkspaceTemplateCoordinator`；`TerminalWorkspaceViewModel` 811 行 + `TerminalWorkspaceTabCoordinator` 321 行；`FileBrowserViewModel` 568 行 + `FileBrowserModels`/`FileBrowserOperationCoordinator`；`SettingsPageViewModel` 语言切换重建选项/分类/快捷键并刷新 Theme/Ai/Automation 子 VM，ThemeCatalog 按语言缓存重建。
- 调度器/任务 UI：`AppBackgroundTasks` 升级有界并发 + 优先级队列调度器（活动/排队快照、进度、按 id/名称取消、queued/running/completed/failed 事件）；`BackgroundTaskCenterViewModel`/MonitorPage 展示运行中与排队任务并支持按任务取消；新增调度/队列/进度/取消与任务中心测试；组合根仍为显式工厂（不引入第三方 DI 容器）。
- i18n：共享本地化下沉 `Attoy.Core.I18n.Localization`（App 兼容门面；Core 嵌入同一份三语 JSON），App 与 Core/Import/Sync/Mcp/Ai/Remote/Security/Terminal/Protocols/Notes 用户可见动态文案全部资源化；三语资源扩至 **4,034 key**；`scripts/i18n-audit.py` 统计仅余 59 处/43 个唯一非 UI 逻辑/协议/检测字面量；新增字面量 key 覆盖与三语占位符/空值一致性测试、XAML 占位文案补齐；`LocalizationManager.SetLanguage` 跨线程事件安全派发。
- 终端/CLI：Kitty 图形新增 zlib `o=z` 有界解压、`a=q` 响应、`a=t`/`a=p` 放置（相对/pixel/crop/z/placement）、区域/placement/数据删除与裁剪偏移渲染，修复/扩充多 id 分块与 24 个 checked-in fuzz 语料 + 1,200 轮确定性 fuzz；`WslDistroParser` 解码 UTF-16LE/UTF-8 `wsl.exe -l -q` 输出并测试；`AiCliProcess` 支持 Windows `.cmd/.bat` shim；真实 `opencode v2.5.1` + 本地 loopback mock provider 互调测试（探测/stdio/JSON 流/用量/清理/密钥不入请求体）及 Windows 7 适配器 shim 测试（macOS 跳过、Windows CI 运行）；CI macOS/Linux 增加 `go test ./...`。
- 交互/测试：Headless 测试 Builder 统一 `.WithInterFont()` 并重生成三页 PNG/签名基线；新增全页面+设置分类可访问名称检查、页面级 Tab 遍历、明暗主题与 900×600/1180×760 帧、三语可见文本与设置选项/分类实时刷新断言；命令注册表快捷键解析/唯一性/命令面板与监控跳转测试；真实 opencode 互调为本地 mock（无外部云端/凭据）。
- 验证：`dotnet build Attoy.slnx --nologo` **0 警告 0 错误**；默认测试 **636 通过 + 33 跳过 = 669**；e2esshd 夹具 **667 通过 + 2 跳过 = 669**（Windows DPAPI + Windows scripted CLI 跳过；Go 测试通过）；13 个源码项目；131 项设置（33 共享/98 设备）；三语资源各 **4,034 key**；45 个 AXAML / 1,001 处 `{loc:Loc}`；`src` 75,655 + `tests` 27,940 = **103,595 行**（470 个 C#/AXAML 文件；355 源码文件 + 115 测试文件（含 AssemblyInfo）；669 个 `[TestMethod]`）；`scripts/i18n-audit.py` 59 处/43 唯一逻辑字面量；真实 opencode mock 互调本机通过；Windows shim/DPAPI 仅 Windows CI 运行（本机跳过）。
- 明确外部边界（未伪造完成）：Windows/WSL/PowerShell/ConPTY/IME 真机清单未执行；其余 6 个第三方 CLI 未安装无法真实互调；三平台无障碍/高对比/缩放与全应用逐控件真机验证未执行；Windows CI 因 e2esshd 依赖 Unix PTY 不跑夹具（运行默认套件 + Windows-only shim/DPAPI 测试），macOS/Linux CI 视觉/夹具稳定性需 CI 观察；en/zh-TW AI 辅助翻译未做母语人工校对；Kitty 动画帧/Unicode 占位等完整扩展未实现；SQL/CSS 仍为轻量格式化器；NOTE-01/02 完整笔记产品、CONN-02 完整连接管理器、TERM-04 ZMODEM 等 S5–S8 项未实现。

### 2026-12-31 线路图整理（新增 S9 外部验证与人工验收线路）

- 将受真实 Windows/WSL/PowerShell/ConPTY/IME、三平台无障碍/高对比/缩放/通知点击/逐控件焦点快捷键、其余第三方 CLI 与真实云端点、i18n 母语人工校对、真实外部服务/协议/设备互操作、CI 夹具与视觉稳定性限制的验证，从 S4/S8 任务行与 S5–S8 阶段验收中抽离，统一登记到 **3.9 S9 外部验证与人工验收线路**（EXT-01–EXT-07），并在 0.3/3.2 总览、1.4/1.5 边界、2.2 差距矩阵、3.8 并行工程轨中交叉引用。
- S4 行保留代码/自动化完成证据，外部验证改为指向 S9（不再在阶段勾选中宣称真机/人工通过）；S8 PLAT-01/PLAT-02/PLAT-04 仅保留内部实现/性能/语料收口，真实凭据/三平台真机/人工校对见 S9。
- [`TODO.md`](../TODO.md) 第 1 节同步改为 S9 EXT-01–EXT-07 清单；S5–S8 未完成代码项仍在 TODO 第 2–6 节与路线图 `[ ]` 项中保留。
- 本次仅文档/线路图整理，不改变代码、测试基线（仍为构建 0 警告 0 错误、默认 636+33=669、夹具 667+2=669）。

### 2026-12-31 开发批次 19（S5-0 NOTE-01 笔记核心产品）

- 域模型/仓库：新增 `RecordKinds.NoteRevision="note-revision"` 并映射 `SyncScope.Notes`；`Attoy.Notes/NoteModels.cs` 增加修订快照/上限 50 条、1MiB 内容与记录 payload 校验、`SaveChecked` 版本检查、`RestoreRevision`、`MergeIncoming`/`PersistMissingRevisions`、`MoveFolder`、`SearchNotes`；新增 `NoteMergeService`（祖先链快进/三路行合并/冲突标记/冲突副本），新增 `NoteLocalStateStore`（设备本地草稿/链接）、`NoteHostLinkParser`/`NoteHostAssociation`；测试覆盖 CRUD/文件夹树/校验/搜索/批量删除/重排/上限/修订恢复/快进/三路合并/冲突副本/编解码。
- 编辑器/界面：`NotesPanelViewModel`/`NotesPanelView` 全面扩展：文件夹树与新建/重命名/删除/选择、标签过滤、固定/排序（更新时间/创建时间/标题/自定义）、笔记拖拽与上下移动、批量删除、修订列表恢复、主机/分组选择器与内联主机标记、本机文件/文件夹链接与状态、草稿自动保存恢复、未保存保护；新增 Markdown 格式工具栏（粗体/斜体/删除线/标题/代码/引用/列表/链接/表格/分隔线/图片/主机标记）、语法高亮叠加 (`CodeSyntaxHighlighter` markdown)、分屏预览 (`MarkdownPreviewView` 复用解析/代码高亮/表格内图片)、滚动同步 (`MarkdownScrollSync`)、查找替换、本地图片/远程 URL/剪贴板粘贴 data URI（512KiB 内联上限/32MiB 资源上限/路径根限制/16MP 探测）、Markdown 导入导出（front matter ≤1MiB）；`NotesWindow` 独立笔记窗口（共享 VM、脏关闭确认）与 `WindowManager` 打开/重复聚焦/关机清理、侧边栏共享 VM；命令面板接入笔记搜索与打开。
- 测试/验证：新增 `S5Batch19NotesCoreTests`（4 项）、`S5Batch19NotesHeadlessTests`（1 项分屏预览/语法高亮控件/独立窗口/关闭保护）；`dotnet build Attoy.slnx --nologo` 0 警告 0 错误；默认测试 646 通过/33 跳过/679（含批次 20 测试）；e2esshd 夹具 677 通过/2 跳过/679；`go test ./...` 通过；三语资源扩至 4,181 key。
- 明确边界：真实外部 MCP 客户端端到端与真实云盘/外部同步目录行为仍归 S9-EXT-06/07；远端图片仅在用户显式插入 URL 时按有界 HTTP(S) 加载；笔记冲突副本为新建 `note` 记录（本机文件冲突同时保留磁盘内容），记录级同步仍由 HLC 决定并保留显式 `MergeIncoming`/`SaveChecked` 祖先链合并入口。

### 2026-12-31 开发批次 20（S5-0 NOTE-02 笔记集成）

- 本机同步：新增 `NoteFileLinkService`：单笔记 Markdown 与笔记文件夹双向同步；归一化内容基线/磁盘原始字节 SHA-256 指纹；UTF-8 BOM/CRLF/LF 保留；临时文件+`File.Move(overwrite)` 原子替换并保留 Unix 权限；外部修改仅拉取/笔记修改仅推送/双方修改且不同则 `file_conflict` 保留磁盘、将草稿保存为新冲突副本；坏 UTF-8/二进制/超过 1MiB 拒绝；文件夹同步按标题清洗文件名（避免冲突后缀）、推送笔记、拉取外部 `.md` 新笔记并阻止覆盖冲突；链接/草稿只写 `local` 表，`BackupService` 本地值导出排除 `note_link:`/`note_draft:` 前缀，同步仅传共享记录不传本机路径；`SyncScopeMapper` 将 `note-revision` 纳入 `Notes`。
- 集成：笔记面板接入 `NoteHostAssociation`（显式主机/分组/内联标记解析与失效保留）/主机选择器/内联标记插入；AI `@note` 提及目标与脱敏上下文复用并加测试；新增 `NoteQueryTool`（Low/observe，按 id 或搜索/标签/文件夹，返回元数据/`revisionId`/可选正文）与 `NoteEditTool`（Medium，创建/更新、更新必须 `expectedRevision`、版本冲突不覆盖、保存后遵守本机 Markdown 指纹冲突并回报 `file_conflict`/冲突副本），注册到 `AiToolCatalog`（内置 22 工具/外部 MCP 20，`note_edit` 在 observe/ask 过滤且仅 all 可调用），审计/审批沿用现有管线；`MainWindowViewModel.RefreshAfterDataChange` 刷新笔记页与侧边栏；搜索接入命令面板；Web 端能力边界写入 `docs/adr/ADR-005-notes-model-and-sync.md` 与 `docs/features.md`（无 Web 版；未来 Web 不暴露本机路径/选择器/独立窗口/文件同步等桌面专属能力，笔记正文/同步/MCP 按既有权限模型）。
- 测试/验证：新增 `S5Batch20NotesIntegrationTests`（5 项：BOM/换行/权限/原子/`file_conflict` 冲突副本、文件夹双向同步/路径不入记录与备份/三端记录同步收敛、主机关联与失效标记、AI 上下文/MCP 版本冲突/访问级别/本机指纹冲突、命令面板搜索/图片加载/表格图片/高亮）；`dotnet build Attoy.slnx --nologo` **0 警告 0 错误**；默认测试 **646 通过 + 33 跳过 = 679**；e2esshd 夹具 **677 通过 + 2 跳过 = 679**（Windows DPAPI + Windows scripted CLI 跳过；`go test ./...` 通过）；13 个源码项目；131 项设置（33 共享/98 设备）；三语资源各 **4,181 key**；46 个 AXAML / 1,043 处 `{loc:Loc}`；`src` 79,948 + `tests` 28,833 = **108,781 行**（481 个 C#/AXAML 文件；363 源码文件 + 118 测试源码文件（含 AssemblyInfo）；679 个 `[TestMethod]`）；`scripts/i18n-audit.py` 59 处/43 唯一逻辑字面量（非 UI，未新增）。
- 明确外部边界（未伪造完成）：真实外部 MCP 客户端端到端、真实三设备/云端同步与冲突收敛、Windows 权限保留语义、真实云盘目录行为等归 S9；本机 Markdown/文件夹同步当前用临时目录夹具覆盖；en/zh-TW 翻译仍待人工校对；S5-1 服务器工具、S5-2 SYNC/IMP 剩余、S5-3 其余 AI/MCP 工具、ZMODEM 等仍未实现。

### 2026-12-31 开发批次 21（NOTE-01/02 剩余并发保存、同步融合与交互修补）

- 并发保存（NOTE-01②）：`NotesPanelViewModel` 记录加载时 `RevisionId`，`SaveCore` 对已有笔记改用 `NoteRepository.SaveChecked`；检测到 `NoteRevisionConflictException` 时保留远端最新内容，将本地编辑草稿保存为新的冲突副本（带本地化后缀、保留标签/主机/置顶/文件夹），清空原笔记草稿并重新载入远端/副本；远端已删除场景同样保留草稿为新笔记；新增本地 `notes.save_conflict_format` 状态。
- 同步融合（NOTE-02⑤）：`Attoy.Sync` 引用 `Attoy.Notes`，新增 `NoteSyncReconciler`；`SyncService` 在 `_store.Merge` 前用 `NoteMergeService.Merge` 对账本地/远端笔记修订，合并后保存非重叠三路合并结果；并发重叠冲突时保留 HLC 胜者原笔记（融合无冲突字段），将败者保存为冲突副本（标题后缀、按标题+正文去重）并随本次推送同步；`SyncResult.NoteConflicts` 报告新建冲突副本数，`BackupSyncSettingsViewModel` 使用新资源化状态提示冲突副本。
- 交互增强（NOTE-01①/NOTE-02①）：笔记面板 `MoveFolder`/`MoveFolderOnDrop` 接入 `NoteRepository.MoveFolder`（循环/缺失父级校验），`FolderList`/`AllNotesButton` 支持文件夹拖拽到文件夹或顶层回收；笔记编辑器主机区增加 `HostPickerQuery` 搜索框与 `FilteredHostOptions`（按名称/ID/地址/用户/分组/标签过滤）。
- 测试/验证：新增 `S5Batch19NotesCoreTests.Notes_panel_save_detects_revision_conflict_creates_copy_and_folder_move_host_filter_work`、`S5Batch20NotesIntegrationTests.Note_sync_merges_non_overlapping_edits_and_creates_conflict_copies`；扩展 Headless 笔记测试断言 `FolderList` `AllowDrop` 与文件夹移动；`dotnet build Attoy.slnx --nologo` **0 警告 0 错误**；默认测试 **648 通过 + 33 跳过 = 681**；e2esshd 夹具 **679 通过 + 2 跳过 = 681**（`go test ./...` 通过）；三语资源各 **4,187 key**；46 个 AXAML / 1,044 处 `{loc:Loc}`；`src` 80,315 + `tests` 28,968 = **109,283 行**（482 个 C#/AXAML 文件；364 源码 + 118 测试源码（含 AssemblyInfo）；681 个 `[TestMethod]`）；`scripts/i18n-audit.py` 仍为 59 处/43 个唯一非 UI 逻辑字面量。
- 保留外部边界：真实外部 MCP 客户端端到端、真实三设备/云盘同步与复杂多端冲突收敛仍见 S9-EXT-06/07；本机拖拽使用 Headless AllowDrop + VM 落点逻辑/手势阈值与额外测试覆盖，未在真实桌面驱动系统级 DnD。
