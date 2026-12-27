# Attoy 文档

本目录只保留与当前代码一致的文档。历史路线图、迁移计划、Motty 功能矩阵与阶段验收记录已删除，不再作为项目状态的依据。

| 文档 | 内容 |
| --- | --- |
| [../README.md](../README.md) | 项目概览、快速开始、当前能力摘要与已知限制 |
| [architecture.md](architecture.md) | 当前工程结构、模块职责、数据/安全/同步/MCP 设计 |
| [features.md](features.md) | 当前已实现功能与明确未实现边界的完整清单 |
| [testing.md](testing.md) | 构建与测试命令、e2esshd 夹具、测试规模、性能回归 |
| [packaging.md](packaging.md) | 三平台打包、CI/发布、签名/公证、更新检查、URL Scheme |
| [adr/README.md](adr/README.md) | 已实现的关键契约：`.attoybak`、同步范围、MCP 访问模型 |

## 文档维护约定

- 功能状态以**当前源码与测试**为准；未实现的能力写入 `features.md` 的「未实现 / 边界」章节，不再保留推测性路线图。
- 代码规模、测试数量、设置项数量等数字只记录当前快照，修改后在 `README.md`、`architecture.md`、`testing.md` 同步。
- 新增或修改功能时，同时更新对应 ADR（若改变契约）与 `features.md`。
