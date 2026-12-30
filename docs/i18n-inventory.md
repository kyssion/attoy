# i18n 资源化盘点与防回退约定

> 更新日期：2026-12-30（批次 15）。

## 当前状态

- 资源入口：`Localization.T(language, key, fallback)`、`Localization.Format(...)` 与 `LocalizationManager`；资源文件 `src/Attoy.App/Resources/Localization/{en,zh-CN,zh-TW}.json`。
- 三语资源覆盖：**932 个 key**（en / zh-CN / zh-TW 三语 key 一致，由 `LocalizationResourceTests` 与 `S4AuditClosureTests` 校验）。批次 15 新增 97 个 key：笔记标题/状态/关闭确认、取色器、工作区草稿折叠、窗口/SFTP 工具栏项目与作用域/菜单、面板工具条/重命名、监控后台任务、终端输出字符集/SSH 复用与 RTT、AI hooks 设置状态等。
- XAML 视图/对话框清扫：`src/Attoy.App/**/*.axaml` 共 45 个文件，其中 40 个含界面文案的视图/对话框使用 995 处 `{loc:Loc ...}` 绑定；`LocalizationManager` 提供实时绑定源，`S4BaselinesTests` 覆盖主题调色板/设置定位/诊断预览，批次 15 `S4Batch15HeadlessTests` 断言语言切换后笔记按钮/菜单助记/导航标题刷新；尚未对每个 XAML 控件逐一断言。
- 已资源化的动态格式键：`main.side_panel.dock_format`、`settings.located_format`、`settings.highlight.builtin_description`、`notes.count_format`/`notes.opened_format`/`notes.saved_format`、`monitor.tasks_summary_format`、`toolbar.move_to_zone_format`、`terminal.encoding_log`、`ssh.reusing_stage_format`、`settings.ai_hooks_saved_count_format` 等；本批新增笔记状态/取色器/工作区草稿/面板工具条/监控任务/编码/hooks 状态等 C# UI 文案已使用资源键（带中文 fallback）。
- 防回退：`LocalizationResourceTests` 检查三语 key 一致性；`S4AuditClosureTests.I18n_resources_are_complete_and_support_runtime_language_switch` 检查资源规模、运行时切换与 XAML 资源化产物；新增 XAML 界面文案必须使用 `{loc:Loc ...}` 或 `Localization.T`，不得直接写中文/英文硬编码。新增 `SettingsPageView` 管理面板/诊断卡片/设置项/主机三态覆盖/AI 面板入口/文件编辑器预览等文案均已入三语 JSON。
- 翻译质量边界：en/zh-TW 资源包含 MyMemory 机器翻译与后续人工/模型补充，已做占位符 `{0}` 对齐与空值检查，但仍需在正式多语言发布前人工校对术语与长度；`settings.show_terminal_rtt` 已改为准确描述“输入→输出响应延迟，非网络 RTT”。机器翻译不改变 zh-CN fallback 的语义。
- C# 动态文案边界：ViewModel/Service/错误与日志中的中文状态/错误消息仍保留中文作为默认 fallback（批次 15 脚本统计 `src/Attoy.App` C# 字符串字面量约 2,304 个唯一含中文字面量，全部 `src` 约 2,918 个，含 `DetachedPanelWindow`/`AutofillPromptWindow`/部分动态面板等 C# 构建 UI、管理面板/诊断状态提示与存量状态文本）；没有声称全部 C# 字符串已迁移。后续新改 UI 必须使用资源键，存量按页面/服务继续迁移。

## 快速验证

```sh
export PATH="$HOME/.dotnet:$PATH"
dotnet test Attoy.slnx --no-build --nologo \
  --filter "FullyQualifiedName~LocalizationResourceTests|FullyQualifiedName~S4AuditClosureTests|FullyQualifiedName~S4Batch14ClosureTests|FullyQualifiedName~S4Batch15HeadlessTests"
```

`docs/features.md` 为功能状态事实源；`docs/roadmap.md` S4-0 的 i18n 条目按“XAML 已资源化 / C# 动态文案未完成”分别标注。
