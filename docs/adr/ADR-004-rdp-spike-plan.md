# ADR-004：RDP 实现路线 spike 计划

- 状态：已接受（S3-0 启动，S3-6 前给出结论）
- 日期：2026-12-25
- 关联：G-01、G-02、G-03、G-04、I-04 desktop 工具

## 背景

Motty 的远程桌面是最大技术差异化，也是 Attoy 最高风险空白：VNC/RDP/SPICE 全未开始，RDP 涉及 TLS/NLA/CredSSP、RDPGFX/H.264、剪贴板/音频/共享文件夹/多显示器/SSH 隧道等大量协议细节。直接承诺 G-03 排期不可接受，必须先做路线 spike。

## 候选路线

1. **嵌入 FreeRDP（C ABI / 原生库）**：通过 P/Invoke 或 C 包装层调用 `libfreerdp`（三平台构建/分发）；优点协议覆盖广、维护活跃；风险是许可（Apache-2.0 需核对分发合规）、包体、三平台原生依赖、Avalonia 渲染集成、剪贴板/音频/rdpdr 回调、证书固定与 SSH 隧道适配。
2. **移植/参考 Motty `rdpcore` 子集到 .NET**：按需实现 TLS/NLA/CredSSP、位图/RDPGFX、输入、剪贴板、SSH 隧道；优点纯托管/可控；风险是协议面大、H.264 需系统解码器、长期维护成本高。
3. **先 VNC 后 RDP 的分阶段路线**：G-01 桌面框架 + G-02 VNC（RFB 3.3–3.8）先落地，验证统一桌面框架/标签/输入/剪贴板/SSH 隧道；RDP 按 spike 结论选择路线 1 或 2；SPICE 放 S4。

## Spike 评估维度（W8–W10 产出报告）

| 维度 | 评估内容 | 通过标准 |
| --- | --- | --- |
| 协议覆盖 | TLS 1.0–1.3、NLA/CredSSP v2–v6 + NTLMv2/SPNEGO/EPA/MIC、RDPGFX/RemoteFX/ClearCodec、H.264 AVC420/AVC444 系统解码、fast-path/ZGFX/MPPC、RDPEDISP/多显示器、CLIPRDR、rdpsnd、RDPDR、Alternate shell、`rdp://` | 至少 TLS+NLA+基本图形/输入/剪贴板/SSH 隧道 PoC 通过；其余有明确实现/不支持清单 |
| 三平台构建 | macOS arm64/x64、Windows x64/arm64、Linux x64/arm64 构建/打包/签名/公证/许可证声明 | 至少 macOS+Linux 或 Windows+Linux 可构建；包体增量可接受 |
| 安全 | 证书固定/变更警告、凭据不落日志、NLA 失败回退策略、标准 RDP Security 默认拒绝 | 无明文凭据/无静默降级；证书 pin 可持久化 |
| 集成 | Avalonia 渲染（位图/纹理/缩放/全屏/多显示器）、输入/IME/焦点捕获、剪贴板/文件接收、SSH 隧道、RTT | PoC 可在 Attoy 标签页显示并交互；性能可接受 |
| 维护/许可 | 依赖版本/更新频率、CVE 响应、许可证/第三方声明、二进制分发 | 许可合规；有明确升级/安全响应方案 |
| 工作量 | 估算 G-03 完整矩阵 vs 子集交付 | 给出可承诺的子集与边界文档 |

## 决策规则

- 若路线 1 在许可/三平台构建/包体/渲染集成上通过，优先 FreeRDP 嵌入，避免重写协议栈；
- 若路线 1 不可行（构建/许可/包体/集成任一硬阻塞），评估路线 2 的按需子集（先 TLS+NLA+位图/输入/剪贴板/SSH 隧道，RDPGFX/H.264 后置），并明确不支持项；
- 无论选哪条，G-01 统一桌面框架与 G-02 VNC 先落地，作为桌面后端接口与测试基线；
- 未完成 spike 前，G-03 不进入硬承诺排期；S3-6 只承诺 spike 结论 + G-01/G-02 + 按结论裁剪的 G-03 子集。

## 交付物

- `docs/spikes/rdp-route.md`：对比矩阵、PoC 结果、许可/包体/性能数据、推荐路线与 G-03 边界；
- 最小 PoC 代码（可放 `spikes/`，不进入主解决方案）与构建说明；
- 更新 `docs/attoy-status-and-roadmap-v3.md` S3-6 排期与 `docs/motty-feature-matrix.md` G-03 边界。
