# ADR-005：笔记数据模型、版本合并与同步（已实现）

- 状态：已实现（S5-0 批次 19/20；批次 21 修补并发保存/同步融合/交互：`Attoy.Notes` + `NotesPanelViewModel`/`NotesPanelView` + `NotesWindow` + `NoteFileLinkService` + `NoteQueryTool`/`NoteEditTool`；测试 `S5Batch19NotesCoreTests`/`S5Batch19NotesHeadlessTests`/`S5Batch20NotesIntegrationTests`）
- 日期：2026-12-27
- 相关路线图：S5-0（NOTE-01/02）、S5-3 AI/MCP 笔记工具
- 实现证据：`src/Attoy.Notes/NoteModels.cs`、`NoteMergeService.cs`、`NoteLocalState.cs`；`src/Attoy.App/Services/NoteFileLinkService.cs`、`NoteMarkdownServices.cs`、`NoteTools.cs`；`src/Attoy.App/ViewModels/NotesPanelViewModel.cs`、`Views/NotesPanelView.axaml(.cs)`、`MarkdownPreviewView.axaml(.cs)`、`NotesWindow.cs`；`src/Attoy.Sync/NoteSyncReconciler.cs`

## 背景

Attoy 已具备记录级配置存储（HLC/墓碑/合并）、加密备份/云同步、Markdown 解析/分栏预览、内置编辑器与 MCP/AI 工具基础，但笔记 UI/存储/同步合并尚未产品化。Motty 笔记支持文件夹树、标签、固定、排序、修订版本与祖先链合并、Markdown 编辑/预览、图片、主机关联、本机 Markdown 链接、AI `@` 提及与 MCP 读写。

## 决策

### 记录与存储

1. 复用 `ConfigStore` 记录类型：
   - `note`：`id`、`title`、`body`（Markdown）、`folderId`、`tags`、`pinned`、`order`、`createdAt`、`updatedAt`、`revision`、`ancestorRevisions`（或等价因果元数据）、`hostIds`（可选关联主机/分组标记），单条 payload 上限 **1 MiB**（写入前校验并给出可读错误）。
   - `note-folder`：`id`、`name`、`parentId`、`order`、`createdAt`、`updatedAt`。
   - `note-revision`：不可变修订快照（`noteId`、`revision`、`parentId`、标题/正文/文件夹/标签/主机关联/固定/创建时间），每笔记保留最近 50 条；同步范围与 `note`/`note-folder` 同为 `SyncScope.Notes`，备份/恢复随记录走。实现字段名沿用 `id`/`title`/`content`/`folderId`/`tags`/`hostIds`/`hostGroups`/`pinned`/`sortOrder`/`revision`/`revisionId`/`parentRevisionId`/`createdAt`/`updatedAt`。
2. 不新增独立数据库：笔记走现有 `records` 表与 `ConfigStore.Change`（乐观并发 `Expected`/`ExpectedKinds`），保证 HLC/墓碑/备份/同步/恢复副本语义一致。
3. 草稿、未保存编辑状态、侧边栏展开/折叠、滚动位置、窗口状态只存本机 `local` 表或临时文件，绝不进入同步/备份（实现：`note_draft:` 草稿与 `note_link:`/`note_folder_link:` 本地链接使用 `ConfigStore.Change.Local`；`BackupService` 导出本地值排除这两个前缀，`SyncService` 仅传共享记录）。
4. 链接到本机 Markdown 文件/文件夹的笔记：路径、指纹基线、关联状态仅存本机；同步/备份只带笔记正文/标题等共享内容（或按范围开关明确排除），不在其他设备恢复本机路径。实现：单笔记链接到 UTF-8 Markdown 文件，文件夹链接同步该文件夹（含子文件夹）笔记与目录顶层 `.md`（忽略隐藏/超大/非 UTF-8 文件，按标题清洗文件名并去重后缀）；游离/缺失文件按当前笔记重建，坏文件拒绝且不覆盖。

