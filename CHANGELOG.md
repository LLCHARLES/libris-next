# 更新日志

## v0.2.0（开发中，未发布，未实机验收）

Libris 全界面 WebView2 重写的第一版。现行版
[LLCHARLES/libris](https://github.com/LLCHARLES/libris) v0.1 不动；
本版验收全过后才转正。以下为代码已落地的改动，标注「待实机」的
项目尚未在 Altium Designer 真机验证，不视为已交付。

### 界面重写

- 全界面进一个 WebView2：搜索 / 列表 / 详情 / 设置 / 预览均为
  React + TypeScript 前端（`web/`），C# 只留 AD 面板注册、WebView2
  容器、JS↔C# 桥与放置（`host/`）。
- 三大块分局：搜索与筛选固定、列表与详情内部滚动、元件预览固定
  底部；分界只用 E 内凹槽面。
- 宽窄双默认布局，切换入口在面板顶部（窄屏 440 档，预览双框上下
  堆叠、窄屏整体滚动）；选完五条抓手照常拉、比例保留。
- 五条分割抓手：尺寸按角色保留差异不统一、全模糊渐变；大抓手单击
  折叠/展开预览、拖动调高、双击复位。
- 深浅统一口径只换色阶（石墨灰 + 淡香槟黄），背景与强调独立
  自定义、多预设；设置页左竖排导航、行式开关、符号外观内嵌展开
  即时保存。
- 液态玻璃控制层：按 bilalgursen/liquid-glass（MIT）的光学模型
  实现 WebGL2 真折射（SDF 胶囊、边缘折射采样、色散、模糊、rim
  高光），教程动效逐项保留；玻璃只上控制层，内容层保持 E 内凹
  实面。实现说明见 `web/src/liquid-glass/SOURCE.md`。待实机确认
  AD 面板内观感与拖动流畅度。

### 后端移植口径

- 后端业务（搜索/详情/筛选/分页/历史/预览数据/获取/放置准备/
  Designator/采纳修改/自动采纳/设置/日志/本地库/诊断/更新检查）
  从现仓 v0.1 移植复用，不重写业务规则；WinForms UI 不移植，
  由前端重做。
- Rust 转换器原样复制现仓源码树接入（`converter/`），调用面与
  命名口径不变：工程总库只装已放置器件、纯型号命名、C 编号在
  `LCSC Part` 参数、Comment 为值/关键参数/封装。
- 桥协议以 `host/BRIDGE.md` 为契约（信封与 payload 小驼峰、
  result 沿现版 DTO 的 PascalCase），正式版见
  `docs/bridge-protocol.md`；异常记日志 + 状态栏提示，不弹 AD
  崩溃框。前端与契约的字段差异核查见 `docs/contract-check.md`，
  对齐与全链路联调待完成。
- 冻结宿主 ABI 不变（命名空间、面板名、命令名同现仓）；数据路径
  不变（`Documents\Libris`、`%LOCALAPPDATA%\Libris`、工程
  `Libraries\Libris\Unified`），升级不迁移、不删除。

### 安装与打包

- 完整安装包一条路：关 AD → 整包解压 → `Install.cmd` 选
  `X2.exe` → 开 AD 看面板；覆盖升级自动备份、失败回滚，提权输出
  回显，WebView2 Runtime 检测，占位包拒绝安装。见
  `installer/README.md`。
- `tools/package.py` 组装发布 zip 并生成全文件哈希清单，
  `tools/verify_package.py` 验成品包（清单对齐、版本戳、资产与
  许可证齐全），`tools/package.ps1` 为 Windows 一条路构建；
  正式包须在 Windows 出并通过不带 `--allow-placeholders` 的校验，
  待实机。

### 待实机（本版未验，不夸大）

- AD 内安装打开面板、搜索→详情→预览→放置全链路。
- 四颗预览回归样本（C660942 / C601651 / C47817653 / C20616763）
  焊盘与 3D、列表空白区悬停不弹框、预览下边距与无结果提示行。
- 液态玻璃折射/动效、五抓手、宽窄与 440 堆叠的真机表现。
