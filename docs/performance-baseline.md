# Attoy 性能基线

> 版本：2026-12-26（S2-0 建立，S3-0 扩展）
> 范围：轻量、可重复的回归门槛，避免阶段 2+ 功能叠加造成明显性能退化；不是生产级基准测试框架。

## 测试入口

```sh
export PATH="$HOME/.dotnet:$PATH"
dotnet test Attoy.slnx --filter "FullyQualifiedName~PerformanceBaselineTests|FullyQualifiedName~S30PerformanceBaselineTests" --logger "console;verbosity=detailed"
```

当前回归用例：

1. `PerformanceBaselineTests.Terminal_feed_throughput_and_scrollback_stay_bounded`（`tests/Attoy.Tests/App/S20EngineeringTests.cs`）
   - 120×40 终端，5000 行回滚；
   - 每轮写入 2000 行带 SGR 颜色的日志（约 0.11 MiB），共 8 轮（约 0.89 MiB）；
   - 断言回滚不超过 5000 行，完整解析耗时 < 20 秒（保守防退化阈值）。
2. `PerformanceBaselineTests.Config_store_commit_baseline_is_sane`
   - 100 次带乐观并发校验的主机记录更新提交；
   - 断言总耗时 < 15 秒。
3. `S30PerformanceBaselineTests.Main_window_view_model_construction_stays_bounded`（`tests/Attoy.Tests/App/S30EngineeringTests.cs`，S3-0 新增）
   - 打开临时数据目录、构造 `AppServices` 与 `MainWindowViewModel`（不启动窗口/不恢复会话）；
   - 断言构造耗时 < 10 秒（保守阈值，用于发现初始化阶段意外阻塞/IO 回归）。

## 当前基线（本地 macOS arm64，Debug 测试构建，2026-12-25）

| 指标 | 结果 |
| --- | --- |
| 终端解析吞吐 | 约 0.89 MiB / 104 ms（≈ 8.6 MiB/s，含 SGR 与回滚裁剪） |
| 回滚上限 | 5000 行严格有界 |
| SQLite 主机提交 | 100 次 / 8 ms |
| MainWindowViewModel 构造 | 约 129 ms（S3-0 实测，含 15+ Catalog/页面 VM 初始化） |
| Headless UI 冒烟 | `MainWindow` 渲染 + 导航 + 命令面板 + 截图帧，约 1 s |
| 测试总数（S3-4 第二十四批后） | 526（默认 497 通过 + 29 跳过；夹具 525 通过 + 1 跳过） |

## 后续扩展（S3 起）

- 终端帧时间/脏区重绘、大输出背压、IME 输入延迟；
- 启动到首窗口时间（真实窗口而非仅 VM 构造）；
- SFTP 大文件吞吐/续传；
- 本地/远程/SOCKS5/HTTP CONNECT 转发吞吐；
- 多标签/多窗格会话内存占用；
- 备份/同步包大小与加解密耗时（Argon2id 参数对启动/同步体验的影响）；
- CI 上记录趋势（至少不劣于基线阈值）。