### 编辑与版本合并

1. 编辑先写工作草稿（内存/本机草稿），显式保存时以 `expectedRevision` 提交；冲突时保留本地草稿为冲突副本（新 `note` id 或草稿区），不静默覆盖远端较新版本。实现：VM 每次编辑自动保存本地草稿并在重新打开笔记/重启后恢复（提示“已从本机存储恢复”）；面板 `SaveCore` 读取加载时 `RevisionId` 并调用 `SaveChecked(note, expectedRevisionId)`，陈旧版本保留远端内容、将本地草稿保存为冲突副本并重载编辑器；MCP `note_edit` 强制要求 `expectedRevision` 并返回当前 `revisionId`。
2. 合并规则：若本机基于的 revision 是远端 revision 的祖先，则应用新 revision；若并发修改，进入冲突副本策略（保留两边文本，提示用户选择/合并），并在同步/保存结果中报告冲突而不是丢内容。实现：`NoteMergeService.Merge` 用共享修订映射找最近公共祖先，单边变更快进，双方非重叠行变更做有界 LCS 三路合并，重叠/字段冲突时返回冲突计数、合并结果与冲突副本候选；`NoteRepository.MergeIncoming` 持久化缺失远端修订快照并在显式合并时输出主笔记+冲突副本；`SyncService` 的自动同步路径用 `NoteSyncReconciler` 采用非重叠合并、冲突时保留 HLC 胜者原笔记并把败者作为新冲突副本（避免冲突标记在多端间反复扩散）。
3. 记录级同步仍由 HLC 合并决定记录胜负；祖先链解决同一笔记的编辑并发，避免“后写覆盖”丢数据。实现补充（批次 21）：`SyncService` 在 `_store.Merge` 前由 `NoteSyncReconciler.Prepare` 对账本地/远端笔记修订并使用 `NoteMergeService.Merge`，合并后 `Apply` 将非重叠合并结果保存为新修订；冲突时保留 HLC 胜者原笔记并将败者保存为冲突副本（标题带“冲突副本”后缀，按标题+正文去重），冲突副本与合并修订随本次推送同步到其他设备。
4. 链接本机 Markdown：保存后原子替换（保留 BOM/换行/权限）；写回前比对基线指纹，外部修改返回 `file_conflict` 并保留磁盘内容，不自动覆盖；草稿与外部文件同时修改时保留冲突副本。实现：磁盘原始字节 SHA-256 与归一化文本基线双指纹；写回用同目录临时文件+`File.Move(overwrite)` 并在 Unix 保留原文件权限；`file_conflict` 时磁盘不动、当前笔记正文改回磁盘内容、草稿保存为新冲突副本并返回副本 id；MCP 编辑同样触发该流程。
5. 修订/时间线可选展示，先确保数据模型可回溯，不提前承诺无限历史存储；清理策略随记录墓碑/备份策略评审。

### Markdown 渲染与安全

1. 复用现有 `MarkdownParser` 并扩展：行内图片（PNG/JPEG/GIF/BMP，16MP/32MiB 上限）、HTML 安全白名单渲染或明确转义、脚注、任务列表、表格内图片、代码高亮、预览选择/复制、查找替换、滚动同步。
2. 远程/本机图片加载仅通过当前笔记所在后端/限定本机路径，禁止任意 URL/路径读取；限制单图大小、总资源预算与内存；加载失败显示可读占位。实现：`NoteImageService` 支持剪贴板粘贴 PNG/JPEG/GIF/BMP 为 ≤512KiB `data:image/*;base64`（受 1MiB 笔记上限约束）、显式 http(s) URL 有界下载（32MiB/16MP/15s）、本机相对/绝对路径仅允许位于已链接 Markdown 文件目录或数据目录 `note-images` 根内（`..`/越界/`file:`/`//` 拒绝）；记录 payload >1MiB 在仓库层报可读校验错误。
3. 笔记内容被视为不可信输入：HTML/链接/图片解析不得执行脚本/命令；XSS/资源放大/路径穿越测试纳入验收。

