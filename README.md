# Attoy

Attoy 是一个 .NET 10 / Avalonia 12 的跨平台桌面 SSH 终端工作区（macOS / Windows / Linux），整合主机与凭据管理、SSH 连接与多跳/代理、终端与工作区、SFTP/SCP 文件传输、内置编辑器、端口转发、监控、AI 助手、MCP、加密备份与记录级同步。

当前实现状态与完整边界以 [`docs/features.md`](docs/features.md) 为准。

## 当前快照（2026-12-31，批次 18）

| 指标 | 当前值 |
| --- | --- |
| 构建 | `dotnet build Attoy.slnx`：0 警告 0 错误（`TreatWarningsAsErrors=true`） |
| 默认测试 | 636 通过 + 33 跳过 = **669**（跳过项为 31 个 e2esshd gated 测试、1 个 Windows-only 测试与 1 个 Windows 脚本化 CLI 测试） |
| e2esshd 夹具测试 | 667 通过 + 2 跳过（Windows DPAPI + Windows 脚本化 CLI 测试）= **669**；`go test ./...` 通过 |
| 代码规模 | `src` 75,655 行 + `tests` 27,940 行 = **103,595 行**（C# + AXAML，不含 bin/obj） |
| 工程规模 | 13 个源码项目 + 1 个测试项目（115 个测试源码文件、669 个 `[TestMethod]`） |
| 界面与设置 | 13 个可见真实页面（含笔记）；131 项设置（33 共享 / 98 设备级）、13 个设置分类；三语资源 4,034 key |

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

- **SSH 与终端**：主机管理（含自动识别链接/SIXEL 三态覆盖）、Tmds.Ssh 连接、known_hosts 主机密钥确认、多级跳板/代理/ProxyCommand、四类端口转发、自绘 VT/xterm 终端、窗格内多标签/分屏/垂直聚合/工作区模板、复制标签/窗格复用 SSH 连接、Shell 集成（含 PowerShell/WSL 路径映射/Remembered Directory/严格空闲提示）、命令块行内折叠/交替底色/右键复制（折叠行不参与搜索/选区/复制）、内联图片（Kitty/iTerm2/SIXEL，SIXEL 广告/主机覆盖/raw RGB·RGBA/缩放/回滚清理）、DECSCUSR 渲染与强制光标、右键实时切换输出字符集、背景图模糊、高亮排序/内置开关/颜色预览、触发器高亮/保险库参数/Instant 行缓冲、连字/光标拖尾/预测回显/win32-input-mode、真实 SSH RTT 采样、`.cast`/`.mottyrec` 写入与回放、脱敏会话日志、命令历史分页与在线命令库。
- **文件工作台**：SFTP/SCP 双栏文件面板与 SFTP 工具栏（刷新/上传/下载/sudo/本地/远程）、传输中心（并发/续传/文件夹/历史导出）、压缩解压、受限 sudo 提权、统一原子替换与终端远程文件链接下载，以及多标签内置编辑器（15 编码/查找替换/增量语法高亮/Markdown profile/格式化/全语言缩进折叠/实时防抖 diff/三方合并/替换预览/Markdown 块锚点/图片拖拽平移/磁盘 diff/外部编辑）。
- **安全、备份与同步**：AES-256-GCM + Argon2id 保险库、三平台系统密钥库、应用锁、密钥链/OTP/身份自动填充；隐私掩码、诊断内容审核预览、日志清理与保留即时生效；`.attoybak` 加密备份；14 类记录级同步（WebDAV、S3、GitHub Gist、Gitee、Gitea/Forgejo、GitLab）。
- **AI 与 MCP**：11 个 AI 服务商预设、7 个本机 CLI 适配器（模型探测/隔离运行/推理档位/登录生命周期/保留手动模型）、内置 AI 助手与 20 个工具（审批门/风险分级/脱敏审计、RunState/Inbox/插话/撤销审批 UI、推理档位/思考过程、整条消息复制、输入队列、`@` 终端与 `@note` 笔记提及、SSH 主机上传确认、本机 AI lifecycle hooks 设置与事件派发）；应用内 HTTP MCP、`mcp-serve`/`mcp-bridge` 与 15 个客户端配置预设。
- **监控与互操作**：Linux SSH 资源监控、全局后台任务调度/队列/进度/按任务取消与监控台/状态栏任务 UI、远程进程工具、17 个主机导入器（含选择器/自动识别/旧编码回退/WindTerm 主密码/UniTerm 加密导出/Netcatty 明文密码确认/Electerm 识别修复）与 SSH Config 同步、`attoy://`/`.xsh`/CLI、托盘/全局热键/单实例多窗口/系统通知点击聚焦回调、GitHub Releases 更新检查、三平台自包含打包与 CI/Release 流程。
- **笔记与工作台**：真实笔记导航页与侧边面板（记录型存储/新建编辑删除/标签/置顶/搜索/脏关闭确认）、窗口/终端/SFTP 三作用域工具栏停靠、侧边面板拖拽独立/回收、窗格内多标签、统一颜色选择器与文件选择器、主题/布局共享持久化；9 个设置分类子 VM（含 `AutomationSettingsViewModel`）与 `SettingsOptionCatalog` 已抽出；`MainWindowViewModel` 继续拆出触发器/通知/终端动作/工作区模板协调器，`TerminalWorkspaceViewModel`/`FileBrowserViewModel` 拆出标签与文件操作协调器/模型；`AppServices` 服务图统一由 `AppServiceFactory.CreateCore` 组装；全局后台任务中心展示运行中/排队/最近任务并支持按任务取消。

