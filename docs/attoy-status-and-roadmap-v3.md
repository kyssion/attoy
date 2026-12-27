# Attoy 现状评估、Motty 差距分析与路线图 v3.0

> 版本：v3.0（2026-12-25）
> Attoy 基线：`f40af6f`（`master`，S2-0..S2-5 主体交付后，工作区干净）
> Motty 基线：`283281b3`（Motty `0.5.5`，Go 1.26 + Viva）
> 验收范围：`docs/motty-feature-matrix.md` 的 117 个编号（A–N，与 `docs/attoy-migration-plan.md` 一致）
> 关系：本版在 v2.0 基础上按当前代码重新复核，修正 v2.0 中能力面总览与逐项状态不一致之处，并把路线图推进到 S3/S4。v2.0 保留为 2026-12-25 的历史快照与 S2 执行记录。
> 配套文档：`docs/motty-feature-matrix.md`（需求与交互基线）、`docs/attoy-migration-plan.md`（技术选型与分阶段映射）、`docs/attoy-status-and-roadmap-v2.md`（117 项逐项明细与 S2 执行记录）、`docs/performance-baseline.md`。

---

## 0. 执行摘要

**结论：S2 主体交付后，Attoy 已经是一座「能日常使用的 SSH 工作台」——终端、SSH/SFTP、四类转发、跳板/代理、保险库/密钥链/OTP/自动填充、工作区模板、快捷命令、会话日志/录制、命令历史/补全、AI Ask/Agent 审批门与基础资源监控/进程管理都已打通；但离 Motty 0.5.5 的完整能力矩阵仍差一个完整产品层，最大缺口不是零散小功能，而是 6 个完整域和若干高频主路径的收尾。**

### 0.1 关键数字（本轮复核）

| 指标 | 结果 |
| --- | --- |
| 构建 | `dotnet build Attoy.slnx` 0 警告 0 错误 |
| 默认测试 | 497 通过 + 29 跳过（gated/平台）= 526 |
| e2esshd 夹具测试 | 525 通过 + 1 跳过（Windows-only）= 526；本轮连续 3 次复验通过；S3-0 已定位并修复 gated 瞬时失败根因并曾连续 8+3 次复验稳定（HTTP CONNECT 响应与 SSH banner 合并时丢失 banner；RemoteStatsViewModel 状态发布顺序） |
| 代码规模 | `src` 57,495 行（C# + AXAML）+ `tests` 21,088 行 = **78,583 行**；12 个源码项目（新增 `Attoy.Sync`、`Attoy.Mcp`） |
| 页面 | 13 项注册导航；12 个可见真实页面；「笔记」为隐藏占位页 |
| 设置 | 92 项已注册设置（22 共享 / 70 设备级） |
| 数据目录 | `config.db`（记录/HLC/墓碑/合并/恢复）、`session-log.db`、`command-history.json`、`vault.json`、`known_hosts`、`logs/` |
| Motty 对照规模 | 86 个 `internal` 包、1,130 个 `workbench` 文件；非测试 Go 代码约 53.8 万行（不含 tools/website/third_party），测试约 23.2 万行 |
| 117 项矩阵（严格口径） | **2 完成 / 88 部分 / 0 骨架 / 27 未开始**（S3-0/S3-1 后 K 域转部分；S3-2 首批后 I-05–I-07 由未开始转部分） |

> 口径说明：`完成` 指整条矩阵（含边界与子项）达标；`部分` 指主路径可用但仍有明确子项缺失；`骨架` 指有底层模型/存储但无端到端流程；`未开始` 指无实现或仅协议枚举。90/117（77%）已有至少可用的主路径（完成 + 部分），27/117（23%）仍是空白。阶段 2 的 4 个 AI 项、2 个监控/进程项都因长尾保持「部分」，不代表 S2 未交付。

### 0.2 结论要点

- **已经能用的**：主机与凭据 → 保险库/三平台密钥库 → SSH 认证与多轮问答 → 主机密钥确认与 known_hosts → 自绘 VT 终端（字体/配色/查找/链接/鼠标/IME/reflow/同步输出）→ 多标签/分屏/广播/恢复 → 侧边与双栏 SFTP（队列/续传/原子替换/权限属主/目录跟随/SCP 回退/基础编辑器/子目录查找）→ 四类端口转发与真实流量统计 → 多跳跳板/命名代理/ProxyCommand → 密钥链/PPK/证书/OTP/自动填充/应用锁 → 8 类客户端导入/SSH Config 双向同步/Excel/快捷命令/高亮/触发器导入导出 → 工作区模板/会话日志/录制回放/命令历史补全 → 单实例多窗口/托盘/热键/通知 → AI 服务商/预设/Ask/Agent/7 种本机 CLI/审批门/20 个工具/上下文脱敏/会话历史/联网读取/取消超时/本地审计 → 资源监控与进程管理最小闭环 → 三平台打包与 CI。
- **仍然空白或未完全收口的领域**：
  1. **备份与云同步**（K-01–K-04）：S3-1 已落地 `.attoybak` 加密备份/恢复、记录级同步引擎、WebDAV/S3/GitHub Gist/Gitee/Gitea/GitLab 后端、设置页备份/同步 UI、自动同步变更触发、跨进程锁/失败分类与 Motty 数据只读导入；仍缺 CNB 后端与更多 Motty 记录类型；
  2. **笔记系统**（J-01–J-02）：占位页已隐藏，仅有 `note`/`note-folder` 记录常量；
  3. **MCP 服务**（I-05–I-07）：已落地 MCP 核心/HTTP/stdio/bridge、应用内 HTTP UI/运行时/审批接线、15 客户端配置预设、命名令牌/权限分层、30 天审计保留/导出；仍缺完整工具矩阵（笔记/桌面/本地代理）；
  4. **远程桌面**（G-01–G-04）：VNC/RDP/SPICE 全空白，RDP 路线 spike 尚未做；
  5. **其他协议与 X11/浏览器集**（C-10–C-17、E-11、F-05/F-06）：Telnet/串口/ADB/FTP/Mosh/ET/SSH 浏览器/本地代理/内置 X 服务端全空白；
  6. **Web/relay 浏览器版**（N-01）：无 ASP.NET Core relay、WebSocket 会话代理、前端与 Docker 镜像；
  7. **服务器工具长尾**（H-02、H-04–H-06）：多主机仪表盘、容器管理、远程日志/主机信息、批量安全工具全空白；H-01/H-03 只有最小闭环。
- **半成品/待补高频能力**：
  - **Shell 集成已覆盖本地与 SSH Bash/Zsh**（含 bash<4.4 DEBUG trap 回退）与本地 PowerShell 提示符/目录集成（`-NoLogo -NoExit -Command`）；PowerShell C/D 命令边界、SSH PowerShell 与真实 Windows 运行验证仍未补；
  - **工作区模板已按 `Grid/SingleColumn/MainRight/MainBottom/Tabs` 做真实分屏布局、保存当前布局为模板、拖拽/上移下移排序并随会话恢复，支持未保存草稿临时打开**；仍缺临时工作区标题/关闭折叠等细粒度管理；工具栏停靠系统（A-07）和通用侧边工具面板（A-08）未开始；
  - **内置编辑器**已补 15 种编码选项与手动重解码/严格往返校验、查找替换（大小写/整词/正则/全部替换）、行操作（复制/删除/上下移动/注释切换）、跳转行、自动换行、Tab/Shift+Tab 缩进、成对括号引号输入与自动闭合符跳过/配对退格、Enter 自动缩进（保留缩进与换行风格、括号内回车自动拆行、JSON 冒号后缩进）、状态栏光标行列/选区/括号匹配（嵌套、前向扫描跳过字符串与注释、未匹配提示）、JSON 格式化、与磁盘文本差异（Myers 行级 diff、512 KiB/20000 行上限、虚拟化差异窗口）、Markdown 分栏预览（标题/段落/列表/引用/代码块/分隔线/行内粗斜体·代码·链接、表格对齐渲染、独立图片块异步加载与 alt/title 说明、源码与预览按比例同步滚动）、多标签编辑器工作区（复用窗口/多选打开/脏标签关闭确认/标签关闭释放外部编辑监视）、只读图片预览（PNG/JPEG/GIF/BMP，1600 万像素/32 MiB 上限，文件面板按扩展名路由）、外部编辑器（system/vscode/zed/自定义命令、私有临时副本、300ms 静默变化监视、哈希冲突校验写回）；仍无双栏语法着色、行号/当前行高亮、代码折叠、C#/JS 等通用格式化、diff 实时防抖/合并；Markdown 行内图片仅显示链接文本，不支持 HTML/脚注/任务列表；
  - **文件工作台**已补独立传输中心与文件夹传输（筛选/速度/ETA/批量重试/清理/取消、递归文件夹聚合进度与 100k/128 层上限、tar.gz 压缩上传+远端解压+缺 tar/gzip 自动回退、失败 Toast/系统通知）、传输历史本地持久化（最多 500 条、独立历史页、搜索/状态筛选、定位/移除/清空、失败项定位本地或远程目录、从历史重试文件/文件夹传输、历史导出 CSV/JSON（按当前视图）与当前失败项批量重试）、新建文件、重命名冲突确认与文件覆盖（本地/SFTP/SCP，目录目标拒绝覆盖）、强制删除（逐项继续/忽略已不存在/失败项保留选中与详情）、本地文件/目录拖出到系统文件管理器、非法字符/Windows 保留名文件名安全校验、本机文件管理器系统显示（macOS Finder/Windows Explorer/Linux xdg-open）、固定下载目录（可叠加服务器/日期归档）与单个远程文件另存为（覆盖确认）、单文件/文件夹传输保留修改时间（本地/SFTP、可关闭、失败提示）、服务器端/本地 tar.gz/zip 压缩解压（缺工具直接报错、zip-slip/链接防护）、属性面板与递归文件夹大小、面包屑/路径输入切换与位置书签（内置主目录/桌面/下载等位置、本地持久化、按主机过滤、支持本地+远程配对目录联动）、懒加载目录树（仅目录、双击跳转）、大目录虚拟滚动列表与错误详情复制、编辑器 15 编码/查找替换/行操作/跳转行/自动换行/缩进与配对括号引号/Enter 自动缩进/状态栏光标行列与括号匹配/跳过自动闭合符与退格删除配对/JSON 格式化/花括号语言缩进格式化/磁盘 diff/外部编辑器/Markdown 分栏预览、多标签编辑器工作区（复用窗口/多选打开/脏标签关闭确认/标签关闭释放外部编辑监视）、只读图片预览、位置书签记录化（云同步/加密备份/旧本地书签自动迁移）；仍缺活动队列跨重启恢复、压缩包精细进度、编辑器语法高亮/行号/当前行高亮/折叠等、sudo 提权、容器文件与目录树当前路径自动同步；
  - **安全**已补登录后多步 expect/send 自动应答（主配置 UI、`{password}` 凭据占位、ANSI 剥离、8192 缓冲、诊断仅记录步骤数）；仍缺 `@cert-authority` 主机证书实际验证、retrust、主机密钥算法选择、自定义 agent socket、agent 转发、登录步骤等待/OTP/正则、Touch ID/Windows Hello、正式安全边界文档与隐私掩码；
  - **AI**缺 MCP 笔记/桌面/本地代理写操作与笔记/桌面工具，以及 OpenCode v2 全局插件隔离边界；7 种 CLI 适配器发现/隔离运行/认证状态与 Ask/Agent 短期回环 MCP 桥、Claude/CodeBuddy/Qoder 第三方插件失败关闭探测、OpenCode v1/v2 兼容探测与外部 MCP 枚举/禁用、可信登录终端隐私隔离、服务商预设、文本/图片附件、@提及多终端上下文、会话历史持久化、联网搜索/网页读取、转发规则写工具、本机传输授权上传/下载、命名令牌与 30 天审计保留/导出已补；
  - **监控/进程**缺本地/Windows/WSL 监控、GPU 探测、多主机仪表盘、容器、远程日志、进程端口/容器归属/完整命令行与环境变量；
  - **导入迁移**缺其余 9 类客户端来源、加密导出/密码导入、Motty `config.db`/`.mottybak`/known_hosts 只读导入、AI 服务商导入；
  - **平台发布**缺真实签名/公证、Inno Setup 实编、Homebrew/Scoop、Velopack 差分/原地升级、系统代理、WSL 完整集成、真机 IME 验证。
- **工程欠账（S3-0 已开始收口）**：
  - `MainWindowViewModel` 已从 1,861 行拆到 1,658 行（主题/Toast/语言 partial + `SessionLogCoordinator`），`SettingsPageViewModel` 从 2,131 行拆到 1,615 行（AI/自动化 partial）；`TerminalWorkspaceViewModel` 758 行仍需拆分；
  - `Attoy.App.csproj` 仍无 DI/Logging/Http 基础设施包，服务靠 `AppServices` 手工组装；
  - 国际化已建立嵌入式 JSON 资源键框架（en/zh-CN/zh-TW 键一致，S3-0 新文案已接入），存量 UI 仍大量硬编码中文；
  - 已加入 Avalonia.Headless 冒烟（真实窗口渲染/导航/设置/命令面板/截图帧）与 MainWindowViewModel 构造性能基线；默认 `dotnet test` 仍跳过 23 个 gated 测试，Windows CI 不跑 e2esshd 夹具；
  - 设置页「备份与同步」「MCP」均已接真实 UI（备份/同步、应用内 HTTP MCP 启停/令牌/访问级别）；CLI `attoy mcp-serve`/`mcp-bridge` 与 MCP 核心可用；
  - `.attoybak` 格式、同步协议、6 个同步后端（WebDAV/S3/Gist/Gitee/Gitea/GitLab）、设置页 UI、自动同步、跨进程锁/失败分类与 Motty 数据只读导入已落地（`Attoy.Sync` + ADR-001/002），仍缺 CNB 后端。

**建议路线**：停止横向增加占位入口，转入 **S3 收口波次**：先用 2 周还工程/测试债并冻结格式契约（S3-0），随后优先交付数据安全（S3-1 备份与同步）、把 AI 从核心闭环推进到完整产品与 MCP（S3-2）、补齐终端/工作台高频体验（S3-3）、文件与安全收尾（S3-4）、笔记/仪表盘/远程工具（S3-5）；远程桌面 RDP spike 与协议扩展在 S3-6 并行启动；最后在 S4 收口 Web、X11/SPICE、平台发布与全量验收。详细编号、依赖与验收门见第 3 节。

---

## 1. 当前系统现状（源码与验证复核）

### 1.1 验证基线（2026-12-27，本地 macOS arm64）

| 项 | 实测结果 | 证据/备注 |
| --- | --- | --- |
| 基线提交 | `f40af6f`（2026-12-25 13:43 +0800） | `git status --short` 干净 |
| 构建 | 成功，0 警告 0 错误 | `dotnet build Attoy.slnx --nologo` |
| 默认测试 | 497 通过 / 29 跳过 / 526 总计，约 2–3s | `dotnet test Attoy.slnx --no-build` |
| 夹具测试 | 525 通过 / 1 跳过 / 526 总计，约 2–3s | `scripts/ssh-fixture.sh start` + 环境变量；5 个 e2esshd 实例（main/KBI/jump/jump2/SCP-only） |
| 测试分布 | 86 个测试文件（不含 AssemblyInfo）；526 个 `[TestMethod]` | 应用 VM、存储、SSH/KnownHosts/PPK/SCP、终端、导入、AI、Remote、Sync、Settings 等 |
| 代码规模 | 78,583 行（src 57,495 + tests 21,088） | 仅 C# + AXAML，不含 bin/obj |
| 源码项目 | 12 个：App/Core/Infrastructure/Terminal/Security/Protocols.Ssh/Protocols.Local/Import/Ai/Remote/Sync/Mcp | 无独立 Desktop/Web 项目 |
| 设置 | 92 项：22 共享 / 70 设备级 | `Attoy.Core/Settings/SettingModels.cs` |
| 导航页面 | 13 项，12 可见真实页面，1 隐藏占位（笔记） | `MainWindowViewModel.cs` / `MainWindow.axaml` |
| 打包/CI | 三平台自包含打包脚本与 GitHub Actions build/test/package/smoke；macOS/Linux CI 跑 e2esshd 夹具，Windows 跑默认套件 | `.github/workflows/ci.yml`、`scripts/package.sh`、`docs/packaging.md` |
| 性能基线 | 终端解析/回滚、SQLite 100 次提交、MainWindowViewModel 构造 3 个用例 | `docs/performance-baseline.md` |

夹具验证说明：S3-0 复现了 gated 用例的瞬时失败并定位到两个真实根因：`ProxyTunnelBridge` 解析 HTTP CONNECT 响应时丢弃了与响应合并在同一 TCP 读取中的 SSH banner；`RemoteStatsViewModel` 在后台线程先发布 History/Error 再更新状态字段。两处已修复并加入回归测试，随后连续 8 次全量夹具运行与 3 次最终复验均 416/1 全绿。

### 1.2 工程结构与体量

| 项目 | 行数（cs+axaml） | 职责与现状 |
| --- | ---: | --- |
| `src/Attoy.App` | 29,574 | Avalonia 12 桌面应用：12 个真实页面 + 1 隐藏占位、自绘终端、文件面板/双栏/编辑器、转发/跳板/代理/密钥链/已知主机/监控/工作区/快捷命令/会话日志/设置、AI 助手/审批/工具/审计、终端监控侧栏、进程窗口、单实例/多窗口/托盘/热键/更新/诊断；S3-0 拆出主题/Toast partial、AI/自动化 partial 与 `SessionLogCoordinator` |
| `src/Attoy.Core` | 4,426 | HLC/记录模型/JSON 补丁/设置注册表、主机/转发/跳板/代理/密钥链/快捷命令/工作区/高亮/触发器/身份/自动填充/命令历史模型与 Catalog；`IRecordStore.RestoreRecords` 支持按原 stamp 恢复 |
| `src/Attoy.Protocols.Ssh` | 2,796 | Tmds.Ssh 0.91.0 封装、known_hosts、PPK、SFTP（续传/权限/属主/哈希前缀）、SCP 客户端与后端、四类转发、ProxyCommand、代理隧道（修复 HTTP CONNECT 响应与 banner 合并丢失）、流量统计、exec 通道、SSH 远端 Bash/Zsh Shell 集成启动器（含 bash<4.4 DEBUG trap） |
| `src/Attoy.Terminal` | 2,128 | 自绘 VT/xterm 核心、输入编码（Kitty 基础/CSI-u/OSC 52 策略）、搜索/选区/配色方案、高亮/输入兼容 |
| `src/Attoy.Import` | 1,697 | 8 类客户端导入器 + OpenSSH config 解析、Excel 主机目录、SSH Config 双向同步（托管区块/备份/去重） |
| `src/Attoy.Infrastructure` | 1,069 | SQLite `config.db`（records/local/meta、WAL、合并、墓碑清理、恢复副本、快照、`OpenShared`、`RestoreRecords`）+ 本地 `session-log.db` |
| `src/Attoy.Security` | 1,055 | AES-256-GCM 保险库、Argon2id 主密码、应用锁、macOS SecItem/Windows DPAPI/Linux secret-tool/文件密钥存储 |
| `src/Attoy.Ai` | 3,334 | AI 服务商模型/Catalog、OpenAI/Anthropic HTTP 客户端（工具调用 + 模型列表 + 多模态附件）、文本/图片附件加载与限额、7 种本机 CLI 适配器（发现/隔离启动/事件解析/进程运行/认证分类/第三方插件探测/OpenCode v1-v2 与外部 MCP 探测）、风险分级器、审批门、上下文脱敏/预算、12 个服务商预设 |
| `src/Attoy.Remote` | 880 | 固定脚本资源采样与有界解码、进程列表/信号/renice 固定命令与有界解析、RemoteStats/RemoteProcess 客户端 |
| `src/Attoy.Sync` | 2,059 | S3-1：`.attoybak` 加密备份/恢复（AES-256-GCM + Argon2id、版本/校验/恢复副本）、记录级同步引擎（14 类范围映射/HLC 合并/冲突重试）、WebDAV/S3/Gist/Gitee/Gitea/GitLab 6 后端、跨进程同步锁与失败分类、Motty 数据只读导入（host/snippet/highlight/known_hosts/schemes） |
| `src/Attoy.Mcp` | 879 | S3-2：MCP JSON-RPC 2.0 会话、loopback-first HTTP 服务（bearer/session/observe 过滤、命名令牌与访问级别、本机主令牌仅回环）、stdio `mcp-serve`、`mcp-bridge`、15 个客户端配置预设 |
| `src/Attoy.Protocols.Local` | 356 | Porta.Pty/ConPTY 本地 Shell、Shell 探测、本地 Bash/Zsh（含老版本 DEBUG trap）与本地 PowerShell 提示符/目录集成钩子 |
| `tests/Attoy.Tests` | 21,088 | 526 个测试（默认 497 通过 + 29 gated/平台跳过；夹具 525 + 1） |

### 1.3 已打通的端到端能力（按主路径）

1. **配置与数据底座**
   - SQLite 记录存储、HLC、墓碑（90 天）、对象递归 diff/数组原子冲突、期望值守卫、合并/未来 stamp 拒收、`Prune`、`Restore` 前 `.before-restore` 副本、`Snapshot`、`DataVersion`、`OpenShared`。
   - 92 项设置的类型/范围/枚举校验、共享/设备语义、并发保护、恢复默认。
   - 已有 Catalog 的记录类型：host、forward、jump-route、proxy-profile、keychain-entry、snippet、workspace-template、highlight、trigger、identity、autofill、ai-provider；`note`/`note-folder`/`known-host` 仅有常量/文件实现，无产品层。
   - **没有同步/备份产品层**：所有记录只在本机 `config.db`。

2. **安全与凭据**
   - 保险库 AES-256-GCM + 随机 256 位数据密钥；Argon2id 主密码包裹/解锁/修改/移除；原子 0600 写入；系统密钥库（macOS SecItem、Windows DPAPI、Linux secret-tool、文件回退）。
   - 应用锁（独立 Argon2id、锁屏遮罩、`Ctrl/Cmd+Shift+L`）、密钥链页（Ed25519 生成/导入/导出/复制/重命名/证书/显示私钥/OTP/部署 `authorized_keys`）、OTP（TOTP/HOTP）+ 连接提示自动填入、身份管理与自动填充规则（提示/正则/范围/优先级/免确认/每会话首次确认）。
   - 主机密钥先于凭据、known_hosts 解析/匹配/写入（通配/否定/哈希/`@revoked`/`@cert-authority` 行保留）、已知主机页搜索/精确删除、`accept-new` 仅自动信任新主机。
   - **缺口**：`@cert-authority` 证书未实际校验；无 retrust/算法选择；无自定义 agent socket/agent 转发；已补登录步骤基础但缺等待/OTP/正则；无 Touch ID/Windows Hello；无隐私掩码/正式安全边界文档。

3. **SSH 连接、跳板、代理与转发**
   - 密码/加密私钥/agent/KBI 多问合并/PPK v2-v3/用户证书自动发现/FIDO2（系统 agent）/Kerberos 标志；连接阶段日志/耗时、取消、超时、保活、自动重连、脱敏诊断导出。
   - 多级 ProxyJump 链（逐跳认证与主机密钥、循环校验）、跳板路由页 CRUD/批量应用、命名 SOCKS5/HTTP CONNECT 代理页、全局默认代理/主机继承/直连、ProxyCommand 子进程桥接；真实 e2esshd 一跳/两跳/代理/ProxyCommand 集成测试。
   - 四类转发（本地/远程/SOCKS5/HTTP CONNECT）规则 CRUD/校验/状态机/真实字节统计/Waiting 随连接自动续启/随 SSH 会话清理；真实四类集成测试。
   - **缺口**：连接共享（多标签/分屏复用底层 SSH）、agent 转发实际通道、X11 通道、login steps 的等待/OTP/正则交互、算法选择器、SetEnv、no_proxy/本地终端代理/系统代理跟随、IPv6/端口冲突策略、转发复制/主机删除保护。

