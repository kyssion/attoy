# Windows 运行验证清单（手工，尚未在 CI 自动化）

> 更新日期：2026-12-31。CI 的 Windows runner 运行默认测试套件（含 Windows `.cmd/.bat` CLI shim 测试与 DPAPI 测试），不启动 OpenSSH/WSL/ConPTY 夹具；
> 以下项目需在真实 Windows 10/11 主机手工执行并记录结果。未执行的项不得在发布说明中标记为已通过。
>
> 已自动覆盖的单元边界：`WslDistroParser`（UTF-16LE BOM/无 BOM 与 UTF-8 `wsl.exe -l -q` 输出解析）和 `AiCliProcess`（Windows npm 风格 `.cmd/.bat` CLI 启动，Windows CI 中由 `RealCliInteropTests.Windows_cmd_scripted_cli_shims_run_all_seven_adapters` 验证）。真实 ConPTY/IME/PowerShell/WSL 发行版启动仍需手工清单验证。

## 本地终端与 Shell 集成

- [ ] PowerShell 7（`pwsh.exe`）启动、OSC 133 `C/D` 标记、退出码、OSC 7 目录报告与 `Title`。
- [ ] Windows PowerShell 5.1（`powershell.exe`）同上；确认 PSReadLine 可用时 Enter 触发 `133;C`，不可用时回退普通 Shell 不损坏提示符。
- [ ] Git Bash（`C:\Program Files\Git\bin\bash.exe`）启动参数 `--login -i`、bash 4.4+ 与 <4.4 DEBUG trap 回退、私有 rc 不污染用户 `~/.bashrc`。
- [ ] WSL 发行版列表探测（`wsl.exe -l -q`）在无发行版/多发行版/UTF-16 输出下正常；选择 `WSL · <distro>` 启动。
- [ ] WSL 路径映射：`C:\Users\alice` ↔ `/mnt/c/Users/alice`、`\\wsl.localhost\Ubuntu\home\alice`；从本地文件面板“在终端中打开文件夹”正确传入 `--cd` 并 `cd`。
- [ ] `RememberedDirectoryStore`：本地终端与 SSH 主机关闭后重启恢复上次目录；通过 OSC 7 更新。
- [ ] 本地 Shell 列表图标与名称显示正常（PowerShell/CMD/Git Bash/WSL）。

## 终端输入与渲染

- [ ] ConPTY 下 win32-input-mode（`CSI ? 9001 h`）按键上报、KeyUp 上报。
- [ ] IME 拼音候选、预编辑文本、光标位置；Ctrl+C/V 复制粘贴与右键粘贴策略。
- [ ] 字体/连字、光标拖尾、滚动条宽度、背景图与模糊（`terminal_background_blur`）。
- [ ] SIXEL 广告开/关（DA1 响应含/不含 `;4`）与主机级覆盖。
- [ ] 粘贴审查、查找、超链接与右键下载远程文件。

## SSH 与文件

- [ ] 使用 Windows OpenSSH Server 或局域网 Linux 主机验证 SSH 连接、主机密钥确认、SFTP/SCP 文件后端、`.attoy-part` 续传与原子替换保存。
- [ ] 远程保存失败（权限拒绝/断线）提示与“重试保存”区别。
- [ ] 跳板/ProxyCommand/端口转发在 Windows 的路径与引号行为。

## 打包与平台

- [ ] `scripts/package.sh win-x64` 自包含产物启动、配置目录（`ATTOY_DATA_DIR`/便携目录）、托盘、单实例、全局热键、系统通知。
- [ ] Windows 签名（若提供证书）与 Inno Setup 安装/升级（S8 范围）。
