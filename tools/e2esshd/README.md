# e2esshd

Attoy 集成测试使用的自包含 SSH/SFTP/转发 Go 夹具（来源与许可见 `NOTICE.md`）。仅监听回环，切勿暴露到公网。

`scripts/ssh-fixture.sh` 会构建并启动 5 个实例，并把端口与临时身份路径写入 `artifacts/ssh-fixture.env`（`ATTOY_SSH_IT_*` 变量）。默认行为：

- 任意用户均可使用密码 `secret` 登录；启动日志会打印临时 Ed25519 私钥路径，口令 `key-secret`；
- 在真实 PTY 中运行 `/bin/bash --norc`，提供可写 SFTP fixture（含 `alpha.txt` 与 `docs/guide.txt`）；
- 提供回环大写 echo 端点，用于本地/远程/SOCKS5/HTTP CONNECT 转发测试；
- `direct-tcpip` 仅允许回环目标；端口参数 2 可指定跳板目标（可串联为两跳）；
- 固定资源监控协议 `# motty-stats-v2` 返回确定性的 CPU/内存/网络数据。

常用环境变量（其余开关见源码与 `go test ./...`）：

- `E2E_ALLOW_EXEC=1`：允许任意 exec 命令（Shell 集成、远程命令等测试）；
- `E2ESSHD_KBI=1`：改用多问题 keyboard-interactive（接受 `secret` 与 `123456`）；
- `E2E_NO_SFTP=1`：拒绝 SFTP 子系统，仅接受 SCP 与限定文件命令（SCP 回退测试）；
- `E2E_X11=1`、`E2E_AGENTFWD=1`：X11 / agent 转发协议实验模式。

直接运行：

```sh
cd tools/e2esshd
go test ./...
go build -o /tmp/e2esshd .
/tmp/e2esshd 2222
```