## 当前边界

- 远程连接后端目前只有 SSH（以及本地 PTY）；Telnet、串口、ADB、FTP、Mosh、ET、RDP、VNC、SPICE、X11 转发通道等未实现。
- 远程桌面运行时、容器管理、完整笔记产品（NOTE-01/02：文件夹树/版本合并/冲突副本/Markdown 编辑器/文件同步/MCP 工具）、CNB 同步后端、Web/relay 浏览器版与真实三平台签名/公证未实现或未验证；RDP 仅有 `spikes/rdp-poc/` 的真实 FreeRDP TLS+NLA+位图/输入本机 PoC 与 ADR-007，未接入应用。
- 批次 14–18 已闭环大部分 S4 审计缺口（含批次 18 的自动化子 VM、主窗口/终端/文件工作台拆分、后台任务调度器、Kitty zlib/查询/放置/裁剪/删除扩展与 24 个新增 fuzz 语料、真实 opencode 本地 mock 互调、Windows `.cmd/.bat` CLI shim 启动、WSL 发行版输出解析、Headless 全页面/设置分类可访问名称与焦点/语言/主题/缩放回归、C#/域项目动态 i18n 全量迁移）；仍未完成/未验证的外部边界以 [`docs/roadmap.md`](docs/roadmap.md) 批次 18 为准（Windows/WSL/PowerShell/ConPTY/IME 真机、其余第三方 CLI、三平台无障碍/高对比/缩放真机、Windows CI e2esshd 夹具、ZMODEM 等）。
- i18n：全部 XAML 视图/对话框与 C#/域项目用户可见动态文案已资源化（4,034 个三语 key；`scripts/i18n-audit.py` 显示仅余 59 个/43 个唯一逻辑/协议/检测用中文字面量，详见 `docs/i18n-inventory.md`；AI 辅助翻译已做三语占位符/空值校验，正式发布前仍建议人工校对术语与长度）。
- 其余长尾限制见 [`docs/features.md`](docs/features.md) 的「未实现 / 边界」章节。

## 文档

- [文档索引](docs/README.md)
- [架构说明](docs/architecture.md)
- [当前功能清单与边界](docs/features.md)
- [测试与性能基线](docs/testing.md)
- [打包与分发](docs/packaging.md)
- [架构决策记录](docs/adr/README.md)
- [Windows 手工验证清单](docs/windows-validation.md)
- [待办清单（TODO）](TODO.md)
