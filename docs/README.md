# Attoy 文档

本目录记录当前代码的架构、功能、测试、打包与已实现的关键契约。

| 文档 | 内容 |
| --- | --- |
| [../README.md](../README.md) | 项目概览、快速开始与文档入口 |
| [architecture.md](architecture.md) | 工程结构、模块职责与跨模块设计 |
| [features.md](features.md) | 当前已实现功能与未实现边界 |
| [testing.md](testing.md) | 构建与测试命令、e2esshd 夹具、性能回归 |
| [security.md](security.md) | 安全威胁模型、凭据/AI/MCP/同步边界与审批测试矩阵 |
| [sbom.md](sbom.md) | 依赖与许可/SBOM 清单 |
| [packaging.md](packaging.md) | 三平台打包、CI/发布、签名/公证、更新检查、URL Scheme |
| [roadmap.md](roadmap.md) | 现状分析、Motty 0.5.5 差距矩阵与分阶段可执行路线图（S4–S8） |
| [../TODO.md](../TODO.md) | 尚未完成的 S4 外部验证边界与 S5–S8 待办清单（可执行 TODO） |
| [windows-validation.md](windows-validation.md) | Windows 真机手工验证清单（尚未在 CI 自动化） |
| [adr/README.md](adr/README.md) | 已实现契约：`.attoybak`、同步范围、MCP 访问模型、协议/笔记/远程桌面规划 ADR |

## 维护约定

- 功能状态以当前源码与测试为准；未实现或仅部分实现的能力列入 `features.md` 的「未实现 / 边界」。
- 修改代码规模、测试数量、设置项数量等快照数字时，同步更新 `README.md`、`architecture.md` 与 `testing.md`。
- 新增或修改功能时更新 `features.md`；改变跨模块契约时同时更新对应 ADR。
