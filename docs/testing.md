# 构建、测试与性能基线

> 快照日期：2026-12-31（批次 21 后实测）。命令默认在仓库根目录执行；需要 .NET 10 SDK（`global.json`：`10.0.405`，rollForward latestFeature）。

## 1. 当前验证结果

| 项 | 结果 |
| --- | --- |
| 构建 | `dotnet build Attoy.slnx --nologo`：**0 警告 0 错误**（`TreatWarningsAsErrors=true`） |
| 默认测试 | **648 通过 + 33 跳过 = 681**（跳过为 31 个 e2esshd gated 测试、1 个 Windows DPAPI 测试与 1 个 Windows scripted CLI 测试） |
| e2esshd 夹具测试 | **679 通过 + 2 跳过 = 681**（仅 Windows DPAPI 与 Windows scripted CLI 测试跳过）；`go test ./...` 通过 |
| 测试源码 | 118 个 `.cs` 文件（含 AssemblyInfo），681 个 `[TestMethod]` |
| 代码规模 | `src` 80,315 行 + `tests` 28,968 行 = **109,283 行**（C# + AXAML，不含 bin/obj；`spikes/rdp-poc` 不计入） |
| 源码文件 | `src` 364 个 C#/AXAML 文件 + 118 个测试 `.cs` = 482 文件；13 个源码项目（含 `Attoy.Notes`） |
| 设置/资源 | 131 项设置（33 共享 / 98 设备）；三语资源 4,187 key；13 个设置分类；46 AXAML / 1,044 处 `{loc:Loc}` |

默认跳过的 33 项 = 31 项 e2esshd 夹具相关集成/契约测试（设置 `ATTOY_SSH_IT_*` 后运行，含批次 15–16 SFTP 上传/下载吞吐、转发吞吐与连接复用）+ 1 项 Windows-only DPAPI 测试 + 1 项 Windows `.cmd/.bat` CLI shim 测试（均在 macOS 上跳过）。

