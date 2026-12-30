# 构建、测试与性能基线

> 快照日期：2026-12-30。命令默认在仓库根目录执行；需要 .NET 10 SDK（`global.json`：`10.0.405`，rollForward latestFeature）。批次 13 审计后测试数字未变；注意“测试全绿”不等于 S4 27 项端到端完成（见下文限制说明与 `docs/roadmap.md` 批次 13）。

## 1. 当前验证结果

| 项 | 结果 |
| --- | --- |
| 构建 | `dotnet build Attoy.slnx`：**0 警告 0 错误**（`TreatWarningsAsErrors=true`） |
| 默认测试 | **583 通过 + 29 跳过 = 612**（跳过为 e2esshd gated 测试与 Windows-only 测试） |
| e2esshd 夹具测试 | **611 通过 + 1 跳过 = 612**（仅 Windows DPAPI 测试跳过；本轮已复验） |
| 测试文件 | 105 个（不含 AssemblyInfo），612 个 `[TestMethod]` |
| 代码规模 | `src` 68,957 行 + `tests` 24,647 行 = **93,604 行**（C# + AXAML，不含 bin/obj） |
| 源码项目 | 12 个（见 [architecture.md](architecture.md)） |

默认跳过的 29 项 = 28 项 e2esshd 夹具相关集成/契约测试（设置 `ATTOY_SSH_IT_*` 后运行）+ 1 项 Windows-only DPAPI 测试（在 macOS 上跳过）。

> 测试覆盖边界（2026-12-30 审计）：`S4AuditClosureTests` 及 S4 批次测试多为 ViewModel/服务/解析/Planner 级单测；未覆盖 XAML 语言绑定刷新、隐私掩码列表渲染、导入器选择/自动识别 UI、内联补全接受按键、后台快捷命令完成通知、主题模糊/动画/调色应用、触发器高亮/保险库参数/Instant 语义、DECSCUSR 渲染、内联图片回滚清理等。测试通过不代表这些用户可见闭环已完成。

## 2. 常用命令

```sh
export PATH="$HOME/.dotnet:$PATH"

# 构建
dotnet build Attoy.slnx

# 默认测试（快速单测/VM/Headless；gated 自动跳过）
dotnet test Attoy.slnx --no-build --nologo

# 启用 e2esshd 夹具后全量测试
./scripts/ssh-fixture.sh start
set -a; source artifacts/ssh-fixture.env; set +a
dotnet test Attoy.slnx --no-build --nologo
./scripts/ssh-fixture.sh stop

# 只跑某个测试类
dotnet test Attoy.slnx --no-build --nologo \
  --filter "FullyQualifiedName~S34EditorFoldTests" --logger "console;verbosity=detailed"

# Go 测试夹具自身测试
(cd tools/e2esshd && go test ./...)
```

e2esshd 夹具由 `scripts/ssh-fixture.sh` 用 Go 构建并启动 5 个 loopback 实例：

- `main`（`ATTOY_SSH_IT_PORT`）：SSH/SFTP/密码+Ed25519/多问题 KBI/SFTP fixture/远端命令执行，允许 direct-tcpip 跳板到 jump 实例；
- `kbi`（`ATTOY_SSH_IT_KBI_PORT`）：多问题 keyboard-interactive；
- `jump`（`ATTOY_SSH_IT_JUMP_PORT`）与 `jump2`（`ATTOY_SSH_IT_JUMP2_PORT`）：一跳/两跳跳板；
- `scp-only`（`ATTOY_SSH_IT_SCP_PORT`）：拒绝 SFTP 子系统，仅接受限定 SCP/列表/重命名/删除等命令，用于 SCP 回退与 SCP-only 兼容测试。

夹具脚本同时把 `ATTOY_SSH_IT_ECHO_PORT`、`ATTOY_SSH_IT_IDENTITY` 写入 `artifacts/ssh-fixture.env`。夹具仅用于本地/CI 测试，不写入诊断包、截图或提交记录。

## 3. 测试组织

`tests/Attoy.Tests` 按域组织：

- `App/`：主机/终端/工作台/文件面板/编辑器/传输中心/转发/跳板/安全/监控/AI/MCP/设置页/Headless UI/性能回归等 ViewModel 与集成测试；
- `Terminal/`：VT 解析、输入编码、配色、选区/搜索、协议 fixture 与模糊语料；
- `Ssh/`：known_hosts、PPK 转换、ProxyTunnelBridge、e2esshd 会话/SCP 后端集成测试（gated）；
- `Sync/`：`.attoybak` 备份/恢复、记录级同步、6 后端契约、Motty 只读导入；
- `Storage/`、`Records/`：ConfigStore SQLite/并发/合并/墓碑/快照/JSON 补丁/HLC；
- `Security/`：保险库、Argon2id、密钥库（含 Windows DPAPI 平台测试）；
- `Mcp/`：MCP 协议、HTTP 服务、stdio、令牌、访问级别与审计；
- `Ai/`：AI 客户端、推理档位与思考解析、工具、审批、附件、CLI 适配器、审计、联网工具；
- `Remote/`：远程资源采样/进程命令解析；
- `Import/`：主机导入器、SSH Config 双向同步；
- `Hosts/`、`Local/`、`Platform/`、`Settings/`：主机/本地 PTY/数据目录/设置注册表。

