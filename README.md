# Libris Next

Libris 的全界面 WebView2 重写，版本从 v0.2 起。正式名仍为 **Libris**；
本仓库是下一代开发线，验收全过后转正。

> **当前状态（2026-12-21）**：宿主、Web 前端、转换器、安装器与打包校验
> 代码均已落地，正在做前后端契约集成与实机验收，**尚未在 Altium
> Designer 实机验证**。已知的前后端字段形状差异见
> [`docs/contract-check.md`](docs/contract-check.md)，待实机清单见
> [`docs/roadmap.md`](docs/roadmap.md)。在实机验收通过前，请勿把本仓
> 构建当作正式版替换现行版。

## 与现仓关系

- 现行版：[LLCHARLES/libris](https://github.com/LLCHARLES/libris)
  （v0.1，WinForms 面板 + WebView2 预览），继续维护不动。
- 本仓：全界面进一个 WebView2（搜索 / 列表 / 详情 / 设置 / 预览），
  C# 只留 AD 宿主与 JS↔C# 桥，后端业务与 Rust 转换器从现仓移植/原样
  接入，不重写业务规则。
- 数据路径不变（见下），升级不迁移、不删除用户数据。
- 验收全过后本仓转正，现仓归档并指向本仓。

## 架构

| 目录 | 内容 |
| --- | --- |
| `host/` | C# 宿主：AD 面板注册、WebView2 容器、JS↔C# 桥、放置进 AD；后端业务（搜索/详情/获取/采纳/设置/本地库等）从现仓 v0.1 移植复用。桥契约见 [`host/BRIDGE.md`](host/BRIDGE.md)，正式版见 [`docs/bridge-protocol.md`](docs/bridge-protocol.md) |
| `web/` | React + TypeScript 前端（Vite 构建）：三大块布局、E 内凹槽面分界、宽窄双布局、五抓手、液态玻璃控制层、符号/封装/3D 预览（3D 用 three.js） |
| `converter/` | Rust 转换器，原样复制现仓源码树：下载 / 转换 / 建库 / 采纳修改 / 命名 / 预览几何 |
| `installer/` | 完整安装包：`Install.cmd` / `Uninstall.cmd`，覆盖升级自动备份与回滚 |
| `tools/` | 打包与校验：`package.py` 组装发布 zip 并生成全文件哈希清单，`verify_package.py` 验成品包，`check_samples.py` 预览样本数据层核查，`package.ps1` 为 Windows 一条路构建 |
| `docs/` | 桥协议、路线与待实机清单、契约核查记录 |

冻结宿主 ABI 不变：命名空间、面板名、命令名与现仓一致，内部保留
LibrarySearch 字样（见 `host/README.md`）。

## 功能

沿用现版定版行为，不回归：

- **搜索**：在线库 / 本地库 / 已下载三来源；分类 / 封装 / 品牌 / 有库存
  筛选与本页排序；分页；历史搜索最近 20 条；C 编号精确搜离线回退本机
  已下载条目。中文接口口径不变（`pro.lceda.cn`）。
- **详情**：产品图（页码与箭头叠图下、点击放大）、基本信息点击复制、
  Designator 可编辑且放置时生效、参数规格 / 库存与价格 / 替代料页签
  （无替代料时隐藏页签，替代料双击进其搜索）、数据手册 / 立创商城
  保持现版位置。无数据源字段显示「—」，不推测填充。
- **放置与下载**：放置原理图符号（主按钮）/ PCB 封装 / 下载器件；
  工程总库只装已放置器件；采纳修改与自动采纳；纯型号命名、C 编号在
  `LCSC Part` 参数、Comment 为值/关键参数/封装；放置后详情无操作
  10 秒倒计时关闭。
- **预览**：符号 / 封装 2D 与 3D 切换，滚轮缩放、拖动平移、双击复位；
  符号绘制顺序填充先画、引脚居中、线与主体边框最后，分类只管颜色；
  OVAL 焊盘胶囊画法、3D 抽稀口径沿用现版。
- **布局**：三大块分局（搜索筛选固定 / 列表详情内部滚动 / 元件预览
  固定底部）；分界只用 E 内凹槽面；宽窄双默认布局、入口在面板顶部
  （窄屏 440 档，预览双框上下堆叠、窄屏整体滚动），选完抓手照常拉、
  比例保留；五条分割抓手尺寸按角色保留差异不统一、全模糊渐变，
  大抓手单击折叠/展开预览、拖动调高、双击复位。
- **外观**：深浅统一口径只换色阶，石墨灰 + 淡香槟黄；背景与强调独立
  自定义、多预设；设置页左竖排导航、行式开关、符号外观内嵌展开即时
  保存（含「显示型号」开关）。
- **液态玻璃**：只上控制层（主按钮、页签、分段轨道、搜索胶囊、图标
  圆钮、预览工具钮、设置导航等），内容层保持 E 内凹实面。实现按
  [bilalgursen/liquid-glass](https://github.com/bilalgursen/liquid-glass)
  （MIT，文档 liquidglass.onemorethink.dev）的光学模型做 WebGL2
  真折射：SDF 胶囊几何、边缘带内沿法线折射采样、色散分通道采样、
  模糊与 rim 内高光，教程中的动效逐项保留不丢。出处与实现说明见
  `web/src/liquid-glass/SOURCE.md`（含未 verbatim 复制上游文件的说明）。
- **异常口径**：桥异常记日志 + 状态栏中文提示，不弹 AD 崩溃框。

## 安装（一条路）

完整安装包，不要手动替换任何文件：

1. **关闭 Altium Designer**（完全退出）。
2. 把发布 zip **整包解压**到一个普通文件夹（不要在 zip 里直接运行）。
3. 双击解压目录根部的 **`Install.cmd`**，按提示选 Altium 的
   **`X2.exe`**（安装器会自动查找并列出候选，找不到会弹文件选择框）。
4. 看到安装成功提示后**启动 Altium Designer**，从 System 面板打开
   Libris 面板确认出现。

细节（覆盖升级备份/回滚、提权、WebView2 Runtime 检测、与现版 v0.1
并存、卸载、日志位置）见 [`installer/README.md`](installer/README.md)。
占位/示例包（无真实 host 构建）会被安装器明确拒绝，不能装。

## 数据路径（不变）

- 全局库：`Documents\Libris`（可在设置中改库目录）
- 设置 / 日志 / WebView2 用户数据：`%LOCALAPPDATA%\Libris`
- 工程总库：工程内 `Libraries\Libris\Unified`（只装已放置器件）

与现版 v0.1 同路径，升级不迁移、不删除。

## 待实机验

以下均未在真实 AD 环境验证，不冒充已验（完整清单见
[`docs/roadmap.md`](docs/roadmap.md)）：

- 前后端契约集成（`docs/contract-check.md` 所列字段差异对齐后，
  搜索→详情→预览→放置全链路在 AD 内跑通）。
- 安装包在 Windows 上用 `tools/package.ps1` 出正式包、
  `verify_package.py` 不带 `--allow-placeholders` 全过，
  并在 AD 实机安装打开面板。
- 四颗预览回归样本 C660942 / C601651 / C47817653 / C20616763 的
  焊盘与 3D 渲染、少结果时划过列表下方空白不弹框、预览下边距与
  左右一致且无结果提示行仍出现。
- 液态玻璃真折射与动效在 AD 面板内的实际观感与拖动流畅度；
  五抓手、宽窄切换、440 堆叠在真实面板尺寸下的表现。

## 致谢与许可证

本项目源于 Libris / LibrarySearch。第三方出处与许可证各自独立，
**不统一称 MIT**，逐项如下：

- [a1659746547/LibrarySearch](https://github.com/a1659746547/LibrarySearch)
  — 上游，MIT。
- [ufuksimsek/lcsc-workbench](https://github.com/ufuksimsek/lcsc-workbench)
  （LCSC Workbench）— 预览前端与引脚交叉探测参考，MIT。
- [bilalgursen/liquid-glass](https://github.com/bilalgursen/liquid-glass)
  — 液态玻璃光学模型与动效参考，MIT；许可证文本保留在
  `web/src/liquid-glass/LICENSE`，实现说明见同目录 `SOURCE.md`。
- SeEx（kurveno）— 早期参考，其代码已于 2026-12-12 从 Libris 删净，
  本仓不含 SeEx 代码；SeEx 本身为非商业相同方式共享。
- easyeda2altium、altiumrs — MIT OR Apache-2.0（转换器两棵源码树
  各带 `LICENSE-MIT` / `LICENSE-APACHE`）。
- easyeda2kicad.py、AltiumSharp — 各按其条款。
- 立创 / EasyEDA 数据服务 — 数据来自其在线接口，各按其服务条款；
  使用前请按数据手册核对器件引脚、焊盘与尺寸。
- [three.js](https://github.com/mrdoob/three.js) — 前端 3D 预览，
  MIT（经 npm 依赖引入）。
- React、Vite、TypeScript 等前端工具链依赖 — 各按其许可证
  （见 `web/package.json` 与锁文件）。

本仓自身许可证见 `LICENSE`。
