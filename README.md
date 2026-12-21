# Libris Next

Libris 的全界面 WebView2 重写。正式名仍为 **Libris**，本仓库是下一代开发线，版本从 v0.2 起。

## 与现仓关系

- 现行版：[LLCHARLES/libris](https://github.com/LLCHARLES/libris)（v0.1，WinForms 面板 + WebView2 预览），继续维护不动。
- 本仓：全界面进一个 WebView2（搜索 / 列表 / 详情 / 设置 / 预览），C# 只留 AD 宿主与 JS↔C# 桥，Rust 转换器不动，数据路径不变（`Documents\Libris`、`%LOCALAPPDATA%\Libris`、工程 `Libraries\Libris\Unified`），用户无感升级。
- 验收全过后本仓转正，现仓归档并指向本仓。

## 架构

| 目录 | 内容 |
| --- | --- |
| `host/` | C# 宿主：AD 面板注册、WebView2 容器、JS↔C# 桥、放置进 AD |
| `web/` | React + TypeScript 前端（液态玻璃控制层、E 内凹槽面分界、宽窄双布局） |
| `converter/` | Rust 转换器接入点（下载 / 转换 / 建库 / 采纳修改，源于现仓） |
| `docs/` | 方案、定版行为清单、桥协议 |
| `tools/` | 打包与校验工具 |

## 状态

第一期（骨架）：宿主桥骨架、Web 前端骨架、转换器接入点、CI。主面板、预览并入、放置桥、设置页、液态玻璃按期推进，每期实机验收。分期见 `docs/roadmap.md`。

## 致谢与许可证

本项目源于 Libris / LibrarySearch。第三方出处与许可证各自独立，不统一称 MIT：

- [a1659746547/LibrarySearch](https://github.com/a1659746547/LibrarySearch) — 上游，MIT。
- [ufuksimsek/lcsc-workbench](https://github.com/ufuksimsek/lcsc-workbench) — 预览前端与引脚交叉探测参考，MIT。
- [bilalgursen/liquid-glass](https://github.com/bilalgursen/liquid-glass) — 液态玻璃组件，MIT，复制文件保留出处。
- SeEx（kurveno）— 早期参考，其代码已于 2026-12-12 从 Libris 删净；SeEx 本身为非商业相同方式共享。
- easyeda2altium、altiumrs — MIT OR Apache-2.0。
- easyeda2kicad.py、AltiumSharp 及立创 / EasyEDA 数据服务 — 各按其条款。

本仓自身许可证见 `LICENSE`。
