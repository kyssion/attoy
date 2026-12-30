# Attoy

Attoy 是一个 .NET 10 / Avalonia 12 的跨平台桌面 SSH 终端工作区（macOS / Windows / Linux），整合主机与凭据管理、SSH 连接与多跳/代理、终端与工作区、SFTP/SCP 文件传输、内置编辑器、端口转发、监控、AI 助手、MCP、加密备份与记录级同步。

当前实现状态与完整边界以 [`docs/features.md`](docs/features.md) 为准。

## 当前快照（2026-12-29）

| 指标 | 当前值 |
| --- | --- |
| 构建 | `dotnet build Attoy.slnx`：0 警告 0 错误（`TreatWarningsAsErrors=true`） |
| 默认测试 | 583 通过 + 29 跳过 = **612**（跳过项为 e2esshd gated 测试与 Windows-only 测试） |
| e2esshd 夹具测试 | 611 通过 + 1 跳过（Windows DPAPI）= **612** |
| 代码规模 | `src` 68,957 行 + `tests` 24,647 行 = **93,604 行**（C# + AXAML，不含 bin/obj） |
| 工程规模 | 12 个源码项目 + 1 个测试项目（105 个测试源码文件 + AssemblyInfo、612 个 `[TestMethod]`） |
| 界面与设置 | 12 个可见页面 + 1 个隐藏占位页「笔记」；130 项设置（31 共享 / 99 设备级）、12 个设置分类 |

## 快速开始

需要 .NET 10 SDK（`global.json` 固定 `10.0.405`，允许 latestFeature）；开发机上通常在 `~/.dotnet/dotnet`：

```sh
export PATH="$HOME/.dotnet:$PATH"
dotnet build Attoy.slnx
dotnet test Attoy.slnx
dotnet run --project src/Attoy.App
```

运行 e2esshd 夹具中的 SSH/SFTP/转发/SCP 集成测试：

```sh
./scripts/ssh-fixture.sh start
set -a; source artifacts/ssh-fixture.env; set +a
dotnet test Attoy.slnx --no-build
./scripts/ssh-fixture.sh stop
cd tools/e2esshd && go test ./...
```

常用环境变量：

- `ATTOY_DATA_DIR=/path`：指定数据目录；或使用与可执行文件同目录的可写便携目录 `attoy-data/`。
- `ATTOY_START_PAGE=hosts|terminal|settings|...`：指定启动页。
- `ATTOY_KEYSTORE=file`：强制使用文件密钥库。
- `ATTOY_DISABLE_UPDATE_CHECK=1`：关闭启动时更新检查。
- `ATTOY_WINDOW_LOG=/path/log`：记录窗口/托盘/热键事件，用于冒烟验证。

## 核心能力

- **SSH 与终端**：主机管理、Tmds.Ssh 连接、known_hosts 主机密钥确认、多级跳板/代理/ProxyCommand、四类端口转发、自绘 VT/xterm 终端、多标签/分屏/垂直聚合/工作区模板、Shell 集成（含 PowerShell/WSL 路径映射）、命令块行内折叠/交替底色/右键复制、内联图片（Kitty/iTerm2/SIXEL）、连字/光标拖尾/预测回显/win32-input-mode、`.cast` 录制与 `.mottyrec` 拖放回放、脱敏会话日志与在线命令库。
- **文件工作台**：SFTP/SCP 双栏文件面板、传输中心（并发/续传/文件夹/历史导出）、压缩解压、受限 sudo 提权，以及多标签内置编辑器（15 编码/查找替换/格式化/折叠/行号与当前行高亮/Markdown 预览/磁盘 diff/外部编辑）。
- **安全、备份与同步**：AES-256-GCM + Argon2id 保险库、三平台系统密钥库、应用锁、密钥链/OTP/身份自动填充；`.attoybak` 加密备份；14 类记录级同步（WebDAV、S3、GitHub Gist、Gitee、Gitea/Forgejo、GitLab）。
- **AI 与 MCP**：11 个 AI 服务商预设、7 个本机 CLI 适配器（真实模型目录动态探测/隔离运行/推理档位/登录生命周期）、内置 AI 助手与 20 个工具（审批门/风险分级/脱敏审计、推理档位/思考过程、整条消息复制、输入队列、`@` 笔记上下文、SSH 主机上传确认）；应用内 HTTP MCP、`mcp-serve`/`mcp-bridge` 与 15 个客户端配置预设。
- **监控与互操作**：Linux SSH 资源监控与远程进程工具、17 个主机导入器（含 WindTerm 主密码/UniTerm 加密导出/Netcatty 明文密码确认）与 SSH Config 同步、`attoy://`/`.xsh`/CLI、托盘/全局热键/单实例多窗口、GitHub Releases 更新检查、三平台自包含打包与 CI/Release 流程。

## 当前边界

- 远程连接后端目前只有 SSH（以及本地 PTY）；Telnet、串口、ADB、FTP、Mosh、ET、RDP、VNC、SPICE、X11 转发通道等未实现。
- 远程桌面运行时、容器管理、笔记产品 UI（导航为隐藏占位页）、CNB 同步后端、Web/relay 浏览器版与真实三平台签名/公证未实现或未验证；RDP 仅有 `spikes/rdp-poc/` 的真实 FreeRDP TLS+NLA+位图/输入本机 PoC 与 ADR-007，未接入应用。
- 2026-12-30 深度审计确认 S4 27 项未全部完成：隐私掩码 UI 未生效、主题模糊/动画为死设置、内联图片缺广告/缩放/回滚清理、DECSCUSR 未渲染、触发器高亮/保险库参数/Instant 未接线、AI Inbox/撤销审批无 UI、6 类新导入器 UI 不可达、Headless/图形/性能基线覆盖有限；详见 [`docs/roadmap.md`](docs/roadmap.md) 批次 13。
- i18n：全部 XAML 视图/对话框文案已资源化（785 个三语 key，实时切换），ViewModel/Service 动态状态/错误消息仍有中文 fallback（详见 `docs/i18n-inventory.md`）。
- 其余长尾限制见 [`docs/features.md`](docs/features.md) 的「未实现 / 边界」章节。

## 文档

- [文档索引](docs/README.md)
- [架构说明](docs/architecture.md)
- [当前功能清单与边界](docs/features.md)
- [测试与性能基线](docs/testing.md)
- [打包与分发](docs/packaging.md)
- [架构决策记录](docs/adr/README.md)