4. **终端与工作区**
   - 自绘 VT：UTF-8 流式、SGR 16/256/真彩与属性、备用屏、可配/无限回滚、宽字符/组合字符、编辑/滚动区、DA1/DSR、括号粘贴、应用光标键、鼠标 X10/SGR/urxvt、焦点上报、DECSCUSR、同步输出延迟、resize 软换行重排、Kitty 键盘基础/CSI-u、OSC 0/2/7/8/52 策略、IME 客户端预编辑/候选光标位置、基础无障碍节点。
   - 交互：拖选/双击选词/跨回滚/宽字符复制、粘贴审查、右键菜单、滚轮回滚/Shift+PageUp/Down、查找高亮/正则/全词/跨行、HTTP/OSC 8/`file://`/`vscode://`/本地与远程路径点击、字号缩放、字体/内边距/行高/光标形状与闪烁/亮色加粗/背景图与透明度/滚动条、11 套配色。
   - 桌面快捷键/多标签/分屏/窗格/广播/重命名/颜色/图标/锁定/关闭其他/右侧/最大标签/悬停切换/双击行为/垂直侧栏/跨窗口移动/会话恢复/bell 限频/Toast/系统通知/后台状态圆点/命令面板/新标签选择器/右键菜单/应用菜单/可自定义快捷键/可配置侧边栏显隐排序。
   - 终端生产力：基于 OSC 133 的命令块捕获与侧栏面板（仅当 shell 发 OSC 133 时生效）、高亮规则（10 条内置 + 自定义正则/颜色/优先级）、输出触发器（基础动作/捕获组/冷却/每会话一次）、快捷命令（变量模板/导入导出）、输出日志（手动开始/停止、轮转）、会话日志（独立 `session-log.db`、可选输入采集）、`.cast` 录制与回放、命令历史（本地 5000 条）+ 内置命令库补全、输入兼容性对话框、密码提示自动填充、广播目标选择、纯本地终端模式。
   - **关键缺口**：SSH 远端 Bash/Zsh Shell 集成（含 bash<4.4 DEBUG trap）与本地 PowerShell 提示符/目录集成已补；PowerShell C/D 命令边界、SSH PowerShell 与真实 Windows 验证未补；工作区模板已落五种真实分屏布局、保存当前布局、拖拽/上移下移排序、临时草稿打开与恢复（缺临时工作区标题/折叠管理）；命令块面板支持折叠/状态/逐块复制（仍缺终端行内底色/折叠）；无内联图片/Sixel、ZMODEM/TRZSZ/XMODEM/YMODEM、连字/光标拖尾/win32-input-mode/字符集转换/完整无障碍；工具栏停靠系统与通用侧边面板未开始；主题编辑器/200+ 配色/自定义界面颜色未开始。

5. **SFTP / SCP 文件工作台**
   - 侧边文件面板（本地/远程、路径/上级/刷新/筛选/隐藏/排序、宽度记忆、自动打开、OSC 7 跟随、重连恢复）；独立双栏窗口（多标签/复制标签重挂载/共享队列/F5 直传/活动传输关闭确认）；前进/后退历史；多选/复制剪切粘贴/拖放/递归目录/冲突策略/新建目录/重命名/删除/权限属主/符号链接安全；传输队列（并发槽/进度/暂停继续/取消重试/原子临时文件/`.attoy-part` 续传 + SHA-256 前缀校验）；下载归档按服务器/日期分组；子目录递归查找；SCP 回退（Auto/Sftp/Scp、近似列表、上传下载、目录递归、无续传显式失败）；基础文本编辑器（编码检测/BOM/换行保留/20MB 限制/保存前哈希冲突/强制覆盖/二进制只读）。
   - **缺口**：完整编辑器长尾（语法着色/行号/当前行高亮/折叠/XML·SQL 等深格式化/diff 合并与实时防抖，以及 15 编码更深自动检测与批量替换预览；Markdown 余行内图片/HTML/脚注/任务列表）、传输中心长尾（活动队列跨重启恢复、压缩包精细进度）、sudo 提权、容器文件、远程文件直接拖出、FTP/ADB 文件面板、反向目录同步/Remembered Directory。新增的新建文件/重命名冲突确认与覆盖（目录拒绝）/强制删除/本地拖出到系统/跨平台文件名校验/本机文件管理器显示/固定下载目录与另存为/传输保留修改时间（本地·SFTP，可关）/属性与文件夹大小/本地与服务器端 tar.gz/zip 压缩解压/面包屑与位置书签（记录化，云同步/备份/旧数据迁移已接）/懒加载目录树与大目录虚拟滚动/错误详情复制/传输历史持久化与失败项定位/历史搜索筛选与重试/历史导出 CSV/JSON 与当前失败项批量重试/编辑器 15 编码与查找替换/行操作/跳转行/自动换行/Tab 缩进与配对输入/Enter 自动缩进与状态栏括号匹配/JSON 格式化/磁盘 diff/外部编辑器/Markdown 分栏预览（表格/图片/滚动同步）/多标签工作区/图片只读预览已可用。

6. **导入、组织与互操作**
   - 8 类客户端导入（OpenSSH config/PuTTY/Xshell/MobaXterm/WinSCP/WindTerm/Electerm/Tabby），自动识别/去重/跳过报告；Excel 主机目录导入导出（无第三方依赖 XLSX）；SSH Config 双向同步（`# --- attoy: begin synced hosts` 托管区块、`.attoy-backup`、原子写、ProxyJump 别名解析、文件值优先、报告）；主机分组/标签筛选/排序/多选/批量移动/批量删除；快捷命令/高亮/触发器导入导出；`attoy://`/`ssh://`/`.xsh`/PuTTY/Xshell/SecureCRT CLI 兼容与注册脚本。
   - **缺口**：9 类客户端来源（SecureCRT/FinalShell/Xterminal/XPipe/UniTerm/mRemoteNG/FileZilla/RDM/Netcatty）、加密导出解锁/密码导入、`.xts` 归档、主机目录含密加密导出、SSH Config 用户自管区块写回/外部变更自动触发/StrictHostKeyChecking accept-new 映射、AI 服务商导入（M-06）、Motty `config.db`/`.mottybak`/known_hosts/`schemes/*.xresources` 导入、更多 URL scheme/Markdown/目录关联。

7. **AI 与远程监控（S2-5 最小闭环）**
   - `Attoy.Ai`：OpenAI 兼容/Anthropic 服务商 CRUD、API Key 入保险库、模型列表查询与刷新、服务商编辑/乐观并发；Ask/Agent 模式（Agent 批准持久化）、当前终端上下文、上下文脱敏（私钥/URL 凭据/Bearer/JWT/常见 token/赋值密码）+ 12000 字符预算、请求取消与 30 分钟超时、Agent 循环最多 8 步、历史保留工具调用。
   - 审批门：Low 自动、Medium/High 仅本次/本次会话始终允许/编辑参数/拒绝、Critical 必须输入确认文字且不可始终允许、非法参数/缺失审批界面拒绝；13 个工具：`terminal_exec`、`terminal_start/poll/stop`、`sftp_list/read/write/delete`、`host_query/host_edit`、`settings_search/settings_set`、`forward_list`；本地 `ai-audit.jsonl`（SHA-256 摘要 + 脱敏预览、2000 条有界）+ 审计查看窗。
   - `Attoy.Remote`：固定 `# motty-stats-v2` 采样脚本 + 有界解码（Linux `/proc`、内存/Swap/磁盘/负载/网络/GPU 可选）、间隔 1/2/5/10/30/60s、120 条历史；监控台页 + 终端右侧监控侧栏（260–560px，跟随活动 SSH 会话）；H-03 远程进程窗口（`ps` 固定命令、500 行/1MiB 有界、搜索/排序/详情、Terminate/Kill/Nice 二次确认、同会话缓存窗口）。
   - **缺口**：AI 7 种本机 CLI 适配器与预置服务商、会话历史持久化/重命名/复制/搜索、@提及多连接、附件与上传授权、联网搜索/网页读取、`note_*`/`desktop_*`/转发与代理写操作/多主机并发、审计 30 天策略与导出；MCP HTTP/stdio/bridge 全部；监控缺本机/Windows/WSL/多主机仪表盘/容器/日志/主机信息/批量与进程详情。

8. **平台集成与发布**
   - 单实例 IPC（Unix socket/Windows NamedPipe）+ 多窗口 + `--reuse-window`/`--new-window`/窗口状态记忆/关闭到托盘/标签移动到新窗口；Avalonia 托盘菜单；三平台全局热键（macOS Carbon/Windows RegisterHotKey/Linux X11）；系统通知；CLI `--dir/--local-shell/--command/--start-page/--version/--help`；`attoy://`/`ssh://` 等深链；三 RID 自包含打包与 macOS app/zip/dmg、Linux tar.gz/deb/AppImage/rpm、Windows zip/签名/Inno 脚本；GitHub Actions 三平台 CI 与 release workflow；GitHub Releases 更新检查。
   - **缺口**：真实 Developer ID/notarytool、Windows 签名与 Inno 实编、Homebrew/Scoop、Velopack 差分/原地升级、系统代理、外部编辑器/文件管理器定位、WSL 完整集成、真机 IME 验证、浏览器版/relay、Avalonia.Headless/视觉基线、性能基准扩展、全量 i18n 与无障碍。

### 1.4 成熟度分级

> 分级：**L4** 日常可用且边界完整；**L3** 主路径可用、有明确缺口；**L2** 基础/适配层可用但未产品化；**L1** 仅占位或极小骨架；**L0** 基本空白。

| 领域 | 成熟度 | 判断 |
| --- | --- | --- |
| 记录存储/HLC/合并/恢复底座 | L3 | 底座完整有测试；同步/备份/产品恢复未建 |
| 保险库/密钥链/OTP/自动填充/应用锁/known_hosts | L3 | 主路径与登录步骤基础可用；CA 验证/agent 转发/登录步骤等待·OTP/生物识别/安全文档缺 |
| SSH 连接/认证/跳板/代理/四类转发 | L3 | 日常 SSH 工作流完整（含登录步骤基础）；共享连接/agent 转发/X11/登录步骤等待·OTP/算法选择缺 |
| 终端核心与交互 | L3 | VT/鼠标/IME/reflow/查找/链接/OSC/Kitty 基础可用；图片/连字/拖尾/win32 模式/完整无障碍缺 |
| 终端生产力与自动化 | L2 | 本地/SSH Bash/Zsh Shell 集成（含老版本 DEBUG trap）、本地 PowerShell 提示符/目录集成、命令块面板/高亮/触发器/日志/历史/补全/录制已起步；PowerShell 命令边界/SSH PowerShell 与动作长尾缺 |
| 多标签/分屏/工作台 | L2 | 标签/分屏/广播/恢复/命令面板/侧栏显隐/快捷键/工作区真实五种布局/保存当前布局/拖拽排序/临时草稿打开可用；工具栏停靠/侧边面板/主题编辑器/临时工作区细粒度管理缺 |
| SFTP/SCP 文件工作台 | L3 | 面板/双栏/队列/续传/权限/SCP 回退/基础编辑器（15 编码/查找替换/行操作/跳转行/自动换行/Tab 缩进/配对输入/Enter 自动缩进/光标行列与括号匹配/JSON 格式化/磁盘 diff/外部编辑器/Markdown 分栏预览（表格/图片/滚动同步）/多标签工作区）/图片只读预览/查找/独立传输中心（速度 ETA/筛选/批量/压缩上传/递归文件夹进度/失败通知/持久化历史/失败定位/搜索筛选/单条与批量失败重试/CSV·JSON 导出）/重命名冲突确认与覆盖/强制删除/本地拖出/名称安全校验/系统文件管理器显示/固定下载目录/另存为/新建文件/传输保留修改时间/属性与递归文件夹大小/服务器端与本地 tar.gz·zip 压缩解压/面包屑与位置书签（记录化同步/备份）/懒加载目录树/大目录虚拟滚动/错误详情可用；编辑器语法高亮/行号/当前行高亮/折叠、队列恢复、sudo/容器/树同步缺 |
| 导入/迁移/互操作 | L2 | 8 类导入 + SSH Config + Excel + 快捷命令/高亮/触发器；其余 9 类与 Motty 数据导入缺 |
| AI 助手 | L2 | 服务商/预置/Ask/Agent/审批/工具/审计/脱敏/取消/会话历史/联网/传输/文本图片附件/@提及多终端/7 种本机 CLI（Ask + Agent 短期 MCP 桥 + 插件探测 + OpenCode v1-v2 与外部 MCP 探测 + 敏感登录终端）可用；笔记/桌面/本地代理工具与 v2 全局插件隔离边界待补 |
| MCP 服务 | L0 | 无实现，仅设置占位 |
| 监控/远程工具 | L1–L2 | H-01 资源监控 + H-03 进程最小闭环；H-02/H-04/H-05/H-06 全缺 |
| 会话日志/录制/命令历史 | L2 | 本地独立审计/`.cast` 录制回放/历史补全可用；筛选/保留/自动日志/补全库更新缺 |
| 备份与云同步 | L3 | `.attoybak` 加密备份/恢复、记录级同步引擎、6 个同步后端（WebDAV/S3/Gist/Gitee/Gitea/GitLab）、设置页 UI、自动同步、跨进程锁/失败分类与 Motty 数据只读导入已落地并有测试；缺 CNB 后端与更多 Motty 记录类型 |
| 笔记 | L0 | 隐藏占位页，仅记录常量 |
| 远程桌面 | L0 | 仅协议枚举，无 VNC/RDP/SPICE 与 spike |
| 其他协议/X11/浏览器集成 | L0 | 仅协议枚举/字段 |
| 平台集成与发布 | L2–L3 | 打包/CI/托盘/热键/通知/深链/更新检查可用；签名公证/安装器/包管理/差分更新/Web 缺 |
| 浏览器版/Relay | L0 | 无 ASP.NET Core relay/前端/Docker 镜像 |

### 1.5 结构性问题与技术债（证据）

| 问题 | 当前证据 | 影响 | 行动 |
| --- | --- | --- | --- |
| 应用层编排集中 | `MainWindowViewModel.cs` 1,658 行（S3-0 已拆主题/Toast partial + SessionLogCoordinator）；`SettingsPageViewModel.cs` 1,615 行（已拆 AI/自动化 partial）；`TerminalWorkspaceViewModel.cs` 758 行；`FileBrowserViewModel.cs` 671 行 | 每加一个域（同步/MCP/桌面/笔记）仍会继续膨胀，测试和合并冲突成本上升 | 继续拆 Session/Navigation/Dialog 协调器与 TerminalWorkspace 子模块；保持 CommandRegistry/DialogService；每域独立项目/服务 |
| 缺少基础设施中间件 | `Attoy.App.csproj` 仅 Avalonia/CommunityToolkit；无 DI/Logging/Http 统一抽象；`AppServices` 手工构造 15+ Catalog | 同步/监控/AI 长任务/桌面会话难以统一生命周期、取消、重试、审计 | 引入轻量组合根/后台任务注册表/事件总线；避免把业务塞回 MainWindow |
| 可观测性仍薄 | `AppLog` 滚动日志 + 崩溃日志 + 诊断包已建；无 UI 隐私掩码检查、诊断包敏感项审核与最近错误中心 | 用户反馈难定位；共享诊断包可能泄漏 | S3-4 完成 D-09 隐私掩码与诊断脱敏确认 |
| 测试形态偏单元 | 526 个方法多数是 VM/Catalog 单测；S3-0 已加 Avalonia.Headless 真实窗口冒烟/截图帧与 MainWindowViewModel 构造基线；性能仍只有 3 个轻量用例；gated 测试默认跳过 | UI 回归/键盘/焦点/布局/无障碍仍缺完整自动化；Windows CI 不跑夹具 | 继续扩 Headless 页面覆盖与视觉基线；扩展性能基线；评估 Windows 夹具 |
| 国际化不完整 | S3-0 已建嵌入式 JSON 资源键（en/zh-CN/zh-TW 键一致，新文案已接入）；存量 UI 仍大量硬编码中文 | 英文/繁体界面仍无法完整交付；新功能需持续接入资源键 | 新/改页面全量资源化；S3-4 做存量 UI 清扫 |
| 占位误导 | 设置页 `backup-sync`/`mcp` 已加「未启用」标识与波次说明；「笔记」隐藏占位页仍在 `_pages` | 已降低误导；仍需在对应波次接真实页 | S3-1/S3-2/S3-5 直接替换真实页面 |
| 数据迁移/备份 | S3-1 已落地 `.attoybak`、同步引擎、6 个同步后端、设置页 UI、自动同步、锁/失败分类与 Motty 数据只读导入；仍缺 CNB 后端与更多 Motty 记录类型 | 用户入口与多后端基础迁移已闭环；CNB 与迁移长尾待补 | S3-1 继续：CNB、Motty 更多记录类型 |
| gated 测试环境不对称 | CI 仅在 macOS/Linux 启 e2esshd；Windows 仅默认套件；S3-0 已修复 HTTP CONNECT/banner 与 RemoteStats 状态发布竞态 | Windows 跨平台 SSH/SFTP/转发回归靠手工 | S3-0 评估 Windows OpenSSH 夹具或明确边界清单 |

### 1.6 外部验证边界

- 真实 Apple Developer ID 签名/公证、真实 Windows 代码签名与 Inno Setup 编译：脚本钩子存在，当前只有 ad-hoc/未签名产物。
- 真实硬件 FIDO2、Kerberos KDC、Windows 中文 IME 人工输入、Linux Secret Service 真实守护进程：代码/单测/CI 模拟覆盖，缺设备/域环境。
- Velopack 差分更新运行时、AppImage/便携版原地升级未验证。
- Motty 的远程桌面/SPICE/Mosh/ET/内置 X11 在真实设备上的边界需在对应 spike 中重新核验；迁移时以 Motty 最新源码与 `docs/remote-desktop.md` 为准。

---

## 2. 与 Motty 0.5.5 的差距分析

### 2.1 117 项总体状态（本轮复核，按域）

| 领域 | 完成 | 部分 | 骨架 | 未开始 | 合计 | 本版判断 |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| A 工作台/窗口/标签/工作区 | 1 | 19 | 0 | 2 | 22 | 标签/分屏/多窗口/命令面板/工作区模板真实布局/保存当前布局/拖拽排序/临时草稿打开/会话恢复/会话日志/录制/历史补全/侧栏显隐/自定义快捷键/纯本地模式可用；工具栏停靠/侧边面板/临时工作区细粒度管理/主题编辑器仍是主要缺口 |
| B 终端模拟与交互 | 0 | 16 | 0 | 2 | 18 | 基础与大量高级能力可用；本地/SSH Bash/Zsh Shell 集成（含 bash<4.4 DEBUG trap）、本地 PowerShell 提示符/目录、高亮/触发器/输出日志/命令块面板/输入兼容/密码提示已落地；PowerShell 命令边界/SSH PowerShell、内联图片、ZMODEM、连字/拖尾、完整无障碍缺位 |
| C 主机与连接协议 | 0 | 10 | 0 | 8 | 18 | SSH 连接/跳板/代理/8 类导入/SSH Config/Excel 可用；其余 9 类导入源、Telnet/串口/ADB/FTP/Mosh/ET/SSH 浏览器/本地代理空白 |
| D 安全与认证 | 0 | 9 | 0 | 0 | 9 | 保险库/密钥链/OTP/自动填充/应用锁/三平台密钥库/accept-new/登录步骤基础可用；CA 证书校验、自定义 agent、agent 转发、登录步骤等待·OTP、生物识别、正式安全文档待补 |
| E 文件管理 | 0 | 10 | 0 | 1 | 11 | SFTP 面板/双栏/队列/续传/权限/子目录查找/下载归档/基础编辑器（15 编码/查找替换/行操作/跳转行/自动换行/Tab 缩进/配对输入/Enter 自动缩进/光标行列与括号匹配/JSON 格式化/磁盘 diff/外部编辑器/Markdown 分栏预览（表格/图片/滚动同步）/多标签工作区）/图片只读预览/SCP 回退/独立传输中心与文件夹传输/传输历史与失败定位/搜索筛选与单条·批量失败重试/CSV·JSON 导出/重命名冲突确认与覆盖/强制删除/本地拖出/名称安全校验/系统文件管理器显示/固定下载目录/另存为/新建文件/传输保留修改时间/属性与递归文件夹大小/本地与服务器端压缩解压/面包屑与位置书签（记录化同步/备份）/目录树/虚拟滚动/错误详情可用；编辑器语法高亮/行号/当前行高亮/折叠、队列恢复、sudo/容器/FTP/ADB 待补 |
| F 转发/代理/X11 | 1 | 3 | 0 | 2 | 6 | 四类转发/跳板路由/代理配置/ProxyCommand 可用；X11、SSH 浏览器、本地代理空白；共享连接/转发复制/MCP 联动待补 |
| G 远程桌面 | 0 | 0 | 0 | 4 | 4 | 完全空白；需先做 RDP 路线 spike，VNC→RDP→SPICE |
| H 监控/仪表盘/远程工具 | 0 | 2 | 0 | 4 | 6 | H-01 资源监控 + H-03 进程最小闭环已落地；多主机仪表盘/容器/日志/主机信息/批量工具空白 |
| I AI 助手/MCP | 0 | 7 | 0 | 0 | 7 | S2 服务商/Ask/Agent/审批门/13 工具/审计；S3-2 首批 MCP 核心/HTTP/stdio/bridge 已落地；CLI 适配器、预置服务商、联网/笔记/桌面工具、应用内 HTTP UI/权限分层待补 |
| J 笔记 | 0 | 0 | 0 | 2 | 2 | 隐藏占位页，仅预留 RecordKinds |
| K 备份与同步 | 0 | 4 | 0 | 0 | 4 | S3-1：`.attoybak` 加密备份/恢复、记录级同步引擎、6 个同步后端、设置页 UI、自动同步、跨进程锁/失败分类与 Motty 数据只读导入已落地；缺 CNB 后端与更多 Motty 记录类型 |
| M 导入导出/集成 | 0 | 6 | 0 | 1 | 7 | 8 类导入/SSH Config/Excel/快捷命令/高亮/触发器导入导出已落地；服务商导入、Motty 数据导入与长尾格式缺 |
| N 平台/浏览器版 | 0 | 2 | 0 | 1 | 3 | 打包/CI/托盘/热键/URL/单实例可用；签名公证/包管理器/差分更新/系统代理/WSL 完整集成/Web relay 待补 |
| **合计** | **2** | **88** | **0** | **27** | **117** | 严格整条口径；S3-0/S3-1 使 K 域转部分，S3-2 首批使 I-05–I-07 转部分 |

### 2.2 能力面差距总览

| 能力面 | Motty 0.5.5 | Attoy 当前 | 差距性质/优先级 |
| --- | --- | --- | --- |
| 迁移与导入 | 17 类客户端来源（含 OpenSSH 独立入口）、SSH Config 双向同步、Excel、快捷命令/高亮/触发器/服务商导入、Motty 数据/备份兼容 | 8 类来源 + OpenSSH/Excel/SSH Config/快捷命令/高亮/触发器；其余 9 类、加密导出解锁、服务商导入、Motty 数据导入缺 | **P0 低风险高价值**：决定存量用户迁移与资产保全 |
| 工作台体验 | 工具栏停靠系统、通用侧边面板/独立窗口、真实工作区网格/主栏布局、垂直聚合标签、主题编辑器、自定义界面色、200+ 配色、完整菜单/对话框/无障碍 | 标签/分屏/命令面板/工作区模板真实五种布局、保存当前布局、拖拽排序与临时草稿打开/垂直会话侧栏/自定义快捷键/侧栏显隐/纯本地模式；无 A-07/A-08，无临时工作区细粒度管理/主题编辑器/完整设置搜索 | **P1 高频**：多会话效率与「自己的方式用」差距大 |
| 终端核心与生产力 | SSH+本地 Bash/Zsh/PowerShell Shell 集成、行内命令块/折叠、内联图片（Kitty/iTerm2/SIXEL）、ZMODEM/TRZSZ/XMODEM/YMODEM、连字/光标拖尾/win32-input-mode、高亮、完整 12 动作触发器、输出日志、自动填充规则、完整无障碍 | 核心 VT + 大量交互；本地/SSH Bash/Zsh Shell 集成（含 bash<4.4 DEBUG trap）与本地 PowerShell 提示符/目录已可用；命令块面板支持折叠/状态/逐块复制但缺终端行内底色/折叠；触发器基础动作；缺 PowerShell C/D 命令边界/SSH PowerShell、图片/ZMODEM/连字/拖尾/win32 模式/完整无障碍 | **P1 核心体验**：主路径深度不足，尤其 PowerShell 命令边界是多个功能的前置 |
| 文件工作台 | 高级编辑器（语法/Markdown/diff/外部编辑器/图片/15 编码）、传输中心（速度/ETA/历史/批量重试/压缩上传）、压缩/解压、sudo 提权、容器文件、FTP/ADB、书签/位置/目录树 | SFTP 面板 + 双栏多标签 + 队列/续传/权限/原子替换/SCP 回退/基础编辑器（15 编码/查找替换/行操作/跳转行/自动换行/Tab 缩进/配对输入/Enter 自动缩进/光标行列与括号匹配/JSON 格式化/磁盘 diff/外部编辑器/Markdown 分栏预览（表格/图片/滚动同步）/多标签工作区）/图片只读预览/子目录查找/下载归档/独立传输中心与文件夹传输/持久化历史/搜索筛选/单条与批量失败重试/CSV·JSON 导出/重命名冲突确认与覆盖/强制删除/本地拖出/名称安全校验/系统文件管理器显示/固定下载目录/另存为/新建文件/传输保留修改时间/属性与递归文件夹大小/服务器端与本地压缩解压（tar.gz/zip）/面包屑与位置书签（记录化同步/备份）/目录树/虚拟滚动与错误详情 | **P1–P2**：高频文件场景差距明显；编辑器语法高亮/行号/当前行高亮/折叠/通用格式化、队列恢复、sudo优先 |
| 安全与身份 | CA 证书校验、retrust、算法选择、自定义 agent socket、agent 转发、login steps 长尾、三平台生物识别、完整隐私/诊断、安全边界文档 | 保险库/密钥链/OTP/自动填充/应用锁/accept-new/隐私清理基础/登录后多步 expect·send 基础；缺 CA 验证/agent 转发/登录步骤等待·OTP/生物识别/安全文档 | **P1–P2**：基础安全保守可用；证书与认证长尾补齐 |
| 服务器监控与远程工具 | H-01–H-06 完整：实时监控/多主机仪表盘/进程/容器/日志/主机信息/批量安全 | H-01 资源监控 + H-03 进程最小闭环；其余空白 | **P1–P2**：已有采样/固定命令安全模式，可复用扩展到 H-02/H-04/H-05/H-06 |
| AI 助手与 MCP | 服务商（OpenAI 兼容/Anthropic/7 种 CLI）、Ask/Agent、审批门、完整工具（终端/多主机/SFTP/主机/笔记/设置/转发/本地代理/联网/桌面）、HTTP MCP + stdio + bridge、访问级别/token/审计 | OpenAI 兼容/Anthropic、Ask/Agent、审批门、13 工具、脱敏/预算/取消/审计查看；无 CLI/预置、联网/笔记/桌面/代理写、无 MCP | **P0 战略差异化**：AI 核心已起步，S3-2 必须补到完整入口与 MCP |
| 备份与同步 | `.mottybak` 加密备份、WebDAV/S3/Gist/Gitee/Gitea/GitLab/CNB 单活、12 类记录范围、HLC/墓碑/恢复、HTTPS/ETag/重定向安全 | S3-1：`.attoybak` 加密备份/恢复、记录级同步引擎（14 类范围映射）、6 个同步后端（WebDAV/S3/Gist/Gitee/Gitea/GitLab）、设置页 UI、自动同步、跨进程锁/失败分类、Motty 数据只读导入；缺 CNB 后端、更多 Motty 记录类型 | **P0 数据安全**：多后端基础闭环已落地，CNB 与迁移长尾待补 |
| 笔记 | 文件夹树/标签/固定/修订/Markdown 编辑预览/主机关联/AI @/MCP/同步 | 空白 | **P1–P2**：依赖同步与编辑器基础；可先最小笔记库再扩 |
| 远程桌面 | VNC（RFB 3.3–3.8）/RDP（TLS/NLA/CredSSP/RDPGFX/H.264/剪贴板/音频/共享文件夹/多显示器/SSH 隧道）/SPICE + 统一桌面框架 | 空白 | **P2 最高技术风险**：先 spike 再承诺；独立于主线并行 |
| 其他协议 | Telnet/串口/ADB/FTP/FTPS/Mosh/ET/SSH 浏览器/本地代理/X11（外置+内置） | 仅枚举/字段 | **P2–P3 长尾**：按协议逐个交付；X11 内置服务端/ET/Web 放后 |
| 平台/浏览器版 | 三平台签名公证/安装器/Homebrew/Scoop/Velopack 原地升级/Web 版 Docker + relay + `/sync` | 自包含打包/CI/更新检查/托盘/热键/通知/深链；无真实签名公证/包管理器/差分更新/Web relay | **P2–P3**：发布闭环与 Web 版放后，不阻塞桌面主线 |

