# 打包与分发说明（阶段 1 基线）

当前阶段已提供自包含发布脚本与三平台 CI 配置；安装器签名、公证与自动更新接入是阶段 1 收口后的发布增强项。

## 本地自包含发布

```sh
./scripts/package.sh            # 自动识别宿主平台
./scripts/package.sh osx-arm64  # 或显式指定 RID
./scripts/package.sh win-x64
./scripts/package.sh linux-x64
```

输出位于 `artifacts/attoy-<rid>/`，包含 `attoy` 可执行文件、.NET 运行时与 Avalonia 原生依赖。便携数据目录：在可执行文件同目录创建可写的 `attoy-data/`，应用会优先使用它；也可用 `ATTOY_DATA_DIR` 指定数据目录。

## CI

`.github/workflows/ci.yml` 在 macOS / Ubuntu / Windows 上执行 Restore → Build → Test（默认跳过 e2esshd gated 集成测试）并上传测试结果。后续发布流水线可在此之上追加 `package.sh` 与产物上传。

## 安装器 / 签名 / 自动更新（后续接入）

- macOS：`dmg`/`zip`，Developer ID 签名 + `notarytool` 公证；可用 Velopack 生成增量更新包。
- Windows：安装器（NSIS/MSIX/WiX）或便携 zip；可选代码签名；Velopack 更新。
- Linux：`.deb`/`.rpm`/`.tar.gz`/`.AppImage`；AppImage 手动更新。
- 发布前必须三平台真机冒烟（本地 PTY、SSH → 终端、SFTP、转发、应用锁/密钥库存储、外观主题）。

> 注：本文件与脚本不包含真实证书/密钥；签名与公证凭据通过 CI secrets 注入，不提交到仓库。
