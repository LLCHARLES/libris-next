# tools

跨平台校验写 Python（本机/CI 真跑），Windows 专属构建写 PowerShell。

打包口径（`installer/README.md`）：包内 `payload/` 镜像运行目录
`System\Libris\0.2.0-pcb5\`，安装器逐项核对、缺一拒绝：

```text
payload/web/index.html（web/dist 的内容，不带 dist/ 一层）
payload/online/bin/easyeda2altium.exe
payload/online/bin/webview2/WebView2Loader.dll
payload/online/bin/webview2/net462/Microsoft.Web.WebView2.Core.dll
payload/online/bin/webview2/net462/Microsoft.Web.WebView2.WinForms.dll
payload/online/bin/webview2/netcore/Microsoft.Web.WebView2.Core.dll
payload/online/bin/webview2/netcore/Microsoft.Web.WebView2.WinForms.dll
payload/online/bin/webview2/LICENSE.txt、NOTICE.txt
payload/host/LibrarySearch-0.2.0-AD<主版本>.dll（薄宿主，可多颗）
payload/host/LibrarySearch.Core-0.2.0*.dll（共享 Core，至少一颗）
```

宿主/Core 用冻结名（LibrarySearch 字样保留），部署到 AD 的
`System\` 根；运行目录的 `Release.psd1` 由安装器从
`installer/Release.psd1` 部署，payload 里不重复放。

| 脚本 | 用途 |
| --- | --- |
| `package.py` | 组装发布 zip：web dist 内容 → `payload/web/`、converter → `payload/online/bin/easyeda2altium.exe`、WebView2 程序集 → `payload/online/bin/webview2/`、冻结名宿主/Core → `payload/host/`，加 installer + LICENSE/致谢，生成 `manifest.json`（含 WebView2 出处与薄宿主↔Core 配对表 `hostCorePairs`，源自宿主产物旁的 `HostRuntime.g.cs`/`host-core-pair.json`；配对不明或配对 Core 不在包内直接拒绝打包）与 `MANIFEST.sha256` 全文件哈希清单。`--host-dir` 可重复（递归找冻结名 DLL）；`--converter` 传 exe 文件（改名部署）或含它的目录；`--webview2-dir` 默认取 vendored 的 `tools/webview2/`（出处见其 README）。`--allow-placeholders` 组装明确标记的示例包（缺哪部分标哪部分：host/core/converter/webview2），示例包不可安装。版本与 `installer/Release.psd1` 不一致直接拒绝打包。 |
| `verify_package.py` | 验成品包本身（zip 或解压目录）：部署清单逐项核对缺一失败、无旧布局残留（`web/dist/`、`converter/`、`LibrisNext.Host.dll`）、清单与实际文件逐一对齐（多/少/哈希不符都报）、版本三处一致（manifest/VERSION.txt/Release.psd1，含冻结名与运行目录）、web 引用资产齐、二进制为真 PE、许可证与 WebView2 出处齐、Install.cmd 与 `Libris.ins.template` 接线正确、每颗薄宿主配对的 Core 都在包内（只有错运行时 Core 判失败）。占位包默认判失败，`--allow-placeholders` 时也须清单诚实标明缺失部分。 |
| `check_samples.py` | 四颗预览回归样本 C660942 / C601651 / C47817653 / C20616763 的数据层核查（pro.lceda.cn 中文搜索只读 GET，同现版口径）；渲染效果标待实机，不冒充。`--offline` 只打表。 |
| `package.ps1` | Windows 一条路：npm ci/build → dotnet build Core（产物已是冻结名 `LibrarySearch.Core-0.2.0-net8.dll`）→ 收集 `host/hosts/AD*` + `host/shared` 里预先编好的薄宿主/Core → 在 `converter/easyeda2altium-*/` 里 cargo test/build --release --locked → `package.py` → `verify_package.py`，任一步失败停并报错。薄宿主需 Altium SDK，本脚本不编：先用 `host/Build.Host.ps1 -AltiumSystem <AD System> -AdMajor <主版本>` 编好再打包；没有薄宿主又不带 `-AllowPlaceholders` 会明确报错停下。 |
| `webview2/` | vendored 的 Microsoft WebView2 程序集（与现版 v0.1 `plugin/online/bin/webview2/` 一致，含 LICENSE/NOTICE），打包默认来源，见其 README。 |

本地示例（无 Windows 构建时，示例包）：

```bash
cd web && npm ci && npm run build && cd ..
python3 tools/package.py --allow-placeholders
python3 tools/verify_package.py dist/LibrisNext-v0.2.0.zip --allow-placeholders
python3 tools/check_samples.py
```

正式发布包必须在 Windows 上用 `tools/package.ps1` 出（真实薄宿主 +
Core + converter），且 `verify_package.py` 不带
`--allow-placeholders` 全过。CI 无 Altium SDK、编不出薄宿主，CI 包
必然是标明 host 占位的示例包，不可当发布包。