关键特性测试示例：S4 新主题/工具栏/侧边面板/终端图片与触发器/Mottyrec/导入器/AI 上下文与上传/安全隐私/RDP spike/Headless 三页面基线/性能基线；S4 审计闭环 `S4AuditClosureTests`（XAML i18n 785 key 与运行时切换、命令块 fallback/预测回显、会话日志脱敏与命令库缓存、垂直标签自动收起/工具栏偏好/侧边面板真实内容、CLI 动态模型探测与推理档位、SSH 附件不覆盖上传、SQL/CSS 格式化与冲突合并/重试保存、WindTerm/UniTerm/Netcatty 解锁与密码仅入保险库）；编辑器（15 编码/查找替换/行操作/磁盘 diff/外部编辑器/Markdown 预览含行内图片·安全 HTML·代码高亮·查找/多标签/缩进与配对/智能 Enter/行号与当前行高亮/代码折叠/格式格式化）、文件（传输中心/文件夹传输/续传/压缩解压/属性/书签同步/重命名冲突/强制删除/文件名校验/本地拖出/固定下载目录/另存为/保留时间/sudo 后端）、安全（保险库/密钥链/OTP/自动填充/登录步骤）、AI/MCP（工具审批/CLI/联网/MCP HTTP/stdio/令牌）、终端（VT/配色/协议/IME/鼠标/查找/选区）。

Headless UI 测试使用 `Avalonia.Headless` + Skia 真实渲染 `MainWindow`、导航、设置、命令面板、截图帧与 `FileEditorView` 行号/高亮显示；默认 `UseHeadlessDrawing=false`。

RDP spike 真实 PoC（非 .NET 自动化套件）：`./spikes/rdp-poc/run-poc.sh` 使用 FreeRDP 3.35 原生客户端与本地 TLS+NLA 脚本化服务器，验证 NLA 凭据、GDI 位图像素、键盘/鼠标输入；本机 macOS arm64 已通过并输出 `POC_OK`（边界见 ADR-007/README）。

## 4. 性能回归基线

入口：

```sh
dotnet test Attoy.slnx --no-build --nologo \
  --filter "FullyQualifiedName~PerformanceBaselineTests|FullyQualifiedName~S30PerformanceBaselineTests" \
  --logger "console;verbosity=detailed"
```

回归门槛与最近本机实测（2026-12-27，macOS arm64，Debug 测试构建；仅作参考，CI 机器会波动）：

| 用例 | 内容 | 断言阈值 | 最近实测 |
| --- | --- | --- | --- |
| `PerformanceBaselineTests.Terminal_feed_throughput_and_scrollback_stay_bounded` | 120×40 终端、5000 行回滚，约 0.89 MiB 带 SGR 日志 | 回滚 ≤ 5000；耗时 < 20,000 ms | 0.89 MiB / 175 ms |
| `PerformanceBaselineTests.Config_store_commit_baseline_is_sane` | 100 次带乐观并发校验的主机记录提交 | 耗时 < 15,000 ms | 4 ms |
| `S30PerformanceBaselineTests.Main_window_view_model_construction_stays_bounded` | 构造 `AppServices` + `MainWindowViewModel`（不启动窗口/不恢复会话） | 耗时 < 10,000 ms | 112 ms |

Headless UI 冒烟覆盖真实窗口渲染 + 导航 + 设置 + 命令面板 + 截图帧；该测试未设置独立耗时门槛，不计入上面的 3 个性能用例。`S4BaselinesTests` 的三页“视觉基线”只保存 `1180x760` 尺寸文本而非图像；性能计时为 VM 构造、大文件替换、本地文件复制和终端吞吐，不含启动到首窗口、SFTP 小文件、转发吞吐/内存；新页面/对话框/快捷键/焦点仍缺 Headless 断言。

当前性能基线只覆盖终端解析/回滚、SQLite 提交与主窗口 VM 构造；尚未建立帧时间、启动到首窗口、SFTP 吞吐、转发吞吐、内存占用、加解密耗时等自动化基准。

## 5. CI 与发布验证

- `.github/workflows/ci.yml`：三平台（macOS/Ubuntu/Windows）`restore → build → test → package → smoke`；macOS/Linux 启动 e2esshd 夹具跑 gated 测试，Windows 跑默认套件；上传 TRX 与打包产物；失败用例以 GitHub annotation 输出；macOS smoke 启动二进制并检查 `config.db`，Linux 优先 `xvfb-run`，无显示环境回退 `--version-probe`。
- `.github/workflows/release.yml`：`v*` 标签或手动触发，三平台构建/测试/打包（读取可选 macOS 签名/公证与 Windows 签名 secrets），通过 `softprops/action-gh-release` 发布产物与校验和。
- 仓库内不包含真实签名/公证/Windows 签名凭据；本地环境无凭据时 macOS 使用 ad-hoc 签名并跳过公证。
