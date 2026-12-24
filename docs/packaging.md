# 打包与分发说明（阶段 1 收口后）

当前已提供可实际执行的自包含发布脚本、三平台 CI/发布 workflow、macOS `.app/.zip/.dmg`、Linux `.tar.gz/.deb`（环境具备时）、Windows `.zip`，以及 GitHub Releases 更新检查。签名、公证与 Windows 代码签名需要发布方注入凭据；未提供凭据时 macOS 会做 ad-hoc 签名，其余跳过。

## 本地打包

```sh
./scripts/package.sh            # 自动识别宿主平台
./scripts/package.sh osx-arm64
./scripts/package.sh linux-x64
./scripts/package.sh win-x64
ATTOY_VERSION=0.2.0 ./scripts/package.sh osx-arm64
```

输出位于 `artifacts/`：

- macOS：`Attoy.app`（`Contents/Info.plist` 注册 `attoy://` scheme、`.xsh` 文档类型与图标，可执行文件 `attoy`）、`Attoy-<rid>.zip`、`Attoy-<rid>.dmg`。
- Linux：`Attoy-<rid>.tar.gz`（含 desktop 文件与 64px 图标）；若存在 `dpkg-deb` 生成 `Attoy-<rid>.deb`，存在 `appimagetool` 生成 `.AppImage`，存在 `rpmbuild` 生成 `.rpm`（通过 `scripts/rpm/attoy.spec.in`）。
- Windows：`Attoy-<rid>.zip`；存在 `iscc` 时使用 `scripts/windows/attoy.iss` 生成 `Attoy-win-x64-setup.exe`；`WINDOWS_CERT_PFX`/`WINDOWS_CERT_PASSWORD` 存在且找到 `signtool` 时对 `attoy.exe` 签名。
- 每个平台生成 `SHA256SUMS-<rid>.txt`。
- 本轮实际在本机（macOS arm64）生成并冒烟验证了 `osx-arm64` 产物；同时交叉发布了 `linux-x64` 与 `win-x64` 产物（运行冒烟需对应系统）。

便携数据目录：在可执行文件同目录创建可写的 `attoy-data/`，应用优先使用它；也可用 `ATTOY_DATA_DIR` 指定数据目录；`ATTOY_KEYSTORE=file` 强制文件密钥库；`ATTOY_DISABLE_UPDATE_CHECK=1` 禁用启动自动检查；`ATTOY_WINDOW_LOG=/path/log` 可记录窗口/托盘/热键事件用于冒烟。

## 签名与公证（可选）

macOS：

```sh
export MACOS_SIGN_IDENTITY="Developer ID Application: ..."
export NOTARY_PROFILE="attoy-notary"   # 已 notarytool store-credentials 的 keychain profile
# 或 NOTARY_APPLE_ID / NOTARY_TEAM_ID / NOTARY_APP_PASSWORD
./scripts/package.sh osx-arm64
```

脚本会执行 `codesign --deep --force --options runtime`、`notarytool submit --wait` 与 `stapler staple`。Windows 代码签名与 MSIX/NSIS 安装器尚未纳入阶段 1 脚本，可在 `release.yml` 中继续接入；Linux `.rpm`/AppImage 尚未生成。

## CI 与发布

- `.github/workflows/ci.yml`：macOS/Ubuntu/Windows 三平台 `restore → build → test → package.sh → 冒烟`，动态解析 runner RID，失败时把失败用例以 GitHub annotation 输出，上传测试 trx 与各 RID 打包产物。Windows 冒烟使用 `--version-probe`；macOS 以临时数据目录启动二进制 6 秒检查 `config.db`（无显示环境自动回退 `--version-probe`）；Linux 优先 `xvfb-run`。当前 GitHub Actions Ubuntu 与 Windows 最新提交通过、macOS 前序提交通过。
- `.github/workflows/release.yml`：`v*` 标签或手动触发，三平台构建测试、打包（读取可选 `MACOS_SIGN_IDENTITY`/`NOTARY_*` secrets），通过 `softprops/action-gh-release` 发布产物与校验和。
- 本轮环境无 `gh` 且未触发远端 Actions，本地已用等价命令完成 `Release` 构建、三 RID 发布与 macOS 运行时冒烟；CI workflow 语法可通过 YAML 解析校验。

## 更新检查

设置页「更新」分类支持 stable/beta 通道、自动检查开关与「立即检查更新」。`UpdateService` 查询 GitHub Releases API（`kyssion/attoy`）：

- stable：`/releases/latest`；beta：`/releases?per_page=10` 选择首个非 draft 版本；
- 解析 `tag_name`/`html_url`/`body`/assets 下载链接，比较 `当前版本 0.1.0-dev` 与最新版本；
- 发现新版本应用内 Toast/状态提示，离线/403/超时返回可读错误不崩溃；单测覆盖。
- 尚未接入 Velopack 安装器/差分增量更新：当前是「检查 + 跳转/下载链接」级别，安装包为自包含绿色包 + 可选 Inno Setup 安装器；真实 Developer ID/公证与 Windows 签名证书由发布方 secrets 注入验证。

## 系统 URL Scheme / 文件关联

应用原生解析：
- `attoy://connect?host=example.com&user=alice&port=2222&key=/path/id&label=prod&dir=/srv`
- `attoy://ssh/user@host:2200?label=quick`
- `attoy://settings`、`attoy://page/<page>`
- `.xsh`（Xshell 风格 SSH 会话文件：`Host`/`Port`/`UserName`/`UserKey`/`SessionName`/`StartFolder`/`Protocol`）

注册脚本（当前用户范围）：

```sh
./scripts/register-protocol.sh --binary /path/to/attoy
./scripts/register-protocol.sh --binary /path/to/attoy --generate-only /tmp/attoy-url  # 仅生成不安装
```

- macOS：生成 `~/Applications/AttoyURL.app`（Info.plist 注册 `attoy://` 与 `.xsh`），调用 `lsregister`；
- Linux：写入 `~/.local/share/applications/attoy.desktop`，调用 `update-desktop-database` 与 `xdg-mime default`；
- Windows：`scripts/register-protocol.ps1` 写 HKCU Classes，或 `scripts/attoy-url.reg.in` 模板生成 `.reg`。

## 发布前检查清单

1. 三平台 CI 通过（含 gated e2esshd 夹具可选任务）。
2. 在目标系统安装打包产物，验证：本地 PTY、SSH/跳板/代理/转发、SFTP 面板/续传、托盘/全局热键/单实例/`--reuse-window`、应用锁/密钥库、主题/终端渲染、`attoy://` 与 `.xsh` 打开。
3. 注入签名/公证凭据并验证 Gatekeeper/SmartScreen；确认更新通道与 Release 资产命名一致。

> 本文件与脚本不包含真实证书/密钥；签名与公证凭据通过 CI secrets 注入，不提交到仓库。
