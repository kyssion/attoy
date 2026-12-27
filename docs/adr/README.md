# Attoy 架构决策记录（ADR）

本目录记录已实现的跨模块契约。所有条目均以当前源码为准；未实现的设计不在本目录保留。

| 编号 | 主题 | 状态 | 实现位置 |
| --- | --- | --- | --- |
| [ADR-001](ADR-001-attoybak-backup-format.md) | `.attoybak` 加密备份格式 | 已实现 | `src/Attoy.Sync/BackupModels.cs`、`src/Attoy.Sync/EnvelopeCodec.cs` |
| [ADR-002](ADR-002-sync-record-scope.md) | 记录级同步范围与本机除外项 | 已实现 | `src/Attoy.Sync/SyncModels.cs`、`SyncSupport.cs`、各同步后端、`src/Attoy.App/ViewModels/SettingsPageViewModel.BackupSync.cs` |
| [ADR-003](ADR-003-mcp-access-model.md) | MCP HTTP/stdio 访问模型与工具分层 | 已实现 | `src/Attoy.Mcp/*`、`src/Attoy.App/Services/McpServerHost.cs`、`McpToolHandlerAdapter.cs`、`McpCli.cs` |
