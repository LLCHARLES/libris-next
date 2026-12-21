# WebView2 程序集（vendored）

`tools/package.py` 默认从本目录取 WebView2 程序集，部署到包内
`payload/online/bin/webview2/`（运行目录 `online/bin/webview2/`）：

```text
WebView2Loader.dll
net462/Microsoft.Web.WebView2.Core.dll
net462/Microsoft.Web.WebView2.WinForms.dll
netcore/Microsoft.Web.WebView2.Core.dll
netcore/Microsoft.Web.WebView2.WinForms.dll
LICENSE.txt
NOTICE.txt
```

出处：与现版 Libris v0.1（LLCHARLES/libris）仓内
`plugin/online/bin/webview2/` 逐文件一致（Microsoft WebView2 SDK
可再分发程序集；宿主晚绑定反射加载，无编译期引用）。本仓此前无此
资产，故原样 vendored 到 `tools/webview2/`，CI 与本机打包都从这里
取，不依赖仓外路径。`LICENSE.txt` / `NOTICE.txt` 随程序集一起进
包（`payload/online/bin/webview2/`），`manifest.json` 的
`sources.webview2` 记录出处。更新时整套替换并核对两份许可证文件
仍在，不要只换单个 DLL。

可用 `--webview2-dir <目录>` 或环境变量 `LIBRIS_WEBVIEW2_DIR`
覆盖来源（目录结构须与上表一致）；未给时依次找
`host/online/bin/webview2/`、`plugin/online/bin/webview2/`、
`tools/webview2/`。
