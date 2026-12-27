# 打包、发布与平台集成

> 快照日期：2026-12-27。脚本与 workflow 以仓库文件为准；真实签名/公证凭据不包含在仓库中。

## 1. 本地打包

使用 `scripts/package.sh` 生成自包含发布目录与平台产物：

```sh
./scripts/package.sh            # 自动识别宿主平台/RID
./scripts/package.sh osx-arm64
./scripts/package.sh osx-x64
./scripts/package.sh linux-x64
./scripts/package.sh linux-arm64
./scripts/package.sh win-x64
ATTOY_VERSION=0.2.0 ./scripts/package.sh osx-arm64
```

输出位于 `artifacts/`（不同平台按可用工具生成）：

- **macOS**：`Attoy.app`（`Info.plist` 注册 `attoy://`、`.xsh` 文档类型与图标）、`Attoy-<rid>.zip`；存在 `hdiutil` 时生成 `Attoy-<rid>.dmg`。未设置 `MACOS_SIGN_IDENTITY` 时脚本尝试 ad-hoc 签名；设置后执行 `codesign --deep --force --options runtime`，并提供公证凭据时执行 `xcrun notarytool submit --wait` 与 `stapler staple`。
- **Linux**：`Attoy-<rid>.tar.gz`（含 `.desktop` 与 `attoy.png` 图标）；存在 `dpkg-deb` 时生成 `.deb`；存在 `appimagetool` 时尝试生成 `.AppImage`；存在 `rpmbuild` 时通过 `scripts/rpm/attoy.spec.in` 尝试生成 `.rpm`。
- **Windows**：`Attoy-<rid>.zip`；设置 `WINDOWS_CERT_PFX`（及可选 `WINDOWS_CERT_PASSWORD`、`WINDOWS_TIMESTAMP_URL`）且存在 `signtool` 时对 `attoy.exe` 签名；存在 `iscc`/`ISCC.exe` 时尝试用 `scripts/windows/attoy.iss` 生成 `Attoy-win-x64-setup.exe`。
- 每个平台生成 `SHA256SUMS-<rid>.txt`。

跨平台产物只能在同一操作系统上做运行冒烟；其他 RID 产物需在对应系统验证。

## 2. 签名与公证

macOS 凭据通过环境变量或 CI secrets 注入：

```sh
export MACOS_SIGN_IDENTITY="Developer ID Application: ..."
export NOTARY_PROFILE="attoy-notary"   # 已 notarytool store-credentials 的 keychain profile
# 或 NOTARY_APPLE_ID / NOTARY_TEAM_ID / NOTARY_APP_PASSWORD
./scripts/package.sh osx-arm64
```

Windows 签名使用 `WINDOWS_CERT_PFX` / `WINDOWS_CERT_PASSWORD`；`signtool` 需存在于 PATH。未提供凭据时跳过签名/公证。仓库内没有真实 Developer ID/公证/Windows 代码签名验证结果，发布前需在对应系统用外部凭据完成验证。

## 3. CI 与 Release 工作流

- `.github/workflows/ci.yml`：macOS/Ubuntu/Windows 三平台矩阵执行 `restore → build → test → package.sh → 冒烟`；Go 环境仅非 Windows 安装；macOS/Linux 启动 e2esshd 夹具后运行 gated 测试，Windows 运行默认套件；失败用例解析 TRX 输出为 GitHub annotations；上传测试结果与各 RID 产物。Windows 冒烟使用 `--version-probe`；macOS 用临时数据目录启动二进制检查 `config.db`（无显示环境回退 `--version-probe`）；Linux 优先 `xvfb-run`，否则回退 `--version-probe`。
- `.github/workflows/release.yml`：`v*` 标签或手动输入 tag 触发，三平台构建测试与打包（读取可选 macOS/Windows 签名 secrets），通过 `softprops/action-gh-release` 发布 `Attoy-<rid>.*`、`SHA256SUMS-<rid>.txt` 与 `Attoy-win-x64-setup.exe`（若生成）。

