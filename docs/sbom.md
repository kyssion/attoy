# 依赖、许可与 SBOM 清单

> 更新日期：2026-12-29。基于仓库 `*.csproj` 的 `PackageReference` 与项目引用生成的人工清单；运行时 .NET SDK 由 `global.json` 固定为 10.0.405。

## 项目

| 项目 | 目标框架 | 直接第三方包 |
| --- | --- | --- |
| `src/Attoy.App` | net10.0 | Avalonia 12.2.2（MIT）、Avalonia.Desktop、Avalonia.Themes.Fluent、Avalonia.Fonts.Inter、CommunityToolkit.Mvvm 8.4.2（MIT） |
| `src/Attoy.Core` | net10.0 | 无（BCL） |
| `src/Attoy.Ai` | net10.0 | 无（BCL） |
| `src/Attoy.Infrastructure` | net10.0 | Microsoft.Data.Sqlite 10.0.9（MIT）、SQLitePCLRaw.bundle_e_sqlite3 2.1.13（Apache-2.0） |
| `src/Attoy.Security` | net10.0 | Konscious.Security.Cryptography.Argon2 1.3.1（MIT） |
| `src/Attoy.Protocols.Ssh` | net10.0 | Tmds.Ssh 0.91.0（MIT）、BouncyCastle.Cryptography 2.7.0（MIT）、Konscious.Security.Cryptography.Argon2 1.3.1（MIT） |
| `src/Attoy.Protocols.Local` | net10.0 | Porta.Pty 2.2.6（MIT） |
| `src/Attoy.Terminal` / `Attoy.Remote` / `Attoy.Mcp` / `Attoy.Import` / `Attoy.Sync` | net10.0 | 无额外直接包（`Attoy.Sync` 引用 Argon2/SQLite 传递包） |
| `tests/Attoy.Tests` | net10.0 | Avalonia.Headless 12.2.2（MIT）、MSTest 4.0.2（MIT）、Microsoft.NET.Test.Sdk 18.8.1（MIT） |

## 开发/构建依赖

- Go（仅用于 `tools/e2esshd` 测试夹具与 `spikes/rdp-poc` RDP PoC；不进入应用产物）。
- FreeRDP 3.35.0（仅用于 `spikes/rdp-poc` 本机 PoC 验证，Apache-2.0；当前未链接进 Attoy 应用/打包产物）。
- `spikes/rdp-poc/internal/rdpcore` 为 MIT 许可的 Motty 参考仓库 `gopher-rdp` 派生测试副本，已在 `spikes/rdp-poc/README.md`/`SPIKE-CHANGES.md` 保留许可与改动说明，不进入 Attoy 应用产物。
- .NET 10 SDK（`global.json`：10.0.405，允许 latestFeature）。
- macOS/Windows/Linux 打包脚本依赖系统安装工具（见 `docs/packaging.md`）。

## 许可策略

- 应用源码采用项目既有许可；第三方依赖均为 MIT / Apache-2.0 兼容许可。
- `Konscious.Security.Cryptography.Argon2`、`BouncyCastle.Cryptography` 用于保险库/PPK 算法；`Tmds.Ssh` 为 SSH 传输；Avalonia 为界面框架。
- 生成正式发布 SBOM 时建议在 CI 使用 `dotnet list package --include-transitive` 与 SPDX/CycloneDX 工具导出并与本表核对；当前清单作为仓库内离线可审计基线。