### 2.3 尚未补齐的能力清单（按建设块）

#### 块 1：迁移、导入与互操作（P0，低风险高价值）

- **矩阵项**：C-04、C-05、C-06、M-01、M-02、M-03、M-04、M-05、M-06、M-07。
- **S2 已交付**：OpenSSH/PuTTY/Xshell/MobaXterm/WinSCP/WindTerm/Electerm/Tabby 8 类导入；SSH Config 双向同步（托管区块/备份/原子写/ProxyJump 别名）；Excel 主机目录导入导出；快捷命令/高亮/触发器导入导出；主机分组/标签/筛选/批量移动；`attoy://`/`ssh://`/`.xsh`/CLI 兼容。
- **仍缺**：
  - C-04/M-01 其余 9 类来源（SecureCRT、FinalShell、Xterminal、XPipe、UniTerm、mRemoteNG、FileZilla、RDM、Netcatty）；Xshell `.xts` 归档；WindTerm/Tabby/UniTerm 解锁流程与密码导入；编码歧义/大文件/跳过报告补全；
  - C-05 含密码加密导出与密码列导入模板；
  - C-06 用户自管 Host 区块原地写回、外部变更自动触发（启动/文件变化后窗口激活，不轮询）、`StrictHostKeyChecking accept-new` 映射、无法映射项报告；
  - M-06 AI 服务商导入（magpie/cc-switch）；
  - M-07 `.xresources` 配色导入、SFTP 位置 Profile、URL scheme（telnet/sftp/ftp/rdp/vnc/jms/xftp 等）与 Markdown/目录关联；
  - **Motty 数据导入**：`config.db`/`.mottybak`/known_hosts/`schemes/*.xresources`/AI 数据只读导入或兼容评估（当前完全不支持）。

#### 块 2：工作台与定制（P1 高频）

- **矩阵项**：A-01–A-11、A-13–A-22；重点 A-04、A-06、A-07、A-08、A-15、A-19、A-20、A-21、A-22。
- **已可用**：13 项导航（12 真实 + 1 隐藏笔记）、页面搜索、侧栏显隐/排序、纯本地模式、命令面板（缺拼音/快捷命令/工作区检索）、新标签选择器、多标签/分屏/广播/恢复/跨窗口移动/颜色图标锁定、垂直会话侧栏、工作区模板 CRUD（打开按模板真实分屏布局、保存当前布局、拖拽/上下移动排序、随会话恢复）、快捷命令、会话日志页、可自定义快捷键、Toast 六位置、后台标签状态圆点。
- **仍缺**：
  - **A-07 工具栏与停靠系统**：窗口/终端/SFTP 工具栏图标拖拽到顶部/侧栏/底栏、右键移动/隐藏/自定义/恢复默认、图标尺寸、终端工具栏位置对调、布局持久化；
  - **A-08 侧边工具面板与独立窗口**：主机/文件/AI/监控/笔记/传输中心/会话日志面板开合/换边/调宽/拖出独立窗口、多窗口共享状态、托盘后台保活；
  - **A-06 工作区真实布局**：`Grid/SingleColumn/MainRight/MainBottom/Tabs` 分屏/主栏/底部排布、保存当前为模板/临时工作区、卡片拖拽排序、缺失主机保留提示与明确移除、打开顺序与「先登录命令后工作区命令」；
  - **A-04 垂直标签**：固定展开/自动收起不改变终端宽度、宽度可调、垂直聚合（同连接目标分组，仅显示不合并）；
  - **A-01/A-09/A-10/A-11/A-13/A-14/A-15 残项**：拖拽排序侧栏/侧栏宽度/图标、纯本地模式 AI 入口/一键切换、再次启动默认策略、退出保留/关闭策略、窗口标题随会话、托盘提示版本/会话数、通知点击聚焦、RTT/延迟/状态灯、更多 URL/文件关联、指定启动主机列表/连接复用/会话结束策略/断开保留最后画面；
  - **A-19 设置中心**：AI/MCP/备份分类真实内容（AI 已接服务商管理但缺完整行为/权限子页；MCP 与备份仍为占位）、全量设置搜索索引与定位、单项默认冲突提示、管理面板（编辑器/自定义 Shell/规则）、完整导出日志/版本说明；
  - **A-20 主题**：自定义界面颜色（背景/面板/正文/次要/强调/边框/悬停/按下/标签状态）、主题编辑器（深浅模板/ANSI 16 色/预览/保存/应用/重置）、200+ 配色与 `schemes/*.xresources`、Logo/界面字体/文字大小/圆角/背景透明度/动画/外观跟随终端配色；
  - **A-21/A-22**：完整菜单与键盘助记导航、鼠标模式 Shift+右键、统一颜色/文件选择器、审批/确认/无障碍焦点体系；
  - **A-02/A-03/A-05**：命令面板拼音/快捷命令/工作区检索、同名自动编号/标签滚动条/全量列表/宽度配置、同窗格多标签/窗格工具条/空窗格校验/自动网格。

#### 块 3：终端与 Shell 生产力（P1 核心体验）

- **矩阵项**：B-01、B-03–B-10、B-12–B-18、A-16、A-17、A-18、M-04、M-05、E-10。
- **已可用**：核心 VT/鼠标/IME/reflow/查找/链接/OSC52/Kitty 基础；本地/SSH Bash/Zsh 私有 Shell 集成（OSC 133 + OSC 7，含 bash<4.4 DEBUG trap）与本地 PowerShell 提示符/目录集成；命令块捕获与侧栏面板（折叠/展开/状态/右键复制）；10 条内置 + 自定义高亮；基础触发器（正则/捕获组/冷却/每会话一次/笔/通知/响铃/标题）；输出日志手动开关；会话日志 SQLite；`.cast` 录制回放；命令历史 + 内置命令补全；输入兼容确认；密码提示自动填充 + 身份/规则；广播目标选集；快捷命令变量模板；基础无障碍节点。
- **仍缺**：
  - **B-03 SSH 远端 Shell 集成**（Bash/Zsh/PowerShell/Windows 本地 Shell）：私有 rc/ZDOTDIR/PROMPT_COMMAND 注入、不改用户启动文件、cwd/命令开始结束/提示符/locale/退出码报告、bash<4.4 DEBUG trap 兼容、回退普通 shell、umask 恢复；这是 SSH 端命令块/E-10 反向同步/自动填充提示/状态检测的共同前置；
  - **B-04/E-10**：终端跟随文件栏（本地/WSL 反向同步）、Remembered Directory、空闲提示符严格校验、在终端中打开文件夹、WSL 路径映射补全；
  - **B-15**：行内命令块交替底色/逐块折叠展开/右键复制命令与输出/搜索保持语义；
  - **B-09/B-10/M-04/M-05**：高亮拖拽排序/颜色选择器/内置规则开关/旧格式兼容；触发器完整动作（Highlight/运行本机命令/超链接/Set Badge 等）、按主机范围、延迟/Instant 精确语义、参数入保险库、`.it2triggers` 扩展字段/RE2 差异报告；
  - **B-11**：Kitty/iTerm2/SIXEL 内联图片与内存上限、SIXEL 广告开关/每主机覆盖；
  - **B-16**：ZMODEM/TRZSZ/XMODEM/YMODEM 终端内传输、进度与安全路径；
  - **B-17/B-18/B-01/B-05/B-06**：连字整形、光标拖尾（关/快/平滑）、强制光标样式、滚动条宽度、win32-input-mode、字符集转换、Kitty 扩展、完整 fuzz 语料；完整无障碍角色/状态/高对比/缩放/键盘导航；文件链接右键下载/子目录查找；Shift+点击/三击/粘贴图片/菜单 C/E 键；
  - **B-12/B-13/B-14**：跨标签广播/IME 组合一致；快捷命令多终端目标/全局快捷键/拖拽排序；自动输出日志设置/目录命名/轮转配置 UI/串口日志；
  - **A-16/A-17/A-18**：会话日志筛选/导出/保留期/异常退出恢复/脱敏；`.mottyrec`/拖放打开/大小上限/录制状态提示；内联灰字建议/命令库在线更新/完整命令库/历史分页；
  - **B-08**：密码提示候选键盘 ↑↓ 细节、后台切回提示、认证失败重选、用户名过滤。

#### 块 4：文件管理（P1–P2）

- **矩阵项**：E-01–E-11。
- **已可用**：SFTP 侧边面板、双栏多标签/F5 直传/共享队列/关闭确认、前进后退、多选/复制剪切粘贴/拖放/递归目录/冲突策略/权限属主/符号链接安全、传输队列/暂停继续/重试/原子替换/续传校验、下载归档、子目录查找、SCP 回退、基础文本编辑器、文件面板传输清理。
- **仍缺**：
  - **E-07 完整编辑器**：多标签、语法高亮（自动/手选语言）、行号、括号匹配/当前行、软换行/自动缩进/成对输入/行操作/注释切换/折叠/格式化、查找替换（大小写/整字/正则）、跳转行、远端 diff、Markdown 预览/源码/分栏/滚动同步/图片、15 编码（GBK/Big5/Shift_JIS/EUC-JP/EUC-KR/ISO-8859 等）与 BOM/换行/字节往返校验、外部编辑器（VS Code/Zed/自定义 + 临时目录监控 + 哈希校验）、图片只读（1600 万像素）、保存原子写/保留权限/冲突保留两边；
  - **E-05 传输中心**：独立传输中心/历史/速度/ETA/批量重试/失败通知/后台继续/递归文件夹进度/压缩上传（tar.gz 远端解压）/历史导出 CSV·JSON/历史失败项批量重试/计划上限 10 万项/深度 128；
  - **E-04 文件操作**：新建文件、强制删除语义、框选、拖出系统、sudo 提权浏览/操作（受限实现 + 横幅 + 密码提示）、容器内文件（依赖 H-04）、服务器端压缩/解压（tar.gz/zip）、属性面板/文件夹大小、重命名冲突；
  - **E-03 浏览**：面包屑/路径输入切换、书签/位置 Profile、目录树、大目录虚拟滚动、错误详情；
  - **E-06**：另存为、下载目录/每次询问、保留时间、非法字符/Windows 保留名/重名冲突、完成后文件管理器定位；
  - **E-02/E-01**：子标签锁定/关闭其他/右侧、拖到对侧目录、状态恢复；书签/多会话状态/传输中心入口/完整设置项；
  - **E-08/E-09**：后台独立连接渐进搜索、结果列表独立操作语义；SCP MCP 近似属性标记/压缩下载/旧版 SCP 兼容验证/权限属主提示；
  - **E-10/E-11**：反向目录同步/Remembered Directory/WSL 文件；FTP/ADB 文件面板（依赖 C-12/C-13）。

#### 块 5：安全、认证与诊断（P1–P2）

- **矩阵项**：D-01–D-09、C-18、F-01/F-02/F-04 残项。
- **已可用**：保险库/三平台密钥库/Argon2id 主密码/应用锁/密钥链/OTP/身份与自动填充/known_hosts/accept-new/隐私清理基础/脱敏诊断导出；转发规则 CRUD/状态/流量/Waiting/清理；代理配置测试；跳板路由页。
- **仍缺**：
  - **D-01**：`@cert-authority` 证书实际验证与未知证书指纹确认、retrust UI、主机密钥算法选择器、known_hosts 导入/同步类别、SSH config StrictHostKeyChecking 映射；
  - **D-02**：自定义 agent socket（1Password/Bitwarden/Windows 命名管道）、默认密钥自动发现策略、agent 转发实际通道（默认关）、login steps 等待/OTP/正则扩展（基础多步 expect/send 已补）、认证重试/取消 UX、IdentitiesOnly/agent 匹配密钥；
  - **D-03/D-04/D-05**：校验登录后切换主机认证、SSH agent 设置 UI、私钥编辑替换；保险库条目查看/编辑/复制/分组/搜索/旧格式迁移/便携版仅主密码策略；OTP 主机绑定管理 UI/复制/参数展示；
  - **D-06**：Touch ID/Windows Hello（取消/失败回退主密码）、全窗口锁覆盖；
  - **D-07**：OTP 规则种子 UI、每会话首次确认状态、规则编辑/排序/导入导出；
  - **D-08/D-09**：安全边界文档（主机密钥先验、保险库/系统密钥库/便携模式、AI 审批、MCP 回环/token、桌面证书固定、无遥测）、隐私掩码开关、完整诊断包/最近日志/崩溃转储说明/选择清理与保留策略；
  - **C-18/F-01/F-02/F-04 残项**：连接历史日志/错误分类/系统代理跟随/完整诊断；转发复制/被引用主机删除保护/共享连接/IPv6 边界/端口冲突策略/no_proxy/本地终端代理。

#### 块 6：服务器监控与远程工具（P1–P2）

- **矩阵项**：H-01–H-06。
- **已可用**：H-01 Linux SSH 资源采样/监控台页/终端侧栏（间隔/120 历史/错误状态）；H-03 进程列表/搜索/排序/详情/信号/Nice/窗口内确认。
- **仍缺**：
  - **H-01**：本地/Windows/WSL 监控、主机信息面板、AMD/ARM GPU 探测、sudo 提权采样、面板宽度/位置持久化/默认打开设置、多主机并行采样；
  - **H-02**：多主机监控仪表盘、CPU/内存/网络曲线、采样间隔/保留期/历史存储、自定义面板、批量启停；
  - **H-03**：端口列、容器归属识别、完整命令行/环境变量按需读取、权限/大小限制详情、批量操作、Windows 远程进程、采集时间；
  - **H-04 容器**：Docker/Podman/containerd/CRI-O 探测、列表/分组/生命周期/详情/日志/镜像/卷/网络/exec；
  - **H-05 远程日志跟随与主机信息**：最多 64 路径/glob、64KiB 行、2MiB 缓冲/5000 行；
  - **H-06 批量安全**：多主机并发/取消/部分失败汇总/超时/权限提权/独立工具窗口。

#### 块 7：笔记（P1–P2）

- **矩阵项**：J-01、J-02。
- **仍缺**：笔记库（`note`/`note-folder` 记录落产品）、文件夹树/标签/固定/排序/修订版本与祖先链、Markdown 编辑/预览/格式工具栏/语法高亮/滚动同步/图片、导入导出 Markdown（1 MiB 记录上限）、内联主机标记、笔记关联主机与分组、AI `@` 提及、MCP `note_query`/`note_edit`、同步合并。

#### 块 8：备份与云同步（P0 数据安全）

- **矩阵项**：K-01–K-04。
- **S3-1 已交付**：`Attoy.Sync` 项目；`EnvelopeCodec`（AES-256-GCM + Argon2id + 版本/校验/上限）；`BackupService`（`.attoybak` 导出/读取/预览/导入、原 stamp 恢复、`.before-restore`、可选 known_hosts/schemes、原子写）；`SyncService`（14 类范围映射、HLC 合并、墓碑、冲突重试、加密同步包）；`WebDavSyncBackend`（ETag/If-Match/If-None-Match、HTTPS 降级拒绝、跨主机上传拒绝、下载去凭据）；`MottyDataImporter`（只读读取 Motty `config.db`，映射 host/snippet/highlight，合并 known_hosts、复制 schemes）；`ConfigStore.RestoreRecords`；设置页「备份与同步」真实 UI（导出/导入密码对话框、恢复确认、WebDAV 配置/测试/立即同步、14 类范围勾选、保险库凭据、启动自动同步、Motty 目录导入）；ADR-001/002；13 个 Sync/Motty 测试 + 1 个 ProxyTunnelBridge 回归测试。
- **仍缺**：
  - **K-01**：`.attoybak` 加密备份导出/导入（全部/所选、导出密码、格式版本/epoch 兼容、无密码导出策略、恢复前 `.before-restore` 安全副本、旧备份升级）；
  - **K-02**：7 个后端单活：WebDAV（路径/测试/ETag/AList/OpenList 302 重定向安全、不降级 HTTPS→HTTP）、S3（SigV4/endpoint/region/bucket/key/accessKey/secret vault/pathStyle/条件写）、GitHub Gist、Gitee、Gitea、GitLab 已实现并有契约测试；CNB 后端待补；token/secret 入保险库；
  - **K-03**：记录级同步引擎、12 类同步范围（默认全开）、共享设置白名单（21 项已注册）、本机除外项（标签/窗口/快捷键/字体/密钥路径/云凭据）、启动与变更后自动同步、并发锁、冲突/失败分类与恢复；
  - **K-04**：从远端恢复确认/重载、before-restore、校验、WebDAV 重定向安全、错误提示、备份文件加密与敏感信息边界；
  - **前置决策**：新增 `Attoy.Sync` 项目；同步记录类别映射需覆盖 known_hosts/证书/主机凭据/密钥链/笔记/快捷命令/跳板/转发/工作区模板/设置/OTP；
  - **互操作**：Motty `.mottybak`/`config.db` 只读导入评估（可先支持导入主机/设置/快捷命令/高亮/触发器）。

#### 块 9：AI 助手与 MCP（P0 战略差异化）

- **矩阵项**：I-01–I-07、M-06。
- **已可用**：OpenAI 兼容/Anthropic 服务商 CRUD、API Key 入保险库、模型列表查询/刷新；Ask/Agent、审批门、13 个工具、上下文脱敏/预算、取消/30 分钟超时、Agent 模式持久化、本地审计（摘要/脱敏/2000 条/查看窗）。
- **仍缺**：
  - **I-01**：预置服务商、7 种本机 CLI 适配器（Claude Code/Codex/OpenCode/Pi/Qoder/CodeBuddy/Antigravity：自动查找/指定路径/私有工作目录/禁用原生工具/第三方 MCP/技能/上下文文件/短期认证 MCP 入口/可信登录终端不进入日志、AI 上下文、录制、同步/认证状态提示）、默认模型标记/手动模型编辑、AI 服务商导入；
  - **I-02**：@提及多连接/可见终端勾选、附件文本/图片与上传授权到 SSH 主机、会话历史持久化/重命名/复制/搜索、单条继续、撤销 Agent 批准 UI、更细预算、模式切换批准文案；
  - **I-03**：MCP 全部允许风险确认、持久化允许列表、审批超时 UI 细化；
  - **I-04**：多主机并发执行、SFTP 上传下载本机目录授权、转发/代理写操作、`note_*`（依赖 J-01）、联网搜索/网页读取（桌面原生，首请求授权）、`desktop_screenshot/act`（依赖 G-01）、审计 30 天保留/导出；
  - **I-05**：HTTP MCP 服务（默认关闭、默认 `127.0.0.1`、bearer token、`Mcp-Session-Id` 隔离、端口默认 17890、非回环警告/命名令牌、15 个客户端配置预设、审计 30 天、不暴露给 Web、observe/ask 模式）；
  - **I-06**：HTTP MCP 工具矩阵（`list_sessions`/`list_hosts`/`terminal_open`/`terminal_duplicate`/`terminal_exec`/`terminal_send`/`terminal_start/poll/stop`/SFTP 工具/`host_query`/`host_update`/`settings_*`/`forward_*`/`local_proxy_*`/`note_*`/`rzsz_status` 等按入口与访问级别分层）；
  - **I-07**：stdio 独立服务（`attoy mcp-serve`：无窗口/无端口/随客户端结束/`--data-dir`/`--host` 授权过滤与撤销即时生效/权限级别/`--allow-shell`/不启动 ProxyCommand 与代理命令）与 `attoy mcp-bridge`（stdio↔HTTP）。

#### 块 10：远程桌面（P2，最高技术风险）

- **矩阵项**：G-01–G-04。
- **仍缺**：
  - **G-01** 统一桌面框架：标签页、工具栏/状态栏、缩放/适应/100%、全屏浮动栏、焦点捕获/释放、只读/纯画面、剪贴板/文件接收、RTT、重连、证书固定、SSH 隧道、IME、隐藏标签停止拉流；
  - **G-02 VNC**：RFB 3.3/3.7/3.8、安全类型 None/VNC Auth/RealVNC RA2、Raw/CopyRect/RRE/Hextile/ZRLE、桌面尺寸变化、剪贴板、只读、显示器选择/区域、SSH 隧道；
  - **G-03 RDP**：TLS 1.0–1.3、NLA/CredSSP v2–v6 + NTLMv2/SPNEGO/EPA/MIC、TLS-only/标准安全警告、证书固定/变更、RDPGFX/RemoteFX/ClearCodec/H.264 AVC420/AVC444 系统解码、fast-path/ZGFX/MPPC、RDPEDISP/多显示器、CLIPRDR 文本/图片/文件、rdpsnd 音频/麦克风、RDPDR 共享文件夹、时区/指针/扫描码/Unicode、Alternate shell、`rdp://`、SSH 隧道；
  - **G-04 SPICE**：QEMU 5930/TLS、证书 pin、显示/输入/剪贴板/动态 resize、`spice:` 条目；
  - **前置**：RDP 路线 spike（FreeRDP C ABI 嵌入 vs 移植/自研子集；许可/包体/证书/剪贴板/音频/rdpdr/SSH 隧道/系统 H.264 解码）必须先于承诺；VNC 可先建立桌面框架。

#### 块 11：其他协议、X11 与长尾（P2–P3）

- **矩阵项**：C-10（Telnet）、C-11（串口）、C-12（ADB）、C-13（FTP/FTPS）、C-14（Mosh）、C-15（ET）、C-16（SSH 浏览器）、C-17（本地代理隧道）、E-11（FTP/ADB 文件面板）、F-05（X11）、F-06（C-16+C-17）、B-18（完整无障碍）、N-01（Web/relay）。
- **仍缺**：
  - Telnet：选项协商（回显/抑制 go-ahead/终端类型/窗口大小/二进制）、中英文自动登录提示、明文警告；
  - 串口：枚举/线路参数（5–8 数据位/校验/停止位/流控）/毫秒时间戳/自动日志/X/YMODEM；
  - ADB：adb 路径探测/设备检测/无线连接/`adb shell`/临时脚本注入与清理/近似文件列表与流式上传下载；
  - FTP/FTPS：显式 TLS 默认、不静默降级、隐式/明文警告、被动模式、独立会话、复用文件面板；
  - Mosh：SSH bootstrap/`mosh-server` 密钥与端口/UDP/SSP 预测/locale 探测/不静默回退；
  - ET：`etterminal` IDPASSKEY/etserver TCP/重连保留会话；
  - SSH 浏览器：Chromium 家族探测/临时 profile/SOCKS5 隧道/清理；本地代理：本机 HTTP 代理反向暴露到远端回环/shell 与 Docker 环境变量备份恢复/MCP 控制；
  - X11：外置 X 服务端（XQuartz/VcXsrv/Xorg）通道/假 cookie 校验替换先行；内置 X 服务端（核心/SHAPE/RENDER/XKEYBOARD/EWMH/XIM）成本很高放 S4；
  - 无障碍：完整 Automation 树/角色/状态/高对比/缩放/键盘导航；
  - Web/relay：ASP.NET Core relay + WebSocket/HTTP 会话代理 + 浏览器前端 + Docker 镜像 + `/data` 卷 + 登录/TLS/secure cookie，复用同步 `/sync`。

