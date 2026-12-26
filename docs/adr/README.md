# Attoy 架构决策记录（ADR）

本目录记录 S3 起需要冻结的跨模块契约与高风险技术决策。每个 ADR 在对应波次启动前评审，实施后回填结果与证据。

| 编号 | 主题 | 状态 | 对应波次 |
| --- | --- | --- | --- |
| [ADR-001](ADR-001-attoybak-backup-format.md) | `.attoybak` 加密备份格式 | 已接受（待实现） | S3-1 |
| [ADR-002](ADR-002-sync-record-scope.md) | 记录级同步范围与本机除外项 | 已接受（待实现） | S3-1 |
| [ADR-003](ADR-003-mcp-access-model.md) | MCP HTTP/stdio 访问模型与工具分层 | 已接受（待实现） | S3-2 |
| [ADR-004](ADR-004-rdp-spike-plan.md) | RDP 实现路线 spike 计划 | 已接受（待执行） | S3-0/S3-6 |
