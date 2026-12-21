# Libris Next Web 前端

React + TypeScript + Vite。宿主（WebView2）存在时走桥，
无宿主时 demo 数据层返回**宿主形状 DTO** 再走同一适配层，
状态栏标注「浏览器预览（示例数据）」。

## 结构

- `src/bridge.ts` — 桥协议类型（21 个 type）与 `callHost` 入口
- `src/hostmap.ts` — 归一化适配层：宿主 PascalCase DTO → UI 类型；
  `settings.set` 合并回全量 UserSettings（保留未映射字段），
  Layout/Theme/UpdateState 双向映射
- `src/demo.ts` — 示例数据层（16 条器件，返回宿主 DTO 形状）
- `src/App.tsx` — 主界面：三大块、E 内凹槽面、五抓手、详情、放置倒计时
- `src/Settings.tsx` — 设置页（左竖排导航、主题预设、符号外观、总库维护，
  扩展动作接真桥：library.*/local.scan/dialog.folder/
  diagnostics.export/update.check/history.clear）
- `src/Grip.tsx` — 分割抓手（大 20/小 8，淡色圈 13/19 与 7 全模糊渐变）
- `src/liquid-glass/` — WebGL2 真折射引擎（SDF 法线折射、色散、模糊、
  rim、LIGHT 点光、GLOW 闪光）+ 玻璃控件 + 动效参数
  （`motion.ts`，清单见 `docs/motion-inventory.md`，MIT 出处见 LICENSE/SOURCE.md）
- `src/preview/` — 预览移植（现版 preview.js 口径：层序填充→线→引脚→
  边框→引脚字→标注、分类只管颜色、交叉探测、OVAL 胶囊、3D 抽稀 60000；
  直接吃契约几何含引脚显隐/反相/时钟、椭圆/弧/轨迹/孔/区域/Model3d）

## 构建

```sh
npm install
npm run build
```

## URL 参数（截图/录帧直达）

- `?theme=dark|light`
- `?view=settings&section=library|appearance|update|help`
- `?state=empty|loading|detail|params|stock|alt|folded|3d`
- `?narrow=1`（440 档）、`?q=关键词`
- `?motion=demo` 自动轮播触发全部动效（见 docs/motion-inventory.md）

组合示例：`?theme=dark&state=detail`、`?narrow=1&state=3d`、
`?view=settings&section=appearance&motion=demo`。
