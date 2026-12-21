# Rust 转换器（原样接入）

转换器源于现仓 [LLCHARLES/libris](https://github.com/LLCHARLES/libris)
v0.1 的 `converter/`，本仓**原样复制源码树、不重写**，负责下载、转换、
建库（总库合并/采纳修改）、命名、去 3D 标志与偏移修正、预览几何、
本地库索引。C# 宿主经现有调用面（子进程 `easyeda2altium.exe` +
参数/JSON 文件）调用，数据路径与命名口径不变：工程总库只装已放置
器件（`Libraries\Libris\Unified`），纯型号命名、C 编号在
`LCSC Part` 参数、Comment 为值/关键参数/封装。

## 目录

| 路径 | 内容 |
| --- | --- |
| `easyeda2altium-ad21515ef0a7dd65cf0462458dc1ba8e8f47ac6d/` | 转换器本体（目录名后缀为现仓钉住的源提交哈希，保留不改）；`src/`、`tests/`、`examples/`、`Cargo.toml`/`Cargo.lock` 原样 |
| `dependencies/altiumrs-2b45c1f91278680255d1f8dac067b95e0917f143/` | 路径依赖 altiumrs（`Cargo.toml` 以相对路径引用 `crates/altium`），原样复制 |

两棵树各带 `LICENSE-MIT` / `LICENSE-APACHE`（MIT OR Apache-2.0），
出处说明保留在各自 `README.md`；本仓不统一称 MIT，见根目录 README
致谢与许可证一节。

## 构建与测试（CI）

需要 Rust 工具链（`edition = "2024"`，即 Rust 1.85+；CI 用 stable 即可）。
在转换器目录执行：

```sh
cd converter/easyeda2altium-ad21515ef0a7dd65cf0462458dc1ba8e8f47ac6d
cargo test --locked
cargo build --release --locked
```

产物 `target/release/easyeda2altium`（Windows 为
`easyeda2altium.exe`），安装包将其放到运行目录
`online/bin/easyeda2altium.exe`，宿主按此路径调用（见 `host/`）。

注意：

- `Cargo.lock` 已随源码钉住，CI 请带 `--locked`，避免依赖漂移；
  首次构建需联网拉 crates.io 依赖（reqwest/rustls/ring 等，
  约 2 MB 源码树之外另计 registry 缓存）。
- 路径依赖 altiumrs 必须与转换器保持相对位置
  （`../dependencies/altiumrs-…/crates/altium`），移动目录要同步改
  `Cargo.toml`。
- 本机（Linux 开发环境）无 cargo，未在此实跑 `cargo test/build`；
  源码与现仓逐文件一致（复制未改），以 CI 结果为准。
