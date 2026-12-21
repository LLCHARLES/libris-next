# JS↔C# 桥协议（正式版）

本文件与宿主契约 [`host/BRIDGE.md`](../host/BRIDGE.md) 同步；
字段级形状以 `host/BRIDGE.md` 为准，本文件给 type 清单、形状要点
与异常口径。两者冲突时以 `host/BRIDGE.md` 为准并回改本文件。
前端对接现状与差异见 [`contract-check.md`](contract-check.md)。

## 信封与字段口径

- Web 前端经 `window.chrome.webview.postMessage({id, type, payload})`
  发消息；宿主以 `PostWebMessageAsJson` 回 `{id, ok, result}` 或
  `{id, ok:false, error}`，`id` 原样回传。
- 信封与 `payload` 字段为小驼峰；**`result` 内字段名与现版模型
  一致（PascalCase）**，即 `ModelCandidate` / `LibraryRecord` /
  `UserSettings` / `PreviewData` 等现版 DTO 的字段名。前端按此
  对接（可在桥层做一次归一化，UI 内部形状自定）。
- 无数据源的字段为 `null` 或空串，前端显示「—」，宿主不推测填充。
- 数据路径不变：库目录默认 `Documents\Libris`
  （`settings.LibraryRoot` 可改），设置/日志/WebView2 用户数据在
  `%LOCALAPPDATA%\Libris`，工程总库在工程
  `Libraries\Libris\Unified`（只装已放置器件）；命名纯型号、
  C 编号在 `LCSC Part` 参数、Comment 为值/关键参数/封装，
  桥层不改这些规则。

## 异常口径

- 任何异常一律记日志（`%LOCALAPPDATA%\Libris\Logs`）+ 回
  `ok:false` 与中文错误信息，前端状态栏提示，**不弹 AD 崩溃框**。
- 业务性失败（如当前文档/工程不对、总库未保存修改、放置前校验
  失败）同样回 `ok:false` 中文原因，不抛到宿主外。
- 前端可自设响应超时（现前端 30 秒），超时按失败提示处理；
  宿主不保证在超时内取消已开始的在线请求。

## 核心 type

| type | payload 要点 | result 要点 |
| --- | --- | --- |
| `ping` | 无 | `{Pong, Version, DisplayVersion, HostTarget, AdMajor}` |
| `search` | `{query, page, pageSize, filters}`，`page` 从 1 起，`pageSize<=0` 时宿主按现版口径取（普通 20、C 编号精确搜 10） | online：`{Source, Query, Page, PageSize, Total, TotalPages, HasPreviousPage, HasNextPage, Items[Candidate], Facets{Catalogs, Packages, Brands}, Warning, OfflineFallback}`；downloaded/local：`Items` 为 Record 数组（最多前 500 条）、`Facets:null`、单页 |
| `detail` | `{code}` | Candidate 全字段 + `{Alternatives[], Resources[], DownloadedRecords[], ShopUrl}` |
| `preview` | `{code}` | 转换器 `--preview-geometry` JSON 原样（`PreviewData`，单位 mm、Y 向上），`Model3d` 可为 `null` |
| `place` | `{code, kind:"symbol"\|"footprint", designator?}` | `{Placed, Code, Kind, Name, AutoAdoptedCodes[], Message}`；`Placed:true` 表示放置命令已发出、等画布点击（Esc 结束） |
| `download` | `{code, refresh?, include3d?}` | `{Code, Reused, Records[], SymbolName, FootprintName, Model3dStatus, Model3dLabel, Warning}` |
| `settings.get` | 无 | `{Settings(UserSettings 全量), UpdateState, Version, DisplayVersion, HostTarget, AdMajor, ProfileRoot, DefaultLibraryRoot, DistributionRoot, Warning}` |
| `settings.set` | `{settings:{…全量…}, updateState?{Automatic, IncludeBeta}}`，**必须传全量**（先 get 再改字段回传） | 同 `settings.get`，另加 `LibraryRootChanged`、`LocalRootsChanged`（后者为 true 时前端应调 `local.scan`） |
| `history.get` | 无 | `{Items:[…]}`，最近在前、上限 20 |
| `history.clear` | 无 | 清空后同 `history.get` 形状 |
| `openExternal` | `{url}`，只允许 http/https | `{Opened, Url}` |
| `log` | `{level, message}` | `{Logged}`，写入 `%LOCALAPPDATA%\Libris\Logs` |

### search 要点

- `filters.source`：`online`（默认）/ `downloaded` / `local`；
  `filters.kind`：`all`（默认）/ `symbol` / `footprint`，仅
  downloaded/local 生效。
- `filters.catalogId` / `brandId` 来自上一页 `Facets`；也可传
  `category` / `brand` 名称，宿主按已缓存候选解析 id。
  `standard`（或别名 `package`）为封装筛选；
  `inStockOnly`（或别名 `inStock`）为仅有库存。