## 4. 更新检查

设置页「更新」分类支持稳定/测试通道、自动检查开关与「立即检查更新」。`UpdateService` 查询 GitHub Releases API（`kyssion/attoy`）：

- stable：`/releases/latest`；beta：`/releases?per_page=10` 选择首个非 draft 版本；
- 解析 tag/页面/说明/资产下载链接并比较当前版本；
- 新版本通过应用内 Toast/状态提示，离线/403/超时返回可读错误；
- **未接入 Velopack/原地安装/差分更新**：当前只做检查与提示，安装包为自包含发布包（可选 Inno Setup 安装器）。

## 5. URL Scheme、文件关联与命令行

应用原生解析：

- `attoy://connect?host=example.com&user=alice&port=2222&key=/path/id&label=prod&dir=/srv`
- `attoy://ssh/user@host:2200?label=quick`
- `attoy://settings`、`attoy://page/<page>`
- `.xsh`（Xshell 风格 SSH 会话文件：`Host`/`Port`/`UserName`/`UserKey`/`SessionName`/`StartFolder`/`Protocol`）

三平台注册脚本（当前用户范围）：

```sh
./scripts/register-protocol.sh --binary /path/to/attoy
./scripts/register-protocol.sh --binary /path/to/attoy --generate-only /tmp/attoy-url
```

- macOS：生成 `~/Applications/AttoyURL.app`（Info.plist 注册 `attoy://` 与 `.xsh`），调用 `lsregister`；
- Linux：写入 `~/.local/share/applications/attoy.desktop`，调用 `update-desktop-database` 与 `xdg-mime default`；
- Windows：`scripts/register-protocol.ps1` 写 HKCU Classes，或 `scripts/attoy-url.reg.in` 生成 `.reg`。

补充命令：应用支持 `--version`/`--version-probe`/`-V`、`--help`/`-h`、`--dir`、`--local-shell`、`--command`、`--start-page`、`--reuse-window`、`--new-window`、`-ssh`/`/ssh`/`/ssh2`、`-P`/`--port`、`-l`/`--login`、`-i`/`--identity`、`-url`/`--url`、位置参数（`ssh://`/`attoy://`/`.xsh`/目录/快速连接）；并提供独立 CLI 子命令 `mcp-serve`（支持 `--data-dir`）与 `mcp-bridge`。数据目录只能通过环境变量 `ATTOY_DATA_DIR`、便携目录或 mcp-serve 的 `--data-dir` 指定。

## 6. 数据目录与环境变量

- `ATTOY_DATA_DIR=/path`：显式指定数据目录；
- 可执行文件同目录存在可写 `attoy-data/` 时优先使用便携数据目录；
- 未指定且无便携目录时使用平台默认目录（macOS `~/Library/Application Support/attoy`、Linux `$XDG_CONFIG_HOME/attoy` 或 `~/.config/attoy`、Windows `%APPDATA%\attoy`）；
- `ATTOY_KEYSTORE=file`：强制文件密钥库；
- `ATTOY_DISABLE_UPDATE_CHECK=1`：禁用启动更新检查；
- `ATTOY_WINDOW_LOG=/path/log`：记录窗口/托盘/热键事件，用于冒烟；
- `ATTOY_START_PAGE=<page>`：指定启动页面。

## 7. 发布前检查清单

1. `dotnet build Attoy.slnx` 无警告无错误，默认 + 夹具测试通过（见 [testing.md](testing.md)）。
2. 三平台 CI 通过；在目标平台运行打包产物，验证本地 PTY、SSH/跳板/代理/转发、SFTP 面板/续传、托盘/全局热键/单实例/`--reuse-window`、应用锁/密钥库、主题/终端渲染、`attoy://`/`.xsh`。
3. 如需正式发布，注入并验证签名/公证凭据；检查 Gatekeeper/SmartScreen、更新通道与 Release 资产命名。