#### 块 12：平台发布与工程闭环（P2 及跨切面）

- **矩阵项**：N-02、N-03 残项 + 跨切面工程。
- **仍缺**：
  - 真实 Apple 签名/公证、Windows 签名与 Inno Setup 实编、Homebrew cask/Scoop、Velopack 差分/原地升级/便携版说明；
  - Touch ID/Windows Hello、系统代理跟随、外部编辑器集成/文件管理器「打开所在目录」、WSL 完整集成、三平台真机 IME；
  - Avalonia.Headless UI 回归/视觉截图、全量 i18n（en/zh-CN/zh-TW）、性能基准扩展（帧时间/启动/SFTP 吞吐/转发吞吐/内存）、无障碍规范；
  - 架构：拆分 `MainWindowViewModel`/`SettingsPageViewModel`/`TerminalWorkspaceViewModel`；轻量 DI/后台任务/事件总线；新增域独立项目；文档状态维护固化。

### 2.4 117 项状态清单（紧凑视图）

- **完成（2）**：A-12 命令行与外部启动参数；F-03 跳板路由管理与批量。
- **骨架（0）**：无（K-03/K-04 已随 S3-1 首批转部分）。
- **未开始（27）**：A-07、A-08；B-11、B-16；C-10、C-11、C-12、C-13、C-14、C-15、C-16、C-17；E-11；F-05、F-06；G-01、G-02、G-03、G-04；H-02、H-04、H-05、H-06；J-01、J-02；M-06；N-01。
- **部分（88）**：A 域 19 项（除 A-07/A-08/A-12）；B 域 16 项（除 B-11/B-16）；C 域 10 项（C-01–C-09、C-18）；D 域 9 项（D-01–D-09）；E 域 10 项（除 E-11）；F 域 3 项（F-01、F-02、F-04）；H 域 2 项（H-01、H-03）；I 域 7 项（I-01–I-07）；K 域 4 项（K-01–K-04）；M 域 6 项（M-01–M-05、M-07）；N 域 2 项（N-02、N-03）。
- **逐项实现/缺口明细**：见 `docs/attoy-status-and-roadmap-v2.md` 第 2.4 节（117 行）；本版对其中过时表述（如 A-19 快捷键“只读”、能力面总览“无导入器/无 AI”）已修正。

### 2.5 高杠杆缺口排序（建议投入顺序）

| 优先级 | 缺口 | 理由 | 矩阵项 |
| --- | --- | --- | --- |
| **P0-1** | 工程基线/测试/契约 | 后续每个域都会放大 VM、缺少 UI 自动化和格式决策风险；先冻结 `.attoybak`/同步记录映射/MCP 协议/远程桌面 spike 方案 | 跨切面 + K/I/G 决策 |
| **P0-2** | 备份与同步（核心已落地，继续 UI/后端/迁移） | 数据只在本机；S3-1 首批已完成加密备份/同步引擎/WebDAV 核心；先于笔记/多端/多设备协同 | K-01–K-04 + Motty 数据导入 |
| **P0-3** | AI 产品化 + MCP | 已有 Ask/Agent/审批/13 工具/审计，是差异化主轴；补 CLI/预置/联网/剩余工具 + HTTP/stdio MCP 即可形成外部 agent 入口 | I-01–I-07、M-06 |
| **P1-1** | SSH Shell 集成 + 终端生产力 | 单点阻塞 SSH 命令块/状态/目录联动/自动填充；再补行内命令块/ZMODEM/图片/完整触发器 | B-03、B-15、B-16、B-11、B-09/B-10 |
| **P1-2** | 工作台定制 | 日常多会话效率：工具栏停靠、侧边面板、真实工作区布局、垂直聚合、主题/设置完整 | A-06、A-07、A-08、A-04、A-19/A-20 |
| **P1-3** | 文件工作台收尾 | 编辑器/传输中心/压缩解压/sudo/容器/书签是高频场景 | E-03–E-10 |
| **P1-4** | 安全认证收尾 | CA 验证/agent 转发/login steps/生物识别/安全文档/隐私 | D-01–D-09、C-18 |
| **P1-5** | 笔记 + 远程工具 | 依赖同步/编辑器/监控模式；形成 Motty 同等的服务器工作台 | J-01/J-02、H-02/H-04–H-06、I-04 note/desktop |
| **P2-1** | 远程桌面 | 技术风险最大，先 spike；框架→VNC→RDP→SPICE | G-01–G-04 |
| **P2-2** | 协议扩展 | Telnet/串口/ADB/FTP/Mosh/ET/SSH 浏览器/本地代理/X11 外置 | C-10–C-17、E-11、F-05/F-06 |
| **P3** | 平台发布/Web 终验 | 签名公证/包管理/差分更新；Web relay/Docker；内置 X11/SPICE/完整无障碍 | N-01–N-03、F-05 内置、B-18 |

### 2.6 关键依赖与风险

1. **Shell 集成是终端生产力前置**：SSH 端命令块、反向目录同步、状态灯、自动填充提示、AI 终端上下文可靠性都依赖远端 OSC 133/OSC 7；必须先做 SSH 侧 Bash/Zsh/PowerShell 集成，而不是继续在 UI 层堆功能。
2. **同步先于笔记/多端**：笔记 J-02、AI `note_*`、MCP `note_*`、多设备设置都依赖记录级同步与备份恢复流程；K-03 的 12 类范围映射需要与现有 Catalog 对齐。
3. **MCP 依赖 AI 工具抽象与审批边界**：I-04 的工具宿主/风险分级、权限分层、审计、后台任务已具备；需要把 MCP 的 observe/ask/全部允许、令牌/会话隔离、stdio 生命周期和桌面桥接单独评审，避免审批绕过。
4. **远程桌面独立高风险**：RDP 的 NLA/CredSSP/RDPGFX/H.264/剪贴板/音频/rdpdr/多显示器工作量大；FreeRDP 嵌入涉及许可与分发包体，自研子集涉及协议兼容。先用 spike 产出可行性与边界报告，再决定 G-03 的实现路径与排期；VNC 可作为 G-01 的首个后端。
5. **文件编辑器与容器/提权**：完整编辑器工作量大但低风险；sudo/容器文件依赖 H-04 与相对命令解析；应避免在 UI 中引入不安全 shell 拼接，继续沿用固定命令/参数校验模式。
6. **测试与平台不对称**：Windows 无 Unix pty e2esshd，需明确 Windows-only 覆盖与跨平台 SSH 用例的替代夹具；gated 用例需稳定性治理；Avalonia.Headless 需评估 12.x API 与 CI 无显示环境。
7. **数据安全/隐私**：备份文件/同步上传前必须客户端加密；token/API key/导出密码入保险库；诊断包/审计/日志默认脱敏；MCP 默认关闭、默认回环、非回环强警告。

---

## 3. 下阶段路线图（S3/S4）

### 3.1 规划原则

1. **先还债和冻结契约，再放量**：S3-0 完成架构拆分、Headless UI 冒烟、i18n 框架、gated 测试稳定性和关键 ADR（`.attoybak` 格式、同步记录映射、MCP 访问模型、RDP spike 方案）。
2. **先数据安全，再协同功能**：S3-1 备份与同步先行，随后笔记/多端/AI/MCP 才能共享数据底座。
3. **按垂直闭环交付，不交占位页**：每个矩阵项以「用户可用入口 + 真实后端/明确边界 + 自动化测试 + 文档状态」为完成；未实现前隐藏入口或标「未启用」。
4. **先高频体验，再长尾协议**：终端/Shell 集成、工作台、文件、安全收尾优先于 Telnet/串口/ADB/FTP/Mosh/ET/X11。
5. **AI/MCP 不能后置**：AI 已是 S2 交付的核心差异点，S3-2 补齐产品化与 MCP，才能形成与 Motty 对等的差异化。
6. **高风险并行 spike**：RDP 路线从 S3 初就启动 spike 并行评估；MCP/同步/编辑器各自独立项目/模块，不阻塞主线。
7. **每个波次结束更新矩阵与证据**：测试/夹具/打包/文档同步更新；避免 v2 中「状态与能力面描述不一致」的再次发生。

### 3.2 路线图总览

> 排期按 **1 名主力开发 + 0.5 名测试/工程** 估算；S3-6 与 S3-2..S3-5 并行需要第 2 名开发。W1 从下一迭代（2026-12-28 当周）起算，时间仅作计划参考，不是承诺。

| 波次 | 主题 | 建议窗口 | 主要矩阵项 | 出口标志 |
| --- | --- | --- | --- | --- |
| **S3-0** | 工程收口与契约冻结（并行）✅ 已完成首批 | W1–W2（2–3 人周） | 跨切面：架构拆分、Headless UI、i18n 框架、性能基线、gated 稳定性、占位清理；ADR：同步/备份、MCP、RDP spike | 三平台 CI 稳定；Headless 冒烟/视觉基线可用；MainWindow/Settings 不再新增无边界代码；`.attoybak`/同步/MCP 契约定稿；RDP spike 启动 |
| **S3-1** | 备份、同步与数据迁移（进行中：核心已落地） | W2–W5（4–6 人周） | K-01、K-02、K-03、K-04；Motty 数据只读导入；设置页备份/同步真实 UI | `.attoybak` 往返/加密/恢复安全 + WebDAV 同步 + 7 后端框架 + 12 类同步范围；恢复演练与并发/失败测试通过 |
| **S3-2** | AI 产品化与 MCP | W4–W8（5–7 人周） | I-01、I-02、I-03、I-04（剩余）、I-05、I-06、I-07、M-06 | 7 种 CLI 适配器/预置服务商；HTTP MCP + stdio `mcp-serve`/`mcp-bridge` + 工具矩阵/访问级别/令牌/审计；安全评审通过 |
| **S3-3** | 终端生产力与工作台收尾 | W6–W10（5–7 人周） | B-03（SSH）、B-04、B-09、B-10、B-11、B-15、B-16、B-17、B-18 基础、A-04、A-06、A-07、A-08、A-14/A-15 残项 | SSH Shell 集成驱动命令块/目录联动/状态；行内命令块、图片/ZMODEM、完整触发器；真实工作区布局；工具栏停靠与侧边面板 |
| **S3-4** | 文件与安全收尾 | W9–W13（5–7 人周） | E-03–E-10 残项；D-01–D-09 残项；C-07/C-08/C-09/C-18 残项；F-01/F-02/F-04 残项；N-02/N-03 残项 | 完整编辑器/传输中心/压缩解压/sudo/容器/书签；CA/agent 转发/login steps/生物识别/隐私诊断；连接/转发/代理收口；签名/打包闭环（凭据就绪时） |
| **S3-5** | 笔记、仪表盘与远程工具 | W12–W16（5–7 人周） | J-01、J-02、H-01 残项、H-02、H-03 残项、H-04、H-05、H-06、I-04 note/desktop 工具 | 笔记库/编辑器/关联/同步/AI/MCP；多主机仪表盘；容器/日志/主机信息/批量安全工具；H-03 详情补齐 |
| **S3-6** | 远程桌面与协议扩展（并行） | W8–W22（10–16 人周） | T-RDP spike（W8–W10）、G-01–G-04、I-04 desktop 工具、C-10–C-17、E-11、F-05 外置、F-06、C-14/C-15 评估 | RDP spike 结论落地；统一桌面框架 + VNC + RDP 核心通过真实服务器互操作；Telnet/串口/ADB/FTP/SSH 浏览器/本地代理可用；Mosh/ET 有据决策；X11 外置先行 |
| **S4** | 长尾与平台终验 | W20+（持续） | B-18 完整、C-14/C-15 剩余、F-05 内置、G-04 SPICE、M-01 剩余源、A-20 完整主题/200+ 配色、N-01 Web relay、B-09/B-10 终项、签名公证/包管理/Velopack 差分、性能/安全/无障碍终验 | 117 项全部为「完成」或「有据差异」；三平台发布候选回归；Web relay/Docker 镜像交付；文档/矩阵/证据收口 |

### 3.3 各波次详细交付与验收门

#### S3-0 工程收口与契约冻结（W1–W2，并行）

**目标**：为 S3 的同步/MCP/桌面/笔记大功能建立可维护边界和可验证基线。

**交付**
- **架构拆分**：`MainWindowViewModel` 拆出 `SessionCoordinator`（连接/恢复/重连/关闭生命周期）、`NavigationController`（导航/侧栏/命令面板）、`DialogCoordinator`（凭据/主机密钥/KBI/审批/文件选择器）等 partial/服务；`SettingsPageViewModel` 按分类拆子 VM/页面；`TerminalWorkspaceViewModel` 抽 `TabManager`/`BroadcastCoordinator`/`SidePanelState`。保持行为不变、补齐现有测试。
- **基础设施**：轻量组合根/服务注册（可引入 `Microsoft.Extensions.DependencyInjection` 或最小自有容器，不强制大框架）；统一后台任务注册表/取消/审计接口；事件总线或消息协议用于 Session/Forward/Monitor/AI 解耦。
- **测试基线**：Avalonia.Headless 冒烟（启动→导航 12 页→打开命令面板→新建本地标签→设置页搜索）与关键页面截图基线（可先在本地/CI 之一启用）；扩展性能基线（终端大输出帧时间/内存、启动到首窗口、SFTP 吞吐、转发吞吐）；gated 测试失败名记录/重复运行/隔离不稳定用例并修复；CI 保留失败测试注释。
- **i18n**：资源键机制（en/zh-CN/zh-TW），本波次新改页面全量资源化；补全导航/设置分类/已存在页面的外部化清单。
- **占位清理**：设置页「备份与同步」「MCP」改为真实占位策略（隐藏或明确「未启用/将随 S3-1/S3-2 上线」）；笔记页保持隐藏直到 S3-5；任何新入口不得指向 `PlaceholderPageViewModel`。
- **ADR/契约**：
  - ADR-001 `.attoybak` 二进制/JSON 封装、加密（AES-256-GCM + Argon2id）、版本/epoch、迁移策略、恢复副本；
  - ADR-002 同步记录范围映射（现有 Catalog kind → 12 类范围）与本机除外列表；
  - ADR-003 MCP HTTP/stdio 协议、令牌/会话/访问级别/审计/工具矩阵；
  - ADR-004 RDP 路线 spike 评估提纲（FreeRDP ABI/许可 vs 移植子集 vs 其它）。
- **并行 spike**：RDP 路线 spike 设计与最小原型（W1–W2 启动，W8–W10 结论）；WebDAV/S3 最小同步原型（本地测试服务器）。

**验收门**：`dotnet build` 0 警告；默认测试 + 夹具连续运行稳定；Headless 冒烟在 CI 三平台通过；架构拆分后现有测试全绿（S3-0 后 417）；ADR 评审通过；占位页/占位设置不再作为可点击成品暴露。

#### S3-1 备份、同步与数据迁移（W2–W5）

**目标**：让用户数据可备份、可跨设备、可恢复，并能从 Motty 迁移。

**交付**
- **K-01 `.attoybak`**：导出（全部/所选、含/不含凭据、导出密码、进度/取消）、导入（预览/冲突/覆盖策略、版本/epoch 校验、恢复前 `.before-restore` 副本）、加密格式与密码错误提示、原子写与磁盘空间错误处理；导入兼容旧版本规则；测试往返/篡改/错误密码/中断恢复。
- **K-03 同步引擎（新项目 `Attoy.Sync`）**：基于 `ConfigStore` HLC/墓碑/Patch/Merge 的记录级同步；12 类范围（设置/主机/分组标签/快捷命令/高亮/触发器/跳板/转发/代理/工作区模板/笔记规划/AI 服务商等映射按 ADR-002）；本机除外项；本地变更防抖/启动同步/手动立即同步；并发锁、失败分类/重试、冲突报告；不同步会话日志/命令历史/AI 审计/密钥路径。
- **K-02 7 后端**：WebDAV（默认路径、测试连接/建目录、ETag、AList/OpenList 302 重定向安全、禁止 HTTPS→HTTP 降级）、S3（endpoint/region/bucket/key/accessKey/secret vault/pathStyle/兼容路径风格）、GitHub Gist、Gitee、Gitea、GitLab、CNB；同一时间单活；凭据入保险库；网络异常/认证失败/限流/离线恢复提示；后端接口可测试。
- **K-04 恢复与安全**：远端恢复确认/重载、before-restore、内容校验、重定向策略、允许不安全 HTTP 的本机开关与警告、备份加密后上传；不泄露明文到日志/诊断。
- **设置 UI**：设置页「备份与同步」真实分类（云同步/同步内容/备份文件三子页或等价结构）：后端配置、测试连接、同步范围开关、立即同步/自动同步、备份导出/导入、恢复与状态；设置项纳入设置注册表并参与搜索。
- **Motty 数据迁移**：只读导入器评估/实现：`config.db`（host/snippet/highlight/trigger/setting 映射）、`known_hosts`、`schemes/*.xresources`；`.mottybak` 兼容评估或明确不支持理由；导入预览/跳过报告/不修改源文件。
- **测试**：`.attoybak` 往返/密码/损坏/版本；同步合并 HLC/墓碑/冲突/未来 stamp；WebDAV 本地测试服务器（含 302/ETag/并发）；S3 用 minio/本地替身或契约测试；恢复安全回归；Motty 数据 fixture 导入测试。

**验收门**：三设备模拟（三数据目录）同步收敛；备份→清空→导入恢复一致；WebDAV/至少两个其他后端真实连接或契约测试通过；无明文凭据进入日志/诊断/同步明文；设置页不再有占位；矩阵 K-01–K-04 至少全部转「完成」。

#### S3-2 AI 产品化与 MCP（W4–W8）

**目标**：把 AI 从「核心闭环」做到 Motty 对等的产品入口，并交付外部 agent 可通过 MCP 使用 Attoy 的完整通道。

**交付**
- **I-01**：预置服务商目录（含 OpenAI 兼容/Anthropic 预设与可选推荐服务商）；7 种本机 CLI 适配器（Claude Code/Codex/OpenCode/Pi/Qoder/CodeBuddy/Antigravity）：PATH/常见路径自动发现 + 指定路径、私有工作目录、禁用原生工具/第三方 MCP/技能/上下文文件、仅暴露短期认证 MCP 入口、可信登录终端不进入日志/AI 上下文/录制/同步、认证状态提示不拦截；默认模型标记/手动模型管理/刷新；M-06 服务商导入（magpie/cc-switch）。
- **I-02**：@提及多连接/可见终端勾选上下文、附件文本/图片与上传授权、会话历史持久化（独立存储/不污染配置同步）、重命名/复制/搜索/单条继续、Agent 模式批准撤销、上下文预算细化、错误重试。
- **I-03/I-04**：MCP 全部允许风险确认、持久化允许列表（按主机/工具/范围）、审批超时；工具矩阵补充：多主机并发执行、SFTP 上传/下载本机目录授权、转发/代理写操作（依赖 F 残项）、联网搜索/网页读取（原生桌面，首请求授权）、`note_*`（随 J-01 接口先行）、`desktop_*`（随 G-01 接口先行）、审计 30 天保留/导出/清空策略；输出截断/分页/超时/取消统一。
- **I-05 HTTP MCP**：独立 `Attoy.Mcp` 项目或模块；默认关闭、默认 `127.0.0.1`、bearer token、`Mcp-Session-Id` 隔离、端口默认 17890、非回环监听警告 + 命名令牌、observe/ask 模式、15 个客户端配置预设、审计 30 天、不对 Web 暴露、工具调用受审批/访问级别约束。
- **I-06 工具矩阵**：按矩阵实现 HTTP MCP 工具与分层（会话/终端/后台任务/SFTP/主机/设置/转发/本地代理/笔记/rzsz 状态等）；`list_sessions` 与 `list_hosts` 语义分离；主机授权过滤即时生效。
- **I-07 stdio 服务与桥接**：`attoy mcp-serve`（无窗口/无端口/随客户端结束/`--data-dir`/`--host` 授权过滤与撤销即时生效/权限级别/`--allow-shell` 等参数/不启动 ProxyCommand 与代理命令）+ `attoy mcp-bridge`（stdio↔HTTP）；日志/诊断不记录敏感内容。
- **安全评审**：审批绕过测试清单覆盖命令注入/参数编辑/主机修改/设置写入/联网首次授权/MCP 全部允许/令牌隔离/session 越权；与 D-08 安全文档联动。

**验收门**：至少一个真实外部 MCP 客户端（如 Claude Desktop/CLI 或脚本）通过 HTTP 与 stdio 完成 `list_hosts`/`terminal_open`/`terminal_exec`/`terminal_poll`/`terminal_stop`/SFTP 工具/审批拒绝路径；MCP 默认关闭/回环/token 隔离测试通过；CLI 适配器私有目录/不读用户配置/不污染日志测试通过；I-05–I-07 转「完成」，I-01–I-04 按矩阵尽量转「完成」。

#### S3-3 终端生产力与工作台收尾（W6–W10）

**目标**：让终端从「能用」变成「高效日常工作」，补齐工作台定制。

**交付**
- **B-03 SSH Shell 集成**：Bash/Zsh（含 bash<4.4 DEBUG trap 注意事项）/PowerShell 私有 rc/ZDOTDIR/PROMPT_COMMAND 注入，不改用户启动文件；上报 cwd/命令开始结束/提示符/locale/退出码；拒绝/不支持回退普通 shell；umask 恢复；SSH 远端首次连接/每会话开关；与本地集成统一协议。
- **B-04/E-10**：正向/反向目录同步（本地/WSL/SSH）、Remembered Directory、在终端中打开文件夹、空闲提示符严格校验、连接/重连行为、失败提示。
- **B-15**：行内命令块交替底色/逐块折叠展开/右键复制命令与输出/搜索保持语义/备用屏不生成；状态圆点联动。
- **B-09/B-10/M-04/M-05**：高亮规则完整管理（拖拽排序/颜色选择/内置开关/旧格式）；触发器 12 类动作（Send Text/Notify/Alert/Ring Bell/Set Title/Highlight Text/Highlight Line/Hyperlink/Set Badge 等按矩阵）、按主机范围、冷却/延迟/每会话一次、捕获组/参数入保险库、Alert 队列、`.it2triggers` 扩展字段/RE2 兼容差异报告、正则超时保护。
- **B-11**：Kitty/iTerm2/SIXEL 内联图片（解码/内存上限/缩放/清理/广告开关/主机覆盖）。
- **B-16**：ZMODEM/TRZSZ/XMODEM/YMODEM 终端内传输（进度/取消/安全路径/不覆盖已有文件）。
- **B-17/B-18/B-01/B-05/B-06**：连字整形（固定网格）、光标拖尾（关/快/平滑/自定义）、强制光标样式、滚动条宽度、win32-input-mode、字符集转换、Kitty 扩展、fuzz/协议夹具扩展；IME/无障碍角色/状态/高对比/缩放/键盘导航；链接右键下载；选择/粘贴细节。
- **B-12/B-13/B-14/B-08**：跨标签广播/IME 一致；快捷命令多目标/全局快捷键/拖拽排序；自动输出日志设置/命名/轮转 UI；密码提示键盘选择/后台提示/失败重选。
- **A-04/A-06/A-07/A-08**：
  - 垂直标签：固定展开/自动收起不改变终端宽度、宽度可调、垂直聚合（仅显示不合并，默认关）；
  - 工作区真实布局：Grid/SingleColumn/MainRight/MainBottom/Tabs 分屏与主栏/底部排布、保存当前为模板/临时工作区、卡片排序、缺失主机保留与移除确认、工作区命令顺序与单行校验；
  - 工具栏停靠系统：窗口/终端/SFTP 工具栏拖拽到顶部/侧栏/底栏、保存/取消/右键移动隐藏/自定义/恢复默认、图标尺寸、终端工具栏位置对调、布局持久化；
  - 侧边工具面板/独立窗口：主机/文件/AI/监控/笔记/传输中心/会话日志面板开合/换边/调宽/拖出、多窗口共享状态、托盘后台保活。
- **A-14/A-15/A-09 残项**：输出提醒规则化、RTT/延迟/状态灯、系统通知点击聚焦；启动主机列表、连接复用、会话结束策略、断开保留最后画面；纯本地模式 AI 入口/一键切换。
- **A-19 部分**：全量设置搜索索引/定位/默认冲突/管理面板（与 S3-4 协作完成）。

**验收门**：真实 bash/zsh/PowerShell SSH 会话中 Shell 集成报告 cwd/退出码/命令边界且不污染用户 rc；命令块行内/折叠/复制可用；工作区模板打开后布局与保存一致、重启恢复；工具栏停靠/侧边面板可持久化/多窗口共享；内联图片/ZMODEM 有真实/模拟协议测试且不影响吞吐基线；B-03/B-15/B-16/B-11/A-06、A-07、A-08 等按矩阵推进到「完成」。

#### S3-4 文件与安全收尾（W9–W13）

**目标**：把文件工作台和认证安全从「基础保守」做到「完整可信」，并完成平台发布闭环。