> 测试覆盖边界（批次 21 更新）：批次 21 在 `S5Batch19NotesCoreTests` 增加面板 `RevisionId` 冲突保存/冲突副本/远程删除保留草稿、文件夹移动/顶层回收/主机搜索过滤测试；在 `S5Batch20NotesIntegrationTests` 增加同步三路合并（非重叠合并、重叠冲突副本、跨设备收敛、`NoteConflicts` 统计）测试；`S5Batch19NotesHeadlessTests` 增加文件夹列表 `AllowDrop`/移动断言；`NoteSyncReconciler` 接入同步调用。批次 19/20 新增 `S5Batch19NotesCoreTests`（4 项：笔记 CRUD/文件夹树/标签/固定/排序/批量删除/重排/上限、修订/快进/三路合并/冲突副本/恢复/上限 50/`SaveChecked`、Markdown 编解码/1MiB/原子导出、`NotesPanelViewModel` 文件夹/排序/批量删除/重排/草稿恢复/工具栏/查找替换/预览/滚动同步/图片/主机选择器/修订恢复）、`S5Batch20NotesIntegrationTests`（5 项：本机 Markdown 同步 BOM/CRLF/权限/原子/`file_conflict` 冲突副本、文件夹双向同步/本地路径不入记录/备份/同步、三端记录同步收敛与修订恢复、主机关联与失效标记、AI 提及上下文/MCP `note_query`/`note_edit` 版本冲突与 all-only/本机指纹冲突、命令面板搜索/远程与本地图片/表格图片/语法高亮）、`S5Batch19NotesHeadlessTests`（1 项分屏预览/Markdown 视图/语法高亮控件/独立笔记窗口/关闭保护）；批次 14 覆盖隐私掩码、主机三态、内联图片、DECSCUSR、触发器/高亮、Remembered Directory、命令历史、`.mottyrec`、语法缓存、实时 diff/三方合并/原子上传、Markdown 锚点、AI UI/模型保留、导入器识别/GB18030 等；批次 15 新增 `S4Batch15ClosureTests`（14 项）+ `S4Batch15HeadlessTests`（7 项）+ `S4Batch15FixtureTests`（3 项 gated）：Notes CRUD/校验/搜索/脏关闭确认/同步映射、三作用域工具栏持久化/执行/错误、窗格多标签/嵌套会话状态恢复、折叠隐藏行搜索/选区/复制、字符集工厂/运行时切换/网络 RTT、拼音 Ext-A/多音词、全语言缩进折叠、AI hooks 校验/保存/真实子进程/助手事件、工作区草稿、取色器/文件选择器辅助、组合根/后台任务事件/监控任务 UI、8 类导入 fixture 与识别、7 适配器脚本化真实子进程探测；Headless 覆盖笔记语言切换刷新、AI 面板真实鼠标点击发送、取色器/文件面板工具栏/独立窗口回收、导入 UI 列表刷新、系统通知点击回调聚焦、焦点循环/递归菜单助记/各页面按钮可访问名称/快捷键打开命令面板聚焦搜索框+Esc 关闭/设置页可见文本语言切换刷新；批次 16 新增 `S4Batch16ClosureTests`（Kitty 多 id 分块/放置/删除/格式上限、终端+Kitty 确定性 fuzz、后台任务 running/completed/canceled 事件、MCP/BackupSync 子 VM 与设置选项目录）；批次 17 新增 `S4Batch17ClosureTests`（8 个设置分类子 VM 与 Automation 剩余边界、全局后台任务中心状态/取消/打开监控、`AppServiceFactory` 完整服务图与任务事件）；e2esshd 覆盖 SFTP 512KiB 上传/下载吞吐、本地转发吞吐与复制会话连接复用。 批次 18 新增 `RealCliInteropTests`（真实 opencode 本地 mock 互调 + Windows `.cmd` shim 7 适配器测试）+ `S4Batch18ClosureTests`（Automation 子 VM、后台调度器、任务中心按任务取消、WSL UTF-16 解析、Kitty zlib/查询/放置/裁剪/删除与 1200 轮 fuzz、24 个 checked-in Kitty fuzz 语料、定位 key 与占位符校验、命令注册表快捷键）+ `S4Batch18HeadlessTests`（全页面与设置分类可访问名称、Tab 遍历、明暗主题与 900×600/1180×760 帧、三语可见文本与设置选项实时刷新、主题/选项语言切换）。
>
> 仍未自动化覆盖/未验证边界：真实第三方 CLI（本机仅 opencode；批次 18 已用真实 `opencode v2.5.1` + 本地 loopback OpenAI-compatible mock provider 验证 Attoy Runner 的隔离探测/stdio/JSON 流解析与外层清理，其余 6 个适配器仅 Unix 脚本化模型与 Windows `.cmd` 测试计划，未安装真实二进制）、真实 Windows/WSL/PowerShell/ConPTY/IME（`docs/windows-validation.md` 手工清单未在真实主机执行）、真实第三方云端点与签名公证、三平台无障碍/高对比/缩放真机、全应用逐控件焦点/快捷键穷举（已覆盖全部页面/设置分类可见可访问名称、Top-level Tab 循环与分页 Tab 遍历、递归菜单助记、命令注册表快捷键解析/唯一性）、真实平台通知中心点击；Windows CI 运行默认套件（含 DPAPI 与 Windows `.cmd/.bat` CLI 测试），因 e2esshd 依赖 Unix PTY 不启动该夹具；macOS/Linux CI 额外执行 `go test ./...` 与 e2esshd 夹具。视觉基线已统一 Headless 使用内置 Inter 字体并重生成 PNG/签名，跨平台仍有抗锯齿差异，需 CI 观察。

## 2. 常用命令

```sh
export PATH="$HOME/.dotnet:$PATH"

# 构建
dotnet build Attoy.slnx --nologo

# 默认测试（快速单测/VM/Headless；gated 自动跳过）
dotnet test Attoy.slnx --no-build --nologo

# 启用 e2esshd 夹具后全量测试
./scripts/ssh-fixture.sh start
set -a; source artifacts/ssh-fixture.env; set +a
dotnet test Attoy.slnx --no-build --nologo
./scripts/ssh-fixture.sh stop

# 只跑某个测试类
dotnet test Attoy.slnx --no-build --nologo \
  --filter "FullyQualifiedName~S4Batch14ClosureTests" --logger "console;verbosity=detailed"

# Go 测试夹具自身测试
(cd tools/e2esshd && go test ./...)
```

e2esshd 夹具由 `scripts/ssh-fixture.sh` 构建并启动 5 个 loopback 实例：main（SSH/SFTP/执行）、kbi（多问题 keyboard-interactive）、jump/jump2（一跳/两跳跳板）、scp-only（拒绝 SFTP，仅允许 scp 与限定列表/重命名/删除/原子 `mv -f` 覆盖命令；批次 14 更新了 `scp_only.go` 允许列表与测试）。夹具脚本同时把 `ATTOY_SSH_IT_ECHO_PORT`、`ATTOY_SSH_IT_IDENTITY` 写入 `artifacts/ssh-fixture.env`。夹具仅用于本地/CI 测试，不写入诊断包、截图或提交记录。

## 3. 测试组织

