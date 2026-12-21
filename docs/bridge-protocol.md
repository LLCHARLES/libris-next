# JS↔C# 桥协议（骨架）

Web 前端经 `window.chrome.webview.postMessage` 发 JSON，宿主以 `PostWebMessageAsJson` 回复。每条消息带 `id`、`type`、`payload`；回复带同 `id`、`ok`、`result` 或 `error`。

| type | 方向 | 说明 |
| --- | --- | --- |
| `ping` | Web→Host | 骨架连通性检查，回复 `pong` 与宿主版本 |
| `search` | Web→Host | 搜索器件（第 1 期接现有后端接口） |
| `detail` | Web→Host | 器件详情 / 参数 / 库存 / 替代料 |
| `place` | Web→Host | 放置进 AD 原理图 / PCB（第 2 期） |
| `settings.get` / `settings.set` | Web→Host | 设置读写（路径不变） |
| `log` | Web→Host | 前端日志进 `%LOCALAPPDATA%\Libris` |

异常一律回 `ok:false` 并记日志，前端状态栏提示，不弹 AD 崩溃框。
