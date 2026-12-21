# JS↔C# 桥协议（Libris Next 宿主）

Web 前端经 `window.chrome.webview.postMessage({id, type, payload})` 发消息，
宿主以 `PostWebMessageAsJson` 回 `{id, ok, result}` 或 `{id, ok:false, error}`。
`id` 原样回传；异常一律记日志（`%LOCALAPPDATA%\Libris\Logs`）+ 回
`ok:false` 与中文错误信息，前端状态栏提示，**不弹 AD 崩溃框**。

字段名口径：信封与 payload 为小驼峰；**result 内字段名与现版模型一致
（PascalCase）**，即 `ModelCandidate` / `LibraryRecord` / `UserSettings` /
`PreviewData` 等现版 DTO 的字段名，前端按本文件对接。无数据源的字段为
`null` 或空串，前端显示「—」，宿主不推测填充。

数据路径不变：库目录默认 `Documents\Libris`（`settings.LibraryRoot` 可改），
设置/日志/WebView2 用户数据在 `%LOCALAPPDATA%\Libris`，工程总库在工程
`Libraries\Libris\Unified`（只装已放置器件）；命名纯型号、C 编号在
`LCSC Part` 参数、Comment 为值/关键参数/封装，均由转换器与
`UnifiedLibrary` 现版规则保证，桥层不改。

## ping

payload 无。result：

```json
{"Pong":true,"Version":"0.2.0","DisplayVersion":"0.2",
 "HostTarget":"AD26 / SDK 26.1.1.7","AdMajor":26}
```

## search

payload：`{query, page, pageSize, filters}`。`page` 从 1 起；
`pageSize<=0` 时宿主按现版口径取（普通 20、C 编号精确搜 10）。
`filters` 可选字段：

| 字段 | 说明 |
| --- | --- |
| `source` | `online`（默认）/ `downloaded`（已下载）/ `local`（本地库） |
| `kind` | `all`（默认）/ `symbol` / `footprint`，仅 downloaded/local 生效 |
| `catalogId` / `brandId` | 分类/品牌 id（来自上一页 `Facets`）；也可传 `category` / `brand` 名称，宿主按已缓存候选解析 id |
| `standard`（或 `package`） | 封装名筛选 |
| `inStockOnly`（或 `inStock`） | 仅有库存 |
| `sort` | `relevance`（默认）/ `stock` / `price` / `model`，只排本页（接口不支持排序，现版口径） |

在线搜索走现版中文接口 `pro.lceda.cn`（口径不变）；第 1 页显式搜索记入
搜索历史（上限 20）。C 编号精确搜在线失败/无结果且本机已下载时，本机
条目并到结果首位，`OfflineFallback:true`。

result（online）：

```json
{"Source":"online","Query":"TP4057","Page":1,"PageSize":20,"Total":123,
 "TotalPages":7,"HasPreviousPage":false,"HasNextPage":true,
 "Items":[ /* Candidate，见下 */ ],
 "Facets":{"Catalogs":[{"Id":1,"Label":"电源管理","Count":5}],
           "Packages":[{"Value":"SOT-23-6","Label":"SOT-23-6","Count":3}],
           "Brands":[{"Id":2,"Label":"TPOWER","Count":4}]},
 "Warning":"","OfflineFallback":false}
```

`Facets` 由当前页结果派生（现版口径），筛选后重新搜索即按新结果重填。

Candidate（列表与详情共用，现版 `ModelCandidate` 全字段 + 状态）：