**交付**
- **E-07 完整编辑器**：独立窗口多标签；20MB 默认加载/可调；图片只读预览（1600 万像素）；等宽网格/行号/语法着色（自动/手选语言）/括号匹配/当前行/软换行/自动缩进/成对输入/注释切换/行移动复制删除/查找替换/跳转行/折叠/格式化；Markdown 预览/源码/分栏/滚动同步/代码高亮/图片/表格内图片；diff（250ms 防抖/512KiB/20000 行上限）；15 编码检测/保留 BOM 与换行/字节往返校验；保存前后哈希/冲突保留两边/原子写/保留权限；外部编辑器（系统/VS Code/Zed/自定义 + 私有临时目录监控 + 300ms 静默 + 哈希校验）；图片/二进制/超大拒绝提示；连接断开/只读/失效处理。
- **E-05 传输中心**：独立/侧边传输中心、进行中/已结束/历史筛选、速度/ETA/已传字节/百分比/剩余时间、批量重试/移除/清空、失败通知（文件+原因）、后台继续、递归文件夹进度、压缩上传（tar.gz 缺工具自动回退）、历史搜索/状态筛选/定位/单条与批量失败重试、CSV/JSON 当前视图导出、100,000 项/深度 128 限制提示。
- **E-04/E-03/E-06/E-01/E-02/E-08/E-09/E-10**：新建文件/框选/属性/文件夹大小/重命名冲突；sudo 提权浏览/操作（受限实现/横幅/密码提示）；服务器端压缩/解压（tar.gz/zip，缺工具报错不下载不安装）；容器内文件（依赖 H-04 接口，可先在 S3-5 前做 Docker 文件）；面包屑/路径输入/书签/位置 Profile/目录树/大目录虚拟滚动/错误详情；双栏子标签锁定/关闭其他/右侧/拖到对侧/状态恢复；后台独立连接渐进搜索；SCP MCP 近似属性/压缩下载/旧版兼容/权限提示；反向同步/Remembered Directory/WSL 文件。
- **D-01–D-09**：CA 证书验证/未知证书确认/retrust/算法选择；自定义 agent socket/默认密钥自动发现/agent 转发/login steps 等待·OTP/认证重试；密钥链登录验证切换/SSH agent 设置 UI；保险库条目查看/编辑/复制/旧格式迁移/便携版策略；OTP 主机绑定 UI；Touch ID/Windows Hello/全窗口锁；自动填充规则完整 UI/导入导出；安全边界文档 + 隐私掩码/诊断脱敏/崩溃转储说明/选择性清理。
- **C-07/C-08/C-09/C-18 残项**：连接共享（muxsession 等价：多标签/分屏/复制复用底层 SSH，拒绝/源断开回退提示）、SetEnv/算法选择、no_proxy/本地终端代理/系统代理跟随、连接历史日志/错误分类/诊断包；F-01/F-02/F-04 残项：转发复制/主机删除保护/IPv6 边界/端口冲突策略/MCP 联动预留；X11 通道接口随 F-05。
- **N-02/N-03 残项**：真实签名/公证/Windows 签名与 Inno 实编（凭据就绪时）、Homebrew/Scoop 清单、外部编辑器/文件管理器定位、系统代理、WSL 完整文件集成、真机 IME 验证清单；Velopack 差分/原地升级评估（如可行）。

**验收门**：编辑器编码/大文件/冲突/外部编辑器/图片/Markdown/diff 测试；传输中心/压缩解压/权限/中断测试；CA/retrust/agent 转发/login steps/生物识别模拟测试；安全文档与隐私脱敏审查；三平台打包冒烟（签名可用时验证签名/公证）；E-07/E-05、D-01/D-02/D-06/D-08、C-09 等按矩阵推进到「完成」。

#### S3-5 笔记、仪表盘与远程工具（W12–W16）

**目标**：补齐 Motty 的服务器工作台与知识沉淀场景，复用现有同步/监控/工具模式。

**交付**
- **J-01/J-02 笔记**：`note`/`note-folder` 记录产品化；文件夹树/标签/固定/排序/修订版本与祖先链；Markdown 编辑/预览/格式工具栏/语法高亮/滚动同步/图片/导入导出 Markdown（单条 1MiB 上限）；内联主机标记（`{@Host:…@Address:…@User:…@Label:…@}`）；笔记关联主机/分组；AI `@` 提及与 `note_query`/`note_edit`；MCP note 工具；同步合并（随 K-03 范围）；导航恢复「笔记」真实页。
- **H-01/H-03 残项**：本地/Windows/WSL 监控、主机信息、AMD/ARM GPU、sudo 提权采样、面板宽度/位置持久化/默认打开、多主机并行；进程端口、容器归属、完整命令行/环境变量按需读取、批量操作、Windows 远程进程、采集时间。
- **H-02 多主机仪表盘**：多主机卡片/CPU/内存/网络曲线/历史存储/采样间隔/保留期/自定义面板/批量启停。
- **H-04 容器**：Docker/Podman/containerd/CRI-O 探测；列表/分组/生命周期（start/stop/restart/remove）/详情/日志/镜像/卷/网络/exec；容器文件浏览/传输接口供 E-04 使用。
- **H-05 远程日志与主机信息**：日志文件跟随（最多 64 路径/glob、64KiB 行、2MiB 缓冲/5000 行）、主机信息面板（OS/内核/CPU/内存/磁盘/网络/uptime/包管理探测）。
- **H-06 批量安全**：批量工具窗口、多主机并发/取消/超时/部分失败汇总/权限提权/独立工具窗口；固定命令参数校验防注入。
- **I-04 残项**：`note_*` 与 `desktop_*` 接口按 J/G 完成接入；审计保留策略与导出。

**验收门**：笔记 CRUD/文件夹/版本/关联/导入导出/同步/AI/MCP e2e；监控对真实 e2esshd/本地 Linux/macOS 采样；容器 mock/e2e（Docker 可用时）；日志跟随大文件/切换/取消；批量工具部分失败/注入测试；J-01/J-02、H-02、H-04、H-05、H-06 按矩阵推进到「完成」。

#### S3-6 远程桌面与协议扩展（W8–W22，并行）

**目标**：补齐 Motty 最大的技术差异化，并按风险从低到高交付其他协议。

**交付**
- **RDP 路线 spike（先于 G-03 承诺）**：W8–W10 产出报告：FreeRDP C ABI 嵌入 vs 移植子集/自研方案的许可/包体/三平台构建/证书/NLA/CredSSP/RDPGFX/H.264（系统解码器）/剪贴板/音频/rdpdr/SSH 隧道/性能/维护成本对比与推荐；最小 PoC（TLS+NLA+基本位图/输入）验证。
- **G-01 统一桌面框架**：桌面标签页、工具栏/状态栏（远端尺寸/缩放/加密/剪贴板/RTT）、适应/100%/全屏浮动栏、焦点捕获/释放 `Ctrl+Alt+G`/`Ctrl+Alt+Enter`、只读/纯画面、剪贴板/文件接收、证书固定、SSH 隧道、重连、IME；隐藏标签停止拉流。
- **G-02 VNC**：RFB 3.3/3.7/3.8、None/VNC Auth/RealVNC RA2、Raw/CopyRect/RRE/Hextile/ZRLE、桌面尺寸变化、剪贴板、只读、显示器/区域选择、SSH 隧道；真实 VNC 服务互操作（含 docs/vnc-realvnc 类似场景）。
- **G-03 RDP**：按 spike 结论实现矩阵要求（TLS 1.0–1.3、NLA/CredSSP v2–v6 + NTLMv2/SPNEGO/EPA/MIC、证书固定/变更、RDPGFX/RemoteFX/ClearCodec/H.264 AVC420/AVC444 系统解码、fast-path/ZGFX/MPPC、RDPEDISP/多显示器、CLIPRDR、rdpsnd、RDPDR 共享文件夹、键盘/指针/时区/Alternate shell、`rdp://` 参数、SSH 隧道）；真实 Windows/linux xrdp 服务器互操作与边界文档。
- **G-04 SPICE**：QEMU 5930/TLS、证书 pin、显示/输入/剪贴板/动态 resize、`spice:` 条目（放 S4 或本波次尾段，视资源）。
- **I-04 desktop 工具**：`desktop_screenshot`/`desktop_act` 接入 G-01 与审批门。
- **其他协议并行（按低风险优先）**：
  - C-10 Telnet（选项协商/自动登录提示/明文警告/设备控制台 MCP 语义）；
  - C-11 串口（枚举/线路参数/时间戳/自动日志/X-YMODEM）；
  - C-12 ADB（探测/设备/无线/adb shell/临时脚本/清理/近似文件）；
  - C-13 FTP/FTPS（显式 TLS 默认不降级/隐式/明文警告/被动/独立会话）+ E-11 文件面板复用；
  - C-16 SSH 浏览器（Chromium 家族/隔离 profile/SOCKS5 隧道/清理）、C-17 本地代理（反向暴露到远端回环/环境变量恢复/Docker/MCP 控制）；F-06 整合；
  - C-14 Mosh（SSH bootstrap/mosh-server/UDP/SSP/不静默回退）与 C-15 ET（etterminal/etserver/重连保留会话）：先小范围评估与真实服务器验证，再决定是否转「完成」；
  - F-05 X11：外置 X 服务端（XQuartz/VcXsrv/Xorg）通道/假 cookie 校验替换先行；内置 X 服务端接口/实现排 S4。

**验收门**：RDP spike 报告评审通过并选定路线；G-01+VNC 真实服务器互操作；G-03 至少 TLS/NLA/基本图形/输入/剪贴板/SSH 隧道通过与真实 Windows/xrdp 互操作，边界写入文档；Telnet/串口/ADB/FTP/SSH 浏览器/本地代理有真实或夹具测试；Mosh/ET 有明确结论（完成或有据差异）；矩阵 G-01–G-03、C-10–C-13、C-16/C-17、F-06 等按实际推进。

#### S4 长尾与平台终验（W20+，持续）

**目标**：收口长尾，达成「117 项全部完成或有据差异 + 三平台发布候选 + Web 版」终态。

**交付**
- **N-01 Web/relay**：ASP.NET Core relay + WebSocket/HTTP 会话代理 + 浏览器前端 + Docker 镜像（`/data` 卷、登录/TLS/secure cookie、复用同步 `/sync`、Web 端能力边界文档）；评估前端技术栈（Blazor/React/原生 JS）与资源体量；先做 SSH 终端+文件最小闭环，再扩监控/AI/MCP 限制说明。
- **剩余协议**：内置 X 服务端（核心/SHAPE/RENDER/XKEYBOARD/EWMH/XIM）、SPICE 完整矩阵、C-14/C-15 若未完成、M-01 剩余导入源与格式兼容细项。
- **完整外观/无障碍**：主题编辑器/200+ 配色/Logo/字体/圆角/透明度/动画/完整菜单助记；B-18 完整无障碍/高对比/缩放/键盘导航三平台验证。
- **发布与平台**：真实签名/公证、Inno 实编、Homebrew/Scoop、Velopack 差分/原地升级（含便携版策略）、三平台安装/卸载/升级回归；Touch ID/Windows Hello 真机、系统代理真实环境、WSL 全文件集成、三平台 IME 人工验证清单。
- **终验**：性能（启动/终端吞吐/帧时间/内存/SFTP/转发）、安全（威胁模型/审批绕过/MCP 边界/备份加密）、文档（矩阵 117 项 + 状态 + 证据）三线验收；`docs/motty-feature-matrix.md` 与本路线图收口。

### 3.4 并行工程轨（贯穿 S3）

| 工程轨 | 内容 | 门禁/节奏 |
| --- | --- | --- |
| 质量与测试 | Headless UI/视觉基线、gated 测试稳定性、夹具跨平台策略、覆盖率重点（终端/文件/安全/AI/MCP）、回归用例命名与失败注释 | 每个波次出口跑默认+夹具；新功能必须带单测 + VM/集成测试；关键协议/加密/审批做边界/fuzz |
| 架构与文档 | VM 拆分、DI/任务/事件、ADR 维护、矩阵状态与文档同步、README/路线图更新 | 新域独立项目（Sync/Mcp/Desktop 等）；每个 PR 更新矩阵状态与证据；文档不滞后于代码 |
| i18n/无障碍 | 资源键、en/zh-CN/zh-TW 三语、控件 Automation 名称/键盘焦点/高对比 | 新/改 UI 必须资源化并提供 Automation 名称；S3-4 做存量页面清扫 |
| 安全与隐私 | 威胁模型、密钥/令牌/备份加密、MCP/AI 审批、证书固定、诊断/审计脱敏、依赖与许可审查 | 每个凭据/网络/工具入口评审；默认关闭/回环/最小权限；无遥测声明 |
| 发布与平台 | 打包/签名/CI/更新/包管理器、平台特性（Touch ID/Hello/系统代理/WSL/IME） | 每波次产出自包含包并冒烟；发布候选前完成签名/安装/升级回归 |

### 3.5 未来两周（S3-0）立即启动清单

1. 复现并修复 gated 夹具测试的瞬时失败（记录失败用例名/重复 10 次）；CI 输出失败测试注释已有，补日志/重试隔离。
2. 冻结 4 份 ADR：`.attoybak` 加密备份格式、同步记录范围映射、MCP HTTP/stdio 访问模型、RDP 路线 spike 计划。
3. `MainWindowViewModel` 抽 `SessionCoordinator`/`DialogCoordinator`/`NavigationController`；`SettingsPageViewModel` 按分类拆子 VM；先保持测试全绿（S3-0 首批后 417）。
4. 加 Avalonia.Headless 冒烟测试（启动/导航/命令面板/本地标签/设置搜索）+ 1 个视觉截图基线；扩 2 条性能基线（启动时间/SFTP 小文件吞吐）。
5. 清理占位：设置「备份与同步」「MCP」改为未启用说明/隐藏；确认「笔记」隐藏；新增 UI 入口不得指向 `PlaceholderPageViewModel`。
6. 建立 i18n 资源键框架，把 S3-0/S3-1 新页面和现有导航/设置标题接入 en/zh-CN/zh-TW。
7. 启动 RDP spike（FreeRDP/自研对比）与 WebDAV/S3 同步 PoC；并行不阻塞主线。
8. 更新 `docs/motty-feature-matrix.md` 与 `docs/attoy-status-and-roadmap-v2.md` 之间的状态引用，明确以 v3 为最新路线图。

### 3.6 工作量与排期假设

| 波次 | 相对人周（1 主力 + 0.5 测试/工程） | 说明 |
| --- | ---: | --- |
| S3-0 | 2–3 | 架构拆分 + Headless + i18n + ADR + spike 启动，不开新功能 |
| S3-1 | 4–6 | `.attoybak` + 同步引擎 + 7 后端 + 设置 UI + Motty 导入；后端用契约测试压缩 |
| S3-2 | 5–7 | CLI 7 适配器 + MCP HTTP/stdio + 工具矩阵 + 安全评审；与 S3-1 尾部可重叠 |
| S3-3 | 5–7 | SSH Shell 集成 + 命令块/图片/ZMODEM/触发器 + 工作区/停靠/侧边面板；工作量大，需按子批交付 |
| S3-4 | 5–7 | 完整编辑器 + 传输中心 + 文件/安全残项 + 平台发布 |
| S3-5 | 5–7 | 笔记 + 监控仪表盘 + 容器/日志/批量工具 |
| S3-6 | 10–16 | RDP spike + 桌面框架/VNC/RDP + 协议扩展；需第 2 开发并行 |
| S4 | 持续 | Web/relay、SPICE/内置 X11、平台终验与长尾 |

> 说明：以上为相对估算，包含测试/文档但不含外部签名/公证等待时间；每波次可按实际代码复核结果裁剪/并行。若只有 1 名开发，S3-6 应顺延并与 S3-3–S3-5 串行，整体日历拉长约 2 倍。

### 3.7 验收口径与文档维护

- **完成判定（DoD）**：矩阵条目的用户入口可见且真实可用；无占位页/假按钮；后端/命令安全（固定命令/参数校验/超时/取消/权限）；单测 + VM 测试 + 必要 gated 集成；不泄露秘密到日志/诊断/审计；包含 en/zh-CN/zh-TW 资源键与无障碍名称；性能不退化；文档（矩阵状态/路线图/证据）同步更新。
- **状态维护**：每个波次结束更新本文件第 2.1/2.4 节计数与 `docs/motty-feature-matrix.md` 的实现备注；新增/改变能力边界写入矩阵；`docs/attoy-status-and-roadmap-v2.md` 第 2.4 节保留历史逐项证据，如需更新以新日期/版本另记，不静默改写历史。
- **测试门**：`dotnet build Attoy.slnx` 0 警告；默认测试 + e2esshd 夹具（macOS/Linux）全绿；Python/Go 夹具与包脚本回归；PR/CI 失败必须带测试名与日志；不稳定用例单独跟踪修复。
- **文档门**：每次交付的 PR/提交说明包含矩阵 ID、测试命令、限制/边界；README/路线图/打包说明不过期；未实现功能不得在主导航或设置页显示为可用。

### 3.8 待决策/风险清单

| 决策/风险 | 选项 | 建议 | 截止 |
| --- | --- | --- | --- |
| `.attoybak` 格式与加密细节 | 自定义二进制/JSON+COSE/zip 容器；AES-GCM+Argon2id；epoch 策略 | 采用显式版本 + 头/AAD + 加密后整体认证；先做往返/迁移/恢复副本；不兼容旧格式时明确报错 | S3-0 ADR-001 |
| 同步并发/后端抽象 | 文件快照式 vs 记录级增量；ETag/重定向细节 | 复用 HLC/墓碑做记录级合并，后端只做 blob/文档条件写；WebDAV ETag + 重定向策略按 Motty 边界 | S3-0 ADR-002 |
| MCP 访问模型 | observe/ask/全部允许；token/命名令牌；stdio 权限 | 默认关闭+回环+bearer；全部允许必须红字确认且不持久化到默认；stdio 授权按主机过滤、撤销即时生效 | S3-0 ADR-003 |
| RDP 实现路径 | FreeRDP 嵌入/自研子集/仅 VNC 先 | spike 按许可/包体/三平台/NLA/RDPGFX/H.264/剪贴板/音频/维护成本量化；不在没有结论前把 G-03 排进硬承诺 | W10 |
| 容器/协议范围 | 全量 vs 按需 | H-04 先 Docker/Podman（覆盖主流），containerd/CRI-O 视 Linux 需求；Mosh/ET 先评估真实环境再投入 | S3-5/S3-6 |
| i18n 工作量 | 全量资源化 vs 仅新增页面 | 先资源键框架 + 新页面全量，S3-4 存量清扫；避免英文半成品交付 | S3-0 起 |
| 测试/签名外部依赖 | 真实证书/硬件 | CI 用模拟/自签；发布前单独用 secrets/真机验收，不阻塞开发主线 | 发布前 |

---

## 4. 附录

### 4.1 复核命令与结果（2026-12-27）

```sh
export PATH="$HOME/.dotnet:$PATH"
dotnet build Attoy.slnx --nologo
# -> 0 警告 0 错误

dotnet test Attoy.slnx --no-build --nologo
# -> 已通过：失败 0，通过 497，已跳过 29，总计 526

scripts/ssh-fixture.sh start
set -a; source artifacts/ssh-fixture.env; set +a
dotnet test Attoy.slnx --no-build --nologo
# -> 失败 0，通过 525，已跳过 1（Windows DPAPI），总计 526（连续 3 次）
scripts/ssh-fixture.sh stop
```

- 源码/测试行数：`find src tests -path '*/bin' -prune -o -path '*/obj' -prune -o \( -name '*.cs' -o -name '*.axaml' \) -print | xargs wc -l`（src 57,495 + tests 21,088 = 78,583）。
- 测试方法数：`grep -rhoE '\[TestMethod\]' tests --include='*.cs' | wc -l`（526）。
- 设置计数：`src/Attoy.Core/Settings/SettingModels.cs` 中 92 个 `Key = "..."`（22 Shared + 70 Device）。
- 页面：`MainWindowViewModel.cs` 13 项 `NavItems`，其中 notes 为 `IsFeatureHidden = true, IsVisibleInNav = false`。

### 4.2 源码锚点

| 领域 | Attoy 锚点 |
| --- | --- |
| 入口/服务组装 | `src/Attoy.App/Program.cs`、`Services/AppServices.cs`、`Services/AppLog.cs`、`Services/DiagnosticsService.cs` |
| 主窗口/导航/命令 | `ViewModels/MainWindowViewModel.cs`、`MainWindowViewModel.Palette.cs`、`Services/CommandRegistry.cs`、`Views/MainWindow.axaml` |
| 设置/外观 | `ViewModels/SettingsPageViewModel.cs`、`Core/Settings/SettingModels.cs`、`Core/Settings/SettingsService.cs`、`Services/Localization.cs` |
| 终端 | `src/Attoy.Terminal/TerminalEmulator.cs`、`TerminalHighlight.cs`、`InputCompatibility.cs`、`ViewModels/TerminalSessionViewModel.cs`、`Views/TerminalPageView.axaml.cs`、`Controls/TerminalControl.cs` |
| 工作台/标签/工作区 | `ViewModels/TerminalWorkspaceViewModel.cs`、`Core/Workspaces/WorkspaceModels.cs`、`ViewModels/WorkspacesPageViewModel.cs`、`ViewModels/SnippetsPageViewModel.cs` |
| SSH/SFTP/转发 | `src/Attoy.Protocols.Ssh/TmdsSshSession.cs`、`ScpClient.cs`、`KnownHostsStore.cs`、`Protocols.Local/ShellIntegration.cs`、`Protocols.Local/LocalPty.cs`、`Services/FileBackends.cs`、`Services/ForwardManager.cs` |
| 文件 | `ViewModels/FilePanelViewModel.cs`、`FileBrowserViewModel.cs`、`FileDualPaneViewModel.cs`、`FileEditorViewModel.cs`、`Services/TextFileCodec.cs`、`Services/FileSearchService.cs` |
| 安全 | `src/Attoy.Security/VaultStore.cs`、`AppLockService.cs`、`PlatformKeyStore.cs`、`Core/Identities/IdentityModels.cs`、`Core/Security/Otp.cs` |
| 导入/同步 | `src/Attoy.Import/HostImportService.cs`、`LegacyClientImporters.cs`、`OpenSshConfigParser.cs`、`SshConfigSyncService.cs`、`ExcelHostDirectory.cs` |
| AI/MCP | `src/Attoy.Ai/AiModels.cs`、`AiProviderClient.cs`、`AiRiskClassifier.cs`、`AiApproval.cs`、`AiContextSanitizer.cs`、`App/Services/AiTools.cs`、`AiExtendedTools.cs`、`AiAgentRunner.cs`、`AiAuditLog.cs`、`AiAssistantViewModel.cs` |
| 监控/进程 | `src/Attoy.Remote/RemoteStatsCommand.cs`、`RemoteStatsDecoder.cs`、`RemoteProcesses.cs`、`App/ViewModels/RemoteStatsViewModel.cs`、`RemoteProcessesViewModel.cs` |
| 测试/夹具 | `tests/Attoy.Tests/**`、`tools/e2esshd/**`、`scripts/ssh-fixture.sh`、`.github/workflows/ci.yml` |

### 4.3 相对 v2.0 的修正

1. **修正过时能力面描述**：v2.0 的 2.2 节仍有「无导入器/无 AI/无监控」等阶段 1 前文字；本版以 `f40af6f` 源码复核后重写。
2. **修正 A-19 与 A-21 矛盾**：v2.0 逐项表 A-19 仍写「快捷键只读」，但 A-21 已落地 `CommandShortcutStore` 自定义快捷键；本版统一为已实现、缺口为菜单/助记/设置搜索完整性。
3. **修正统计与基线**：v2.0 基线标注 `d705851` 但包含 S2-5 内容；本版基线明确为 `f40af6f`，行数/设置/测试/导航以当前代码复核。
4. **明确「部分」里的真实边界**：如 Shell 集成覆盖本地/SSH Bash/Zsh（含老版本 DEBUG trap）与本地 PowerShell 提示符/目录（缺 PowerShell C/D 与 SSH PowerShell）、工作区模板已落五种分屏布局、保存当前布局、拖拽排序与临时草稿打开但缺临时工作区标题/关闭折叠等管理、命令块面板支持折叠/复制但缺终端行内底色/折叠、监控仅 Linux SSH 资源/进程，避免把主路径可用误读为整项完成。
5. **路线图推进**：v2 的 S2-0..S2-5 已成历史；本版给出 S3-0..S3-6 + S4，补齐每波矩阵 ID、交付、验收门、工程轨、依赖/风险与两周启动清单。

---

## 5. 执行记录（2026-12-25，S3-0 完成首批 + S3-1 核心）

### S3-0 工程收口与契约冻结 ✅ 首批完成

