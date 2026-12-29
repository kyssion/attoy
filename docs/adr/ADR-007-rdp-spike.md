# ADR-007：RDP 技术路线 Spike 结论

- 状态：已评审（S4-0 / DESK-01 spike 结论）
- 日期：2026-12-29
- 相关：ADR-004（远程桌面框架）、`src/Attoy.App/Services/RdpSpikeProbe.cs`

## 背景

Attoy 需要在不重写完整 RDP 协议栈的前提下，为 S7 交付可维护、可跨平台分发、满足安全边界的远程桌面。候选路线：

| 候选 | 许可/分发 | 优点 | 风险/成本 |
| --- | --- | --- | --- |
| FreeRDP 3.x C 库（P/Invoke） | Apache-2.0；需按平台构建/分发 native 库 | TLS/NLA/CredSSP/NTLMv2/SPNEGO、RDPGFX/AVC444、剪贴板/音频/RDPDR/多显示器成熟；三平台上游支持 | 包体增加、三平台二进制构建/签名/公证与原生依赖管理；回调/线程边界需要 wrapper |
| 纯托管自研（参考 Motty 纯 Go 实现） | 自主可控 | 无 native 依赖/单文件发布 | 协议面极大（CredSSP/NLA、ZGFX/MPPC、RDPGFX/AVC 解码、输入/剪贴板…），S7 窗口内不可维护，需大量 fuzz/互操作测试 |
| rdesktop / xrdp 客户端复用 | rdesktop GPLv3、xrdp 许可需核对 | 已有基础 | GPL 与项目分发不兼容；xrdp 是服务端非客户端 |
| 商业 SDK | 商业许可 | 完整/支持 | 许可/费用/无法开源分发，不采用 |

## 结论

1. **主路线：FreeRDP 3.x 原生库 + 薄 C# P/Invoke 适配层**（封装在独立桌面域项目/适配器中，UI 不直接接触 native 句柄）。
   - 三平台按 RID 构建/打包 `libfreerdp3` 及依赖（或使用系统/自包含策略在打包 ADR 中冻结）；
   - 使用 `freerdp_settings`/`freerdp_connect`/GDI 回调边界，封装连接/认证/证书校验（固定证书 SHA-256 pin、变更阻断）、显示通道（RDPGFX/AVC）、键盘/指针/剪贴板/声音/共享文件夹；
   - 回调统一投递到 UI 线程；所有网络/解码在专用线程；取消/关闭回收句柄。
2. **Spike 结论（最低 PoC 路径）**：
   - 以 `RdpSpikeProbe` 验证目标 URL/参数解析（`rdp://user@host:3389?shell=&resolution=WxH&width&height&size`）、证书指纹规范化、FreeRDP 库/CLI 探测与能力矩阵输出；
   - 真实 TLS+NLA+图形/输入 PoC 依赖 FreeRDP 原生库构建（macOS `brew install freerdp` / Linux `libfreerdp3-dev` / Windows vcpkg 或官方构建），已在 ADR 中冻结为 S7-0 首个开发任务，CI 中以 `ATTOY_FREERDP_LIBRARY` 或系统库探测；
   - 若三平台 native 构建/包体/许可评审失败，退回"仅 VNC + RDP 外部客户端"的有据差异方案（需新 ADR）。
3. **安全边界**：
   - 默认启用 TLS 与证书固定（TOFU 时需用户确认，pin 变更阻断）；
   - 默认只读关闭；剪贴板文本/图片/文件接收需确认；隐藏标签停止拉流；SSH 隧道复用既有 `ISshSession` 直接通道；
   - RDP 不保存明文密码，凭据只来自保险库/登录提示。
4. **不支持边界（首版）**：不实现内置 X11/ET，不含音频麦克风高级编码超出 FreeRDP 默认能力部分，不承诺 4K 全帧无丢帧。

## 后续（S7）

- DESK-02 统一会话接口/UI 框架按 ADR-004；
- DESK-04 依据本 ADR 接入 FreeRDP；DESK-03 VNC 独立实现；DESK-05 SPICE 独立评估。
