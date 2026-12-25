# Attoy 性能基线

> 版本：2026-12-25（S2-0 建立）
> 范围：轻量、可重复的回归门槛，避免阶段 2+ 功能叠加造成明显性能退化；不是生产级基准测试框架。

## 测试入口

```sh
export PATH="$HOME/.dotnet:$PATH"
dotnet test Attoy.slnx --filter "FullyQualifiedName~PerformanceBaselineTests" --logger "console;verbosity=detailed"
```

当前回归用例位于 `tests/Attoy.Tests/App/S20EngineeringTests.cs` 的 `PerformanceBaselineTests`：

1. `Terminal_feed_throughput_and_scrollback_stay_bounded`
   - 120×40 终端，5000 行回滚；
   - 每轮写入 2000 行带 SGR 颜色的日志（约 0.11 MiB），共 8 轮（约 0.89 MiB）；
   - 断言回滚不超过 5000 行，完整解析耗时 < 20 秒（保守防退化阈值）。
2. `Config_store_commit_baseline_is_sane`
   - 100 次带乐观并发校验的主机记录更新提交；
   - 断言总耗时 < 15 秒。

## 当前基线（本地 macOS arm64，Debug 测试构建，2026-12-25）

| 指标 | 结果 |
| --- | --- |
| 终端解析吞吐 | 约 0.89 MiB / 104 ms（≈ 8.6 MiB/s，含 SGR 与回滚裁剪） |
| 回滚上限 | 5000 行严格有界 |
| SQLite 主机提交 | 100 次 / 8 ms |
| 测试总数（S2-0 后） | 见 `dotnet test` 输出 |

## 后续扩展（S2-2 起）

- 终端帧时间/脏区重绘、大输出背压、IME 输入延迟；
- 启动到首窗口时间；
- SFTP 大文件吞吐/续传；
- 本地/远程/SOCKS5/HTTP CONNECT 转发吞吐；
- 多标签/多窗格会话内存占用；
- CI 上记录趋势（至少不劣于基线阈值）。
