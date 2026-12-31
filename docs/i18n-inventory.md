# i18n 资源化盘点与防回退约定

> 更新日期：2026-12-31（批次 21）。

## 当前状态

- 资源入口：共享实现 `Attoy.Core.I18n.Localization`（`T`/`Format`/`TCurrent`/`FormatCurrent`/`Keys`/`CurrentLanguage`），`Attoy.App.Services.Localization` 为兼容门面；`LocalizationManager`/`LocExtension` 为 XAML `{loc:Loc}` 提供 UI 线程实时切换；资源文件 `src/Attoy.App/Resources/Localization/{en,zh-CN,zh-TW}.json` 同时嵌入 Core 与 App 程序集。
- 三语资源覆盖：**4,187 个 key**（批次 21 新增 6 key；批次 19/20 新增笔记 UI/错误/工具栏/导入导出/主机/链接/MCP 工具等 147 key）（en / zh-CN / zh-TW 三语 key 一致、无空值、占位符 `{0}`/`{1}` 集合一致；由 `LocalizationResourceTests`、`S4AuditClosureTests`、`S4Batch18ClosureTests` 校验）。
- XAML 视图/对话框清扫：`src/Attoy.App/**/*.axaml` 共 46 个文件（新增 `MarkdownPreviewView.axaml`），其中 40 个含界面文案的视图/对话框使用 **1,044 处** `{loc:Loc ...}` 绑定；所有 AXAML 已无中文字面量（`WorkspacesPageView` 草稿占位文案已补 key）。
- C#/域项目清扫：`Attoy.App` 与 `Attoy.Core`/`Attoy.Import`/`Attoy.Sync`/`Attoy.Mcp`/`Attoy.Ai`/`Attoy.Remote`/`Attoy.Security`/`Attoy.Terminal`/`Attoy.Protocols.*`/`Attoy.Notes` 所有用户可见状态/错误/标签/选项/搜索项均改用资源键；`SettingsOptionCatalog` 与设置子 VM 支持语言切换时重建选项/分类/快捷键帮助，`SettingsSearchService` 与主题/预设目录按当前语言动态解析。
- 剩余中文字面量（`python3 scripts/i18n-audit.py`，排除 `PinyinSearch` 词典）：**59 处 / 43 个唯一值**，全部为有意保留的非 UI 逻辑/数据：
  - `Attoy.Import.ExcelHostDirectory`（14 个唯一）：Excel 列名/协议/认证方式别名解析；
  - `Attoy.Sync.SyncSupport.SyncFailureClassifier`（12）：错误文本分类子串；
  - `Attoy.App.ViewModels.FileEditorViewModel.ClassifyRemoteSaveError`（4）：外部错误文本分类子串；
  - `Attoy.Core.Security.Otp`、`Core.Highlights.HighlightModels`、`Core.Identities.IdentityModels`（8）：OTP/提示词检测与内置高亮正则匹配中文日志关键字；
  - `Attoy.App.Services.LoginPromptHelper`（2）：密码提示正则；
  - `Attoy.App.ViewModels.FileBrowserOperationCoordinator`（2）：`压缩失败`/`解压失败` 内部前缀兼容；
  - `Attoy.Remote.RemoteProcesses` / `Attoy.App.ViewModels.RemoteProcessesViewModel`（各 1）：`"成功"` 结果哨兵；
  - `Attoy.App.Services.FileBackends`（1）：SCP 新建文件固定脚本中的 `目标已存在` 远端错误标记。
- 防回退：`scripts/i18n-audit.py` 检查三语 key 集合、空值、源码引用 key 是否存在、剩余 CJK 字面量分布；`S4Batch18ClosureTests` 检查字面量 key 覆盖与占位符一致性；新增界面文案必须使用 `{loc:Loc ...}` 或 `Localization.TCurrent`/`FormatCurrent`，不得直接写中文/英文可见文案。
- 翻译质量边界：en/zh-TW 为模型/代理生成的翻译并逐 key 做占位符、空值与 zh-CN 语义原样保留校验，仍建议在正式多语言发布前由母语者校对术语、长度和语气；不存在自动断言可以替代人工审校。
- 兼容门面：`Attoy.App.Services.Localization` 保留原 API 供视图模型/测试使用；`LocalizationManager.SetLanguage` 在非 UI 线程调用时异步派发绑定通知，避免测试线程与 Headless 绑定冲突。

## 快速验证

```sh
export PATH="$HOME/.dotnet:$PATH"
dotnet test Attoy.slnx --no-build --nologo \
  --filter "FullyQualifiedName~LocalizationResourceTests|FullyQualifiedName~S4AuditClosureTests|FullyQualifiedName~S4Batch18ClosureTests|FullyQualifiedName~S4Batch18HeadlessTests"
python3 scripts/i18n-audit.py
```

`docs/features.md` 为功能状态事实源；`docs/roadmap.md` S4-0 的 i18n 条目按“用户可见动态文案已迁移 / 逻辑字面量边界 / 人工翻译校对边界”标注。
