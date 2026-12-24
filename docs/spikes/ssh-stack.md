# 阶段 0 Spike：SSH 栈对比（SSH.NET vs Tmds.Ssh）

> 日期：2026-12-24
> 环境：macOS arm64，.NET 10.0.405；服务端为 Motty 自带测试夹具 `tools/e2esshd`（OpenSSH 兼容的 loopback SSH 服务器，password `secret`、加密 Ed25519 身份 `key-secret`、SFTP fixture、echo 端点、`E2ESSHD_KBI=1` 多问题 keyboard-interactive、允许 direct-tcpip 跳板到第二个 fixture）。
> 复现：启动 3 个 e2esshd 实例（主 22261、KBI 22262、跳板目标 22263），用主实例日志中的 identity 与 echo 端口运行：

```sh
export PATH="$HOME/.dotnet:$PATH"
dotnet run --project spikes/SshSpike -- \
  --port 22261 --kbi-port 22262 --jump-port 22263 \
  --echo-port <e2esshd echo 端口> --identity <e2esshd identity 路径>
```

## 包与许可

| 库 | 版本 | 许可 | 包体 API 概况 |
| --- | --- | --- | --- |
| SSH.NET (`Renci.SshNet`) | 2026.0.1 | MIT | 成熟、同步为主（含部分 async）、`SshClient`/`SftpClient`/`ForwardedPortLocal`/`ForwardedPortRemote`、`PrivateKeyFile`（OpenSSH/PuTTY 解析）、`HostKeyReceived` 事件、keyboard-interactive/SSH agent 认证 |
| Tmds.Ssh | 0.91.0 | MIT | 现代 `async` 全链路；`SshClientSettings`（凭据列表、host auth 回调、known_hosts 文件、算法列表、agent/X11 转发、Proxy、auto-reconnect、environment、keepalive）、`SshConfigSettings`（ssh_config 解析、ProxyJump/StrictHostKeyChecking/IdentitiesOnly 等 30+ 选项）、`SshAgentCredentials`/`CertificateCredential`/`KerberosCredential`/`KeyboardInteractiveCredential`/`PasswordCredential`/`PrivateKeyCredential`、SFTP 目录上传下载、本地/远程/SOCKS 转发、`StartSocksForwardAsync`、`OpenTcpConnectionAsync` |

## 实测结果（15/15 通过）

| 库 | 场景 | 结果 | 细节 |
| --- | --- | --- | --- |
| SSH.NET | password | PASS | 连接 + 交互 shell 标记输出 + 主机指纹回调 |
| SSH.NET | private-key | PASS | 带口令 Ed25519 私钥 |
| SSH.NET | keyboard-interactive | PASS | 同轮多问题（Password + Verification code） |
| SSH.NET | sftp | PASS | 列目录、读 `alpha.txt`、上传/读回/删除（工作目录相对路径） |
| SSH.NET | local-forward | PASS | `ForwardedPortLocal` → echo 返回 `HELLO` |
| SSH.NET | remote-forward | PASS | `ForwardedPortRemote` → server 监听端 → echo 返回 `REMOTE` |
| SSH.NET | jump-forward | PASS | 经 direct-tcpip 本地转发连接第二台 SSH 服务器并取到其主机指纹 |
| Tmds.Ssh | password | PASS | 连接 + shell 标记 + `HostAuthentication` 回调取得 `SHA256FingerPrint` |
| Tmds.Ssh | private-key | PASS | 带口令 Ed25519 私钥 + shell 标记 |
| Tmds.Ssh | keyboard-interactive | PASS | `KeyboardInteractiveCredential` 回答多问题 |
| Tmds.Ssh | sftp | PASS | `OpenSftpClientAsync` 列目录、读、`UploadFileAsync`、读回、删除 |
| Tmds.Ssh | local-forward+remote-dns | PASS | `StartForwardAsync` + `RemoteHostEndPoint("echo.gop.test", port)` 证明远端 DNS 解析；返回 `HELLO` |
| Tmds.Ssh | remote-forward | PASS | `StartRemoteForwardAsync` + `RemoteIPListenEndPoint`；返回 `REMOTE` |
| Tmds.Ssh | socks-forward | PASS | `StartSocksForwardAsync`；手工 SOCKS5 CONNECT 到 `echo.gop.test` 成功 |
| Tmds.Ssh | jump-forward | PASS | 经 direct-tcpip 本地转发连接第二台 SSH 服务器并执行 shell |

（另：Tmds.Ssh 的 API 还直接提供 `SshConfigSettings` + ssh_config 解析/`ProxyJump`、`ForwardAgent`、`ForwardX11`、`SshAgentCredentials`、`CertificateCredential`、`KerberosCredential`、`UserKnownHostsFilePaths`/`GlobalKnownHostsFilePaths`、`UpdateKnownHostsFileAfterAuthentication`、`HostAuthentication` 回调与算法列表；本次仅实测上表场景。）

## 结论与决策建议

1. **首选 `Tmds.Ssh 0.91.0`（MIT）作为 SSH 传输/连接层**：原生 async、API 覆盖面最接近 Motty 需求（known_hosts 文件与回调、凭据类型、agent/X11 转发、SshConfig/ProxyJump、SOCKS 转发、SFTP 目录传输、算法配置），本次 8 个场景全部通过；相比 SSH.NET 同步模型更适合终端并发与取消（CancellationToken）。
2. **保留 SSH.NET 作为备选/特定解析辅助**：若后续发现 Tmds.Ssh 在 PPK/安全密钥/旧算法/边界兼容上缺口，可用 SSH.NET `PrivateKeyFile` 解析 PPK 或切换/封装；对外暴露 Attoy 自己的 `Attoy.Protocols.Ssh` 抽象（`SshConnection`/`SshChannel`/`PortForward`/`SftpBackend`），避免业务层直接绑定库 API。
3. **暂不自研 SSH 传输层**：当前阶段没有必要；阶段 1 使用 Tmds.Ssh，仅把缺口做成适配器。
4. **仍需在阶段 1 验证的缺口**（列入 Sprint）：
   - PuTTY `.ppk` v2/v3（含 Argon2id）解析/转换为 Tmds.Ssh 可用的私钥（若库不支持则用 `PrivateKeyFile`/BouncyCastle 辅助）；
   - 自定义 `ssh-agent` socket/Windows 命名管道、1Password/Bitwarden agent、`sk-*` 安全密钥（OpenSSH `ssh-agent`/`ssh-sk-helper` + 隐藏 askpass）与 agent 转发；
   - 主机证书 `@cert-authority` 与用户证书（`CertificateCredential`）互操作；known_hosts `accept-new`/`trust once`/changed 回调流程；
   - 跳板多级链与 ProxyCommand 子进程桥接（Tmds `Proxy`/`SshConfigSettings` 能力确认 + 自定义实现）；
   - 密码/口令提示、多轮 keyboard-interactive 的 UI 桥接与取消；自动重连/共享连接/多通道复用行为；
   - 终端 shell 流式吞吐、窗口 resize、`WriteAsync`/`ReadAsync` 背压与二进制透明性（UTF-8/宽字符边界由终端层处理）；
   - 旧服务器算法兼容（TLS? 无关；SSH KEX/cipher/hostkey 列表配置）。
5. **实施约定**：Tmds.Ssh 0.91 仍是 0.x 版本，必须在 `Directory.Packages.props` 或 csproj 精确锁定版本，并封装在内部适配层；升级前跑本 spike 与互操作回归。
