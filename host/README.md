# Libris Next 宿主后端（host/）

C# 只留 AD 面板注册 + WebView2 容器 + JS↔C# 桥 + 放置；后端业务
（搜索/详情/筛选/分页/历史/预览数据/获取/放置准备/Designator/
采纳修改/自动采纳/设置/日志/本地库/诊断/更新检查）从现仓
LLCHARLES/libris v0.1 移植复用，不重写业务规则。桥协议与每个
type 的 result 形状见 [BRIDGE.md](BRIDGE.md)。

## 移植清单

原样复制（与现仓 `plugin/src/` 逐文件一致，仅 `LibraryStore.cs`
版本号 0.1.0→0.2.0）：

- `src/LibraryStore.cs` — 设置/历史/Designator、下载获取、本地库索引、工程复制
- `src/UnifiedLibrary.cs` — 总库合并、采纳修改、自动采纳、命名
- `src/ModelSearch.cs` — 中文 lceda 搜索/筛选/分页、替代料、产品图缓存
- `src/PreviewPane.cs` — 预览几何 DTO + `PreviewLoader`（含 GDI 回退，未启用）
- `src/WebPreviewPane.cs` — WebView2 晚绑定加载（预览回退保留）
- `src/HostLibraryRefresh.cs` — AD 库刷新/关库文档（晚绑定）
- `src/PortableJson.cs`、`src/Diagnostics.cs`、`src/PartStatus.cs`
- `src/UiTheme.cs`、`src/PanelLayout.cs`、`src/ToolbarLayout.cs` — 设置模型与派生
- `src/Updates.cs` — 更新检查（`UpdatePage` WinForms 页未启用）
- `src/UiHelpers.cs` — 现版 UI 辅助类型最小抽取（`PanelButton`/
  `DragSplitter` 及依赖，`UpdatePage`/GDI 回退预览引用；面板专属
  呈现未移植，见文件头注释）

新写（编排/容器，不含业务规则）：

- `src/BackendService.cs` — 现版 `LibraryPanel`/`InlineSearch` 的非 UI
  编排搬到桥后面（搜索合并离线回退、获取、放置准备、采纳、设置等）
- `src/Bridge.cs` — `{id,type,payload}` 分发，异常记日志 + `ok:false`
- `src/WebPanel.cs` — 全界面 WebView2 容器（晚绑定反射，照
  `WebPreviewPane` 加载口径；前端静态文件在运行目录 `web/`，
  虚拟主机 `https://libris.local/`，用户数据
  `%LOCALAPPDATA%\Libris\WebView2`）
- `src/Plugin.cs` — AD 薄宿主入口，照现版改面板内容为 WebPanel

未移植的 WinForms UI（前端重做）：`LibraryPanel.cs`、`InlineSearch.cs`、
`SettingsPage.cs`、`ThemePage.cs`、`ToolbarPage.cs`、`PanelPages.cs`、
`ResultScrollBar.cs`。

## 冻结宿主 ABI（LibrarySearch 字样保留处）

照现仓口径：每版 AD 一个薄宿主 DLL
`LibrarySearch-0.2.0-AD<主版本>.dll`（只含 `Plugin.cs` + 生成的
`HostRuntime.g.cs`），加载共享 Core
`LibrarySearch.Core-0.2.0[-netN].dll`；命名空间 `LibrarySearch` /
`CSharpPlugin`、类名 `PluginFactory`/`SearchModule`/`SearchPanelView`/
`SearchForm`、面板名 `Libris`、命令 `ShowSearch` 均不变。
`Libris.ins.template` 与现仓一致。

## 构建

- CI / 现代运行时：`dotnet build host/LibrisNext.Host.csproj -c Release`
  （net8.0-windows，产 Core；无编译期 WebView2 引用）。
- 全运行时 Core：`host/Build.Core.ps1 -ManagedRuntime netfx48|net6windows|net8windows|net10windows`
  （netfx48 用 Framework csc，照现仓 `Build.Shared.ps1`）。
- AD 薄宿主：`host/Build.Host.ps1 -AltiumSystem <AD System 目录> -AdMajor 26 -ManagedRuntime net8windows -SdkVersion <版本>`
  （照现仓 `Build.Host.ps1`；AD 版本/运行时自动探测归 installer 接入）。
- 运行目录布局（安装包负责）：`<AD System>\Libris\0.2.0-pcb5\` 下含
  `Release.psd1`、`web/index.html`（前端 dist）、
  `online/bin/easyeda2altium.exe`、`online/bin/webview2/{net462,netcore}/`
  WebView2 程序集 + `WebView2Loader.dll`。

数据路径不变：`Documents\Libris`、`%LOCALAPPDATA%\Libris`
（settings.json/Logs/WebView2）、工程 `Libraries\Libris\Unified`。
