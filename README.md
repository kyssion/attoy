# Attoy

Attoy 是一个 .NET 10 / Avalonia 12 的跨平台桌面 SSH 终端工作区（macOS / Windows / Linux），整合主机与凭据管理、SSH 连接与多跳/代理、终端与工作区、SFTP/SCP 文件传输、内置编辑器、端口转发、监控、AI 助手、MCP、加密备份与记录级同步。

当前实现状态与完整边界以 [`docs/features.md`](docs/features.md) 为准。

## 当前快照（2026-12-30，批次 14）

| 指标 | 当前值 |
| --- | --- |
| 构建 | `dotnet build Attoy.slnx`：0 警告 0 错误（`TreatWarningsAsErrors=true`） |
| 默认测试 | 594 通过 + 29 跳过 = **623**（跳过项为 e2esshd gated 测试与 Windows-only 测试） |
| e2esshd 夹具测试 | 622 通过 + 1 跳过（Windows DPAPI）= **623** |
| 代码规模 | `src` 71,553 行 + `tests` 25,610 行 = **97,163 行**（C# + AXAML，不含 bin/obj） |
| 工程规模 | 12 个源码项目 + 1 个测试项目（106 个测试源码文件 + AssemblyInfo、623 个 `[TestMethod]`） |
| 界面与设置 | 12 个可见页面 + 1 个隐藏占位页「笔记」；130 项设置（33 共享 / 97 设备级）、13 个设置分类；三语资源 835 key |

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

- **SSH 与终端**：主机管理（含自动识别链接/SIXEL 三态覆盖）、Tmds.Ssh 连接、known_hosts 主机密钥确认、多级跳板/代理/ProxyCommand、四类端口转发、自绘 VT/xterm 终端、多标签/分屏/垂直聚合/工作区模板、Shell 集成（含 PowerShell/WSL 路径映射/Remembered Directory/严格空闲提示）、命令块行内折叠/交替底色/右键复制、内联图片（Kitty/iTerm2/SIXEL，SIXEL 广告/主机覆盖/raw RGB·RGBA/缩放/回滚清理）、DECSCUSR 渲染与强制光标、背景图模糊、高亮排序/内置开关/颜色预览、触发器高亮/保险库参数/Instant 行缓冲、连字/光标拖尾/预测回显/win32-input-mode、`.cast`/`.mottyrec` 写入与回放、脱敏会话日志、命令历史分页与在线命令库。
- **文件工作台**：SFTP/SCP 双栏文件面板、传输中心（并发/续传/文件夹/历史导出）、压缩解压、受限 sudo 提权、统一原子替换与终端远程文件链接下载，以及多标签内置编辑器（15 编码/查找替换/增量语法高亮/Markdown profile/格式化/折叠/实时防抖 diff/三方合并/替换预览/Markdown 块锚点/图片拖拽平移/磁盘 diff/外部编辑）。
- **安全、备份与同步**：AES-256-GCM + Argon2id 保险库、三平台系统密钥库、应用锁、密钥链/OTP/身份自动填充；隐私掩码、诊断内容审核预览、日志清理与保留即时生效；`.attoybak` 加密备份；14 类记录级同步（WebDAV、S3、GitHub Gist、Gitee、Gitea/Forgejo、GitLab）。
- **AI 与 MCP**：11 个 AI 服务商预设、7 个本机 CLI 适配器（模型探测/隔离运行/推理档位/登录生命周期/保留手动模型）、内置 AI 助手与 20 个工具（审批门/风险分级/脱敏审计、RunState/Inbox/插话/撤销审批 UI、推理档位/思考过程、整条消息复制、输入队列、`@` 终端与 `@note` 笔记提及、SSH 主机上传确认）；应用内 HTTP MCP、`mcp-serve`/`mcp-bridge` 与 15 个客户端配置预设。
- **监控与互操作**：Linux SSH 资源监控与远程进程工具、17 个主机导入器（含选择器/自动识别/旧编码回退/WindTerm 主密码/UniTerm 加密导出/Netcatty 明文密码确认）与 SSH Config 同步、`attoy://`/`.xsh`/CLI、托盘/全局热键/单实例多窗口、GitHub Releases 更新检查、三平台自包含打包与 CI/Release 流程。

## 当前边界

- 远程连接后端目前只有 SSH（以及本地 PTY）；Telnet、串口、ADB、FTP、Mosh、ET、RDP、VNC、SPICE、X11 转发通道等未实现。
- 远程桌面运行时、容器管理、笔记产品 UI（导航为隐藏占位页）、CNB 同步后端、Web/relay 浏览器版与真实三平台签名/公证未实现或未验证；RDP 仅有 `spikes/rdp-poc/` 的真实 FreeRDP TLS+NLA+位图/输入本机 PoC 与 ADR-007，未接入应用。
- 批次 14 已修复批次 13 审计发现的大部分高频闭环（隐私掩码、主题调色板/预览/模糊、内联图片/广告/回滚清理、DECSCUSR、触发器高亮/保险库参数/Instant、AI UI/导入器选择与识别、Markdown/语法缓存/实时 diff/三方合并/原子上传、真实 PNG 视觉基线等）；仍未完成/未验证的边界以 [`docs/roadmap.md`](docs/roadmap.md) 批次 14 为准（C# 动态 i18n、Windows/WSL/真实第三方 CLI 验证、AI hooks、窗口/SFTP 工具栏停靠、侧边面板拖拽手势、窗格内多标签、ZMODEM 等）。
- i18n：全部 XAML 视图/对话框文案已资源化（835 个三语 key，实时切换，机器翻译待人工校对），ViewModel/Service 动态状态/错误消息仍有约 2,800 个中文 fallback（详见 `docs/i18n-inventory.md`）。
- 其余长尾限制见 [`docs/features.md`](docs/features.md) 的「未实现 / 边界」章节。

## 文档

- [文档索引](docs/README.md)
- [架构说明](docs/architecture.md)
- [当前功能清单与边界](docs/features.md)
- [测试与性能基线](docs/testing.md)
- [打包与分发](docs/packaging.md)
- [架构决策记录](docs/adr/README.md)
- [Windows 手工验证清单](docs/windows-validation.md)