### 集成边界

1. **同步**：`SyncScope.Notes` 已预留；接入同步范围 UI，支持文件夹/标签/正文合并与冲突报告；链接本机文件指向的内容不同步。
2. **AI/MCP**：`note_query` 只读；`note_edit` 仅“全部允许”暴露；使用 `expectedRevision` 防并发覆盖；MCP 编辑需遵守本机 Markdown 指纹冲突，未保存草稿不被外部读取；外部入口不提供整篇删除/主机分组编辑/文件目录关联（按需决策）。实现：`note_query` Low（observe 可调用，按 id 返回正文与 `revisionId`，列表搜索可限 limit/includeContent）；`note_edit` Medium 在 `McpToolHandlerAdapter` 与 `McpProtocolSession` 对非 `all` 拒绝/过滤，只改 title/content/tags/folderId/pinned 并保留 HostGroups/本机链接，保存后若存在本机链接则调用 `NoteFileLinkService.SyncNote` 并回报 `status=file_conflict` 与新冲突副本 id；内置 AI/CLI agent 目录共 22 工具，外部 MCP 20 工具。
3. **主机关联**：笔记可记录 `hostIds` 与内联主机标记（`{@Host:…@Address:…@User:…@Label:…@}`），展示/跳转复用现有主机目录；删除主机时保留文字引用并提示失效，不静默改写笔记。实现：`NoteHostLinkParser`/`NoteHostAssociation` 解析显式主机/分组/内联标记并标出未解析项，笔记面板提供主机/分组复选选择器与内联标记插入。
4. **Web/边界**：本机 Markdown 链接/对话框等桌面专属能力在 Web 端隐藏并文档说明；笔记正文与同步在 Web 可用时按现有 MCP/同步权限模型执行。当前仓库无 Web/relay 浏览器版（PLAT-03 未实现）；未来 Web 端不暴露本机 Markdown/文件夹双向同步、本机路径显示/选择器、独立笔记窗口与原生文件对话框，笔记列表/正文/搜索/同步/MCP 仍需遵守现有访问级别与权限模型。

## 测试与验收

- 数据：CRUD/文件夹树/标签/固定/排序/搜索/批量删除/1 MiB 限制/记录级同步收敛/墓碑/备份恢复。
- 版本：祖先链合并、并发冲突副本、外部修改 `file_conflict`、草稿恢复、原子写回与权限保留。
- 渲染：行内图片/HTML/脚注/任务列表/表格图片/代码高亮/滚动同步/XSS 与资源上限。
- 集成：AI `@` 提及、MCP `note_query`/`note_edit` 版本冲突、与同步范围/搜索联动。

## 未决问题（实现前评审）

- 冲突副本形态（S5-0 决定）：本机文件冲突与祖先链冲突副本均为新建 `note` 记录（标题带本地化“冲突副本”后缀），主笔记保留合并/磁盘内容；草稿仅在本机 `local` 表用于未保存恢复。
- 修订保留期限（S5-0 决定）：每笔记保留最近 50 条不可变修订快照，参与记录同步与备份；超限按旧修订记录删除。
- 笔记上限/图片（S5-0 决定）：正文上限 1MiB 且保存前检查记录 payload ≤1MiB；粘贴图片为 ≤512KiB data URI 内嵌正文，不引入二进制附件记录；本机/远程图片仅引用路径/URL 并以 32MiB/16MP 上限加载。
- 本机文件夹同步与 Web 边界（S5-0 决定）：仅同步文件夹内笔记与目录顶层 UTF-8 `.md`（≤1MiB、忽略隐藏/异常文件），不递归子目录/符号链接；本机路径/草稿不入同步与备份；Web 端桌面专属笔记能力不暴露，详见上文集成边界第 4 条。
