# i18n 资源化盘点与防回退约定

> 更新日期：2026-12-30（批次 14）。

## 当前状态

- 资源入口：`Localization.T(language, key, fallback)`、`Localization.Format(...)` 与 `LocalizationManager`；资源文件 `src/Attoy.App/Resources/Localization/{en,zh-CN,zh-TW}.json`。
- 三语资源覆盖：**835 个 key**（en / zh-CN / zh-TW 三语 key 一致，由 `LocalizationResourceTests` 与 `S4AuditClosureTests` 校验）。批次 14 新增 50 个 key：主机覆盖/设置 UI、主题预览/背景模糊、AI 运行状态/Inbox/插话/撤销审批、编辑器替换预览、管理面板（标题/说明/快捷入口/覆盖项/刷新/恢复）、诊断审核清单/预览/清理、合并策略与分割等新界面文案。
- XAML 视图/对话框清扫：`src/Attoy.App/**/*.axaml` 共 44 个文件，其中 39 个含界面文案的视图/对话框使用 966 处 `{loc:Loc ...}` 绑定；`LocalizationManager` 提供实时绑定源，`S4BaselinesTests` 新 Headless 测试覆盖主题调色板/设置定位/诊断预览，但尚未对每个 XAML 控件逐一断言语言切换后的文本刷新。
- 已资源化的动态格式键：`main.side_panel.dock_format`、`settings.located_format`、`settings.highlight.builtin_description`；管理面板快捷入口与诊断审核清单通过 `Localization.T` 从三语 JSON 读取并在 `ApplyLanguage` 时刷新。
- 防回退：`LocalizationResourceTests` 检查三语 key 一致性；`S4AuditClosureTests.I18n_resources_are_complete_and_support_runtime_language_switch` 检查资源规模、运行时切换与 XAML 资源化产物；新增 XAML 界面文案必须使用 `{loc:Loc ...}` 或 `Localization.T`，不得直接写中文/英文硬编码。新增 `SettingsPageView` 管理面板/诊断卡片/设置项/主机三态覆盖/AI 面板入口/文件编辑器预览等文案均已入三语 JSON。
- 翻译质量边界：en/zh-TW 资源包含 MyMemory 机器翻译与后续人工/模型补充，已做占位符 `{0}` 对齐与空值检查，但仍需在正式多语言发布前人工校对术语与长度；`settings.show_terminal_rtt` 已改为准确描述“输入→输出响应延迟，非网络 RTT”。机器翻译不改变 zh-CN fallback 的语义。
- C# 动态文案边界：ViewModel/Service/错误与日志中的中文状态/错误消息仍保留中文作为默认 fallback（批次 14 脚本统计 `src` 下 C# 字符串字面量约 2,817 个唯一含中文字面量，含 `DetachedPanelWindow`/`AutofillPromptWindow` 等 C# 构建 UI、管理面板/诊断状态提示与新功能状态文本）；没有声称全部 C# 字符串已迁移。后续新改 UI 必须使用资源键，存量按页面/服务继续迁移。

## 快速验证

```sh
export PATH="$HOME/.dotnet:$PATH"
dotnet test Attoy.slnx --no-build --nologo \
  --filter "FullyQualifiedName~LocalizationResourceTests|FullyQualifiedName~S4AuditClosureTests|FullyQualifiedName~S4Batch14ClosureTests"
```

`docs/features.md` 为功能状态事实源；`docs/roadmap.md` S4-0 的 i18n 条目按“XAML 已资源化 / C# 动态文案未完成”分别标注。