- **契约冻结**：新增 `docs/adr/`：ADR-001 `.attoybak` 加密备份格式、ADR-002 同步记录范围与本机除外项、ADR-003 MCP HTTP/stdio 访问模型、ADR-004 RDP 路线 spike 计划。
- **架构拆分**：`MainWindowViewModel` 拆出 `MainWindowViewModel.Theme.cs`（主题/语言/Toast）与 `SessionLogCoordinator`（会话日志/命令历史/输入审计映射，独立可测）；`SettingsPageViewModel` 拆出 `SettingsPageViewModel.Ai.cs` 与 `.Automation.cs`；主 VM 行数 1,861→1,658、Settings 2,131→1,615。
- **Headless UI 基线**：测试项目引入 `Avalonia.Headless 12.2.2`；新增 `HeadlessUiSmokeTests`（真实 `MainWindow` 渲染、导航到设置、打开/关闭命令面板、`CaptureRenderedFrame` 非空且尺寸有效）。
- **i18n 框架**：`Localization` 改为加载嵌入式 JSON 资源（`Resources/Localization/{en,zh-CN,zh-TW}.json`），新增键一致性测试；S3-0 新文案（占位说明/通用操作）已接入三语言。
- **占位清理**：设置页「备份与同步」「MCP」分类增加 `IsUnavailable` 标识与「未启用」徽标，说明文字明确 S3-1/S3-2 波次；不再伪装可用。
- **性能基线**：新增 `MainWindowViewModel` 构造耗时基线（<10s 保守阈值，实测约 129ms）；`docs/performance-baseline.md` 更新。
- **gated 稳定性修复（真实缺陷）**：
  - `ProxyTunnelBridge` HTTP CONNECT 解析会丢弃与响应合并在同一 TCP 读取中的 SSH banner，导致并行/负载下 `Line delimited by '\r\n' exceeds 255`；已保留 leftover 并先转发给客户端，新增 `ProxyTunnelBridgeTests` 回归。
  - `RemoteStatsViewModel` 先发布 History/Error 再更新状态字段，导致测试/观察者看到半更新状态；已调整发布顺序，修复 `ViewModel_starts_stops_formats_metrics_and_history` 与 `ViewModel_handles_missing_target_errors_and_target_switch` 竞态。
  - 修复后全量夹具连续 8 次 + 最终 3 次均 416 通过 + 1 跳过。

### S3-1 备份、同步与数据迁移 🚧 核心首批

- **新增 `src/Attoy.Sync`**（加入 `Attoy.slnx`、App/Tests 引用）：
  - `EnvelopeCodec`：AES-256-GCM + Argon2id（参数范围校验、AAD、版本、64MiB 上限、错误密码/篡改拒绝）。
  - `BackupService`：`.attoybak` 导出/读取/预览/导入；保留原 HLC stamp（`ConfigStore.RestoreRecords`）；恢复前 `.before-restore`；可选 `local`/`known_hosts`/`schemes/*.xresources`；原子写与 0600；密码/版本/载荷校验。
  - `SyncService`：14 类范围映射（含 Notes 预留）、本机除外项（device-setting/unknown 等）、HLC 合并、墓碑传播、加密同步包、ETag 冲突重试一次。
  - `WebDavSyncBackend`：GET/PUT、ETag/If-Match/If-None-Match、401/403/404/412 处理、HTTPS→HTTP 降级拒绝、跨主机上传拒绝、下载跨主机去 Authorization、显式允许不安全 HTTP。
- **测试**：新增 `tests/Attoy.Tests/Sync/BackupAndSyncTests.cs`（10 项：备份加密/往返/墓碑/错误密码/篡改/版本/本机与文件；两库同步收敛/范围过滤/冲突重试；WebDAV ETag/重定向/HTTP 开关）。
- **S3-1 后续批次（本轮继续）**：
  - 设置页「备份与同步」真实 UI：导出/导入 `.attoybak`（文件选择器 + `BackupPasswordDialog` + 恢复确认）、WebDAV 配置/测试连接/立即同步、14 类同步范围勾选、WebDAV 密码与同步加密密码写入保险库、启动自动同步（保险库已解锁时）、导入后刷新主机/快捷命令/工作区/密钥链/设置页面。
  - 自动同步变更触发：`ConfigStore.Changed` 在本地 Commit/Restore/RestoreRecords 后触发（Merge 不触发避免同步回环）；`MainWindowViewModel` 在 `sync_auto` 且保险库解锁时 5 秒防抖后静默同步。
  - `MottyDataImporter`：只读打开 Motty `config.db`（不修改源文件、不读取 Motty 保险库），映射 host/snippet/highlight，合并 `known_hosts`、复制 `schemes/*.xresources`；设置页「从 Motty 导入…」目录选择器；预览/跳过/警告报告。
  - 新增 5 个设置页/导入/变更通知测试（备份往返、同步配置校验与保险库、Motty 预览/导入/重复跳过/缺失目录、ConfigStore Changed 语义）。
- **S3-1 第二批（本轮继续）**：
  - 新增 S3 后端：AWS SigV4（通过官方文档示例向量）、path-style/virtual-host、ETag/If-Match/If-None-Match、HTTPS 默认/显式 HTTP、禁止自动重定向；S3 设置页字段（Endpoint/Region/Bucket/Key/AccessKey/Secret/PathStyle/不安全的 HTTP）。
  - 新增 GitHub Gist / Gitee 代码片段后端：GET/PATCH（Gitee 用 access_token 查询参数、GitHub Bearer）、内容 SHA-256 tag、基于当前 tag 的冲突检测、基础 401/403/404 处理。
  - 新增 Gitea / GitLab 仓库文件后端：contents API GET/POST/PUT、Gitea `token` / GitLab `Bearer` 鉴权、base64 内容、`sha`/`last_commit_id` 条件更新、缺失文件自动创建、冲突映射。
  - 设置页同步后端扩展到 WebDAV/S3/GitHub Gist/Gitee/Gitea/GitLab（CNB 待补），按后端动态显示字段，凭据入保险库；`TestSyncCommand` / `SyncNowCommand` 支持全部已实现后端。
  - 新增 6 个后端契约测试（S3 SigV4、S3 条件写/重定向、Gist/Gitee、Gitea/GitLab、仓库创建/冲突）+ 设置项总数 85。
- **S3-1 第三批（本轮继续）**：
  - 新增 `SyncLock` 跨进程/跨窗口独占锁（数据目录 `sync.lock`，`FileShare.None`，进程退出自动释放）；`SyncNowAsync` 获取锁，忙时返回分类明确的提示。
  - 新增 `SyncFailureClassifier`（Network/Auth/Conflict/Format/RateLimit/Busy）与中文描述，测试连接/同步失败状态按类别标注。
  - 新增三设备同步收敛测试（含新增/删除墓碑传播、跨设备记录合并）；新增锁互斥与失败分类测试。
- **仍待 S3-1 后续**：CNB 后端（git smart HTTP 提交）、真实服务多设备验收（本地 fake/契约测试已覆盖）、Motty 触发器/转发/设置/笔记等更多记录类型与 `.mottybak` 兼容评估。

### S3-2 AI 产品化与 MCP 🚧 首批（MCP 核心）

- 新增 `src/Attoy.Mcp` 项目（加入 `Attoy.slnx`、App/Tests 引用）：
  - `McpProtocolSession`：JSON-RPC 2.0 / MCP initialize、notifications/initialized、ping、tools/list、tools/call；协议版本协商（2024-11-05/2025-03-26/2025-06-18）；observe 模式只暴露/调用 Low 风险工具；解析错误/未知方法/未初始化/未知工具/非法参数返回标准错误码；审计回调。
  - `McpHttpServer`：基于 `TcpListener` 的 loopback-first Streamable HTTP 服务（默认 127.0.0.1:17890，`POST /mcp`），bearer 常量时间校验、`Mcp-Session-Id` 隔离/撤销、非回环需显式 `AllowRemote` 且 token ≥16 字符、请求体 4MiB 上限、OPTIONS/401/404/413/202/200 处理，不记录请求体与 Authorization。
  - `McpStdioServer`：行分隔 JSON-RPC stdio 服务；`HttpMcpBridge`：stdio→HTTP 桥接。
  - **App 集成**：`McpToolHandlerAdapter` 将现有 `AiToolCatalog`/`AiToolHost`/`AiApprovalGate`/`AiAuditLog` 适配为 MCP handler（observe 拒绝非 Low、Ask 无审批提示拒绝、All 允许 Medium/High、Critical 仍需审批、`--allow-shell` 仅允许 terminal_*）；`McpAuditLogSink` 写本地 `ai-audit.jsonl`；`AppServices.OpenDirectory` 支持显式数据目录；CLI `attoy mcp-serve [--data-dir] [--access observe|ask|all] [--allow-shell]` 与 `attoy mcp-bridge [--url] [--token]`；`--help` 补充说明。
- 测试：新增 6 个 MCP 测试（协议/stdio/HTTP 鉴权与会话隔离/配置校验/工具适配策略）。
- **S3-2 第二批（本轮继续，应用内 HTTP MCP UI/运行时）**：
  - 新增 5 项 MCP 设备设置（`mcp_enabled` 默认关、`mcp_host` 默认 127.0.0.1、`mcp_port` 默认 17890、`mcp_access` observe/ask/all、`mcp_allow_remote` 默认关；设置总数 90），令牌存保险库 `mcp:token`。
  - 设置页「MCP」真实 UI：启用开关、监听地址/端口、访问级别、Bearer 令牌（写入保险库）、允许非回环（≥16 字符令牌约束）、保存并应用、运行状态/地址显示；移除「未启用」占位标识。
  - `McpServerHost`：主窗口持有唯一应用内 HTTP MCP 实例（仅 `ownsSessionState` 窗口启动），按设置启停，工具宿主绑定当前活动 SSH 会话，审计写 `ai-audit.jsonl`；`UiThreadApprovalPrompt` 把 `ask`/Critical 审批弹窗从后台线程调度到 UI 线程。
  - `AiToolCatalog.CreateDefault()` 统一 AI 助手 / HTTP MCP / `mcp-serve` 的工具集构造；`ApplyMcpSettings` 在窗口 Attach 与设置变更时重建服务；退出时释放。
  - 新增 2 个测试（MCP 设置保存/校验/保险库/事件、McpServerHost 启停与 HTTP 工具列表）。
- **S3-2 第三批（本轮继续，AI 预设/MCP 客户端预设/审计保留）**：
  - `AiProviderPresets`：12 个服务商预设（Claude/OpenAI/Gemini/DeepSeek/Kimi/Qwen/Zhipu/MiniMax/OpenCode/Ollama/Infistar 等），设置页 AI 分类新增预设下拉与「应用预设」，自动填入名称/类型/Endpoint/默认模型。
  - `McpClientPresets`：15 个客户端配置预设（Claude Code/Cursor/CodeBuddy/ZCode/TRAE/VS Code/Windsurf/Codex/DeepSeek Harness/OpenCode/Cherry Studio/Qoder/WorkBuddy/Pi/Antigravity），按客户端生成 JSON/TOML/YAML/CLI 配置；设置页 MCP 分类新增预设下拉与只读配置预览（令牌不回显，未输入时用 `<MCP_TOKEN>` 占位）。
  - `AiAuditLog`：30 天保留期（与 2000 条上限共同裁剪）、`Prune`、`ExportToFile`（导出脱敏 JSONL）；`AiAuditWindow` 新增导出按钮并使用系统保存对话框。
  - 新增 3 个测试（预设校验与 15 个 MCP 客户端渲染、审计 30 天保留/导出、MCP 预设配置随端点/令牌更新）。
- **S3-2 第四批（本轮继续，AI 会话历史持久化）**：
  - 新增 `AiConversationStore`（本地 `ai-conversations.json`、原子写、最多 100 条、仅本机不同步/不备份）。
  - `AiAssistantViewModel` 支持会话列表、自动以首条用户消息命名、切换加载、勾选/保存标题、复制会话、删除会话、新建对话；Ask/Agent 历史与工具消息分别持久化并在加载时恢复；Agent 模式加载要求已批准（未批准时回退 Ask）。
  - `AiAssistantWindow` 顶部新增会话下拉、标题编辑、新建/保存标题/复制/删除按钮；`MainWindowViewModel` 注入 `AiConversationStore`。
  - 新增 2 个测试（存储排序/更新/裁剪/删除；VM 发送后持久化/重命名/复制/删除）。
- **S3-2 第五批（本轮继续，联网搜索/网页读取）**：
  - 新增 `AiWebService`：Bing RSS 搜索（1–10 条、结果清洗）、公共 HTTPS 网页读取（2 MiB 响应上限、2 万字符输出上限、HTML 去 script/style/标签、实体解码、最多 3 次重定向）；拒绝非 HTTPS、凭据 URL、fragment、localhost/私有 IP/链路本地/元数据地址与重定向到危险地址。
  - 新增 `web_search` / `web_fetch` AI 工具（Medium 风险）；`AiAgentRunner` 对同一用户请求的首次联网工具调用审批一次，后续联网调用自动放行；外部 MCP 适配器隐藏并拒绝联网工具（仅在桌面 AI 助手可用）。
  - 新增 `AiToolHost.Web` 与 `MainWindowViewModel` 共享 `AiWebService`；`AiToolCatalog.CreateDefault()` 纳入联网工具。
  - 新增 4 个测试（RSS 搜索/网页清洗、危险 URL/私有重定向拒绝、工具参数校验与 MCP 隐藏、Agent 每请求首次联网审批一次）。
- **S3-2 第六批（本轮继续，MCP 命名令牌/多令牌权限分层）**：
  - 新增 `McpTokenStore`（本地 `mcp-tokens.json`、原子写 0600、最多 32 个命名令牌、只保存 SHA-256 哈希、明文仅创建时返回一次、常量时间匹配、撤销）。
  - `McpHttpServer` 支持命名令牌：每个令牌自带访问级别（observe/ask/all）；主令牌仅接受回环请求，非回环客户端必须使用命名令牌；撤销立即拒绝。
  - `AppServices.McpTokens` 共享令牌存储；`McpServerHost` 注入命名令牌；设置页「MCP」新增命名令牌列表、名称/访问级别、创建/撤销按钮、新令牌一次性明文显示与说明。
  - 新增 3 个测试（令牌哈希/认证/撤销/校验、HTTP 命名令牌独立访问级别与撤销、设置页命名令牌创建/列表/撤销）。
- **S3-2 第七批（本轮继续，AI/MCP 转发写工具）**：
  - 新增 `forward_create`（Medium）、`forward_update`（Medium，支持部分字段更新）、`forward_remove`（High）工具；校验主机存在、转发类型/地址/端口，使用 ForwardCatalog 乐观并发更新，不自动启动监听；纳入 `AiToolCatalog.CreateDefault()`，AI 助手与 MCP 共享（observe 仍过滤非 Low）。
  - 新增 1 个测试（创建/校验/更新/删除/风险分级）。
- **S3-2 第八批（本轮继续，AI 本机传输授权 + sftp_upload/download）**：
  - 新增 `ai_transfer_root` 设备设置（默认空=禁用），设置页 AI 分类新增「AI 本机传输根目录」；持续持久化到设置注册表（设置总数 91）。
  - 新增 `sftp_upload` / `sftp_download` 工具（Medium 风险）：仅允许已授权根目录内本机文件；拒绝根目录逃逸、符号链接、不存在/非普通文件、>100MiB、目标已存在覆盖；下载自动创建根目录内父目录。
  - 纳入 `AiToolCatalog.CreateDefault()`，AI 助手与 MCP 共享并走审批门；observe 模式过滤。
  - 新增测试（根目录内上传/下载、拒绝越界/绝对路径逃逸、拒绝覆盖、未配置根目录禁用、设置持久化）。
- **S3-2 第九批（本轮继续，7 种本机 CLI 适配器基础 + 隔离 Ask 运行）**：
  - 新增 `Attoy.Ai` CLI 适配器模块：`AiCliAdapters` 覆盖 Claude Code/Codex/OpenCode/Pi/Qoder/CodeBuddy/Antigravity；`AiCliDiscovery` 支持自定义路径、`~/`、PATH 与常见安装目录（不经过 shell）；`AiCliAuthClassifier`/`AiCliAuthChecker` 分类已登录/未登录/未知（5 秒超时、不回显原始输出）。
  - `AiCliLaunchPlanner` 为 7 种适配器创建 0700 私有工作区与 0600 配置文件：禁用原生工具/扩展/技能/上下文文件/第三方 MCP；Claude/CodeBuddy/Qoder 使用私有 settings/mcp JSON；Codex 使用私有 `CODEX_HOME` + `-c` 关闭 features/外部 MCP，令牌仅经环境变量；OpenCode 使用 inline config + 内存 DB + `--pure`；Pi/Antigravity 使用私有 agent/gemini 目录并仅复制登录所需凭据/模型设置；MCP 短期令牌不进入 argv。
  - `AiCliEventParser` 解析 7 种 JSONL 流（文本/usage/完成/错误脱敏分类）；`AiCliRunner` 通过 stdin 传入有界 prompt，并发读取 stdout/stderr，支持超时/取消回收进程树、输出/stderr 上限与运行目录清理。
  - AI 服务商新增 `LocalCli` 类型（`CliAdapterId`/`CliPath`），`HttpAiProviderClient` 路由到 CLI runner；设置页 AI 分类新增本机 CLI 适配器选择、可执行路径、刷新检测、登录状态检查与 7 种适配器检测列表；AI 助手 Ask 模式可真实运行 CLI，Agent 模式明确阻止并提示后续接入 MCP 工具桥。
  - 新增 6 个测试（7 适配器/发现、服务商/设置、7 适配器隔离与无 argv token、7 适配器事件解析/错误与认证分类、真实伪 CLI 进程执行/清理/认证检查、AI 助手 CLI Ask/Agent 保护）。
- **S3-2 第十批（本轮继续，本机 CLI Agent 模式短期 MCP 工具桥）**：
  - 新增 `AiCliAgentRunner`：每次 Agent 请求在 `127.0.0.1` 随机端口启动一次性 `McpHttpServer`（256-bit 随机 bearer token、仅回环、`AccessLevel=Ask`），把全部工具（含桌面联网工具）经短期入口暴露给 CLI；请求结束立即停服，MCP 端点/令牌不写入设置或审计，令牌仍只进入 0700/0600 私有运行目录或环境变量。
  - `McpToolHandlerAdapter` 新增内部运行选项：`includeWebTools`（外部 MCP 仍隐藏联网工具）、共享审批门、首次联网调用每请求仅审批一次、工具事件回调与 `AiToolCallRecord` 输出（拒绝/失败均记录并审计）；外部 MCP 的 observe/ask/all 语义保持不变。
  - `AiCliRunner` 新增 `CompleteAgentAsync`，将短期 MCP 绑定交给 7 种 CLI 隔离启动器并执行 CLI 自身 agent 循环；`AiAssistantViewModel` 的 CLI Agent 模式改用 `AiCliAgentRunner`，Ask 模式保持无工具；`MainWindowViewModel` 为 HTTP Agent 与 CLI Agent 共享同一个 `AiApprovalGate`，改用 `UiThreadApprovalPrompt` 以支持后台 MCP 线程弹审批，CLI 事件经 UI Dispatcher 回传。
  - 设置页文案更新为 Ask/Agent 双模式；新增 3 个测试（适配器联网工具单次审批/事件记录、真实短期回环 MCP 鉴权/会话/审批拒绝/审计/outcome、CLI Agent 配置无 argv token 的真实伪进程与助手 Agent 路由）。
- **S3-2 第十一批（本轮继续，CLI 插件隔离探测 + 可信登录终端隐私隔离）**：
  - 新增 `AiCliCompatibilityProbe`：对会加载用户插件的 Claude Code/CodeBuddy/Qoder 在运行前执行只读 `plugin list --json` / `plugins list --json` 探测，解析并排序插件 ID；命令失败、输出非法/缺 id/超时/超出上限一律 fail-closed（`AiCliException.Failed`），再把插件 ID 交给 `AiCliLaunchPlanner` 通过私有 settings 显式禁用；Codex/OpenCode/Pi/Antigravity 继续依靠私有目录/隔离开关。
  - 新增敏感登录终端：`AppLaunchOptions.Sensitive/LoginProgram/LoginArgs`；`LocalTerminalViewModel` 直接以 CLI 可执行文件+登录参数启动独立 PTY（不注入 shell 集成、使用临时工作目录并在关闭时清理、不可复制），标题/状态明确标注敏感；`TerminalSessionViewModel.IsSensitive` 阻止输出日志/录制入口，`SessionLogCoordinator` 不建会话日志/命令历史/输入审计，`TerminalWorkspaceViewModel.CaptureSessionState` 排除敏感标签/窗格（不进入会话恢复/同步），`MainWindowViewModel.GetCurrentAiTerminalContext` 排除敏感终端（不进入 AI 上下文）。
  - 设置页本机 CLI 区域新增「打开登录终端」：检测可执行文件后触发敏感登录终端；Codex 登录清除凭据前弹确认；`MainWindowViewModel` 订阅事件、切换到终端页并显示不入日志提示。
  - 新增 3 个测试（Claude/CodeBuddy/Qoder 插件探测及非法输出失败关闭；敏感终端日志/历史/录制/复制隔离；工作区会话状态与 AI 上下文跳过敏感标签 + 设置页登录事件）。
- **S3-2 第十二批（本轮继续，AI 文本/图片附件 + @提及多终端上下文）**：
  - 新增 `AiAttachmentLoader`：UTF-8 文本 ≤256 KiB（超长截断为 12000 字）、图片 ≤5 MiB（png/jpeg/gif/webp，扩展名+文件头魔数校验），拒绝二进制、非法 UTF-8、超大/缺失文件；新增 `AiAttachment` 并扩展 `AiChatMessage.Attachments`；OpenAI 兼容客户端使用 `image_url` data URL，Anthropic 使用 base64 `image` block；本机 CLI prompt 仅内联文本附件，图片附件明确拒绝，且不泄漏 base64。
  - `AiAssistantViewModel` 支持待发送附件（最多 8 个、添加/移除/清除/发送后清空）、附件标签、本地会话历史持久化（`AiStoredMessage.AttachmentsLabel`、Ask/Agent 历史含附件）；本机 CLI 选择图片附件时阻止发送并保留附件；`AiAssistantWindow` 新增「添加附件」系统文件选择、附件列表/提示与消息附件标签。
  - 新增 `AiMentionParser` 与 `@提及` 多终端上下文：支持 `@标题`、`@[标题]`、`@sessionId`，ASCII 边界精确匹配避免前缀误命中，最多 4 个非敏感终端；`MainWindowViewModel.GetAiMentionTargets/GetAiMentionContext` 提供可见终端列表与屏幕文本（排除敏感登录终端）；Ask/Agent 请求按 12000 字符上下文预算附上当前终端与提及终端屏幕；AI 助手窗口显示可用 @ 提示；敏感终端不进入提及列表。
  - 新增 4 个测试（附件类型/大小/魔数/截断/拒绝；OpenAI/Anthropic 附件编码与 CLI 图片拒绝/文本 flatten；VM 附件发送/会话持久化/恢复/CLI 图片阻止/移除清除；@提及精确匹配与多终端 Ask/CLI Agent 上下文）。
- **S3-2 第十三批（本轮继续，OpenCode v1/v2 兼容探测 + 外部 MCP 运行时枚举/禁用）**：
  - `AiCliCompatibilityProbe.ProbeOpenCodeAsync`：在 0700 私有探测目录中先读取 `--help` 识别 v1 `--pure` / v2 `--standalone`（无法识别即 fail-closed），再在隔离环境运行 `debug config --pure`（v1）或 `--standalone debug config`（v2），解析合并配置中的外部 MCP 名称（v1 `mcp` 映射、v2 源数组 `info.mcp.servers` 或 V1 兼容映射）；命令失败、非法 JSON、超时、超限均拒绝继续。
  - `AiCliLaunchPlanner` 支持 `Flavor` 并新增 OpenCode v2 配置：`--standalone run --format json --agent <server> --title attoy --thinking`，`permissions` 全局 deny + agent 仅允许 `server_tool`（无 MCP 时全部拒绝），`mcp.servers` 配置 Attoy 临时 remote MCP 并显式禁用探测到的外部 MCP；不设置 `OPENCODE_DB=:memory:`（保留 v2 用户登录数据库），不再传 `--pure`；v1 保持 `--pure` + inline config + 内存 DB。
  - `AiCliRunner` 对 OpenCode 运行前自动执行探测并传递 flavor/外部 MCP 列表；探测失败返回明确错误；MCP token 仍不进入 argv。
  - 新增 3 个测试（OpenCode v1/v2 探测/外部 MCP 解析/清理/非法失败；v2 计划 flags/权限/禁用外部 MCP/无 token；v2 伪 CLI 真实探测+执行+usage+清理）。
  - 边界：OpenCode v2 无与 v1 `--pure` 等价的全局插件开关，用户全局插件仍可能加载（与上游 Motty 相同；配置内 MCP 与代理已隔离）。
- **仍待 S3-2 后续**：MCP 笔记/桌面/本地代理工具（依赖 S3-5/S3-6 接口）与 OpenCode v2 全局插件隔离边界。

### S3-3 终端生产力与工作台