```json
{"Code":"C7473159","Model":"TP4057","Manufacturer":"TPOWER",
 "Package":"SOT-23-6","Description":"…","Catalog":"电源管理",
 "Stock":"12345","Price":"0.35","Highlight":"…",
 "ImageUrl":"https://…","Images":["https://…"],
 "DatasheetUrl":"https://atta.szlcsc.com/…","HasLibrary":true,
 "ProductId":"123456","StockUnit":"个","PackageUnit":"编带",
 "Designator":"U?","DesignatorOverride":null,"EffectiveDesignator":"U?",
 "PartClass":"Basic","ParamDescription":"…",
 "Specs":[{"Key":"工作电压","Value":"4.5V~6.5V"}],
 "PriceTiers":[{"Key":1,"Value":"0.35"},{"Key":100,"Value":"0.30"}],
 "PackageNumber":3000,"SplitRatio":1,"CatalogId":1,"BrandId":2,
 "Status":"Downloadable","StatusLabel":"可下载","LocalState":"None"}
```

`Status` 取值：`Downloaded` 已下载 / `InLocalLibrary` 本地库已存在 /
`Downloadable` 可下载 / `NotDownloaded` 未下载 / `UpdateOrConflict`
存在更新或冲突；`StatusLabel` 为对应中文。`LocalState`：
`None`/`Downloaded`/`InLocalLibrary`/`UpdateOrConflict`。
`Stock`/`Price` 为接口原始字符串（可能带单位/为空），前端解析展示。

result（downloaded/local）：`Items` 为 Record 数组，`Total` 为匹配总数
（最多返回前 500 条），`Facets:null`，分页字段固定单页。

Record（现版 `LibraryRecord` 展示字段）：

```json
{"Code":"C7473159","Name":"TP4057","Kind":"Symbol","KindLabel":"原理图符号",
 "DisplayName":"TP4057","DisplayRelatedName":"SOT-23-6","RelatedName":"…",
 "Description":"…","ShortDescription":"…","PackageName":"SOT-23-6",
 "FilePath":"…\\Libris.SchLib","SourcePath":null,"LibraryRoot":"…\\Documents\\Libris",
 "ValidationError":null,"Downloaded":true,"Model3dStatus":"embedded",
 "Model3dLabel":"含 3D","SymbolName":"TP4057","FootprintName":"SOT-23-6",
 "DesignatorOverride":null}
```

## detail

payload：`{code}`。result 为 Candidate 全字段，另加：

```json
{"Alternatives":[{"Code":"C123","Model":"…","Brand":"…","Package":"…",
                  "Description":"…","Catalog":"…"}],
 "Resources":[{"Key":"symbol","Name":"原理图符号","State":"Cached",
               "LocalLabel":"已下载","Update":null,"Error":false,"Folder":"…"},
              {"Key":"footprint",…},{"Key":"model3d",…},{"Key":"datasheet",…}],
 "DownloadedRecords":[ /* Record 数组，本机已下载的符号+封装 */ ],
 "ShopUrl":"https://item.szlcsc.com/123456.html"}
```

替代料来自立创海外站 `wmsc.lcsc.com`（现版口径，只取型号/编号/品牌/
封装/参数，不展示海外库存价格）；为空或获取失败时 `Alternatives:[]`，
前端隐藏替代料页签。`Resources.State`：
`Unknown`/`None`/`Cached`/`InLibrary`；`Update` 无在线比对来源恒
`null`（显示「—」）。

## preview

payload：`{code}`。result 为转换器 `--preview-geometry` 的 JSON 原样
（现版 `PreviewData` DTO，单位 mm、Y 向上）：

