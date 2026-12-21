# 契约核查：host/BRIDGE.md ↔ web/src/bridge.ts

复核时点：2026-12-21（CST，集成后回改）。本文件取代 17:31 的
初版核查——初版写的「result 系统性不对齐、前端缺 10 个 type、
无归一化层、面板名/运行目录不一致」均已不成立，不要再按初版
重做。契约真值仍以 `host/BRIDGE.md` 为准（与
`docs/bridge-protocol.md` 冲突时同此口径）。

**结论：已对齐。** 信封/payload 小驼峰、result PascalCase，
前端经 `web/src/hostmap.ts` 归一化层映射为 UI 小驼峰形状；
无宿主时 `demo.ts` 返回宿主形状 DTO、与真宿主走同一归一化层，
浏览器预览与 AD 内共用一条代码路径。

## 对齐项（逐项核过）

- 信封：`{id, type, payload}` → `{id, ok, result|error}`，`id`
  原样回传，前端按 `id` 配对、30 秒超时；宿主异常记日志并回
  `ok:false` + 中文原因。
- type 清单：契约 21 个（12 核心 + 9 扩展），前端 `HostType`
  全部声明，含 `history.clear` 与 9 个扩展（`library.open`、
  `library.delete`、`library.repair`、`library.detect`、
  `library.adopt`、`local.scan`、`dialog.folder`、
  `diagnostics.export`、`update.check`）；宿主 `Bridge.cs`
  分发同为 21 个，无契约外 type。
- result 归一化：`mapHostResult` 逐 type 映射
  ping/search/detail/preview/place/download/settings.get/
  settings.set/history.get/history.clear/openExternal/log 及
  9 个扩展；`default` 分支原样透传只兜未知 type。ping 取
  `DisplayVersion`/`Version` 拼状态文案；place/download 取
  `Message`/`Warning`/`AutoAdoptedCodes`；history 取 `Items`。
- settings 双向映射：`settings.set` 先 get 全量再改，映射层
  合并回 raw 全量对象、未知字段原样保留（不冲现版
  `settings.json` 的布局/工具栏/历史/Designator 覆盖等）；
  `Theme.Background/Accent` 自定义值回填、与预设默认相同才
  置空；`preset` 空串回退用 `||`；多本地库目录
  `LocalLibraryRoots[]` 未改动时保留原数组。
- 面板名与运行目录：面板 `Libris`、注册 `System\Libris.ins`、
  运行目录 `System\Libris\0.2.0-pcb5\`，host/installer/tools
  文档与 `installer/Release.psd1` 一致（早期并存版
  `LibrisNext.ins` 安装时备份后移除，只留一个面板）。
- 数据路径：全局库 `Documents\Libris`、设置/日志/WebView2
  `%LOCALAPPDATA%\Libris`、工程总库 `Libraries\Libris\Unified`
  （只装已放置），与现版同口径，安装/卸载不动用户数据。

## 仍待实机/集成确认（不是契约不对齐）

- preview 符号主体/图形分类（矩形/圆/椭圆按 `Fill`/`Layer`
  判定）须与现版定版颜色口径在四颗样本上实机对：
  C660942、C601651、C47817653、C20616763（见
  `tools/check_samples.py`，数据层可离线/联网查，渲染结论
  归 Sato AD 实机）。
- search 的 `pageSize` 与 facets 回传（`catalogId`/`brandId`
  而非名称）在真宿主翻页/换词下确认不失效。
- 设置迁移：现版 `settings.json` 被新版读入、settings.set
  后不丢字段，实机验（真机联调前仍建议备份）。
- 薄宿主加载、WebView2 面板、放置全链路等 AD 实机清单见
  `docs/roadmap.md`，未验前不要冒充已验。
