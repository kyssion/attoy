# ADR-004：远程桌面协议后端与统一桌面框架（规划）

- 状态：规划中（S7-0 RDP 路线 spike 待评审；当前无远程桌面实现）
- 日期：2026-12-27
- 相关路线图：S7（DESK-01–07）；本 ADR 先冻结接口与评估口径，不提前承诺具体协议子集。

## 背景

Attoy 当前 `HostProtocol` 已包含 Rdp/Vnc/Spice，但 `SshConnectionFactory` 对这些协议明确返回“连接后端尚未接入”。路线图 S7 要交付统一远程桌面框架与 VNC/RDP/SPICE，而 RDP 的 NLA/CredSSP、图形管线、剪贴板、音频、共享文件夹与多显示器工作量大，必须先做路线评估再承诺。

## 决策（框架层）

1. **统一会话接口**：新增独立 `Attoy.Desktop`（暂定名）项目，协议后端不直接依赖 Avalonia 控件；对外暴露会话生命周期（`ConnectAsync`、`PresentAsync`、`InputAsync`、`ResizeAsync`、`CloseAsync`）、帧呈现回调、剪贴板/文件/音频接收器与状态事件（连接中/已连接/断线/错误/重连）。
2. **宿主职责**：协议后端只负责字节流与协议语义；`Attoy.App` 负责桌面标签页/分屏、帧渲染、输入焦点捕获/释放、状态栏、全屏浮动栏、证书确认对话框、剪贴板/文件接收确认与 AI 桌面工具。
3. **SSH 隧道复用**：桌面后端通过 `ISshSession` 的 `direct-tcpip` 通道连接目标（`rdp+ssh://`/`vnc+ssh://` 或主机“通过 SSH 连接”），不绕过主机密钥/认证流程。
4. **证书固定**：RDP/VNC/SPICE 服务器证书/密钥指纹先于凭据发送确认；记录独立于 `known_hosts`（如 `rdp_certificates` / `spice_certificates`），支持仅本次/信任并保存/拒绝与变更告警；参与备份/同步边界评审。
5. **安全边界**：默认只读/不自动发送本机剪贴板；文件/图片从远程传到本机需确认；外部 MCP 使用 `desktop_screenshot`/`desktop_act` 需单独屏幕共享同意；协议实现按不可信输入处理，解析器 fuzz/panic 隔离到单连接。
6. **能力声明**：每个后端暴露 capabilities（图形编码、剪贴板、音频、文件传输、resize、多显示器、加密状态），UI 据此隐藏/禁用不支持项，并写入 `docs/features.md` 边界。

## RDP 路线 spike（S7-0，W8–W10）待决问题

| 方案 | 评估重点 |
| --- | --- |
| 嵌入 FreeRDP C ABI | 许可与 NOTICE、三平台构建/打包/动态库分发、体量/启动/内存、回调线程与 Avalonia 集成、NLA/CredSSP、RDPGFX/AVC444/系统解码、音频/rdpdr/剪贴板/多屏、维护/升级成本 |
| 纯 .NET 子集/自研 | 协议覆盖与兼容性风险、NLA/CredSSP 实现工作量、图形解码性能、长期维护成本；只作为可控子集方案评估 |
| 混合 | 证书/NLA/传输用库或子集，图形/剪贴板/输入自行适配；评估边界与包体 |

Spike 必须产出：可运行最小 PoC（至少 TLS+NLA+基本图形/输入）、三平台构建记录、许可证/NOTICE 清单、性能/内存基线、支持/不支持功能矩阵、最终 ADR 决策。

## VNC / SPICE 约束（参考 Motty 边界，落地前复核）

- **VNC**：RFB 3.3/3.7/3.8、None/VNC Auth/RealVNC RA2（RSA-AES）、Raw/CopyRect/RRE/Hextile/ZRLE、桌面尺寸变化/显示器选择、文本剪贴板、只读、SSH 隧道；不支持 Tight/JPEG/音频/文件传输/修改远端分辨率等需明确文档。
- **SPICE**：QEMU 5930/TLS、证书 pin、QXL 显示解码（QUIC/LZ/GLZ/LZ4/JPEG）、指针/键盘/光标、剪贴板/resize（vdagent）、ticket 密码、SSH 隧道。
- **RDP**：TLS/NLA/CredSSP/NTLMv2/SPNEGO/MIC、证书 pin、图形管线（按 spike 结论）、显示通道 resize/DPI/多显示器、文本/图片/文件接收确认、音频/麦克风、RDPDR 共享文件夹、键盘映射/Alternate shell、`rdp://` 参数（shell/width/height/resolution/size）、连接结束与重连策略、SSH 隧道、质量/带宽设置。

## 测试与验收

- 单元/协议 fixture：认证、证书 pin/变更、编码解码、fuzz/异常包、剪贴板/文件确认、断线重连。
- 真实互操作：TigerVNC/RealVNC（或 lo-fixture）；Windows/xrdp RDP；QEMU/SPICE（可用环境）；至少两平台客户端互操作记录。
- UI：Headless 桌面框架（标签/缩放/焦点/隐藏停流/全屏浮栏）与输入法/键盘安全测试；真实物理键盘/IME 保留人工验证清单。
- 边界：所有未实现能力进入 `features.md` 与用户文档；未完成前主机连接按明确“尚未接入”处理，不能误连 SSH。

## 后续

Spike 完成后把状态改为“已接受”，补齐选定方案、具体版本/依赖/许可证与实施批次；未通过前不改变本 ADR 的规划状态。