```json
{"Version":1,"Code":"C7473159","Unit":"mm","YAxis":"up",
 "Symbol":{"Name":"TP4057","Units":[
   {"Prefix":"U","Pins":[{"Number":"1","Name":"TEMP","X":0,"Y":0,
     "EndX":0,"EndY":0,"Rotation":0,"Length":0,"Visible":true,
     "NameVisible":true,"NumberVisible":true,"Inverted":false,"Clock":false}],
    "Rectangles":[{"X":0,"Y":0,"Width":0,"Height":0,"StrokeWidth":0,"Layer":0,"Fill":false}],
    "Circles":[],"Ellipses":[],"Polylines":[],"Arcs":[],"Texts":[]}]},
 "Footprint":{"Name":"SOT-23-6",
   "Pads":[{"Number":"1","Shape":"RECT","X":0,"Y":0,"Width":0,"Height":0,
     "Rotation":0,"HoleDiameter":0,"HoleLength":0,"SlotAngle":0,
     "Layer":1,"Plated":true,"Points":null}],
   "Tracks":[],"Circles":[],"Arcs":[],"Rectangles":[],"Texts":[],
   "Holes":[],"Regions":[]},
 "Model3d":{"Name":"…","Vertices":[[0,0,0]],"Faces":[[0,1,2,0]],
   "Materials":[[0.5,0.5,0.5,1]],"Size":[0,0,0],
   "SourceFaceCount":0,"Truncated":false}}
```

`Model3d` 可能为 `null`（无 3D）。符号绘制顺序与主体/图形分类口径
（填充先画、引脚居中、线与边框最后；分类只管颜色）由前端按现版
`PreviewPane`/`preview.js` 规则实现，宿主只给几何。

## place

payload：`{code, kind:"symbol"|"footprint", designator?}`。
`designator` 传了就先按现版口径校验（字母/数字/`?`/`_`/`-`/`.`，
最长 16）并持久化覆盖值（等于 LCSC 原值则清除覆盖），放置用修改值。
未下载或校验失败时宿主先获取再放置。result：

```json
{"Placed":true,"Code":"C7473159","Kind":"Symbol","Name":"TP4057",
 "AutoAdoptedCodes":[],"Message":"在画布点击位置；按 Esc 结束放置。"}
```

`Placed:true` 表示放置命令已发出、等用户在画布点击（Esc 结束）；
自动采纳发生时 `AutoAdoptedCodes` 非空且 `Message` 为采纳提示。
当前文档/工程不对、总库未保存修改等情况回 `ok:false` 中文原因。

## download

payload：`{code, refresh?, include3d?}`。`refresh:true` 重新获取；
`include3d:true` 补齐 3D（默认按 `settings.Download3dByDefault`）。
result：

```json
{"Code":"C7473159","Reused":false,"Records":[ /* Record×2 */ ],
 "SymbolName":"TP4057","FootprintName":"SOT-23-6",
 "Model3dStatus":"embedded","Model3dLabel":"含 3D","Warning":""}
```

`Model3dStatus`：`embedded`/`available`/`unavailable`/
`download-failed`/`invalid`。

## settings.get / settings.set

`settings.get` result：

```json
{"Settings":{ /* UserSettings 全量，见下 */ },
 "UpdateState":{"Automatic":true,"IncludeBeta":false,
                "LastAttemptUtc":"","NotifiedVersion":""},
 "Version":"0.2.0","DisplayVersion":"0.2","HostTarget":"AD26 / SDK …",
 "AdMajor":26,"ProfileRoot":"…\\AppData\\Local\\Libris",
 "DefaultLibraryRoot":"…\\Documents\\Libris",
 "DistributionRoot":"…\\Libris\\0.2.0-pcb5","Warning":""}
```

`settings.set` payload：`{settings:{…全量…}, updateState?{Automatic,IncludeBeta}}`。
**必须传全量对象**（先 `settings.get` 再改字段回传）；宿主按现版
`Effective()` 规则校验规范化（主题/工具栏/布局/符号外观/历史/Designator），
库目录变更时建目录+写探针确认可写、已有下载不搬移并重载目录。
result 同 `settings.get`，另加 `LibraryRootChanged`、`LocalRootsChanged`
两个布尔（后者为 true 时前端应调 `local.scan` 重扫）。

UserSettings（与 `settings.json` 同形状，现版字段全量）：