- **S3-3 第一批（本轮继续，SSH 远端 Bash/Zsh Shell 集成）**：
  - 新增 `RemoteShellIntegration`：通过远程 PTY 命令包装器发现用户登录 Shell（`getent` / macOS `dscl` / `$SHELL` 回退），Bash 使用私有 `--rcfile`，Zsh 使用私有 `ZDOTDIR` + `.zshenv/.zprofile/.zshrc`；不改写用户启动文件，注入 OSC 133 A/B/C/D 与 OSC 7 cwd，首次加载后清理临时目录；不支持/探测失败自动回退普通 Shell（避免对 Windows 远程强注 POSIX 脚本）。
  - `SshShellRequest.Command` 与 `TmdsSshSession.OpenShellAsync` 支持带 PTY 执行启动命令；`SshTerminalViewModel` 在启用 Shell 集成设置时先做 2 秒超时 exec 探测（探测时关闭 stdin 以兼容夹具/部分服务端），失败或启动异常自动回退；诊断输出记录 `ShellIntegration` 与探测结果；启动目录/登录命令保持原有行为。
  - 设置页文案更新为本地/SSH Bash/Zsh；`scripts/ssh-fixture.sh` 主夹具开启 `E2E_ALLOW_EXEC=1` 支持真实 PTY 启动命令测试。
  - 新增 2 个测试（远程包装脚本内容/引用/`sh -n` 语法校验；e2esshd 真实 SSH 会话验证 OSC 133 命令块、退出码、OSC 7 cwd 与诊断标记）。
  - 边界：PowerShell C/D 命令边界与 SSH PowerShell 集成待后续批次；无 exec 权限或非 POSIX 登录 Shell 的服务器自动回退普通 Shell。

- **S3-3 第二批（本轮继续，bash<4.4 DEBUG trap + 本地 PowerShell 集成 + 命令块同块捕获修复）**：
  - 本地与 SSH Bash 集成改为按版本分流：Bash ≥ 4.4 继续用 PS0 报告 `133;C`；Bash < 4.4（如 macOS 自带 3.2）使用 `PROMPT_COMMAND` disarm/arm + DEBUG trap 回退，保留用户已有 DEBUG trap，避免把提示符钩子/补全误报为命令，空回车不触发；启动仍不改用户 rc 文件。
  - 本地 PowerShell（`pwsh`/`powershell5`）接入 `ShellIntegrationSetup.TryApply`：通过 `-NoLogo -NoExit -Command` 注入包装 prompt 的脚本，报告 OSC 133 A/B 与 OSC 7 本地 cwd，不改用户 profile；受 PowerShell 无 preexec 钩子限制暂不报告 C/D 命令边界。
  - 修复真实缺陷：`TerminalSessionViewModel.FeedAndRedraw` 在 `133;C`、命令输出与 `133;D` 落在同一输出块时会丢失命令块输出；改为在送入 VT 前预解析 C 之后的内容并在 `CommandStarted` 时并入捕获（真实旧版 Bash 3.2 本地终端测试暴露）。
  - 新增/扩展测试：本地 Bash 3.2 真实 PTY 命令块与 cwd（旧版 DEBUG trap 路径）、PowerShell 参数/脚本内容、本地 Shell 集成断言扩展；总新增 1 个 `[TestMethod]`。
  - 边界：本地 PowerShell 仅完成脚本/参数生成测试，真实 Windows PowerShell 运行验证待 Windows CI/真机；SSH PowerShell 与 PowerShell C/D 命令块待后续。

- **S3-3 第三批（本轮继续，真实工作区布局与布局持久化）**：
  - 新增 `TerminalPaneLayout`（Automatic/Grid/SingleColumn/MainRight/MainBottom）与 `TerminalTabViewModel.Layout/GridColumns`；`TerminalTabView` 抽取可复用窗格宿主，支持自定义动态网格（最多 4 列）、单列垂直、主栏+右侧堆叠、主栏+底部网格及比例分割条，同时保留原自动 2x2/左右/上下分屏。
  - `OpenWorkspaceTemplateAsync` 按模板真实布局分组：Grid 单标签按 Columns 排布全部终端；SingleColumn 单列；MainRight 主窗格左侧+其余右侧堆叠；MainBottom 主窗格上方+其余底部网格；Tabs 每终端一标签；标签容量按所需标签数提前检查；抽取 `CreateHostSessionAsync` 复用 SSH 凭据/主机密钥/保存流程并支持工作区不立即建标签，缺失或取消主机会跳过；新增测试可注入 session factory。
  - `SessionTabState` 增加 `Layout`/`GridColumns` 可选字段；`CaptureTabState` 捕获、`ApplySessionStateAsync` 恢复，工作区布局与网格列数随会话恢复保留。
  - 新增 2 个测试（五种布局的分组/窗格数/标题/列数；布局+列数+活动窗格经会话捕获/恢复保持）。
  - 边界：临时工作区、卡片拖拽排序与工作区命令顺序精细化仍待后续；A-07 工具栏停靠/A-08 通用侧边面板未开始。

- **S3-3 第四批（本轮继续，保存当前布局为模板）**：
  - `MainWindowViewModel.CaptureCurrentWorkspaceTemplate/SaveCurrentWorkspaceTemplate`：从当前非敏感终端生成模板；单标签保留 Grid/SingleColumn/MainRight/MainBottom 布局与 GridColumns，自动分屏按方向/窗格数映射为 Grid/SingleColumn；纯单窗格多标签映射为 Tabs；多标签含分屏明确拒绝并说明原因；敏感登录终端跳过；本地保留 LocalShell/Title/Command，SSH 保留 HostId/Title；保存时按已知主机校验并刷新工作区页。
  - `WorkspacesPageViewModel` 新增 `CaptureCurrentRequested` 事件与 `CaptureCurrentCommand`，工作区页新增「保存当前布局」按钮；MainWindow 弹名称输入框并显示保存结果；页面说明更新为真实分屏布局与捕获说明。
  - 新增 2 个测试（单标签 MainBottom 捕获、敏感终端跳过、保存目录；纯 Tabs 映射、多标签分屏拒绝、仅敏感终端拒绝、页面捕获事件）。

- **S3-3 第五批（本轮继续，命令块面板折叠/展开与逐块复制）**：
  - `TerminalCommandBlock` 改为 ObservableObject（保留 Command/Output/ExitCode/CompletedAt/Header/ExitLabel），新增状态符号/颜色、输出字符与行数摘要、`IsExpanded`/`ToggleExpandedCommand`；`TerminalSessionViewModel` 新增 `CollapseAllCommandBlocks`/`ExpandAllCommandBlocks`。
  - 命令块面板 UI 新增全部折叠/全部展开、逐块折叠/展开按钮、成功/失败状态符号、输出摘要；右键命令块菜单支持复制命令、复制输出、复制命令与输出；保留顶部复制所选块、清空与 Shell 集成提示。
  - 新增 1 个测试（成功/失败状态符号与退出码、输出摘要、逐块折叠/展开、全部折叠/展开）。
  - 边界：当前为侧栏命令块面板增强；终端缓冲区行内交替底色/折叠（B-15 完整形态）待后续批次。

- **S3-3 第六批（本轮继续，工作区模板拖拽排序与顺序持久化）**：
  - `WorkspaceTemplate` 新增 `SortOrder`（可选兼容旧记录）；`WorkspaceCatalog.List` 按 SortOrder→Name→Id 排序，`Add` 自动追加末尾，`Normalize` 保证非负；新增 `Reorder(ids)` 单次提交更新顺序（忽略未知/重复 id，未列模板追加末尾），无变化不写库。
  - `WorkspacesPageViewModel.MoveTemplate` 支持拖动重排（向下拖放到目标后、向上拖放到目标前），新增上移/下移命令；重排后刷新列表、保留所选模板并提示；异常刷新回滚。
  - `WorkspacesPageView` 模板卡片接入 Avalonia 拖放（8px 阈值、透明背景命中、进程内 DataTransfer 格式），新增上移/下移按钮与拖动提示。
  - 新增 2 个测试（Catalog 顺序持久化/追加/无变化不写；页面拖动与上移下移后目录顺序一致）。
  - 边界：模板卡片拖拽排序已补；临时工作区仍待后续。

- **S3-3 第七批（本轮继续，临时工作区草稿打开）**：
  - `WorkspacesPageViewModel` 抽取 `TryBuildEditorTemplate` 统一校验列数/终端/名称/主机；新增 `OpenDraftRequested` 与 `OpenDraftCommand`，按编辑器当前未保存内容生成临时模板（`Id` 为空、名称为空时默认「临时工作区」、保留布局/列数/主机或本地终端），不写入 Catalog；校验失败显示错误不触发；保存仍要求非空名称。
  - 工作区页编辑器按钮改为 WrapPanel 并新增「临时打开（不保存）」；MainWindow 订阅 `OpenDraftRequested` 直接按真实布局/SSH 凭据流程打开草稿，之后可用「保存当前布局」保存。
  - 新增 1 个测试（无名草稿默认名、命名草稿、不写入 Catalog、空终端拒绝、MainWindow 按 MainRight 布局打开草稿）。
  - 边界：临时工作区当前为“未保存草稿直接打开”，Motty 的临时工作区标题/关闭折叠/后续另存等细粒度状态仍待后续。

### S3-4 文件与安全收尾

- **S3-4 第一批（2026-12-26，独立传输中心 E-05 首批）**：
  - `TransferItem` 新增 `BytesPerSecond`/`EtaSeconds`/`StartedAt`/`FinishedAt`、进度百分比、可读大小与速度/ETA 格式化；`TransferQueueViewModel` 采样速度/ETA、完成/失败/取消/跳过记录结束时间、新增 `RetryFailed`；保留暂停/继续/重试/原子续传。
  - 新增 `TransferCenterViewModel`：共享队列订阅、筛选（全部/进行中暂停/已结束/失败）、汇总（总数/进行中/失败/已结束/总速度）、批量重试失败/清理已结束/取消全部、单项暂停/继续/取消/重试；窗口关闭只释放视图不取消传输。
  - 新增 `TransferCenterWindow`（速度/ETA/大小/错误/筛选/批量操作/单项操作）；终端工具栏新增「传输」按钮，命令面板新增「打开传输中心…」；MainWindow 复用单实例窗口并在退出时关闭。
  - 新增 2 个测试（慢速传输速度/ETA/时间戳/完成清理；筛选/批量重试失败/清理/空状态/工具栏事件）。
  - 边界：传输中心首批完成队列/筛选/批量/速度 ETA 与独立窗口；压缩上传、递归文件夹进度、失败通知定位与 100k 上限提示等后续补。

- **S3-4 第二批（本轮继续，E-05 文件夹传输/压缩上传/失败通知）**：
  - 新增 `FolderTransferScanner`（100,000 文件/128 层上限、跳过符号链接并计数、错误收集）、`FolderArchiveBuilder`（.NET TarWriter+GZipStream 生成含空目录与 UTF-8 名称的 tar.gz）、`RemoteArchiveCommands`/`RemoteArchiveExtractor`（单引号转义、tar/gzip 探测、远端解压并清理临时包、失败删除临时包）。
  - `TransferQueueViewModel` 新增 `EnqueueFolder` 与文件夹聚合项：上传/下载递归文件夹按总计字节/文件数聚合进度（含 0 字节文件）、创建子目录与空目录、文件夹级冲突策略（跳过/保留两者/替换）、失败事件 `ItemFailed`、SCP 类无续传后端自动回退 `UploadAsync`/`DownloadAsync`；压缩上传显示压缩/上传压缩包/远端解压阶段，远端缺 tar/gzip 自动回退逐文件上传，解压失败清理临时包并报告原因。
  - `FilePanelViewModel` 上传/下载目录改用受限扫描并入队聚合文件夹项；`sftp_compress_folders` 接入 `CompressFolders` 设置；`MainWindowViewModel` 订阅失败事件显示 Toast 并发送系统通知（受 `notifications_enabled` 控制）；文件面板/传输中心显示文件计数与阶段状态。
  - 修复 `SshRemoteCommandExecutor`/`SshRemoteCommandRunner` 固定远程命令未发送 stdin EOF 导致服务端 stdin 泵阻塞；e2esshd 夹具 `E2E_ALLOW_EXEC` 在夹具 SFTP 根目录运行，使相对路径与真实 sshd 家目录一致。
  - 新增 9 个测试（扫描/符号链接/上限、tar.gz 压缩上传+远端解压+中文与空目录、缺 tar 回退、解压失败清理与失败通知、文件夹下载与冲突策略、SCP 无续传回退、设置接线与 MainWindow 失败通知、e2esshd 真实压缩上传、e2esshd SCP-only 压缩回退）。
  - 边界：传输历史仍为内存队列（不跨重启持久化）；失败通知已接 Toast/系统通知，但失败项定位跳转/单项移除/压缩包精细进度仍待补。

- **S3-4 第三批（本轮继续，E-04 新建文件/属性与文件夹大小/压缩解压）**：
  - 新增 `CreateFileAsync`（本地/SFTP 新建空文件、已存在/非法名称拒绝；SCP 通过受限命令创建，失败给原因），文件面板新增「新建文件」按钮与对话框。
  - 新增 `FileArchives`：`ArchiveFormat`（`.tar.gz/.tgz/.zip`）、`FileArchiveSupport` 名称校验/格式识别/解压目标建议、`FileArchiveCommandBuilder`（tar/gzip 或 zip/unzip 探测、单引号路径转义、目标存在检查、失败清理部分压缩包/解压目录）、`FileArchiveRemoteOperations`（SFTP/SCP 通过远程 exec 运行，缺工具返回“缺少远端工具：…”不下载不安装）、`LocalFileArchiveOperations`（.NET Tar+GZip / ZipArchive，原子临时文件、解压临时目录 + 防 zip-slip/拒绝链接与设备条目）。
  - `SftpFileBackend` 接入 `SshRemoteCommandExecutor`，`ScpFileBackend.RunAsync` 补 stdin EOF；文件面板新增「压缩…」「解压…」按钮：压缩默认 `<首项>.tar.gz`，解压默认同目录新建 `<归档名去扩展名>` 目录，冲突/非法扩展名给出明确错误。
  - 新增 `FilePropertiesViewModel` + `FilePropertiesWindow`（名称/路径/类型/大小/修改时间/权限；目录递归文件夹大小复用 100k/128 层上限、跳过符号链接，显示文件/目录计数与截断原因；多选显示汇总）。
  - 修复 `FileBrowserViewModel.SelectedEntry` 程序化切换时不更新多选集合、`SftpFileBackend.ListAsync` 相对目录下 FullPath 混入服务器绝对路径导致压缩目录校验失败。
  - 新增 7 个测试（新建文件与非法/重复名称、本地 tar.gz/zip 目录与中文往返、zip-slip 拒绝与清理、远程压缩/解压命令探测与转义、缺工具与目标冲突错误、属性/递归文件夹大小、e2esshd 真实 SFTP 新建文件+tar.gz 压缩解压）。
  - 边界：服务器端 zip/unzip 真实链路目前由命令构建与本地/缺工具测试覆盖，夹具真实验证覆盖 tar.gz；压缩包覆盖/合并策略、压缩配额与大归档进度、sudo 提权、容器文件、书签/位置/目录树仍未做。

- **S3-4 第四批（本轮继续，E-03 面包屑与位置书签）**：
  - 新增 `FileBookmark` / `FileBookmarkStore`：本地 `ConfigStore.Local` 持久化（非云同步），支持名称/本地路径/远程路径/可选主机范围，最多 200 条、同名路径去重更新、非法名称/控制字符/空路径校验。
  - `FileBrowserViewModel` 新增面包屑导航（本地绝对路径与远程相对/绝对路径分段、点击跳转、与路径输入一键切换），以及内置位置（本地主目录/桌面/下载/文档/图片/音乐/视频/根目录；远程家目录/根目录）和位置书签收藏/前往/移除；远程书签按主机 ID 过滤并支持对所有主机共享。
  - 配对位置 Profile：单个书签可同时保存本地与远程目录；在面板中从任一侧书签跳转时通过 `CounterpartNavigation` 联动另一侧，主机不匹配时拒绝切换并提示；`FilePanelViewModel`/`TerminalWorkspaceViewModel`/双栏新标签共享同一书签库，MainWindow 经 `AppServices.FileBookmarks` 注入。
  - 文件浏览器 UI 新增路径/面包屑切换按钮、位置下拉框、前往/☆收藏/移除按钮与面包屑点击事件。
  - 新增 3 个测试（本地与远程面包屑/路径切换、书签持久化/两侧与主机过滤/去重/移除/非法输入、e2esshd 真实 SFTP 配对书签双侧联动与主机范围拦截）。
  - 边界：书签目前保存在设备本地（未进入同步范围/备份记录），UI 提供当前侧收藏入口，配对 Profile 通过共享书签数据联动；目录树、大目录虚拟滚动与错误详情面板仍未做。

- **S3-4 第五批（本轮继续，E-03 目录树/大目录虚拟滚动/错误详情）**：
  - 新增 `FileTreeNodeViewModel` 与 `FileBrowserViewModel.TreeRoots`/`IsTreeVisible`/`ToggleTreeCommand`/`RefreshTreeCommand`/`NavigateToTreeNodeAsync`：本地根节点为主目录/根目录，远程为 `~` 与 `/`；目录树懒加载（仅列子目录、按名称排序、展开时加载、占位节点与错误记录），双击节点跳转当前浏览器目录。
  - 文件列表显式使用 `VirtualizingStackPanel` 支持大目录虚拟滚动；目录树开关位于位置栏，面板内以可折叠 168px 侧栏展示并可刷新。
  - 错误详情：`FileBrowserViewModel` 新增 `ErrorDetail`/`HasErrorDetail` 与 `SetError/ClearError`，主要文件操作失败时记录目标路径、异常类型/消息与内部原因，成功操作自动清除；UI 显示等宽错误详情并提供「复制」按钮。
  - 新增 2 个测试（远程懒加载目录树仅列目录/展开/跳转/开关刷新；后端失败详情记录目标+异常并在成功导航/操作后清空，覆盖读取与新建文件失败）。
  - 边界：目录树当前不自动展开/高亮当前路径，虚拟滚动依赖 Avalonia ListBox 虚拟化面板，错误详情已覆盖主要文件操作但后台/传输失败仍在传输中心与 Toast 中展示。

- **S3-4 第六批（本轮继续，E-05 传输历史持久化与失败项定位）**：
  - 新增 `TransferHistoryEntry` / `TransferHistoryStore`：本地 `ConfigStore.Local` 保存最近最多 500 条完成/失败/取消/跳过记录（最新在前、并记录方向/名称/源目标路径/总字节/错误/文件夹文件数），支持 `Record/Add/Remove/Clear` 与 `Changed` 事件；暂停中的任务不写入历史。
  - `TransferQueueViewModel` 注入共享 `TransferHistoryStore`，单文件/文件夹/压缩上传/取消/失败/跳过结束时写入历史；`AppServices`、`TerminalWorkspaceViewModel`、`FilePanelViewModel`、`MainWindowViewModel` 接线共享持久化历史库。
  - `TransferCenterWindow` 改为「当前队列 / 传输历史」双页签：历史页展示摘要、时间、方向、状态、大小/文件计数、路径与错误，支持单条移除与清空；`TransferCenterViewModel` 实时订阅历史变化并提供 `RemoveHistory/ClearHistory/LocateRequested`。
  - 失败项定位：`FilePanelViewModel.LocateTransferHistoryAsync` 对上传优先在已连接远程面板定位目标父目录，否则回退本地源路径；下载定位本地目标路径；父目录不存在时回退最近存在祖先目录，并在目录中找到条目时自动选中；MainWindow 接收定位事件后打开文件面板执行定位。
  - 新增 3 个测试（历史持久化/上限 500/通知/移除/清空；队列历史记录与传输中心实时更新/移除/清空/定位事件/文件夹计数；文件面板本地下载/上传回退/缺失父目录上溯/远程上传路径定位）。
  - 边界：传输历史为设备本地数据（未进入云同步/备份范围），历史页暂未提供搜索筛选、从历史重跑/重新下载或单条失败详情跳转远程面板之外的额外动作；活动队列仍不跨重启恢复。

- **S3-4 第七批（本轮继续，E-07 完整编辑器首批）**：
  - `TextFileCodec` 扩展为 15 种可选编码（UTF-8/UTF-8 BOM、UTF-16 LE/BE、UTF-32 LE/BE、GB18030/GBK、Big5、Shift_JIS、EUC-JP、EUC-KR、ISO-8859-1、Windows-1252、KOI8-R），全部使用严格解码/编码器；新增 `EncodeAs/DecodeAs` 支持手动重解码、BOM/换行保留，`EncodeText` 增加字节往返校验，遇到不可表示字符抛出 `EncoderFallbackException` 阻止有损保存。
  - `FileEditorViewModel` 新增 `SelectedEncoding`（切换时按原始字节重新解码并保留未修改状态）、`EncodingOptions`、查找替换（`FindText/ReplaceText/CaseSensitive/WholeWord/UseRegex`、`FindAllMatches/FindNextMatch/ReplaceAllMatches`，正则捕获替换与非法表达式提示，`SelectRequested` 选区事件）及行操作命令（复制行/删除行/上移/下移/按扩展名切换 `//`、`--`、`#` 行注释，`CaretRequested` 光标事件）。
  - 新增 `EditorTextOperations`（行边界解析、CRLF/LF 保留、复制/删除/上下移动行、批量切换注释、光标位置计算）；编辑器窗口新增编码下拉、行操作按钮、查找/替换工具栏，并在 TextBox 与 ViewModel 间同步选区/光标。
  - 新增 4 个测试（15 编码往返/手动解码/BOM/换行/有损保存拒绝、编辑器切换编码重新解码与拒绝有损保存、查找替换大小写/整词/正则/选区事件、行操作与 CRLF 保留/注释切换）。
  - 边界：自动编码探测仍以 BOM/UTF-8/常见 CJK 顺序/Windows-1252 为主，其余编码需手动选择；编辑器仍缺多标签、语法高亮、行号/括号匹配、当前行、软换行、自动缩进/成对输入、折叠、格式化、跳转行、Markdown 预览、图片、diff 与外部编辑器。

- **S3-4 第八批（本轮继续，E-07 完整编辑器第二批：磁盘 diff / 只读图片预览）**：
  - 新增 `TextDiffService`：行级 Myers diff，输出 Equal/Added/Removed 与旧/新行号、增删统计；512 KiB 单侧字节上限与 20000 行上限返回截断/错误说明；`DiffLine` 提供前缀/行号/样式标记，`FileDiffViewModel` 提供标题/摘要。
  - `FileEditorViewModel.CompareWithDiskAsync` 下载当前磁盘内容、自动检测解码并与编辑器文本比较；二进制文件、只读/超限文件给出明确错误；`DiffRequested` 事件驱动 `FileDiffWindow`（虚拟化行列表、增删颜色、行号列、关闭按钮），编辑器工具栏新增「与磁盘比较」。
  - 新增 `ImagePreviewService`：按 PNG/JPEG/GIF/BMP 文件头解析尺寸，强制 1600 万像素与 32 MiB 上限，读取失败/格式不支持/空内容给出明确错误；`ImagePreviewViewModel` + `ImagePreviewWindow` 只读预览并显示格式/尺寸/大小；文件浏览器对 `.png/.jpg/.jpeg/.gif/.bmp` 的编辑/双击路由到图片预览窗口。
  - 新增 4 个测试（diff 算法/行号/增删/CRLF/行数与字节上限；编辑器与磁盘比较及二进制拒绝；图片格式探测与像素/大小上限；后端图片加载与非法/超大图片拒绝、扩展名路由）。
  - 边界：diff 为手动触发，暂无实时防抖/行内合并/上下滚动同步；图片预览支持 PNG/JPEG/GIF/BMP（不含 WebP/SVG），采用等比适配显示，无缩放/平移/EXIF 旋转；Markdown 预览与多标签编辑器仍未做。

- **S3-4 第九批（本轮继续，E-07 完整编辑器第三批：外部编辑器）**：
  - 新增 `ExternalEditorSession`：下载到私有临时目录（目录 `0700` / 文件 `0600`）、文件名清洗、拒绝二进制与超过 50 MiB 文件；记录基线哈希并轮询监视临时文件，`WaitForChangeAsync` 要求变更后静默稳定（调用方 300ms）才返回；`ApplyAsync` 返回无变化/已写回/冲突（写回前下载远端并比对基线哈希），支持强制覆盖，释放时清理临时目录。
  - 新增 `ExternalEditorService`：支持 `system`（macOS `open` / Linux `xdg-open` / Windows `explorer.exe`）、`vscode`（`code --wait`）、`zed` 与自定义命令；自定义命令按引号拆分参数、仅替换 `{file}` 占位或追加路径，不经过 shell；`DefaultEditorChoice` 探测 `code`/`zed`。
  - `FileEditorViewModel.StageExternalAsync` 暴露暂存入口；编辑器工具栏新增「外部编辑…」：先保存当前修改、选择预设/自定义命令、启动后后台监视并在静默 300ms 后自动校验写回、重新载入编辑器；冲突时停止监视并提示；关闭编辑器窗口时取消监视并清理临时目录。
  - 新增 3 个测试（暂存私有权限/防抖变更检测/无变化/写回/冲突与强制覆盖/取消/清理；二进制拒绝与文件名清洗；命令预设与自定义引号解析）。
  - 边界：外部编辑器用轮询哈希而非系统文件事件监视，300ms 静默阈值当前写在窗口调用处；冲突时不会自动合并两边而交给用户重新载入/强制覆盖；自定义命令不支持 shell 管道/环境变量展开。