- `filters.sort`：`relevance`（默认）/ `stock` / `price` /
  `model`，只排本页（接口不支持排序，现版口径）。
- 在线搜索走现版中文接口 `pro.lceda.cn`；第 1 页显式搜索记入
  历史（上限 20）。C 编号精确搜在线失败/无结果且本机已下载时，
  本机条目并到结果首位，`OfflineFallback:true`。
- `Facets` 由当前页结果派生，筛选后重新搜索即按新结果重填；
  `Catalogs`/`Brands` 项为 `{Id, Label, Count}`，`Packages` 项为
  `{Value, Label, Count}`。

### Candidate / Record 要点

- Candidate（列表与详情共用）：`Code, Model, Manufacturer,
  Package, Description, Catalog, Stock, Price, Highlight,
  ImageUrl, Images[], DatasheetUrl, HasLibrary, ProductId,
  StockUnit, PackageUnit, Designator, DesignatorOverride,
  EffectiveDesignator, PartClass, ParamDescription,
  Specs[{Key, Value}], PriceTiers[{Key, Value}], PackageNumber,
  SplitRatio, CatalogId, BrandId, Status, StatusLabel,
  LocalState`。
- `Status`：`Downloaded` / `InLocalLibrary` / `Downloadable` /
  `NotDownloaded` / `UpdateOrConflict`，`StatusLabel` 为对应中文；
  `LocalState`：`None` / `Downloaded` / `InLocalLibrary` /
  `UpdateOrConflict`。`Stock`/`Price` 为接口原始字符串（可能带
  单位/为空），前端解析展示。
- Record（downloaded/local 与下载结果）：`Code, Name, Kind,
  KindLabel, DisplayName, DisplayRelatedName, RelatedName,
  Description, ShortDescription, PackageName, FilePath,
  SourcePath, LibraryRoot, ValidationError, Downloaded,
  Model3dStatus, Model3dLabel, SymbolName, FootprintName,
  DesignatorOverride`。

### detail / preview / place 要点

- `Alternatives` 来自立创海外站 `wmsc.lcsc.com`（只取型号/编号/
  品牌/封装/参数，不展示海外库存价格）；为空或失败时为 `[]`，
  前端隐藏替代料页签。`Resources` 四项
  （symbol/footprint/model3d/datasheet）的 `State`：
  `Unknown` / `None` / `Cached` / `InLibrary`；`Update` 无在线
  比对来源恒 `null`（显示「—」）。
- `preview` 宿主只给几何；符号绘制顺序与主体/图形分类（填充先画、
  引脚居中、线与边框最后；分类只管颜色）由前端按现版规则实现。
- `place` 的 `designator` 传了就先按现版口径校验（字母/数字/
  `?`/`_`/`-`/`.`，最长 16）并持久化覆盖值（等于 LCSC 原值则
  清除覆盖），放置用修改值；未下载或校验失败时宿主先获取再放置；
  自动采纳发生时 `AutoAdoptedCodes` 非空且 `Message` 为采纳提示。
- `download` 的 `Model3dStatus`：`embedded` / `available` /
  `unavailable` / `download-failed` / `invalid`；`include3d`
  默认按 `settings.Download3dByDefault`。

### settings 要点

- `UserSettings` 与 `settings.json` 同形状，现版字段全量：
  `UsageNoticeVersion, Download3dByDefault, AutoAdoptEdits,
  Appearance{…}, Theme{Background, Accent, Preset},
  Toolbar{Order, Hidden}, Layout{…}, LibraryRoot, LocalIndex,
  LocalLibraryRoots[], Designators{}, SearchHistory[]`。
- `Appearance.Mode`：`Modern` / `Classic` / `Custom`
  （`Label` 只读，set 时忽略）；`Layout` 各比例为百分比，宿主
  钳制到现版范围；宿主按现版 `Effective()` 规则校验规范化。
- 库目录变更时建目录 + 写探针确认可写，已有下载不搬移并重载目录。

## 全功能扩展 type

现版设置页/右键菜单动作，payload/result 字段级形状见
`host/BRIDGE.md` 末表：

| type | 说明 |
| --- | --- |
| `library.open` | `{code, kind}` 在 AD 打开符号/封装库 |
| `library.delete` | `{codes:[…]}` 删除下载缓存（工程库/本地库不动） |
| `library.repair` | `{}` 备份并重建已下载总库 |
| `library.detect` | `{scope:"global"\|"project"}` 检测总库手工修改 |
| `library.adopt` | `{scope}` 采纳修改进 Overrides 并重建总库 |
| `local.scan` | `{roots?, force?}` 扫描本地库（无已存目录时弹文件夹对话框） |
| `dialog.folder` | `{description?, initialPath?}` 原生文件夹对话框 |
| `diagnostics.export` | `{path?}` 导出反馈 ZIP（空则弹保存对话框） |
| `update.check` | `{}` 检查官网更新；下载/安装仍走安装包流程，桥只做检查与 `openExternal` 打开官网 |
