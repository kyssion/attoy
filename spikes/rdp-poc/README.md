# RDP Spike PoC（FreeRDP 3.35 原生客户端 + TLS/NLA/图形/输入）

本目录是 S7 DESK-01 的真实最小 PoC，不是生产桌面后端：

- `freerdp_client.c`：用 FreeRDP 3.x C API（`libfreerdp3`/`libwinpr3`）建立 TLS + NLA/CredSSP 会话，通过 GDI 接收服务器位图更新，检查帧缓冲像素，并发送键盘（scancode `0x1E`）与鼠标移动事件。
- `internal/rdpcore/`：来自 Motty 参考仓库（`gopher-rdp` 派生，MIT，见 `LICENSE`/`NOTICE.md`）的仅测试用本地脚本化 RDP 服务器与协议包，用来在无外部 Windows/xrdp 主机时也可复现完整握手。为使 FreeRDP macOS homebrew 构建（无 Kerberos，直接 NTLM）可互通，spike 副本补充了：
  - TLS + CredSSP/NLA（直接 NTLMv2）服务器握手、`public key binding` 校验与 TSPasswordCreds 解密；
  - 标准 GCC Connect Response 与 Demand Active 能力集；
  - `STATUS_VALID_CLIENT` 许可应答；
  - 1×1 像素位图更新与输入 PDU 捕获。
- 测试 (`poc_freerdp_test.go`) 断言：服务器实际验证 `alice/alice-secret` 的 NLA 登录、FreeRDP GDI 收到并呈现位图像素、服务器收到键盘和鼠标输入 PDU。

## 运行

前置：macOS/Linux 安装 FreeRDP 3.x（本机验证 Homebrew `freerdp 3.35.0`）和 Go 1.26+。

```sh
./spikes/rdp-poc/run-poc.sh
```

成功末尾会输出：

```
POC_OK: TLS+NLA authenticated "alice", bitmap rendered, keyboard scancode 0x1E and mouse input received
```

## 明确边界

- 这是协议互通 PoC，不是 Attoy 的 RDP UI/后端；尚未接 `HostProtocol.Rdp`、证书 pin/TOFU、SSH 隧道、剪贴板/音频/RDPDR/多显示器。
- 脚本化服务器仅用于本机回归；`/cert:ignore` 仅用于合成自签证书测试，生产必须实现证书 SHA-256 pin/变更阻断。
- 本机 Homebrew 构建因未编译 Kerberos 使用直接 NTLM，不覆盖 SPNEGO/Kerberos；需在 CI/真机补充 SPNEGO 服务器互操作。
- 图形仅验证 legacy bitmap update + GDI 帧缓冲像素；RDPGFX/AVC444 等编码仍需在 S7-0 与真实 Windows/xrdp 主机测试。
