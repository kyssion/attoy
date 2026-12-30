# i18n 资源化盘点与防回退约定

> 更新日期：2026-12-30。

## 当前状态

- 资源入口：`Localization.T(language, key, fallback)`、`Localization.Format(...)` 与 `LocalizationManager`；资源文件 `src/Attoy.App/Resources/Localization/{en,zh-CN,zh-TW}.json`。
- 三语资源覆盖：**785 个 key**（en / zh-CN / zh-TW 三语 key 一致，由 `LocalizationResourceTests` 与 `S4AuditClosureTests` 校验）。
- XAML 视图/对话框清扫：`src/Attoy.App/**/*.axaml` 共 44 个文件，其中 39 个含界面文案的视图/对话框、941 个含中文的 `Text/Content/Header/Title/PlaceholderText/ToolTip.Tip` 属性、743 个唯一文案，全部替换为 `{loc:Loc ui.<hash>}` 绑定；其余 5 个 AXAML（App/ConfirmDialog/PlaceholderPageView/SidePanelHost/TerminalTabView）无中文。`LocalizationManager` 提供实时绑定源，但当前没有 Headless 测试断言 XAML 控件在切换语言后刷新（仅测试管理器索引器与资源完整性）。
- 已资源化的动态格式键：`main.side_panel.dock_format`、`settings.located_format`、`settings.highlight.builtin_description`。
- 防回退：`LocalizationResourceTests` 检查三语 key 一致性；`S4AuditClosureTests.I18n_resources_are_complete_and_support_runtime_language_switch` 检查资源规模、运行时切换与 XAML 资源化产物；新增 XAML 界面文案必须使用 `{loc:Loc ...}` 或 `Localization.T`，不得直接写中文/英文硬编码。
- 翻译质量边界：本轮批量补齐的 en/zh-TW 文案由机器翻译（MyMemory）生成，已做占位符 `{0}` 对齐与空值检查，但仍需在正式多语言发布前人工校对术语与长度；机器翻译不改变 zh-CN fallback 的语义。
- C# 动态文案边界：ViewModel/Service/错误与日志中的中文状态/错误消息仍保留中文作为默认 fallback（2026-12-30 脚本统计 `src/Attoy.App` 的 C# 字符串字面量中约 2,102 个唯一值，含 `DetachedPanelWindow`/`AutofillPromptWindow` 等 C# 构建 UI；主要在服务层/ViewModel 内部分支与状态提示）；没有声称全部 C# 字符串已迁移。后续新改 UI 必须使用资源键，存量按页面/服务继续迁移。

## 快速验证

```sh
export PATH="$HOME/.dotnet:$PATH"
dotnet test Attoy.slnx --no-build --nologo \
  --filter "FullyQualifiedName~LocalizationResourceTests|FullyQualifiedName~S4AuditClosureTests"
```

`docs/features.md` 为功能状态事实源；`docs/roadmap.md` S4-0 的 i18n 条目已按真实边界拆分标注。
