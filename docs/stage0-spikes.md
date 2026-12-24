# 阶段 0 技术验证追踪

> 对应 `docs/attoy-migration-plan.md` 第 4.1 节。每项 spike 完成后在此记录结论与证据，并同步更新迁移方案。

| # | Spike | 状态 | 当前进展 / 下一步 |
| --- | --- | --- | --- |
| 1 | SSH 栈（SSH.NET vs Tmds.Ssh，含 agent/SFTP/转发/跳板/known_hosts） | **已完成**（见 `docs/spikes/ssh-stack.md`） | 15/15 场景通过（密码/加密 Ed25519/多问题 keyboard-interactive/SFTP/本地·远程·SOCKS 转发/经 direct-tcpip 跳板）；**决策：首选 Tmds.Ssh 0.91.0（MIT），SSH.NET 作为备选/PPK 解析辅助，暂不自研传输层**；待验证：PPK/FIDO2/自定义 agent/主机证书/ProxyCommand 子进程/多级跳板链/吞吐与背压 |
| 2 | Avalonia 自绘终端 + Porta.Pty/ConPTY + 中文 IME + 空闲不重绘 | 进行中（核心链路、交互与配色已补齐） | 已完成：自绘 `TerminalControl` 网格渲染（SGR/256 色/属性/光标）、键盘输入编码、`Attoy.Terminal` 模拟核心、Porta.Pty 本地 Shell、resize 同步、本地终端页面、多标签工作区、回滚查看、鼠标选择/双击选词/复制粘贴、粘贴审查、内置终端配色方案与深浅外观联动；剩余：中文 IME 候选窗口位置与预编辑、高 DPI、空闲不重绘验证 |
| 3 | 终端协议一致性测试套件（Motty `internal/term/testdata`） | 未开始 | 盘点 testdata 格式，建立可重复运行的协议用例框架 |
| 4 | RDP 路线（FreeRDP ABI vs 移植 rdpcore） | 未开始 | 评估 FreeRDP 动态库可用性/许可/包体；决定阶段 3 RDP 范围 |
| 5 | 系统密钥库 / 应用锁三平台 PoC（Keychain / CredMan / Secret Service、Touch ID / Hello） | 未开始 | macOS 先验证 Security.framework SecItem + LocalAuthentication P/Invoke |
| 6 | 记录模型 / 保险库 / 同步 / Motty 导入 PoC | 进行中（保险库已完成 PoC） | 已完成：记录模型、HLC、SQLite 存储、设置服务、主机模型/目录；**保险库**（AES-256-GCM、Argon2id 主密码、macOS Keychain CLI/文件密钥存储、原子 0600 写入、连接对话框预填与保存、设置页主密码设置/修改/解锁/移除与锁定）；待做：WebDAV/S3 同步 PoC、Motty `config.db` 只读导入器、Windows DPAPI/Linux Secret Service 原生提供方 |
| 7 | 打包/更新 PoC（Velopack、签名/公证、三平台安装包） | 未开始 | 在 CI 或本机验证 Velopack 与 macOS 签名流程 |

## 环境信息（2026-12-24）

- macOS arm64（Darwin 27.3.0），.NET SDK 10.0.405，Avalonia 12.2.2，Microsoft.Data.Sqlite 10.0.9（SQLitePCLRaw.bundle_e_sqlite3 2.1.13，已规避 GHSA-2m69-gcr7-jv3q）
- 构建：`export PATH="$HOME/.dotnet:$PATH"; dotnet build Attoy.slnx`，测试 157 项（默认 149 通过 + 8 SSH 集成测试待 e2esshd 环境）。
- SSH spike：`spikes/SshSpike`（SSH.NET 2026.0.1 + Tmds.Ssh 0.91.0）15/15 通过，详见 `docs/spikes/ssh-stack.md`。
