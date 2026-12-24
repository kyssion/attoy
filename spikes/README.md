# Spikes

阶段 0 技术验证代码，不进入应用运行时依赖（不在 `Attoy.slnx` 中）。

## SshSpike

对比 SSH.NET 与 Tmds.Ssh 的互操作能力。使用 Motty 的 `tools/e2esshd` 夹具：

```sh
# 1) 构建夹具（在 motty 仓库）
cd /path/to/motty/tools/e2esshd && go build -o /tmp/e2esshd .

# 2) 启动三个实例（普通、keyboard-interactive、跳板目标）
/tmp/e2esshd 22263 &
E2ESSHD_KBI=1 /tmp/e2esshd 22262 &
/tmp/e2esshd 22261 127.0.0.1:22263 &
# 从 22261 实例日志读取 identity 路径与 echo 端口
```

```sh
# 3) 运行对比
export PATH="$HOME/.dotnet:$PATH"
dotnet run --project spikes/SshSpike -- \
  --port 22261 --kbi-port 22262 --jump-port 22263 \
  --echo-port <echo 端口> --identity <identity 路径>
```

结果与结论记录在 `docs/spikes/ssh-stack.md`。