- **S3-4 第十批（本轮继续，E-07 Markdown 分栏预览 / 跳转行 / 自动换行）**：
  - 新增 `MarkdownParser`：支持 ATX 标题（1–6 级）、段落、围栏代码块（含语言与未闭合围栏）、无序/有序列表与缩进、引用、分隔线，以及行内粗体/斜体/代码/链接解析（`ParseInlines`）。
  - 新增 `MarkdownPreviewViewModel` + `MarkdownPreviewWindow`：左右分栏显示只读 Markdown 源码与渲染预览；预览用 Avalonia 文本内联渲染粗斜体/代码/链接（链接显示 URL 并高亮下划线），代码块等宽带边框滚动，列表/引用/分隔线/标题分级样式；支持 `UpdateMarkdown` 重新解析并触发 `Rendered`。
  - `FileEditorViewModel` 新增 `JumpToLineNumber`/`JumpToLineCommand`（行号校验与错误提示、光标定位）、`WordWrap`/`TextWrappingMode` 自动换行切换与 `IsMarkdown` 识别；编辑器工具栏新增自动换行、跳转行输入与「MD 预览」按钮（Markdown 文件可见）。
  - 新增 3 个测试（Markdown 块级/行内解析与未闭合代码块/空内容；预览 ViewModel 更新块/摘要/事件；跳转行成功与无效/越界/非数字错误、自动换行模式切换、Markdown 识别、行号定位 Helper）。
  - 边界：Markdown 预览仅解析常用子集，暂不支持表格、图片、任务列表、嵌套行内组合、代码高亮与源码/预览滚动同步；预览为模态分栏窗口而非编辑器内联分栏实时刷新；自动换行、跳转行已可用，自动缩进/成对输入/折叠/格式化/行号/语法高亮/括号匹配仍未做。

- **S3-4 第十一批（本轮继续，位置书签记录化云同步/备份/旧数据迁移）**：
  - `RecordKinds` 新增 `file-bookmark`；`SyncScope` 新增 `FileBookmarks = 1 << 13` 并纳入 `All`，`SyncScopeMapper` 映射新记录类型；设置页同步范围新增「文件书签」（共 14 项）。
  - `FileBookmarkStore` 从本地 `ConfigStore.Local` 改为读写 `file-bookmark` 记录：新增/去重更新使用乐观并发 `Expected`，删除写墓碑，`List()` 每次从记录刷新以接收同步拉取结果；保留无 `IRecordStore` 时的内存模式。
  - 旧本地书签迁移：记录库无书签时读取本地 `file.bookmarks`，校验/补全 ID/跳过与现存 live 记录冲突的条目后一次性写入记录并清空旧本地键；已有记录时不覆盖。
  - 加密备份通过通用记录快照自动包含 `file-bookmark`；同步按范围过滤并在关闭书签范围时保留远端书签记录不丢失。
  - 新增 2 个测试（旧本地书签迁移一次/记录增删墓碑/重开持久化；两设备书签同步/Scope 过滤保留远端/加密备份导入/删除墓碑同步）；更新同步范围数量断言 13→14。
  - 边界：书签同步沿用记录级 HLC 合并（并发改名以较新 stamp 为准，无额外冲突 UI）；书签列表按名称排序展示；迁移只在记录库暂无书签时执行。

- **S3-4 第十二批（本轮继续，传输历史搜索筛选/从历史重试）**：
  - `TransferCenterViewModel` 历史页新增 `HistoryFilters`（全部/完成/失败/已取消/已跳过）、`HistoryQuery`、`VisibleHistoryItems`/`HasVisibleHistory`/`VisibleHistoryCount`，按名称/源目标路径/错误原因搜索并按状态筛选；摘要显示总数与显示数；新增 `RetryHistory` 与 `RetryHistoryRequested` 事件。
  - 传输中心历史页新增搜索框、状态筛选下拉框、「重试」按钮与空筛选提示；`TransferCenterWindow` 接线重试事件。
  - `FilePanelViewModel.RetryHistoryAsync`：要求已连接 SSH 远程面板；按历史方向选择本地/远程后端，文件重试重新计算源大小并入队，文件夹重试按 100k/128 层扫描后入队（上传遵循 `CompressFolders` 设置），继承当前冲突策略；成功/缺少 SSH/缺少路径/扫描上限/异常均有状态提示；MainWindow 打开文件面板并执行重试。
  - 新增 2 个测试（历史搜索/状态筛选/空结果/重试事件；文件上传与文件夹下载从历史重试到本地模拟远程后端、未连接 SSH 拒绝）。
  - 边界：从历史重试依赖当前已连接 SSH 会话并使用当时已解析的源/目标路径及当前冲突/压缩设置，不保留原任务暂停状态；活动队列跨重启恢复、历史导出与批量重试尚未实现。

- **S3-4 第十三批（本轮继续，E-07 多标签编辑器工作区）**：
  - 从原单文件编辑窗口抽取复用控件 `FileEditorView`（保持编码/行操作/查找替换/跳转行/自动换行/磁盘 diff/Markdown 预览/外部编辑器/图片路由全部能力）；外部编辑会话生命周期迁入 `FileEditorViewModel.StartExternalEditAsync/StopExternalEdit/Dispose`，标签关闭或工作区关闭时取消监视、清理私有临时目录。
  - 新增 `EditorWorkspaceViewModel` + `EditorWorkspaceWindow`：`TabControl` 多标签、每标签独立编辑器与脏标记 `TabTitle`（`文件名 *`）、选中标签切换、`WindowTitle`/`TabSummary`（标签数/未保存数）、关闭当前/指定标签、关闭脏标签二次确认、关闭窗口时汇总未保存确认并释放所有标签。
  - `FileBrowserView` 改为每个浏览器实例重用同一个模型化多标签编辑窗口：多选文本文件「编辑」批量打开标签、双击/编辑追加新标签并激活已有窗口；图片仍走只读预览；移除旧单文件 `FileEditorWindow`。
  - 新增 2 个测试（工作区加载两份文件/选中切换/重复添加不重复/脏标记与摘要/关闭标签与清空/`WindowTitle`；二进制只读与缺失文件错误标签保留、只读禁止外部编辑）。
  - 边界：每个 `FileBrowserView` 持有独立工作区窗口（侧栏与双栏标签不共享窗口）；标签暂不支持拖拽排序、右键菜单、重开已关闭标签或跨窗口移动；外部编辑监视随标签/窗口关闭结束。

- **S3-4 第十四批（本轮继续，E-07 编辑器缩进/配对输入/JSON 格式化）**：
  - `EditorTextOperations` 扩展 `EditorTextChange` 可选选区字段并新增 `IndentSelection`（选中多行增加/减少缩进、折叠光标插入/回退缩进、Tab 缩进、空格退格、保留 CRLF/LF、选区位置调整）与 `TryFormatJson`（允许尾逗号/注释跳过、2 空格缩进、UnsafeRelaxedJsonEscaping、保留换行风格与末尾换行、非法 JSON 返回错误文本）。
  - `FileEditorViewModel` 新增 `IndentSelection`/`OutdentSelection`、`TryInsertPaired`（折叠光标插入配对括号/引号，有选区时用配对符号包裹）、`IsJson` 与 `FormatJsonCommand`；`ApplyLineChange` 支持恢复选区和触发 `SelectRequested`。
  - `FileEditorView` 接入 Tab / Shift+Tab 缩进（跳过 Ctrl/Alt/Meta 组合）、`TextInput` 配对 `()[]{}""''` 与反引号自动补全、工具栏「格式化」按钮（仅 JSON 文件显示）；保留现有外部编辑/预览/查找等能力。
  - 新增 2 个测试（多行/折叠光标/CRLF/空格与 Tab 缩进与回退；编辑器缩进选区事件、配对插入与包裹、JSON 格式化保留换行/末尾换行、非法 JSON 错误与 CRLF 保留）。
  - 边界：Tab 缩进和配对输入仅处理 ASCII 符号，中文输入法全角标点不触发配对；Enter 自动缩进尚未实现；格式化仅支持 JSON（不支持 C#/JS 等通用格式化）；行号/当前行/括号匹配/语法高亮/折叠仍未实现。

- **S3-4 第十五批（本轮继续，E-07 智能 Enter 缩进与光标/括号状态）**：
  - `EditorTextOperations` 新增 `InsertNewLineWithIndent`（回车保留当前行缩进、以文件换行风格插入、`([{` 或 JSON 冒号后自动增加 4 空格、折叠光标与选区替换、`{|}`/`[|]`/`(|)` 等成对闭合符自动拆成三行并定位到缩进空行）、`TryFindMatchingBracket`/`HasBracketAtCaret`（光标相邻括号的嵌套匹配，前向扫描跳过字符串/行注释/块注释，支持闭合方向反向配对与未匹配判定）和 `IsMatchingPair`。
  - `FileEditorViewModel` 新增 `InsertNewLineWithAutoIndent`、`TrySkipClosing`（输入已有闭合符时直接越过）、`TryBackspacePair`（空配对中间退格一次删除两侧），`CaretStatusText` 实时显示当前行/列、选中字符数与括号匹配状态（`匹配 ()` / `括号未匹配`）；`OnCaretIndex/SelectionStart/SelectionEndChanged` 同步刷新状态。
  - `FileEditorView` 通过 `KeyDown` 隧道事件接管 Enter 自动缩进、Backspace 配对退格与 Tab 缩进（保留 Ctrl/Alt/Meta 默认行为）；`TextInput` 先尝试跳过已有闭合符再自动配对；底部状态栏展示光标状态。
  - 新增 4 个测试（智能缩进/换行风格/成对闭合拆行/选区替换/JSON 冒号；嵌套/字符串/块注释括号匹配与未匹配；编辑器状态刷新/回车/跳过闭合符/配对退格/只读；JSON 文件 CRLF 自动缩进）。
  - 边界：当前行/行号仍仅在状态栏以行列文本呈现，无编辑器行号槽与当前行视觉高亮；反向括号扫描未做字符串/注释跳过；缩进固定 4 空格，不读取文件缩进配置；无语法高亮/折叠/通用格式化。

- **S3-4 第十六批（本轮继续，E-08 传输中心历史导出与批量失败重试）**：
  - 新增 `TransferHistoryExporter`：按扩展名导出 `.csv`（UTF-8 BOM、中文表头、逗号/引号/换行字段转义、CRLF）或 `.json`（复用 `AttoyJson` camelCase/snake_case 选项并缩进）；空路径与非 `.csv/.json` 明确报错。
  - `TransferCenterViewModel` 新增 `ExportVisibleHistoryAsync`（导出当前搜索/状态筛选后的可见历史，空视图与 IO/参数错误写入 `StatusMessage`）、`RetryVisibleFailedHistory` 与 `RetryFailedHistoryCommand`（逐个触发当前可见失败记录的 `RetryHistoryRequested`），并公开 `CanExportVisibleHistory`/`VisibleFailedHistoryCount`/`HasVisibleFailedHistory` 状态并随筛选、搜索与历史变更通知。
  - `TransferCenterWindow` 历史页新增「导出当前视图…」（系统保存对话框支持 CSV/JSON）与「重试当前失败项」按钮；保留搜索、状态筛选、清空、单条重试、定位、移除与实时历史刷新。
  - 新增 3 个测试（CSV BOM/中文表头/字段转义与 JSON 格式化/字段；按筛选导出与空视图/非法扩展名错误；批量重试仅覆盖当前可见失败项且筛选/查询变化后事件与状态正确）。
  - 边界：导出范围仅为当前可见视图，历史仍本地保存且最多 500 条；批量重试依赖已连接 SSH 面板，逐个触发事件且不汇总单项成功/失败结果。

- **S3-4 第十七批（本轮继续，E-07 Markdown 表格、图片与滚动同步）**：
  - `MarkdownParser` 扩展 `MarkdownTable`（表头、Left/Center/Right 对齐、行，支持 `\|` 转义、列数补空/截断与单列表格）、`MarkdownImage` 独立图片块（alt/url/双引号或单引号 title）及 `MarkdownInline.ImageUrl` 行内图片解析；段落遇到表格/独立图片会正确分段。
  - 新增 `MarkdownDocumentResources` 与 `FileEditorViewModel.ResolveMarkdownResourcePath/LoadMarkdownImageAsync`：解析当前本地/远程后端的相对或绝对图片路径，支持 `%20` 解码、去除 query/fragment、`../` 相对路径；拒绝 http/https/data/file/协议相对 URL；复用 `ImagePreviewService.LoadPathAsync` 下载、临时文件清理与 PNG/JPEG/GIF/BMP 16 MP/32 MiB 探测校验。
  - `MarkdownPreviewViewModel` 支持可选图片加载器、图片缓存（`UpdateMarkdown` 清空）、`HasImageLoader`/`ImageCount`/`TableCount` 与摘要计数、`LoadImageAsync` 空路径校验；`MarkdownPreviewWindow` 渲染表格网格（表头底色、对齐、单元格内联样式）、独立图片块异步加载及失败提示（alt/title 说明）、行内图片链接样式；源码 TextBox 与预览 ScrollViewer 双向按比例同步滚动，`MarkdownScrollSync.MapOffset` 处理空范围与边界钳制。
  - 新增 4 个测试（表格/转义/对齐/单列表格/图片与行内图片解析；相对/编码/绝对路径加载与远程协议/非法图片/缺失文件错误；预览 VM 计数/缓存/无加载器/更新清空；滚动同步比例映射与空范围）。
  - 边界：仅独立图片块实际渲染图片（行内图片以 `图片：alt (url)` 链接文本显示）；图片只支持当前编辑器后端路径，不抓取 HTTP(S)/data URL；滚动按整体比例而非逐块锚点，表格列宽等分；不支持 HTML/脚注/任务列表。

- **S3-4 第十八批（本轮继续，E-03 文件重命名冲突覆盖）**：
  - `IFileBackend.RenameAsync` 增加 `overwrite` 参数；`LocalFileBackend`/`SftpFileBackend`/`ScpFileBackend` 统一冲突语义：默认目标已存在抛 `IOException`；`overwrite=true` 时仅允许文件/符号链接覆盖现有文件/链接，目标为目录或源为目录且目标已存在时拒绝覆盖；规范化后源与目标相同视为 no-op。
  - `FileBrowserViewModel.RenameSelectedAsync` 返回 `bool` 并新增 `HasRenameConflict`：名称未变提示且不请求后端；未覆盖时先探测目标存在并只标记冲突不修改磁盘；`CancelRenameConflict` 清理状态与错误；覆盖成功后刷新列表并保留成功状态。
  - `FileBrowserView` 重命名冲突时弹出 `ConfirmDialog`「重命名冲突」（覆盖/取消），取消调用 `CancelRenameConflict`，确认后以 `overwrite: true` 重试；保留原有权限/属主/属性/删除确认流程。
  - e2esshd SCP-only fixture 扩展精确匹配覆盖重命名命令并校验所有源/目标捕获均为同一路径且在 fixture root 内；Go 单测修正 chmod 期望并新增覆盖命令允许/越界拒绝用例。
  - 新增 3 个测试（浏览器冲突/取消/同名/覆盖/后端直接冲突；目录目标与目录覆盖拒绝及普通目录重命名；e2esshd 真实 SFTP+SCP 冲突、覆盖、目录拒绝与清理，gated）；构建与夹具复验通过。
  - 边界：SFTP 冲突检查依赖列父目录，检查与 rename/删除非原子，并发下仍可能竞态；覆盖只支持文件/链接，不支持目录覆盖；本地大小写-only 重命名未做特殊处理。

- **S3-4 第十九批（本轮继续，E-05/E-06 传输保留修改时间）**：
  - `IFileBackend` 新增可选 `GetLastWriteTimeAsync`/`SetLastWriteTimeAsync`：`LocalFileBackend` 读写文件/目录 mtime；`SftpFileBackend` 通过 `SshSftpClient` 读写 SFTP 时间属性（access+modify）；SCP 获取返回 null、设置不支持，传输时静默跳过。
  - `TransferQueueViewModel` 新增 `PreserveTimes`（默认 true）：单文件上传/下载前后读取源 mtime 并写入目标；文件夹逐文件保留 mtime 并统计失败数；关闭时不读取/不写入；目标拒绝写时间时传输仍成功并在 `StatusDetail` 追加「修改时间未保留」/「N 项修改时间未保留」。
  - `FilePanelViewModel.PreserveTimes` 与共享 `TransferQueue.PreserveTimes` 联动，`CloneForTab`/双栏新标签复制该设置；`MainWindowViewModel.ApplySftpSettings` 读取 `sftp_keep_times`（默认 on）并应用，设置页勾选即时生效。
  - 新增 2 个测试（单文件上传/下载与递归文件夹 mtime 保留；关闭设置不保留、目标写入失败提示、面板/队列/克隆联动、缺失路径）；并在现有 e2esshd gated 测试中校验真实 SFTP 写入/读取 mtime。
  - 边界：SCP 暂不写回修改时间；压缩 tar.gz 文件夹上传依赖 tar 自身保留时间；目录 mtime 不单独保留；保留时间失败不使传输失败只追加状态提示。

- **S3-4 第二十批（本轮继续，E-06/N-03 本机文件管理器显示与文件名校验）**：
  - 新增 `FileManagerService`：按平台解析本机文件管理器命令（macOS 目录 `open <dir>` / 文件 `open -R <file>`；Windows 目录 `explorer.exe <dir>` / 文件 `explorer.exe /select,<file>`；Linux `xdg-open <dir>`），`LaunchRevealAsync` 不经过 shell 直接 `ProcessStartInfo.ArgumentList` 启动，缺失路径/启动失败给出异常。
  - `FileBrowserViewModel` 新增 `CanRevealInFileManager`（仅本地）、`RevealInFileManagerAsync`（优先显示选中条目，否则打开当前目录；远程拒绝并提示「仅本地」）与 `RevealInFileManagerCommand`；文件面板工具栏新增「系统显示」按钮（远程禁用）。
  - 新增 `FileNameValidator`：校验空名、`.`/`..`、255 字符上限、控制字符、`< > : " / \ | ? *`、末尾空格/点以及 Windows 保留名（CON/PRN/AUX/NUL/COM1-9/LPT1-9，含带扩展名）；接入新建文件、新建目录、重命名，错误保留「无效」前缀并说明具体原因。
  - 新增 3 个测试（三平台文件/目录 reveal 命令与缺失路径；本地/远程 reveal 行为与错误详情；校验器非法/保留名与浏览器新建/重命名拦截）。
  - 边界：仅本地路径支持系统显示，不会自动把远程文件下载到本地；文件名校验为跨平台保守策略（远程 Linux 的 `:` 等字符也会被拦截）；未实现另存为/固定下载目录/框选/拖出系统。

- **S3-4 第二十一批（本轮继续，E-06 固定下载目录与另存为）**：
  - 新增共享设置 `sftp_download_directory`（默认空=使用本地文件面板当前目录）：设置页 Files 分类新增固定下载目录文本框与文件夹选择按钮；`MainWindowViewModel.ApplySftpSettings` 同步到 `FilePanel.DownloadDirectory`；`CloneForTab`/双栏新标签复制；清空恢复当前目录。
  - `FilePanelViewModel` 下载基路径改为 `ResolveDownloadBasePath`：优先固定目录并可叠加「按服务器地址和日期归档」计划；新增 `DownloadSelectedAsAsync(localPath)` 将单个远程文件加入下载队列，自动创建目标父目录，遇到多选/文件夹/目标为目录/无远程时返回明确状态；目标覆盖通过任务级 `TransferConflictPolicy.Replace` 强制生效（系统保存对话框已确认覆盖）。
  - `TransferQueueViewModel` 的 `TransferItem` 新增 `ConflictPolicyOverride`，`Enqueue`/`EnqueueFolder` 支持可选任务级冲突策略，`ResolveConflictAsync` 优先使用任务覆盖；`FilePanelView` 远程工具行新增「另存为…」按钮接入系统保存对话框。
  - 新增 3 个测试（固定目录/归档分组/清空恢复与克隆；另存为覆盖、父目录创建与多选/文件夹/目录目标/无远程拒绝；设置持久化与 MainWindow/面板联动）；设置总数断言由 91 更新为 92。
  - 边界：「另存为」仅支持单个远程文件，不支持文件夹或多选批量；下载目录仅支持当前目录或固定目录（无每次询问弹窗）；覆盖确认依赖系统保存对话框，队列内不再二次弹窗；固定目录与归档分组可叠加。

- **S3-4 第二十二批（本轮继续，D-02 登录后多步自动应答 login steps）**：
  - `Host` 新增 `LoginSteps: IReadOnlyList<HostLoginStep>`（Expect/Send）；`HostValidator` 校验最多 32 步、Expect 1–256 字符、Send ≤1024、禁用控制字符，`Normalize` 去除首尾空白；主机记录自动随同步/备份序列化。
  - 新增 `LoginStepRunner`：按顺序匹配（ANSI 剥离、大小写不敏感、8192 字符滚动缓冲、支持跨 chunk 分割提示）、`{password}` 占位从登录后凭据解析（缺失时跳过并报告阶段、不阻塞下一条）；返回的 `LoginStepAction` 不包含凭据以外的秘密状态。
  - `SshTerminalViewModel` 每次连接初始化 runner；配置 LoginSteps 时由步骤接管应答（未配置时保留原单次密码提示自动应答）；按步骤向 shell 发送 `send + \r` 并记录阶段；诊断文本只记录步骤数，不包含 Expect/Send/密码。
  - `HostsPageViewModel` 新增 `LoginStepsText` 与 `ParseLoginSteps`/`FormatLoginSteps`（每行 `expect => send`，支持空行与 `#` 注释，格式错误定位行号）；`HostsPageView` 编辑表单新增「登录步骤」多行输入与 `{password}` 提示。
  - 新增 4 个测试（Host 校验/规范化/持久化；解析/格式化与表单保存校验；Runner 分片/ANSI/占位符/缺失凭据/缓冲上限；诊断不泄露）。
  - 边界：匹配为字面量子串（不支持正则、等待时长/条件分支/OTP 生成）；`{password}` 仅使用主配置的登录后凭据；未与一次性 OTP/autofill 规则联动。

- **S3-4 第二十三批（本轮继续，E-04 强制删除语义）**：
  - `FileBrowserViewModel.DeleteSelectedAsync(bool force = false)`：普通模式保持遇首个错误即停，并在多选时记录实际失败项路径（`ErrorDetail` 含目标路径）；`force=true` 进入逐项强制删除，单条失败不中断。
  - 强制删除遇到 `FileNotFoundException`/`DirectoryNotFoundException` 或删除失败后 `ExistsAsync` 为 false 时计为「忽略已不存在」；汇总已删除/忽略/失败数量，刷新后仅重新选中仍存在的失败项，并以 `ErrorMessage` 汇总、`ErrorDetail` 逐项列出路径与原因；全部成功则清空选区。
  - `FileBrowserView` 工具栏新增「强制删除」按钮与专属确认对话框（说明逐项继续/忽略不存在/失败保留）；原「删除」流程保持普通首错即停。
  - 新增 2 个测试（普通删除首错即停并记录失败路径；强制删除继续、忽略缺失、失败项保留选中与错误详情、全成功状态与空选区）。
  - 边界：强制删除仍逐项调用后端递归删除（不做权限提升/ACL 绕过）；目录部分失败时保留仍存在目录并列出原因；拖出系统仍未实现。

- **S3-4 第二十四批（本轮继续，E-04/E-07 本地拖出到系统 + 花括号语言格式化）**：
  - `LocalFileDrag.ResolvePaths` 解析本地已有文件/目录路径（去重、过滤缺失、远程返回空）；`FileBrowserView` 拖拽时同时写入应用内复制标记与系统 `DataTransferItem.CreateFile(...)`（本地文件/目录），可拖到系统文件管理器；远程条目仍需先通过「另存为」或下载落盘。
  - `EditorTextOperations.FormatIndentation`：按 `{}` 深度规范缩进，忽略字符串/字符/模板引号与 `//`、`/* */` 注释，支持跨行块注释、前导 `}` 退级、`} else {`、CRLF/LF 与末尾换行保留、空行与行内容保留。
  - `FileEditorViewModel` 新增 `IsBraceFormattable`/`IsFormattable` 与 `FormatDocumentCommand`（JSON 走完整 JSON 格式化，C/C#/JS/TS/Go/Rust 等走花括号缩进）；工具栏「格式化」按钮按文件类型显示并更新提示。
  - 新增 3 个测试（格式化器嵌套/字符串/注释/CRLF/空行/前导双括号；VM 格式化命令与只读/不支持类型；本地拖拽路径解析与远程过滤）。
  - 边界：拖出到系统目前仅支持本地文件/目录；通用格式化只规范花括号语言缩进（不重排空白/换行/逗号，不覆盖 XML/CSS 规则/SQL 等深格式化）；编辑器行号/当前行高亮/折叠/语法高亮仍未实现。

### 当前验证（2026-12-27，S3-4 第二十四批后）

- `dotnet build Attoy.slnx`：0 警告 0 错误。
- 默认测试：497 通过 + 29 跳过 = 526；夹具测试：525 通过 + 1 跳过 = 526（连续 3 次）。
- 下一步：完成 S3-1 UI/后端/迁移 → S3-2 AI 产品化与 MCP → S3-3 终端/工作台 → S3-4 文件/安全 → S3-5 笔记/监控 → S3-6 远程桌面/协议 → S4 终验。
