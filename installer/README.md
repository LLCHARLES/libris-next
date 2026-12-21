# Libris 安装（一条路）

完整安装包，不要手动替换任何文件。与现版 v0.1 同名升级：面板还是
**Libris**，装完无感，数据与设置原样保留。

1. 把发布 zip **整包解压**到一个普通文件夹（不要在 zip 里直接运行）。
2. **关闭 Altium Designer**（完全退出）。
3. 双击解压目录根部的 **`Install.cmd`**。
4. 按提示选 Altium 的 **`X2.exe`**：安装器会自动在
   `D:\AppData\Altium`、`C:\AppData\Altium` 和 Program Files 里找，
   找到几个就列几个让你选编号；没找到会弹文件选择框让你指 `X2.exe`。
5. 看到 `Libris 0.2.0 installed successfully.` 就装好了，
   再启动 Altium Designer，从 Panels 打开 **Libris**。

## 说明

- **装到哪里**：登记 `System\Libris.ins`（面板名 Libris），运行目录
  `System\Libris\0.2.0-pcb5\`（含 `Release.psd1`、`web\`、
  `online\bin\easyeda2altium.exe`、`online\bin\webview2\` 程序集），
  宿主/Core DLL 按冻结名（`LibrarySearch-0.2.0-AD<主版本>.dll` 等）
  放 `System\` 根目录，与 v0.1 同口径。安装器按 AD 主版本选宿主 DLL。
- **覆盖升级 / 回滚**：旧登记 `Libris.ins` 先复制成带时间戳备份，
  v0.1 运行目录 `System\Libris\0.1.0-pcb5\` 原样保留不动；要回 v0.1，
  关 AD 后把备份的旧 `Libris.ins` 覆盖回去即可。同版本重装时旧的
  `0.2.0-pcb5` 先改名成带时间戳备份；中途失败自动回滚，不留半成品。
  新版确认没问题后，备份可手动删。早期并存版的 `LibrisNext.ins`
  若存在，会先备份再移除，面板只留一个 Libris。
- **需要管理员权限时**：Windows 会弹提权确认，点「是」即可；提权子进程的
  全部输出会回显到安装窗口，失败原因看得见，不会静默失败。
- **WebView2 Runtime**：面板依赖 Microsoft Edge WebView2 Runtime。
  安装器会检测，没装会给出微软官方下载链接并让你确认是否继续；
  没装运行时面板打不开，装好运行时再开 AD 即可，不用重装 Libris。
- **数据不动**：全局库在 `Documents\Libris`，设置与日志在
  `%LOCALAPPDATA%\Libris`，与 v0.1 同路径，升级不迁移、不删除。
  工程总库仍是工程内 `Libraries\Libris\Unified`。
- **日志与版本证明**：每次安装在 `%LOCALAPPDATA%\Libris\install-*.log`
  留日志（卸载为 `uninstall-*.log`），运行目录里有
  `install-receipt.json` 记录版本、AD 路径、宿主 DLL 与备份位置。
  出问题把日志文件发回来，不要先清缓存或反复重装。
- **卸载**：关 AD 后双击根目录 `Uninstall.cmd`，同样选 `X2.exe`。
  只把 `System\Libris\0.2.0-pcb5\` 与指向 0.2.0 宿主的 `Libris.ins`
  移到 `System\Libris-0.2.0-uninstalled-<时间戳>\`，可手动移回撤销；
  v0.1 运行目录、安装备份、System 里的 DLL 与用户数据都不动。

## 高级（命令行）

```powershell
# 只验包不装（哈希清单 + 部署清单全核对）
powershell -File installer\Install.ps1 -SelfCheck
# 预演：打印将要做什么，不落盘
powershell -File installer\Install.ps1 -AltiumExe "D:\AppData\Altium\...\X2.exe" -DryRun
# 无交互（CI/脚本）：X2.exe 必须能唯一自动找到，或用 -AltiumExe 指定
powershell -File installer\Install.ps1 -NonInteractive -AltiumExe "D:\...\X2.exe"
```

占位/示例包（无真实 host/converter 构建）会被安装器明确拒绝，不能装。

## 打包口径（给打包侧）

包内 `payload\` 镜像运行目录，安装器逐项核对、缺一拒绝：

```text
payload\web\index.html（及前端静态文件）
payload\online\bin\easyeda2altium.exe
payload\online\bin\webview2\WebView2Loader.dll
payload\online\bin\webview2\net462\Microsoft.Web.WebView2.Core.dll
payload\online\bin\webview2\net462\Microsoft.Web.WebView2.WinForms.dll
payload\online\bin\webview2\netcore\Microsoft.Web.WebView2.Core.dll
payload\online\bin\webview2\netcore\Microsoft.Web.WebView2.WinForms.dll
payload\host\LibrarySearch-0.2.0-AD<主版本>.dll（可多颗，按 AD 选）
payload\host\LibrarySearch.Core-0.2.0*.dll（至少一颗）
```

薄宿主↔Core 配对：每颗薄宿主按名加载一颗 Core
（`HostRuntime.CoreFileName`，如 AD26/net8 宿主加载
`LibrarySearch.Core-0.2.0-net8.dll`、netfx48 宿主加载无后缀那颗）。
打包时配对表写进 `manifest.json` 的 `hostCorePairs`（源自
`host/Build.Host.ps1` 产物旁的 `HostRuntime.g.cs` /
`host-core-pair.json`）；`verify_package.py` 与安装器都校验所选
薄宿主指向的 Core 在包内，只有错运行时 Core 的包会被拒绝，
不会装成功后才在 AD 里加载失败。

运行目录里的 `Release.psd1` 由安装器从 `installer\Release.psd1`
部署，不必在 payload 里重复放。
