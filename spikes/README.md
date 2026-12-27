# Spikes

`SshSpike` 是早期对比 SSH.NET 与 Tmds.Ssh 互操作能力的独立验证程序，不进入 `Attoy.slnx` 或应用运行时依赖；当前应用传输层使用 `Tmds.Ssh`（见 [../docs/architecture.md](../docs/architecture.md)）。

使用仓库自带的 `tools/e2esshd` 夹具运行对比：

```sh
./scripts/ssh-fixture.sh start
set -a; source artifacts/ssh-fixture.env; set +a
export PATH="$HOME/.dotnet:$PATH"
dotnet run --project spikes/SshSpike -- \
  --port "$ATTOY_SSH_IT_PORT" --kbi-port "$ATTOY_SSH_IT_KBI_PORT" \
  --jump-port "$ATTOY_SSH_IT_JUMP_PORT" --echo-port "$ATTOY_SSH_IT_ECHO_PORT" \
  --identity "$ATTOY_SSH_IT_IDENTITY"
./scripts/ssh-fixture.sh stop
```

该 spike 项目未纳入主解决方案构建与测试；保留它仅用于手动复现协议库对比实验。