```json
{"UsageNoticeVersion":1,"Download3dByDefault":true,"AutoAdoptEdits":true,
 "Appearance":{"Mode":"Classic","Background":"#FFFFFF","BodyFill":"#FFFFB0",
   "BorderColor":"#800000","PinColor":"#800000","GraphicBorderColor":"#0000FF",
   "GraphicFillColor":"#0000FF","TextColor":"#000080","PinNumberColor":"#000000",
   "AccentColor":"#9B3030","FontFamily":"Times New Roman","PinNameSize":10,
   "PinNumberSize":10,"LabelSize":10,"LineWidth":0,"CornerRadius":20,
   "FillBody":true,"RoundedCorners":false,"HideDuplicatePinNames":false,
   "ShowComment":true,"Label":"经典 AD"},
 "Theme":{"Background":"#1E1E20","Accent":"#E6D29B","Preset":"深灰"},
 "Toolbar":{"Order":["kind-all","kind-symbol","kind-footprint","catalog",
                      "package","brand","stock","sort"],"Hidden":[]},
 "Layout":{"DetailWidth":42,"PreviewHeight":40,"PreviewCollapsed":false,
   "DetailHeaderHeight":42,"DetailImageWidth":54,"DetailResourceHeight":18,
   "PreviewSplitWidth":50},
 "LibraryRoot":"…\\Documents\\Libris","LocalIndex":"",
 "LocalLibraryRoots":[],"Designators":{"C7473159":"U?"},
 "SearchHistory":["TP4057"]}
```

`Appearance.Mode`：`Modern`/`Classic`/`Custom`（`Label` 只读，set 时忽略）；
`Layout` 各比例为百分比，宿主钳制到现版范围。

## history.get / history.clear

result：`{"Items":["最近搜索", …]}`，最近在前、上限 20。
`history.clear` 清空后返回同形状。

## openExternal

payload：`{url}`，只允许 http/https（数据手册、立创商城、反馈页等）。
result：`{"Opened":true,"Url":"…"}`。

## log

payload：`{level, message}`，写入 `%LOCALAPPDATA%\Libris\Logs`。
result：`{"Logged":true}`。

## 全功能扩展 type（现版设置页/右键菜单动作）

| type | payload | result |
| --- | --- | --- |
| `library.open` | `{code, kind}` 在 AD 打开符号/封装库（已下载走总库视图） | `{Opened,Code,Kind,FilePath,Message}` |
| `library.delete` | `{codes:[…]}` 删除下载缓存（工程库/本地库不动） | `{DeletedCodes,FailedCodes,Errors,ResidualPaths,Versions,Cancelled,UnifiedError}` |
| `library.repair` | `{}` 备份并重建已下载总库 | `{BackupPath,Message}` |
| `library.detect` | `{scope:"global"\|"project"}` 检测总库手工修改 | `{Scope,Changes,Modified,Missing}`，Change=`{Code,SymbolName,FootprintName,Status,SymbolChanged,FootprintChanged}`，Status 如 `modified`/`only-in-baseline`/`only-in-edited`/`unchanged` |
| `library.adopt` | `{scope}` 采纳修改进 Overrides 并重建总库 | `{Scope,AdoptedCodes,Message}` |
| `local.scan` | `{roots?:[…], force?}` 扫描本地库（roots 空且无已存目录时弹文件夹对话框） | `{Cancelled,Roots,IndexPath,Records,ScannedFiles,CacheHits,Warnings}` |
| `dialog.folder` | `{description?, initialPath?}` 原生文件夹对话框 | `{Cancelled,Path}` |
| `diagnostics.export` | `{path?}` 导出反馈 ZIP（path 空弹保存对话框） | `{Cancelled,Path}` |
| `update.check` | `{}` 检查官网更新 | `{Available,Version,Release?{Version,Date,Channel,Notes,FileName,DownloadUrl,Size,SHA256,MinAdMajor,MaxAdMajor}}` |

更新下载/安装仍走安装包流程，桥只做检查与打开官网（`openExternal`）。
