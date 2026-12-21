# Rust 转换器接入点

转换器源于现仓 [LLCHARLES/libris](https://github.com/LLCHARLES/libris) 的 `converter/`，负责下载、转换、建库、采纳修改、命名、去 3D 标志与偏移修正。本仓不重写转换器：第 2 期以子模块或复制方式接入，C# 宿主经现有调用面调用，数据路径不变。

接入前确认：

- 调用面与现仓一致（搜索 / 详情 / 放置 / 采纳）。
- 工程总库仍只装已放置器件，`Libraries\Libris\Unified` 不变。
- 命名口径不变：纯型号、C 编号在 LCSC Part、Comment 值/参数/封装。
