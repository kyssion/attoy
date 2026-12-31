# Attoy 架构决策记录（ADR）

本目录记录已实现的跨模块契约，以及明确标注为规划/评审阶段的 ADR（未实现的设计不在本目录保留；规划项在状态列注明，不代表已接入运行时）。

| 编号 | 主题 | 状态 | 实现位置 |
| --- | --- | --- | --- |
| [ADR-001](ADR-001-attoybak-backup-format.md) | `.attoybak` 加密备份格式 | 已实现 | `src/Attoy.Sync/BackupModels.cs`、`src/Attoy.Sync/EnvelopeCodec.cs` |
| [ADR-002](ADR-002-sync-record-scope.md) | 记录级同步范围与本机除外项 | 已实现 | `src/Attoy.Sync/SyncModels.cs`、`SyncSupport.cs`、各同步后端、`src/Attoy.App/ViewModels/SettingsPageViewModel.BackupSync.cs` |
| [ADR-003](ADR-003-mcp-access-model.md) | MCP HTTP/stdio 访问模型与工具分层 | 已实现 | `src/Attoy.Mcp/*`、`src/Attoy.App/Services/McpServerHost.cs`、`McpToolHandlerAdapter.cs`、`McpCli.cs` |
| [ADR-004](ADR-004-remote-desktop-protocol-framework.md) | 远程桌面协议后端、统一桌面框架与 RDP 路线 spike | 规划（S7-0） | 待实现 `src/Attoy.Desktop`（暂定） |
| [ADR-005](ADR-005-notes-model-and-sync.md) | 笔记数据模型、版本合并与同步 | 已实现（S5-0 批次 19–21） | `src/Attoy.Notes` + 笔记 UI/本机同步/MCP 工具 + `src/Attoy.Sync/NoteSyncReconciler.cs` |
| [ADR-006](ADR-006-protocol-backend-and-fixed-command-safety.md) | 协议后端抽象与固定命令安全模式 | 规划（S6） | 待实现协议扩展与服务器工具 |
| [ADR-007](ADR-007-rdp-spike.md) | RDP 技术路线 Spike 结论（FreeRDP 3.x C ABI；TLS+NLA+位图/输入 PoC） | 已评审（S4-0） | `src/Attoy.App/Services/RdpSpikeProbe.cs`、`spikes/rdp-poc/` |
