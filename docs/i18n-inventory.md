# i18n 资源化盘点与防回退约定

- 资源入口：`Localization.T(language, key, fallback)`，资源文件 `src/Attoy.App/Resources/Localization/{en,zh-CN,zh-TW}.json`。
- 三语 key 一致性由 `LocalizationResourceTests` 强制校验；新增 key 必须同时补齐 en / zh-CN / zh-TW。
- 导航标题、设置分类/页面标题（`Localization.NavTitle/CategoryTitle/PageTitle`）、命令面板占位/提示、主题编辑器、内联图片/回显/连字/触发器范围与导入器来源说明已资源化。
- 存量内部状态/日志/服务错误消息仍保留中文作为默认 fallback，属于本机内部文案；后续新改 UI 必须使用资源键，不新增硬编码界面文案。
- 防回退：CI/本地运行 `dotnet test --filter LocalizationResourceTests`；`docs/features.md` 为功能状态事实源。
