# 构建、测试与性能基线

> 快照日期：2026-12-30（批次 14 后实测）。命令默认在仓库根目录执行；需要 .NET 10 SDK（`global.json`：`10.0.405`，rollForward latestFeature）。

## 1. 当前验证结果

| 项 | 结果 |
| --- | --- |
| 构建 | `dotnet build Attoy.slnx --nologo`：**0 警告 0 错误**（`TreatWarningsAsErrors=true`） |
| 默认测试 | **594 通过 + 29 跳过 = 623**（跳过为 e2esshd gated 测试与 Windows-only 测试） |
| e2esshd 夹具测试 | **622 通过 + 1 跳过 = 623**（仅 Windows DPAPI 测试跳过） |
| 测试源码 | 107 个 `.cs` 文件（含 AssemblyInfo），623 个 `[TestMethod]` |
| 代码规模 | `src` 71,553 行 + `tests` 25,610 行 = **97,163 行**（C# + AXAML，不含 bin/obj；`spikes/rdp-poc` 不计入） |
| 源码文件 | `src` 329 个 C#/AXAML 文件 + 107 个测试 `.cs` = 436 文件；12 个源码项目 |
| 设置/资源 | 130 项设置（33 共享 / 97 设备）；三语资源 835 key；13 个设置分类 |

默认跳过的 29 项 = 28 项 e2esshd 夹具相关集成/契约测试（设置 `ATTOY_SSH_IT_*` 后运行）+ 1 项 Windows-only DPAPI 测试（在 macOS 上跳过）。

> 测试覆盖边界（批次 14 更新）：本批新增测试覆盖隐私掩码真实列表刷新、主机三态覆盖、SIXEL 广告/关闭、内联图片 RGB/RGBA 解码与缩放/删除/回滚清理、DECSCUSR 强制样式、命令块范围平移/清理、触发器 Instant/行缓冲/VaultParameter/高亮事件、高亮排序/内置开关/颜色与触发器 UI 字段、Remembered Directory/严格空闲提示、命令历史分页、`.mottyrec` 写入/回放往返、后台快捷命令完成事件基础、语法增量缓存/Markdown 高亮/CSS 词法格式化、实时防抖 diff/三方合并/替换预览/保存错误分类/原子上传、Markdown 块锚点与 HTML section、AI UI 绑定状态/模型保留/Codex 档位/Unix 脚本化 CLI 进程、导入器识别/GB18030、隐私/设置/主题资源等。
>
> 仍未自动化覆盖/未验证边界：真实第三方 CLI（claude/codex/opencode 等）互调、真实 Windows/WSL/PowerShell 与 ConPTY/IME、真实第三方云端点与签名公证、SFTP/转发吞吐基准、所有新对话框/快捷键/焦点的逐一 Headless 交互回归、AI lifecycle hooks、原生系统通知点击聚焦；Windows CI 仅跑默认套件，不启动 e2esshd 夹具（见 `docs/windows-validation.md`）。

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

- `tests/Attoy.Tests/App/`：主机/终端/工作台/文件面板/编辑器/传输/转发/跳板/安全/监控/AI/MCP/设置/Headless UI/性能；本批新增 `S4Batch14ClosureTests`。
- `Terminal/`、`Ssh/`、`Sync/`、`Storage/`、`Records/`、`Security/`、`Mcp/`、`Ai/`、`Remote/`、`Import/`、`Hosts/`、`Local/`、`Platform/`、`Settings/`。
- Headless UI 使用 `Avalonia.Headless` + Skia（`UseHeadlessDrawing=false`）真实渲染 `MainWindow`、导航、设置、命令面板、文件编辑器行号/高亮；`S4BaselinesTests` 覆盖三页帧抓取、主题调色板/圆角资源、设置搜索定位（分类/子页/卡片）、诊断预览与首窗口渲染/内存日志。
- 视觉基线：`tests/Attoy.Tests/VisualBaselines/{hosts,settings,terminal}.png` 为真实渲染 PNG 基线，同名 `.txt` 记录分辨率与 16×10 灰度粗粒度签名；测试断言非空白、分辨率匹配、PNG 存在与签名平均差 ≤24（`ATTOY_WRITE_BASELINES=1` 可重写基线）。跨平台字体/抗锯齿差异可能影响签名，需在 CI 上观察；这是粗粒度视觉回归，不是逐像素黄金图。
- 性能/基线：`S4BaselinesTests.Performance_baseline_startup_edit_small_transfer_and_stream_throughput` 记录 MainWindow VM 构造、大文件替换、本地小文件原子传输与终端吞吐；Headless 测试额外输出首窗口渲染耗时与托管内存，断言 <10s 与 <768 MiB；`PerformanceBaselineTests` 与 `S30PerformanceBaselineTests` 保持原三条基线。SFTP/转发吞吐尚未纳入自动化基准。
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
| `S4BaselinesTests`（headless/perf） | 主窗口首帧渲染、托管内存、大文件替换、本地 256 KiB 原子传输、8×终端流吞吐 | 首帧 <10s、内存 <768 MiB、替换/传输/吞吐各有阈值 | 新增首窗口/内存与本地传输；SFTP/转发吞吐仍待补 |

当前仍缺自动化：帧时间分布、SFTP 小文件吞吐、端口转发吞吐、真实网络 RTT 测量、Windows/Linux 运行性能；这些只在手测/外部验证范围。

## 5. CI 与发布验证

- `.github/workflows/ci.yml`：三平台 `restore → build → test → package → smoke`；macOS/Linux 启动 e2esshd 夹具跑 gated 测试，Windows 跑默认套件；上传 TRX 与产物；macOS smoke 启动二进制并检查 `config.db`，Linux 优先 `xvfb-run`，无显示环境回退 `--version-probe`。
- `.github/workflows/release.yml`：标签/手动触发，三平台构建/测试/打包（可用 secrets 做 macOS 签名/公证与 Windows 签名），发布产物与校验和。
- 仓库内无真实签名/公证/Windows 签名凭据；Windows 真机验证清单见 `docs/windows-validation.md`（尚未在 CI 自动化，未执行项不得标记通过）。