- `tests/Attoy.Tests/App/`：主机/终端/工作台/文件面板/编辑器/传输/转发/跳板/安全/监控/AI/MCP/设置/笔记/Headless UI/性能；笔记新增 `S5Batch19NotesCoreTests`/`S5Batch20NotesIntegrationTests`/`S5Batch19NotesHeadlessTests`。
- `Terminal/`、`Ssh/`、`Sync/`、`Storage/`、`Records/`、`Security/`、`Mcp/`、`Ai/`、`Remote/`、`Import/`、`Hosts/`、`Local/`、`Platform/`、`Settings/`。
- Headless UI 使用 `Avalonia.Headless` + Skia（`UseHeadlessDrawing=false`）真实渲染 `MainWindow`、导航、设置、命令面板、文件编辑器行号/高亮；`S4BaselinesTests` 覆盖三页帧抓取、主题调色板/圆角资源、设置搜索定位（分类/子页/卡片）、诊断预览与首窗口渲染/内存日志。
- 视觉基线：`tests/Attoy.Tests/VisualBaselines/{hosts,settings,terminal}.png` 为真实渲染 PNG 基线，同名 `.txt` 记录分辨率与 16×10 灰度粗粒度签名；测试断言非空白、分辨率匹配、PNG 存在与签名平均差 ≤24（`ATTOY_WRITE_BASELINES=1` 可重写基线）。跨平台字体/抗锯齿差异可能影响签名，需在 CI 上观察；这是粗粒度视觉回归，不是逐像素黄金图。
- 性能/基线：`S4BaselinesTests.Performance_baseline_startup_edit_small_transfer_and_stream_throughput` 记录 MainWindow VM 构造、大文件替换、本地小文件原子传输与终端吞吐；Headless 测试额外输出首窗口渲染耗时与托管内存，断言 <10s 与 <768 MiB；`PerformanceBaselineTests` 与 `S30PerformanceBaselineTests` 保持原三条基线；`S4Batch15FixtureTests` 在 e2esshd 夹具下测量并输出 SFTP 512KiB 上传/下载与本地转发吞吐（阈值 0.1/0.05 MiB/s，默认套件跳过）。
- RDP spike PoC（非 .NET 套件）：`./spikes/rdp-poc/run-poc.sh` 输出 `POC_OK`（macOS arm64 已复验）。

## 4. 性能回归基线

```sh
dotnet test Attoy.slnx --no-build --nologo \
  --filter "FullyQualifiedName~PerformanceBaselineTests|FullyQualifiedName~S30PerformanceBaselineTests" \
  --logger "console;verbosity=detailed"
```

| 用例 | 内容 | 断言阈值 | 说明 |
| --- | --- | --- | --- |
| `PerformanceBaselineTests.Terminal_feed_throughput_and_scrollback_stay_bounded` | 120×40 终端、5000 行回滚，约 0.89 MiB 带 SGR 日志 | 回滚 ≤ 5000；耗时 < 20,000 ms | 原有基线 |
| `PerformanceBaselineTests.Config_store_commit_baseline_is_sane` | 100 次带乐观并发校验的主机记录提交 | 耗时 < 15,000 ms | 原有基线 |
| `S30PerformanceBaselineTests.Main_window_view_model_construction_stays_bounded` | 构造 `AppServices` + `MainWindowViewModel` | 耗时 < 10,000 ms | 原有基线 |
| `S4BaselinesTests`（headless/perf） | 主窗口首帧渲染、托管内存、大文件替换、本地 256 KiB 原子传输、8×终端流吞吐 | 首帧 <10s、内存 <768 MiB、替换/传输/吞吐各有阈值 | 新窗口/内存与本地传输 |
| `S4Batch15FixtureTests`（e2esshd） | SFTP 512KiB 上传/下载、本地转发 32KiB 回显往返 | 上传/下载 >0.1 MiB/s、转发 >0.05 MiB/s | gated；控制台输出 `s4_sftp_*` / `s4_forward_*` 指标 |

当前仍缺自动化：帧时间分布、真实网络 RTT 分布（仅有 exec 探测与可注入探测测试）、Windows/Linux 真机运行性能；这些只在手测/外部验证范围。

## 5. CI 与发布验证

- `.github/workflows/ci.yml`：三平台 `restore → build → test → package → smoke`；macOS/Linux 先跑 `tools/e2esshd` 的 `go test ./...` 并启动 e2esshd 夹具跑 gated 测试，Windows 跑默认套件（含 Windows-only DPAPI 与 `.cmd/.bat` CLI shim 测试）；上传 TRX 与产物；macOS smoke 启动二进制并检查 `config.db`，Linux 优先 `xvfb-run`，无显示环境回退 `--version-probe`。
- `.github/workflows/release.yml`：标签/手动触发，三平台构建/测试/打包（可用 secrets 做 macOS 签名/公证与 Windows 签名），发布产物与校验和。
- 仓库内无真实签名/公证/Windows 签名凭据；Windows 真机验证清单见 `docs/windows-validation.md`（尚未在 CI 自动化，未执行项不得标记通过）。
