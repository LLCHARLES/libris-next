# 液态玻璃动效清单（独立审计）

> Sato 要求「每个液态玻璃的动效也不能丢」。本文逐项枚举 bilalgursen/liquid-glass
> （MIT，clone 于 `/tmp/libris-work/liquid-glass-src`，HEAD `eb79ea7`，2026-12-16）
> 与其 docs 站（https://liquidglass.onemorethink.dev/docs，源码即本仓
> `src/docs/content.ts` + `src/routes/{-$locale}/*-lab.tsx` + `src/site/`）里
> **源码实际存在**的每一个动效。没有的不要编——§11 专门列「以为有、其实没有」。

## 0. 读法与计数口径

- **一项 = 一个可独立触发/独立验收的动效机制**。同一机制被多个组件复用只计一次，
  在「适用控件」列写全；参数不同到肉眼可辨的变体（如 GLOW 的小控件版）合并为一行并写明。
- **总数 120 项**：A–H 为组件库 + 页面级动效 **108 项**；S 为 docs 站点专有
  （非组件库、Libris 未必需要）**12 项**。集成验收以 A–H 为准，S 供参考取舍。
- 出处路径均相对仓根。`engine.ts` = `src/components/liquid-glass/engine.ts`，
  其余组件同目录下只写文件名；`controls/` 为同目录子目录。
- 弹簧参数记法：`ω` = 角频率 rad/s（越大越快），`ζ` = 阻尼比（<1 过冲回弹，
  =1 临界不回弹）。引擎弹簧是解析解阻尼振子（`stepSpring`，engine.ts:320），
  不是 CSS transition；停稳阈值 |x−目标| < 5e-4×max(1,|目标|) 且 |v| < 0.005×同。
- 设计单位：玻璃按 120 单位高设计（`DESIGN_HEIGHT=120`），光学数值多为设计单位，
  实际 px = 数值 × 控件高/120。折射 `refract`、色散 `dispersion`、放大 `magnify`
  均为 shader 无量纲量，下文照抄源码数值，不换算成 px。
- **两条总规则先记住**（engine.ts GLOW 上方注释，作者明文）：
  1. **没有光跟随指针**。静止悬停不点亮任何东西；按压光固定在落点、按住不移。
     所谓 sheen 只有边缘光向光标方向「倾斜」（A4），不是一团高光跟着鼠标跑。
  2. **按压是长大不是压扁**。玻璃按钮按下 scale 到 1.08（A2）；只有对话框/
     popover/toast 内部的普通 CSS 按钮才是按下缩到 0.97（F3）。两种按压语言并存，
     别混。

---

## A. 引擎通用动效（所有玻璃控件共享）

| # | 动效 | 出处 | 触发 | 参数 | 适用控件 |
|---|---|---|---|---|---|
| A1 | **Hover 膨胀果冻晃动**：宽高以不同弹簧胀大、错相过冲，像水滴晃 | engine.ts `SPRINGS.hoverX/hoverY`；glass-layer.tsx:727-730、852-853 | 指针进入（或 trigger 祖先被 hover） | 目标 scale 1.04（`HOVER_SCALE`），且每轴额外胀 `0.08×高`（`HOVER_GROW`）；宽弹簧 ω17 ζ0.42、高弹簧 ω12 ζ0.34（低阻尼、明显过冲）；总胀幅封顶 `1+12/宽px`（`MAX_GROW_PX=6`，宽控件胀得少） | Button、ActionButton、ButtonGroup（整组）、popup 关闭态触发器；`swell={false}` 的 Card/Search/Input 无 |
| A2 | **按压长大**：按下整体放大、松开弹簧回落（不是压扁） | glass-layer.tsx `PRESS_SCALE`；engine.ts `SPRINGS.press` | pointerdown / 按住拖出仍算按住（held） | 目标 scale 1.08（同样受 `1+12/宽` 封顶）；弹簧 ω16 ζ0.6；press 量钳制 −0.12…1.15 允许过冲；宿主元素（含文字）一起 scale | 同 A1；Lens/Slide thumb 的「打开」量也用同一弹簧 |
| A3 | **按压光学形变**：按下时斜面变宽、折射变弱、阴影加深下沉 | glass-layer.tsx:916-917、974-976、1173 | 随 A2 的 press 量 pc 连续插值 | bevel 50.4→62 设计单位；refract 44→37（×`optics.refraction`，默认 1）；dispersion 恒 0.12、magnify 恒 0；阴影强度 0.12×(0.55→1)、柔和 34×(0.6→1)、偏移 22×(0.5→1) | GlassLayer 系（Button/Group/Action/Search/Input 宿主）；Lens/Slide 方向相反，见 B8/G1 |
| A4 | **边缘光向光标倾斜（唯一的 sheen）**：rim light 方向朝光标转，固定棚拍光只倾斜 40% | engine.ts:1584-1600（shader）、2134、2376-2386、3113-3116；controls/glass/runtime.ts:317-319、659-668 | 鼠标在页面上移动（全页共享一个光标光）；离开窗口淡出 | 倾斜混合 `lean = mix×0.4`；mix 以 `dt×6`/s 指数趋近 1/0（约 0.5s 淡入淡出）；方向量化到 0.5° 步进；无光标时 rim 为右 0.9/左 0.55/下 0.2 的固定分布，fresnel 指数 6 | `cursorLight` 默认开的玻璃（Button/Group/Lens/Badge/Slide thumb/Switch/Slider/Checkbox）；Card/Dialog/Accordion/Toast 明确关 |
| A5 | **LIGHT 按压白光**：落点一团柔白光，按住常亮、松开沉降；不跟随指针移动 | engine.ts `LIGHT`（501-517）、2193、2392-2399 | 任意玻璃被按下（含 Space/Enter，落点取中心）；最内层玻璃独占 | 强度：亮页 0.30、暗页 0.16（按页面亮度 smoothstep 0.25–0.6 混合）；半径 = 0.9×长边，钳制 36–180px，线性衰减到 0；升起约 0.24s（ω=2π/0.24≈26.2，ζ=1−0.2=0.8，微过冲），沉降 0.42s（ω≈15，ζ1） | 一切玻璃（表面类只有它；按钮类在 GLOW 之下叠加）；`pointerLight:false` 或 `LIGHT.on=false` 关 |
| A6 | **GLOW 按钮闪光**：按压往玻璃里「放进一束光」，停留后边扩散边淡出；只提亮已有颜色（L→L^(1/(1+amount))，黑白不变） | engine.ts `GLOW`（380-415）、2256-2257 | 按钮类玻璃被按下；连按叠加 | 单次 amount 3.55，最多叠 3 次（stack）；初始半径 1.65×高，扩散再 +3×高；hold ≥0.2s（按住期间不淡）；升起 ω60、淡出 ω5.5、扩散 ω5（均 ζ1） | Button、ActionButton、ButtonGroup、popup 触发器（关闭态）；pulse 时在中心自动放一次（A17） |
| A7 | **GLOW 变体**：小控件版 / 落地短闪版 / morph 版 | engine.ts `GLOW_SMALL`、`GLOW_BRIEF`、`MORPH_GLOW(_SMALL)` | 同 A6，按控件尺寸/场景自动选 | 小控件（约 ≤2 倍宽高比）：半径 0.7×高、扩散 +0.7×高、升起 ω24、cover 保持到打开 50%；短闪（Tabs lens 落地、Slide 成功）：hold 0.05s、升起 ω90、淡出 ω11、扩散 ω10；morph（Popover）：stack 3.5、hold 0.5s | 小图标按钮；Lens/Slide 落地；Popover/Dropdown-over 触发器 |
| A8 | **选项选择光**：在打开的表面里按一个选项，选项周围一团宽柔光 | engine.ts `GLOW.select*`；glass-popup.tsx 自带同光 | 按下 option/menuitem/`data-glass-item`/`data-glass-pick` | 强度 = 0.45×一次按压；半径 1.6×高起、再扩散 1.2×高；表面收回到 50% 时熄灭（selectLeave）；不溢出玻璃边缘 | Menu/Select/Dropdown/Popover 列表、带行的 Card、Toast 的 action/close（data-glass-pick） |
| A9 | **开表面 cover 光**：打开表面的那次按压光随表面长大、铺满整个表面再熄灭成一闪 | engine.ts `GLOW.cover*`；glass-popup.tsx:492-493 | popup 触发器按下并打开 | 光半径终点 = 0.9×表面对角线；表面打开到 10%（小控件 50%）后放手，淡出 ω10；溢出边缘 halo 0.35 | Select/Dropdown（stretch）、Popover（morph，hold 更长）；Menu（grow）明确不用 GLOW |
| A10 | **Pull 橡皮筋拖拽**：按住拖走，玻璃被拉着跟一小段、沿拉向拉伸、横向变细 | engine.ts `PULL`（548-587）；glass-layer.tsx pull 段 | 按住按钮拖动（`pull` 默认开）；popup 触发器关闭态同理 | 小玻璃（长边 ≤72px）从落点跟随，最远 4+0.15×长边 px；大玻璃指针出界后才动，最远 min(3+0.04×长边, 10)px；橡皮筋 resistance 0.55（`rubberBand`）；跟随时间 0.18+0.0005×长边 s、无回弹；拉伸 = 0.5×位移/该轴尺寸 + 7e-5×拉速 + 5e-5×漂移速，上限小玻璃 +20%、大玻璃 +12%；横向按拉伸平方根变细 | Button、ActionButton、ButtonGroup、Select/Dropdown/Popover/Menu 触发器（关闭态）；Card/Search/Input/Lens 不拉 |
| A11 | **Pull 松手果冻回弹**：放手后摆回原位、过冲振荡 | engine.ts `PULL.release*` | 拖拽中松手（界内界外都回） | 回位约 0.5s，releaseBounce 0.42（ζ≈0.58 量级）；漂移速度平滑入 12/s、出 10/s | 同 A10 |
| A12 | **Cohesion 相邻熔合**：两个按钮靠得够近，相对的边探出、结桥、并成一体；分开时桥变细断开；并体后按压光流入邻居 | engine.ts `COHESION`（602-626）、cohesionSoftness | 任何原因使两按钮间隙变小（pull、膨胀、布局） | 桥软度 = clamp(1.2×较矮者高, 2, 6)px；间隙 < 软度开始熔（渐入至半程）、< 软度/2 并体；每玻璃最多认 4 个邻居；光流入量 0.07，衰减至 1/3 的距离 = 1×半高 | 按钮类之间（Button/Action/Group）；表面类（Card/Menu/Lens）永不熔，按钮不熔进包着它的玻璃 |
| A13 | **Rim 镜像邻居色**：clear 玻璃边缘映出周围彩色邻居，朝向哪边哪边亮；换图时呼吸式过渡 | engine.ts `MIRROR`（420-471） | 周围画面变化（滚动停下、邻居变色/移动） | 镜像强度：rim 线 1、内带 0.7，深 0.58×短半边，衰减指数 1，柔和 1，增益 1.8，暗邻居压暗 0.65；探看距离 0.55×高钳制 24–96px；新旧图交叉淡化 600ms | clear 玻璃（tinted 不镜像）；Badge tint≤0.6 时、Slide thumb `mirror` 时亦然 |
| A14 | **玻璃颜色渐变**：宿主背景色变化时 tinted 玻璃颜色平滑过渡而非跳变 | glass-layer.tsx:751-753（colorT，速率 14/s） | 宿主 bg 类/主题变化 | 指数趋近速率 14/s（约 0.25s 到位）；色差 ≤0.004 不触发 | tinted Button/Group/Action |
| A15 | **单液滴分离/熔回（gooey droplet）**：末端一颗圆滴与主体靠粘性桥相连，分离时桥拉长变细断开，熔回时反之；主体同时回缩让位 | engine.ts `SPRINGS.dropletOut/In`；glass-layer.tsx:734、855-856、925-933 | droplet 状态 apart↔merged 切换；apart 时按下也熔回 | 分离弹簧 ω5 ζ0.72（慢、一次小过冲），熔回 ω13 ζ0.7；液滴与主体间隙 0.25×高，主体回缩 1.25×高（液滴+间隙）；桥软度峰值 0.34×高，在行程 0–15% 渐入、80–100% 渐出；熔到剩 15% 时玻璃点头一次（nod，A17）；液滴半径 = 主体半高 | ActionButton 箭头滴、Input 清除滴；Search/Carousel 的多滴是 A16 |
| A16 | **Bud 液滴链出芽**：主体末端回缩，一串液滴依次捏出、长大、散到各自位置，彼此松开；收回是一记快动作 | engine.ts `BUD`（637-661）、`SPRINGS.budBody/budOut/budIn`；glass-layer.tsx:735-745、935-952 | 多个 `data-glass-drop` 子元素 apart↔merged | 主体回缩弹簧 ω9 ζ0.6；第一滴等 0.117s 后出，其余 +0.05s 后每颗隔 0.02s；出芽弹簧 ω10.8 ζ0.75，收回 ω31.46 ζ1（快、无弹）；滴初始大小 0.35×，行程 55%（每颗 +5%）长满；过冲上限 6% 行程；桥软度 ≤0.26×高；其余滴从「第一滴到自己位置的 50% 处」出发；元素经 `--glass-drop-x/size/out` 跟随 | Search 层滴（≤4）、Carousel 播放钮/步进钮自点阵药丸出芽（单个 beside/above 滴同律） |
| A17 | **Pulse 脉冲膨胀 + 内容弯曲**：无按压地自己胀一次（如成功），内容随玻璃拉伸后回正；已 hover 时改为推弹簧 | glass-layer.tsx `PULSE/PULSE_KICK/PULSE_BEND`（229-240）、666-675、746-749 | `pulse` prop 变化；液滴分离/熔回的 nod | 保持膨胀 0.16s（`pulseHold` 可改，Action 成功时更长见 B2）；已 hover 时给宽/高弹簧速度踢 +24/+20 /s；内容拉伸量 = 脉冲胀幅的 0.5 倍（`--glass-bend`），入速 30/s、出速 5/s、保持期匀回 4/s、放手跟随 12/s；同时中心放一次 GLOW（A6） | ActionButton 成功、液滴 nod；任何 GlassLayer 可用 |
| A18 | **逐字标签切换**：纯文本标签逐字从模糊+变暗中浮现 | glass-layer.tsx GLASS_CSS `glass-letter`；engine.ts `TEMPO_CSS` | Button/GroupItem/Action/popup 触发器标签文字变化（首次渲染不播） | 每字 0.4s ease-out（quick 0.25s cubic-bezier(0.23,1,0.32,1)），逐字延迟 0.01s；起始 blur(10px) brightness(0) opacity 0；ActionButton 恒 quick（0.25s/字） | GlassSwap（Button、GroupItem）、ActionButton、Popover/Dropdown-over 触发器标签回归（D5） |
| A19 | **整块标签/图标切换**：非纯文本（图标等）整块从柔焦中上升浮现 | glass-layer.tsx `glass-in` | 图标或富标签变化 | 0.38s cubic-bezier(.2,.8,.2,1)（quick 0.25s 同 A18 曲线）；起始 opacity 0、blur 3px、translateY 4px | GlassSwap 的图标侧、ActionButton spinner/check 互换 |
| A20 | **对勾自绘**：✓ 笔画自己画出来 | glass-layer.tsx `glass-draw` | 成功态 check 出现 | stroke-dashoffset 25→0，0.42s cubic-bezier(.65,0,.35,1)，延迟 0.12s（合计 0.54s 画完） | ActionButton 成功；Checkbox 的勾是另一套（C7） |
| A21 | **Spinner 旋转**：等待圈匀速转；reduced-motion 下改呼吸明暗 | glass-layer.tsx `glass-spin`/`glass-breathe` | pending 态 | 0.8s linear 无限旋转；reduced-motion：opacity 呼吸 1.6s ease-in-out（谷值 0.35） | ActionButton、SlideToConfirm pending |
| A22 | **Marquee 跑马灯**：内容无缝横滚 | glass-layer.tsx `glass-marquee` | 挂载即滚（`data-glass-marquee`） | translateX 0→−50% linear 无限，周期 `--glass-marquee-duration` 默认 5s；reduced-motion 停 | Badge 无 WebGL2 回退、Search 过长 placeholder（E5 有自己的速度）、docs 卡片演示背景 |
| A23 | **Reveal 图标↔词展开**：图标旁的词展开/收起，按钮随之长宽，词被远边裁切、不滑动 | glass-layer.tsx `GlassReveal`、`GLASS_REVEAL`（393） | hover/focus（GroupItem reveal）、Toast 头按钮 hover | 320ms cubic-bezier(0.4,0,0.6,1)（两头都缓；注释明说 ease-out 同长会读成 snap）；宽度+padding 同步过渡；`keep` 版图标不动、词在旁出现，非 keep 版词占图标位 | ButtonGroupItem `reveal`、Toast 头部 Show less/Clear、docs 按钮 |
| A24 | **Tempo 双速系统**：default（原速）/ quick（Emil Kowalski 时限）整页或单组件切换，只改时间不改形 | engine.ts `QUICK`（674-682）、`TEMPO_CSS`、`setGlassTempo` | `tempo` prop 或 `setGlassTempo('quick')` | quick 目标：列表/菜单 250ms 内到位（2% 内）、200ms 关完，disclosure 300ms，标签 250ms；倍率：stretch 开 ×2.12 关 ×1.12，morph 开 ×3.4 关 ×2.08，menu 弹簧周期 0.94→0.4s / 0.56→0.27s；各组件另有自己的 quick 数值（Search/Accordion 见 E3/F4） | Select/Dropdown/Popover/Menu/Search/Accordion/Button/Group（标签） |
| A25 | **Reduced-motion 总闸**：弹簧直接落到目标、位移动画改淡入淡出 | engine.ts 头注释；各组件 `motion-reduce:` 类 | 系统 `prefers-reduced-motion: reduce` | 引擎弹簧冻结在目标值；逐字/整块切换改 0.15s 纯 fade；marquee/check 自绘停；spinner 改呼吸（A21）；pull 不动；sweep/gather 不播；CSS 按压 scale 取消 | 全库 |


---

## B. 按钮 / 徽章 / 页签 / 计数器

| # | 动效 | 出处 | 触发 | 参数 | 适用控件 |
|---|---|---|---|---|---|
| B1 | **Action 液滴熔合/分离 + 本体宽度让位**：箭头滴按下熔进本体并保持，失败/重置时弹回分离；本体末端预留宽度同步收放 | glass-action-button.tsx:112-123、319-342；液滴本体 A15 | 按下（idle→pending 熔合）；失败、resetAfter 到期、resetKey 变化（分离） | 宽度 spacer 过渡 300ms cubic-bezier(.2,.8,.2,1)；apart 预留 = 1.625×高（sm/md/lg 52/65/78px），merged 只留图标槽（30/36/42px）；图标熔合后内移 3px（MERGED_SHIFT）同曲线 300ms；液滴弹簧见 A15 | GlassActionButton |
| B2 | **Action 成功膨胀保持**：成功瞬间玻璃胀起、标签被拉伸，保持到标签与对勾都入场后再放手 | glass-action-button.tsx:134-140、295-302；A17 | onAction resolve | pulseHold = max(标签入场时长, 对勾 0.54s) + 0.6s（SUCCESS_WAIT）；标签入场 = 0.25 + 0.01×(字数−1)s；内容弯曲见 A17 | GlassActionButton |
| B3 | **Action 标签宽度形变**：标签盒宽度平滑长到新文字宽，边缘渐隐不裁字 | glass-action-button.tsx:319（transition-[width] 300ms 同 B1 曲线；8px 渐隐 mask） | pending/success/error 标签切换 | 300ms cubic-bezier(.2,.8,.2,1)；逐字入场 A18（恒 quick） | GlassActionButton |
| B4 | **ButtonGroup 整组膨胀**：指任何一项，整条玻璃一起胀；按一项整组长大。单项无自己的玻璃、无 hover 底色 | glass-button-group.tsx 头注释；GlassLayer 同 A1/A2 | hover/press 组内任意项 | 同 A1/A2（宿主是整组）；竖排组阴影偏移/柔和 ×0.35（STACKED，多项高时拉回单项量级） | GlassButtonGroup（横/竖、嵌套组各自成体） |
| B5 | **GroupItem reveal 词展开**：图标项 hover/focus 时词在图标旁展开、整组长宽、邻组被推开；手指离开后词多停一会儿 | glass-button-group.tsx:141、238；A23 | pointerenter / focus-visible；touch 离开延迟收 | 展开 320ms（A23）；padding 由 0→12/14/18px（sm/md/lg）同步；touch 收起延迟 1200ms（TOUCH_HOLD）；`--glass-open:1` 可常开 | GlassButtonGroupItem `reveal` |
| B6 | **Badge 文字流过玻璃**：一词加方点无缝循环流过，边缘把字母掰弯；背后景物柔焦透出 | glass-badge.tsx:33-36、83-89、177-184 | 常驻（可见时）；reduced-motion 静止居中 | 默认 speed 0.4 圈/s；refract 22×0.9=19.8、magnify 0.1、dispersion 0.12、blurEdge 2.2；背景快照 1/4 分辨率、500ms 刷新 | GlassBadge |
| B7 | **Badge hover 加速**：hover 其定位父元素，流速平滑升到 3.5 倍 | glass-badge.tsx `HOVER_SPEED/HOVER_ACCEL` | 父元素 hover | 速率倍率 1→3.5，指数趋近速率 1.6/s（约 1.5s 升满、同样降回） | GlassBadge |
| B8 | **Tabs lens 旅行**：选中高亮离开旧项、胀成 clear 玻璃滑过去、放大掰弯途经标签、落回扁平药丸；落地轻闪一下 | glass-lens.tsx:40-48、319-335、362-412；engine.ts `SPRINGS.slide` | 选中变化（点击/方向键/程序赋值） | 位移/尺寸/圆角弹簧 ω14 ζ0.75；旅行中宽 +12%（TRAVEL_W）、高 +35%（TRAVEL_H），由 press 弹簧 ω16 ζ0.6 驱动开合；光学：refract 6→37（×0.9，再 ×(0.06→1) 双重渐入）、magnify 0→0.12、dispersion 0→0.12、frost 1→0、blurCenter 0.35↔4；距目标 <6% 项宽视为落地，落回扁平并放 GLOW_BRIEF（A7）；标签在 lens 下读选中色、界外读本色，颜色按 lens 形状硬切不渐变 | GlassTabs、GlassLens（自带 Radix Tabs/radiogroup） |
| B9 | **Lens 按住原地开玻璃**：按住选中项 lens 原地胀开；按住别项，玻璃自落点长出、原高亮淡出，松手在该项落定；快点则照常旅行 | glass-lens.tsx:43-48、500-560（HOLD/GRACE） | 按住 ≥100ms（HOLD）或拖动；松手后 80ms（GRACE）内无 click 则玻璃收走 | 长出缩放弹簧同 press（ω16 ζ0.6，上限 1.15）；原高亮淡出 140ms ease-out；apart 态保持 clear | GlassTabs/GlassLens |
| B10 | **Lens 拖拽跟随选**：拖着 lens 走、松手选最近项 | glass-lens.tsx:319；engine.ts `SPRINGS.drag` | 按住拖动 | 跟随弹簧 ω40 ζ0.999（紧跟手指、几乎无弹）；目标钳制在选项行内；松手后转 B8 弹簧落定 | GlassTabs/GlassLens（横/竖） |
| B11 | **Counter 数字鼓滚动**：每位数字在 0–9 鼓上滚到新值，邻位更小更暗更糊；未变的位不动；拖动中改值不断续滚 | glass-counter.tsx `REEL`（29-51）、53-58 | value 变化 | 每滚一位 130ms，列间错开 90ms；曲线 cubic-bezier(0.35,−0.02,0.43,1)；鼓角步进 50°；邻位 scale 0.7、偏移 0.52em、opacity 0.17；中心位滚动中 scale 0.9、blur 0.042em；follow 模式按值增减定向滚 | GlassCounter（RangeSlider 值显示）；非玻璃 |
| B12 | **Counter 落地回弹**：目标数字先回缩蓄势、冲过原位、弹簧落定 | glass-counter.tsx `REEL.antic*/land*` | 滚动到目标位 | 蓄势 100ms：scale 0.94、上提 0.125em；落地 740ms 阻尼波（exp(−3s)cos(3πs)(1−s)），峰值 scale 1.03；行程 29% 处到中心，邻位/模糊 200ms 内清掉 | GlassCounter |

## C. 独立渲染控件（Switch / Slider / Checkbox，自有 WebGL2 渲染器）

这三件不走 engine.ts 的 GlassLayer，而走 `controls/glass/`（physics.ts +
runtime.ts + draw.ts），但光（LIGHT、cursor rim）与主引擎同律、同数值。

| # | 动效 | 出处 | 触发 | 参数 | 适用控件 |
|---|---|---|---|---|---|
| C1 | **Pressed-lens 形变（共享）**：静止的磨砂白药丸按住/移动时胀成大块 clear 透镜：尺寸长大、霜化开、折射/色散/rim/阴影全量上来 | controls/glass/physics.ts `pressedLens`、`sliderOptics`、`PRESS` | press 量 0→1（弹簧 ω16 ζ0.6，可过冲，钳制 −0.12…1.15） | refract 6→37（restRefraction→refraction，再 ×(0.06→1) 随 clear 度）；dispersion 0→0.12；magnify 默认 0；bevel 静止高×0.42→62；blurCenter 0.35→霜 4、blurEdge 2.2→4（随 frost）；rim 0.55×(0.04→1)；caustic 0.08×clear；inner 0.1×clear；topRefl 0.3×clear；阴影 opacity 0.12×(0.55→1)×clear、softness 34×(0.6→1)、offset 22×(0.5→1)；frost = 静止霜×(1−pc) | Switch 旋钮、Slider thumb、Checkbox 盖（各自尺寸/霜量不同，见 C2/C4/C8） |
| C2 | **Switch 旋钮穿越膨胀**：旋钮滑过轨道途中胀成 clear 透镜、到站落回白药丸；轨道填充随位置渐满 | controls/Switch.tsx:34-42、87-91 | 点击/键盘切换；拖动中亦胀 | 设计单位轨道 137×60、旋钮 81×51（iOS 比例）；位置弹簧 ω15 ζ=1−knobBounce（默认 bounce 0.3→ζ0.7，过冲）；距目标 >8% 行程判定 travelling 并驱动 press；透镜尺寸 = 旋钮×lensScale（默认 1.55），refraction 默认 26；填充 opacity = 位置量 | Switch（sm/md/lg 高 22/28/36px） |
| C3 | **Switch 拖拽与甩动**：拖旋钮跟手，松手按位置或甩速决定开关 | controls/Switch.tsx:40-42、89、129-155 | 按住拖（移动 >3px 起拖）；松手 | 拖动跟随弹簧 ω40 ζ1；甩动判定：末 80ms 窗口速度 ≥0.11px/ms 按甩向定，否则过半定；pointercancel 不切换 | Switch |
| C4 | **Slider 按住开透镜 + 值平滑跟随**：小药丸按住胀成宽透镜掰弯轨道，玻璃位置弹簧平滑追值 | controls/RangeSlider.tsx:50-56、121-131 | 按住 thumb 或轨道 | 静止 132×68 → 按住 245×120 设计单位（lensScale 0.57–1 可缩）；值弹簧 ω=motionSmoothing（默认 30）ζ1；press 弹簧 ω16 ζ0.6（pressSpeed/pressBounce 可调）；静止霜 restFrost 默认 1（全白），按住必 clear；光学同 C1（refraction 37/dispersion 0.12/rim 0.55/magnify 0 可调） | RangeSlider |
| C5 | **Slider 速度挤压拉伸**：拖得越快 thumb 越宽越扁并反向偏移，停下回正 | controls/RangeSlider.tsx:125-128、148-150 | 拖动/键盘改值（值弹簧速度驱动） | stretch = clamp(速度×3e-5×motionStretch(默认3), ±0.04)；平滑速率 18/s；scaleX=1+\|stretch\|（≤+4%）、scaleY=1−0.45\|stretch\|（≥−1.8%）、shiftX=−60×stretch 设计单位 | RangeSlider |
| C6 | **Slider 点轨道跳位 + 按压前探**：点轨道远处值跳过去再相对拖；按住时透镜中心向后让 22 单位、边缘内收 | controls/RangeSlider.tsx:53、107-111、165-175 | 点轨道（距透镜中心 > 半宽+8 单位） | 跳位后相对拖动；PRESS_LEAD=22 设计单位×lensScale×pc 后移；中心钳制 inset=半宽×(1−0.44pc) | RangeSlider |
| C7 | **Checkbox 填充 + 对勾自绘**：勾选时强调色填满凹盒、白勾在玻璃盖下画出；取消反之 | controls/Checkbox.tsx:64-96、138-163 | 勾选状态变化 | fill 弹簧 ω18 ζ1（无弹）；填充 opacity=fill 量；勾笔画 dashoffset 随 fill 量走完两段（线宽 0.13×盒）；盒 100 设计单位、圆角 30（circle 为 50） | Checkbox（及注释提及的 RadioGroup 共用 useGlassCap） |
| C8 | **Checkbox 玻璃盖常驻 + 按压膨胀**：静止时盖已罩在盒上掰弯盒面（永远读作玻璃），按下再胀 | controls/Checkbox.tsx:34-38、88-95 | 常驻；pointerdown 按压 | 盖 = 盒×1.2（CAP）外悬；静止折射 = 全量×0.55（REST_BEND）；按压胀到 ×swell（默认 1.18）走 C1，静止霜 0（恒 clear） | Checkbox |


---

## D. 弹层家族（GlassPopup 三种打开方式 + 子菜单）

三种打开方式共用同一套表面玻璃：60% tint、10.25px 霜（透 11% 锐图）、饱和
1.5、bendCurve 12/bendDepth 0.7、0.3px 边线（glass-popup.tsx `CARD`）；
关闭态触发器都是普通玻璃按钮（A1/A2/A6/A10 全套）。

| # | 动效 | 出处 | 触发 | 参数 | 适用控件 |
|---|---|---|---|---|---|
| D1 | **Stretch 胀出 + 颈部拉断**：列表自整个触发器胀出，一条颈连着两者、变细、断开，触发器被颈坠得下沉 | engine.ts `GOOEY`（721-763）；glass-popup.tsx:125-126、1244-1268 | 点击 Select/Dropdown 触发器（松手时开，见 D10） | 打开弹簧 ω11 ζ1（openSpeed/openDamping）；面板离开触发器点 detachAt=打开 10%；颈变细速率 snapSpeed ω5.6；桥软度 50px（小控件 14px、颈宽下限 0.6×高→1.2×高）；颈回拉 neckPull 11px；触发器下沉 triggerSag 6px；桥形成弹簧 ATTACH ω28 ζ1、断后释放 LET_GO ω16 ζ1；重量 weight 6；**jolt 幅度 triggerJolt=panelJolt=0**（回弹弹簧 recoil ω=4/√6≈1.63 ζ1 在跑但位移为零，见 §11） | GlassSelect、GlassDropdownMenu（默认）、GlassPopup `opening:'stretch'` |
| D2 | **Stretch 条目逐个升起**：选项一个接一个淡入上浮 | engine.ts `GOOEY.items*`；glass-popup.tsx:108-111、CSS 段 | 面板打开到 85% 起 | 首项于打开 0.85 处出现，逐项间隔 0.06s，每项淡入 0.22s、上浮 6px→0；第 8 项（place 7）之后同批升起；列表在近边越过间隙 30% 时显形（NEAR_EDGE） | 同 D1 |
| D3 | **Stretch 倒放关闭 + 落座点头**：关闭 = 打开逐帧倒放（更快），收回后触发器胀一下落座 | engine.ts `GOOEY.closeSpeed`；glass-popup.tsx:116、134-135 | 选中/Escape/外点关闭；中途重开从当前处续 | 关闭速率 = 打开×(26/11≈2.36)（closeSpeed 26，ζ0.7）；列表在关闭开始 0.07s 内先消失（LIST_OUT）；收回后触发器 hover 式膨胀保持 0.16s（SETTLE）；quick：开 ×2.12（250ms 到位）、关 ×1.12（200ms） | 同 D1 |
| D4 | **Morph 展开（按钮变表面）**：表面在按钮原地长出——先被自身重量抛一下、从下方升入、长过头再落定，圆角最后到，内容随玻璃对焦 | engine.ts `MORPH`（770-845）；glass-popup.tsx:1202-1215 | 点击 Popover/Dropdown-over 触发器 | 主轴弹簧 ω30 ζ1、横轴 ω16 ζ0.58（过冲）；圆角/霜/对焦跟随弹簧 ω12 ζ1，圆角在跟随量 30% 后才从全圆变自身圆角；按压抛掷 kick 8/weight 8，摆动 ω=17.5/√8≈6.2 ζ0.6，throw 80px；表面延迟 0.1s 出（先抛按钮）；升入 drop 60px、延迟 0.2s、弹簧 ω9 ζ1；标签打开 2% 即消失；内容淡入至跟随量 75% 全显，起始 blur 5.5px，zoom 跟随玻璃 1:1（内容横向拉伸钳制 ±6%，MAX_STRETCH 1.06）；霜面在跟随量 0–5% 交接；pinch=0、labelBlur=0、gooey=0（数值关着，见 §11） | GlassPopover（over center/edge、from top/bottom）、GlassDropdownMenu `over`、GlassPopup `opening:'morph'` |
| D5 | **Morph 温和关闭 + 标签逐字回归**：内容先淡走，表面滑回按钮、临落减速，按钮胀一下接住、标签逐字回来 | engine.ts `MORPH.close*`；glass-popup.tsx:135-141 | 关闭 | closeSoft=1 独立关闭律：回缩弹簧 ω14 ζ1（无弹、临落慢）；内容 0.12s 内消失（closeFade）；接住膨胀 0.16s + 中心光 0.7×按压（SETTLE_GLOW），选择光随表面收回窄到 1×高；标签逐字 0.4s/字、间隔 0.01s、起始 blur 10px brightness 0（A18，quick 0.25s）；quick 开 ×3.4 关 ×2.08 | 同 D4 |
| D6 | **Grow 生长（按钮长成菜单）**：按钮轮廓被抛向菜单方向、胀成菜单，前缘与尺寸各走一弹簧，整团冲过菜单再回来，途中保持药丸圆、到站才取菜单圆角 | engine.ts `MENU`（866-919）；glass-popup.tsx:1100-1107 | 点击 Menu 触发器（任意 side/align） | 节奏弹簧周期 open 0.94s bounce 0.18（约 0.59s 落定）；沿向：前缘周期 0.43s bounce 0.47（冲过头）、尺寸 0.33s bounce 0（先到）；横向：前缘 0.54s/0.28、尺寸 0.58s/0.2；圆角保持 ≥0.5×短边至行程 55–85% 间渐变到菜单圆角；标签行程 1–12% 消失、blur 3px；内容行程 30–70% 显形、blur 8px→0、放大 1.22 倍自按钮侧边缘对焦、行程 45% 起落回原大；霜面交接行程 0–30%；不用 GLOW，按压光在原地淡出不随玻璃扩 | GlassMenu（可出自整个 ButtonGroup）、GlassPopup `opening:'grow'` |
| D7 | **Grow 收缩关闭 + 中途反转**：整形缩回按钮（盒对盒），关一半重开带着速度续上 | engine.ts `MENU.close*` | 关闭；关闭中再触发 | 关闭单弹簧周期 0.56s bounce 0.1（约 0.42s 落定）；内容 0.12s 先消失；反转保留位置与速度；quick 周期开 0.4s 关 0.27s | 同 D6 |
| D8 | **子菜单淡入缩放**：子菜单在行旁淡入微缩（不是玻璃生长，是普通卡片过渡） | glass-menu.tsx:227（SURFACE_CARD 玻璃 + CSS transition） | hover/按压/方向键开子菜单行 | opacity+scale 150ms cubic-bezier(0.23,1,0.32,1)，起始 scale 0.97；关闭 100ms 同曲线缩回 0.97 淡出；origin 随定位 | GlassMenuSub |
| D9 | **表面内光的骑行**：按压光/选择光随表面形变移动缩放，morph 时光在内容上留柔白 bloom | glass-popup.tsx:139（CONTENT_GLOW）、CSS `--glass-ride-*` | 表面内按压（A5/A8）期间表面仍在动 | 内容提亮 lift 0.55×光强，bloom 半径 7px、alpha 0.65；列表经 `--glass-ride-x/y/zoom/clip/soft` 每帧跟随玻璃位置/缩放/裁切/模糊 | Popover/Select/Dropdown/Menu 表面 |
| D10 | **触发器按住拉拽、松手才开**：关闭态按住触发器可 pull 拖走（表面不开），在按钮上松手才从拉到的位置打开；界外松手不开 | glass-popup.tsx 头注释；A10 | 按住 popup 触发器拖动 | pull 参数同 A10；打开起点 = pull 当前位置；按压光随之进入表面（A9） | Select/Dropdown/Popover/Menu 触发器 |

## E. 搜索与输入

| # | 动效 | 出处 | 触发 | 参数 | 适用控件 |
|---|---|---|---|---|---|
| E1 | **Search 层液滴出芽 + 图标骑行**：空字段等一会儿，层自末端成串捏出（A16），图标随滴而来、落地时对焦 | glass-search.tsx:109-163（SEARCH/SEARCH_QUICK）、561、682 | 空字段在 focus 或指针下停留 `layersAfter`（默认 2000ms） | 最多 4 滴、字段至少留 120px 打字（bodyMin）、滴间隙 8px、滴高 = 字段高 48px；图标在滴行程 70%→99% 间淡入、scale 0.4→1、blur 7px→0；文字区 padding 随滴出让位 500ms cubic-bezier(.2,.8,.2,1)（quick 250ms）；placeholder 被挤窄后走 E5 | GlassSearch |
| E2 | **Search 液滴熔回 + 延迟展开**：一打字液滴一记收回，字段等它收完才向下长 | glass-search.tsx `SEARCH.meltMs/rowBackMs`；A16 收回弹簧 | 输入首字 | 熔回后延迟 91ms 才展开结果；文字区 padding 收回 248ms（quick 200ms） | GlassSearch |
| E3 | **Search 向下长成结果**：字段高度弹簧长到结果列表高，玻璃一体、按静止高着色 | glass-search.tsx `SEARCH.opening`、431 | 有结果（typing） | 高度弹簧 mass 7 / stiffness 586 / damping 132（ω≈9.15，ζ≈1.03，约 640ms、微沉）；已展开时结果数变化高度直接跳（不重播）；quick：mass1/k545/c47（ζ≈1.0，250ms 内 2% 到位）；高度下限钳制 0.85×48px | GlassSearch |
| E4 | **Search 软关**：清空后玻璃自下而上软软合上，绝不 snap | glass-search.tsx `SEARCH.closing` | 清空/Escape/选中后 | mass 4 / k307 / c132（ω≈8.76，ζ≈1.19 过阻尼，约 1.6s）；quick k841/c58（200ms 关完） | GlassSearch |
| E5 | **Search placeholder 跑马灯**：放不下的 placeholder 无尽流过字段，两端渐隐 | glass-search.tsx:158-166、460-480 | placeholder 宽于文字区（滴出时最窄） | 流速 44px/s，两份拷贝间距 40px，端部 14px 渐隐 mask | GlassSearch |
| E6 | **Search 召唤入场**：被唤出的字段大一点、糊着进来落定 | glass-search.tsx:160-172（arriveMs/arriveScale、ARRIVE_CSS） | `arrive` 且挂载 | 149ms cubic-bezier(.2,.9,.3,1.12)（末端微过冲），scale 1.1→1、blur 4px→0、opacity 0→1；reduced-motion 改 0.15s fade | GlassSearch `arrive` |
| E7 | **Search 分隔线/层 chips 显隐**：结果区顶线淡入；答过的层排成 chips | glass-search.tsx:569、624、635 | 结果展开/收起 | 分隔线 opacity 200ms ease-out；chips 本身无入场动画（随列表出现，hover bg 加深 current/10→15） | GlassSearch |
| E8 | **Input 清除滴捏出 + × 对焦**：一有字清除钮自末端捏成液滴，主体回缩让位，× 迟一点从模糊中进来 | glass-input.tsx:87、254-294；A15 | 输入非空 | 主体让位 1.25×高，文字区宽度过渡 300ms cubic-bezier(.2,.8,.2,1)；× 入场延迟 150ms、300ms 同曲线，scale 0.4→1、blur 6px→0、opacity 0→0.7；液滴弹簧同 A15 | GlassInput |
| E9 | **Input 清除滴熔回**：清字后液滴熔回一体，× 先缩糊消失 | glass-input.tsx:277、294 | 清除/删空 | × 退出 150ms 同曲线（无延迟）；宽度收回 300ms；熔回弹簧 ω13 ζ0.7（A15） | GlassInput |
| E10 | **Input 校验抖动**：值不合格时整字段左右抖（Field 内连标签消息一起） | glass-input.tsx `INPUT_SHAKE`（122） | 表单提交触发 invalid；或代码标记 Field invalid | translateX [0,−2,2,−2,2,0]px，200ms，每步 cubic-bezier(.42,0,1,1)（motion easeIn） | GlassInput |
| E11 | **Input 错误药丸升入**：消息药丸自下方小而糊地弹簧升到字段下，微过冲 | glass-input.tsx `INPUT_ERROR`（129-135）、springCurve、ErrorPill | 校验失败（每次失败提交重来一颗） | 起始 y+20px、scale 0.9、blur 4px、opacity 0；弹簧 bounce 0.2 / visualDuration 0.2（换算 ω=2π/(1.2×0.2)≈26.2、ζ0.8，采样成 linear() 曲线）；reduced-motion 150ms fade | GlassInputError |
| E12 | **Input 错误药丸升走**：停留后向上长大糊掉；新一颗进来时旧的同路离开、叠在同一格 | glass-input.tsx `INPUT_ERROR.leave/hideAfter` | 显示满 hideAfter（默认 2000ms，0=常驻） | y−20px、scale 1.4、blur 12px、opacity 0，300ms cubic-bezier(0,0,.58,1)；中途离开从当前状态续 | GlassInputError |


---

## F. 对话框 / 手风琴 / Toast

| # | 动效 | 出处 | 触发 | 参数 | 适用控件 |
|---|---|---|---|---|---|
| F1 | **Dialog 玻璃板升起**：板在屏中自 92% 长大、冲过原大、落定，同步淡入；只缩放不滑动 | glass-dialog.tsx:98-107（MOTION） | 打开（触发器/控制器/confirm） | scale 0.92→1，0.6s linear() 采样弹簧（ω16 ζ0.6，峰值约 1.094 于行程约 40%）；opacity 0.2s ease-out；玻璃 60% tint/10.25px 霜（同 D 表面） | GlassDialog / alert |
| F2 | **Dialog 变暗 + 关闭沉降**：页面压暗等待；关闭板缩到 97% 淡走、比来时快得多 | glass-dialog.tsx:87、107、189 | 打开/关闭 | dim 默认黑 30%，淡入 200ms ease-out、淡出 150ms；关闭 scale→0.97 + opacity，150ms cubic-bezier(0.23,1,0.32,1) | GlassDialog |
| F3 | **表面内普通按钮按压缩小**：对话框/popover/toast 内的胶囊按钮按下缩、hover 变色/变亮（与玻璃按钮长大相反） | glass-dialog.tsx:117-127；glass-popover.tsx:136-142；glass-toast.tsx:231 | hover / active | transition 150ms（bg/scale/opacity）；active scale 0.97；solid hover brightness 95%（暗玻璃 110%）；quiet bg current/10→15 | Dialog 动作钮、PopoverClose、Toast action/close |
| F4 | **Accordion 药丸长成卡**：药丸宽高同长成卡，其余药丸让位；上下钮在卡间步进不关卡 | glass-accordion.tsx:93-100（MORPH）、297 | 按药丸 / Previous / Next | 450ms cubic-bezier(0.645,0.045,0.355,1) 宽高同步（引擎帧写尺寸）；quick 开 300ms 关 250ms；卡宽 ≤400px 且 ≤容器−80px | GlassAccordion（pills） |
| F5 | **Accordion 标签退场/内容升入**：标签立刻缩小淡走，内容等卡有地方了升进来；关时反序 | glass-accordion.tsx:196-209（LABEL/CONTENT 及 QUICK 版） | 开/关卡 | 标签出 150ms scale→0.9 opacity→0；回 300ms（延迟 200ms，卡缩大半后）；内容入延迟 150ms、400ms ease-out、translateY 16px→0；内容出 150ms；quick：内容入延迟 100ms/200ms、出 120ms，标签回延迟 150ms/150ms | GlassAccordion（pills） |
| F6 | **Accordion 瓦片分开 + 高度弹簧过冲**：瓦片自邻居间退开 10px、四角变圆、相邻角跟着圆，高度冲过原大再落定；关时沉到负高再回来 | glass-accordion.tsx:103-120（STIFFNESS/DAMPING/GAP/CORNER） | 按瓦片开/关 | 高度弹簧 k300 c20 m1（ζ0.58，约 240ms 时过冲 11%，约 650ms 落定）；`bounce={false}` 改临界 c35（2√300）；间距 GAP 10px、圆角 CORNER 18px 同弹簧；quick k545 c35（ζ0.75，过冲约 3%，250ms 内 2%）/ 无弹 c47 | GlassAccordion `variant="tiles"` |
| F7 | **Accordion 答案对焦 + 箭头/控制钮**：答案自 2px 模糊清过来；瓦片箭头转 180°；上下/关钮缩放淡入 | glass-accordion.tsx:182-183、211-212、757 | 瓦片开/关；卡打开 | 答案 opacity+blur 300ms cubic-bezier(0.22,1,0.36,1)；chevron rotate 200ms；控制钮 scale 0.9→1（250ms）+ opacity（150ms）ease-out，藏时 150ms | GlassAccordion |
| F8 | **Toast 页面内吸（gather lean）**：toast 落点周围页面被吸向该点、环形柔焦，像页面迎它 | glass-gather.ts `GATHER`（59-75）；glass-toast.tsx:162、174 | toast 出现后 48ms（LEAD）起 | 内吸 360ms（GATHER.in），曲线 ease(p)×p；位移 pull 0.16×距点距离×exp(−dist/(0.45×span))，span 420、场半径 1.15×span；环形 haze 模糊 toast 用 40px（通用 16px）；场只在位移 ≥0.2px 处显形 | GlassToaster（`gather={false}` 关）；通用版见 H1 |
| F9 | **Toast 升起**：页面吸到一半，toast 自 80% 长大、冲过原大落定、淡入 | glass-toast.tsx `ARRIVE`（162）、MOTION（228） | toast 入队 | 等待 = 内吸时长的 50%（wait 0.5）；scale 0.8→1 弹簧 m1/k256/c19.2（ω16 ζ0.6，同 Dialog 板），采样 linear() 约 0.6s；opacity 0.2s ease-out 同延迟 | GlassToast |
| F10 | **Toast 落地涟漪**：页面放手，一道波峰自落点扩散、页面恢复平整 | glass-gather.ts 头注释 + `GATHER.release/run/crest/trough/wake/split` | toast 落地（内吸结束） | 放手 220ms，曲线 (1−t/220ms)²；波峰推页面 22px、2.6 波宽后波谷拉回 8px；波峰后模糊 wake 14px；两侧发丝色差 split 2px；波峰行程 1100ms，推进曲线 1−(1−k)^2.4、淡出 (1−k)^1.2；起始 peek 0.08、紧度 tight 28 | GlassToaster；Sweep 借用同涟漪（H2） |
| F11 | **Toast 堆叠↔列表展开**：新 toast 在前、旧的在后缩 5%/个露 10px 成堆；按堆展开成列表（头行 + 逐条），Show less 折回 | glass-toast.tsx:118-121、138、219-228、523-529 | 按堆 / 焦点进入；Show less | 堆↔列一号量 `--glass-toast-open` 混合全部尺寸，translate/scale/height 450ms cubic-bezier(.22,1,.36,1)，opacity 250ms ease-out；堆中后位 scale 每级 −5%、露 10px；列间距 GAP 10px、头行 ROW 44px；头行霜晕 HAZE：外扩 x40/top50/bottom40、渐入 rampX143/rampTop120、4 层、峰值 2×toast 模糊，显隐 opacity 300ms + translate 300ms ease-out（藏时近 8px） | GlassToaster |
| F12 | **Toast 头按钮词展开**：Clear 的 × hover 展开成词，Show less 折成箭头（A23 的用法） | glass-toast.tsx:523、540-560；A23 | 头按钮 hover/focus-visible | 320ms（A23）；padding px-2.5↔3.5 同步；整行玻璃跟随重测 | GlassToaster 头部 |
| F13 | **Toast 划走 + 原地消散**：跟手划（无过渡），松手沿划向飞出；任何关闭方式都原地糊掉长大淡走 | glass-toast.tsx `LEAVE`（172）、MOTION、677 | 划动 / 点 × / 超时（默认 5s）/ Clear | 划动位移 1:1 跟手（--toast-swipe-x/y）；飞出 translate ±110%（或 ∓100% 竖）300ms cubic-bezier(.32,.72,0,1)；消散 150ms：文字 blur→10px（首帧即 2px）、玻璃 scale→1.03、opacity→0，blur 曲线 linear(0.2,0.55,0.8,0.93,1)；后位 toast 内容 opacity 延迟 (1−open)×300ms | GlassToast |
| F14 | **Toast 关闭钮显隐**：× 只在指针/焦点在 toast 上时出现（触屏常显） | glass-toast.tsx:737 | hover/focus-within | opacity+scale 150ms；按下 scale 0.92；后位 toast 中隐藏 | GlassToast |

## G. 滑动确认 / 日期轮 / 轮播

| # | 动效 | 出处 | 触发 | 参数 | 适用控件 |
|---|---|---|---|---|---|
| G1 | **Slide thumb 按住变 clear 透镜**：磨砂白圆按住/行进时胀 12% 成 clear 玻璃，掰弯填充与标签 | glass-slide-to-confirm.tsx:86、660、786-814；B8 同律 | 按住拖动 / 行进中（距目标 >6% thumb 宽保持 clear） | 膨胀 SWELL +12% 双轴（保持圆）；press 弹簧 ω16 ζ0.6；refract 6→37×0.9×(0.06→1)、magnify 0→0.12、dispersion 0→0.12、frost 1→0；图标在 clear 时取填充文字色（200ms 颜色过渡，mirror 时加 drop-shadow 0 0 5px 白 35%） | GlassSlideToConfirm |
| G2 | **Slide 速度拉伸 + 填充尾巴颈桥**：thumb 随速拉长变扁；填充尾巴落后约 90ms 追、与 thumb 间颈桥随距捏细 | glass-slide-to-confirm.tsx:88-94、669、475-476 | 拖动 | 拉伸上限宽 +20%（STRETCH_W）、高 −12%（STRETCH_H），随速连续；尾巴弹簧 ω17 ζ0.8；颈捏入 = 距离×0.2、上限 0.74×thumb 半径；填充露头 6px 全显（FILL_SHOWN） | GlassSlideToConfirm |
| G3 | **Slide 轨道膜膨胀**：轨道在按住的 thumb 周围像膜一样鼓起、边缘晃一下落定 | glass-slide-to-confirm.tsx:96-103、670 | 按住拖动 | 鼓包高 0.043×轨高，宽 1.35×thumb 半径（随速再 +80% 宽）；弹簧 ω24 ζ0.32（欠阻尼晃）；填充同鼓 0.8 倍 | GlassSlideToConfirm |
| G4 | **Slide 两端橡皮与撞墙挤压**：冲过终点轨道末端被带出；顶住起点墙让一点；飞回家撞起点时 thumb 挤扁变高 | glass-slide-to-confirm.tsx:103-115、472-474 | 拖过两端 / 回家落地 | 终点轨道跟出 0.78×过冲量、两端外伸上限 16px；起点墙让 0.75×顶入量（上限 thumb 内缩）；挤压：窄 = 1.15×顶入/thumb 宽、上限 20%，高 += 0.6×挤压量；手指顶起点走橡皮公式 pad·x/(半径−x) | GlassSlideToConfirm |
| G5 | **Slide 早放弹回 / 甩动确认**：没到阈值松手弹簧回家；甩得够快过半也确认；到终点手指未抬即确认 | glass-slide-to-confirm.tsx:83、656 | 松手 / 到终点 | 回家弹簧 SPRINGS.slide ω14 ζ0.75；拖动跟随 ω40 ζ0.999；甩动：末 80ms 速度 ≥0.6px/ms 且过半（from 0.5）确认；threshold 比例过线松手亦确认 | GlassSlideToConfirm |
| G6 | **Slide 标签 shimmer**：暗标签上一道光带周期扫过，静止与玻璃下都扫 | glass-slide-to-confirm.tsx:129-137、349-366 | idle 且未失败/未禁用 | 周期 2s 无限；光带半宽 = 2px×字数；mask 与文字反向各移 ±75% 标签宽；reduced-motion 关 | GlassSlideToConfirm |
| G7 | **Slide 空闲提示轻推**：没人碰过时 thumb 每隔几秒被轻推一下、弹簧带回 | glass-slide-to-confirm.tsx:126-127、985-990 | idle、可见、未触碰 | 每 4200ms 给速度踢 v=8×thumb 直径 px/s，回家弹簧（G5）带回；触碰/确认/隐藏/reduced-motion 后停 | GlassSlideToConfirm `hint` |
| G8 | **Slide pending 轨道收成环**：确认后轨道收进 thumb 成环，chevron 让位 spinner | glass-slide-to-confirm.tsx:143-148、684、716 | 到终点、onConfirm 运行中 | 收轨弹簧 DRAW ω13.4 ζ1（不回弹）；收进 60% 时 spinner 换入（SPIN ω18 ζ1 淡入，退出用 DISSOLVE ω40）；标签随轨边淡走（smooth 0.5–1） | GlassSlideToConfirm |
| G9 | **Slide 成功溶解 + 勾形变 + 膨胀闪光**：白盘溶进填充色，chevron 三点旅行成 check，thumb 胀一下并闪光 | glass-slide-to-confirm.tsx:146-166、717-722 | onConfirm resolve 且轨道收满 99%（DRAWN） | 溶解 DISSOLVE ω40 ζ1；勾形变 MORPH ω20 ζ1（点位 chevron→check 插值）；自定义图标改互换 SWAP ω30 ζ1（缩到 0.25、blur 4px、约 0.3s）；膨胀踢 popX v+=29、popY v+=18.7（hoverX/Y 弹簧，峰值约 +12% 宽）；中心 GLOW_BRIEF（A7） | GlassSlideToConfirm |
| G10 | **Slide 重置重开 + 飞回家**：resetAfter 后轨道先重开、标签随边走，thumb 再飞回家撞起点微挤 | glass-slide-to-confirm.tsx:158-172、686-691 | resetAfter 到期 | 重开同 DRAW 弹簧反向；溶解盘保持到收轨量 75%（REFORM）；轨道开到剩 9%（REOPEN）thumb 才出发；回家弹簧 HOME ω22 ζ0.75（比早放快）；落地挤压 G4 | GlassSlideToConfirm |
| G11 | **Slide 键盘滑行**：方向键十等分步进，End 确认，Home 回家，按住 Space/Enter 滑到终点 | glass-slide-to-confirm.tsx:124-125、644 | 键盘 | 按住滑行 0.9s 线性到终点（HOLD_SECONDS），thumb 弹簧跟随（drag 弹簧）；步进走 slide 弹簧 | GlassSlideToConfirm |
| G12 | **DateReel 鼓面几何**：每行绕鼓转 20°、透视收窄、转离时淡出；带内另有一份锐字副本 | glass-date-reel.tsx:96-114（DATE_REEL）、317-340 | 常驻（位置连续量驱动） | 行高 36px；角步进 20°；鼓半径 3.36 行；透视距 4 半径；scale=(p, p·cosθ)，p=D/(D+R(1−cosθ))；opacity=cos^1.5；两侧各画 5 行 | GlassDateReel |
| G13 | **DateReel 拖动跟手 + 末端拉伸**：鼓面跟手指走（一行弧长一行），拖过首/末项橡皮拉伸回弹 | glass-date-reel.tsx:90-95、DATE_REEL.drag/stretch | 拖轮 | 拖动换算 drag 42（px/行量级，注释：指下弧长一行走一行）；末端 rubberBand limit 3 行、resistance 0.5；点带上/下项转入该项 | GlassDateReel |
| G14 | **DateReel 甩动摩擦滑行**：甩开后摩擦减速、轨迹微整形正好落在一项上 | glass-date-reel.tsx DATE_REEL.friction、step glide 段 | 甩动松手 | 摩擦 e^(−3t)（friction 3）；剩余距 <0.002 项落定；循环轮（月/日/时/分）绕圈，年/AM-PM 有端 | GlassDateReel |
| G15 | **DateReel 落定弹簧 + 外部赋值依次转**：松手/点选弹簧落定不回弹；程序赋值各轮依次转过去 | glass-date-reel.tsx DATE_REEL.spring/set/stagger | 松手落定；controller 赋值 | 落定 ω17.5 ζ1.04（微过阻尼）；外部赋值 ω12.75 ζ1.04，轮间隔 stagger 0.07s；onValueChange 只在停稳时发 | GlassDateReel |
| G16 | **DateReel 滚轮转 + 停轮吸附**：鼠标滚轮转轮，停 150ms 后吸附到整项 | glass-date-reel.tsx DATE_REEL.wheel/wheelSpring、step wheel 段 | wheel 事件 | 60px deltaY = 一行；跟随弹簧 ω52.5 ζ1.18（硬）；闲置 >0.15s 目标取整吸附 | GlassDateReel |
| G17 | **DateReel 入场依次转入**：首次可见各轮多转几行依次落位、淡入 | glass-date-reel.tsx DATE_REEL.intro/reveal/stagger | 首次进入视口 | 每轮多转 intro 6 行（后轮逐个 +1），间隔 0.07s；淡入 0.36s cubic-bezier(.22,1,.36,1)，转入在淡入后 0.12s 起 | GlassDateReel |
| G18 | **Carousel 邻片缩放变暗**：中间片正大，邻片按距中间的步数缩小变暗，逐帧跟手无滞后 | glass-carousel.tsx:112-115、271-272、606-620 | 拖/甩/滚动中逐帧 | 一步外 scale 0.9、opacity 0.5，更远保持；由滚动位置逐帧写 scale/opacity；首帧前 CSS 先给邻片 0.9/0.5 防闪 | GlassCarousel |
| G19 | **Carousel 送达滑行（视觉弹簧）**：点圆点/邻片/方向键/自动轮换时，画面以软弹簧滑到目标片（底层滚动是 UI SDK 的硬弹簧，画面在后面补差） | glass-carousel.tsx:152-158（glide） | 程序送达（非拖放） | 视觉弹簧 ω5 ζ1（HorizonX 实测拟合）；UI SDK 自身弹簧 18.5（response 0.34s）不可调，故只补画面差；拖放松手用 UI SDK 弹簧；停后继续读位置 240ms（watch） | GlassCarousel |
| G20 | **Carousel 圆点变条 + 自动轮换填充**：当前点长成三点宽的条，自动播放时填充沿条走满一页时长，悬停暂停 | glass-carousel.tsx:116-123、265-286 | 换页；autoplay（interval） | 点 8px→条 24px（小控件 6→18px），宽过渡 400ms cubic-bezier(0.645,0.045,0.355,1)；填充 scaleX 0→1 linear，时长 = interval（默认 5000ms），paused 时 animation-play-state 暂停；静止时条满格 | GlassCarousel 指示器 |
| G21 | **Carousel 控制钮入场出芽**：首次可见播放钮+点阵药丸自下方一体升起，播放钮（或首个步进钮）自药丸末端出芽捏出 | glass-carousel.tsx:159-167（arrive）、1336-1345；A16 | 首次进入视口 | 一体升起 rise 40px，弹簧 ω10 ζ0.8；剩 15% 行程时开始出芽（BUD 同律）；图标行程 70%→99% 淡入、scale 0.4→1、blur 7px→0；reduced-motion 只淡入 | GlassCarouselControls |
| G22 | **Carousel 两端渐糊 / 厚玻璃掰弯（opt-in）**：窗口两端片渐糊渐隐；或厚玻璃把端下画面推向中间、色散分开 | glass-carousel.tsx:124-151（edge/blur/layers/bend）、342-358 | `fade` / `bend` 开启后常驻（随滑动） | fade：端宽 min(20cqw,240px)，4 层 backdrop blur 逐层翻倍至端部 16px + mask 渐隐（sm 以下只渐隐）；bend：push 2、reach 2、swell 0.095、swellReach 0.89、bow 0.31、depth 3.15、split 1.255（均为片宽份额，指数衰减） | GlassCarouselSlides `fade`/`bend`（默认都关） |


---

## H. 页面级动效（Gather / Sweep / PullPage）

| # | 动效 | 出处 | 触发 | 参数 | 适用 |
|---|---|---|---|---|---|
| H1 | **leanPage 页面内吸（通用）**：任意调用方可把页面吸向一点、保持、放手出涟漪 | glass-gather.ts `GATHER`（59-75）、leanPage | 调用 leanPage(x,y,{hold}) | 同 F8/F10 数值（内吸 360ms、放手 220ms、波峰 22px/1100ms、haze blur 16px 通用版）；hold 时持续内吸至 release()；快照每 120ms 仅在画面自己动时重拍 | Toast（F8）、Sweep 的 drag 阶段、Slide pullPage |
| H2 | **Sweep 页面波浪转场**：旧页向一点内吸积蓄（粒子、柔焦、色彩在波前），波前扫过换新页，涟漪收尾；按下/滚动立刻结束 | glass-sweep.ts `SWEEP`（93-126）、sweepPage | sweepPage({work, change, from})；ActionButton `sweep` 成功、Slide 确认 | gather 1500ms（hold 1.35 倍速积蓄、strike 1.8 亮度）、snap 700ms、letGo 240ms；波前 wake 600px、line 30px、dots 0.5、linger 0.5；涟漪 ripple 1、rippleRun 900ms；release 1200ms、run 1700ms、ramp 140ms、peek 0.08、tight 15、curve 0.4；alpha 1.1、brightness/dim 1.8、swell 0.3；拖拽内吸 drag lean 0.2、curve 指数 3、haze 1；warm 3000ms 预热 | 任意页面转场（view transition 承载） |
| H3 | **Wave 波前本体**：波前把页面掰弯糊开、粒子在波前飞散、屏边染波色；自中心时成环 | glass-wave-model.ts `defaultStyle`、glass-wave-renderer.ts | H2 的波前阶段 | anticipation 0.5s（环 0.25s）；pull 24、inhale 56（环 14.4/33.6）；gatherGlow 0.33、gatherDots 1（环 0）；blur 18、blurAhead 90、blurBehind 240（环 ×0.6）；粒子 64 颗（环 89）、size 1.8、reach 150、flight 30、gap 24、life 2.19s（环 3.93s）、spread 1（环 0.64）；亮表面缩放 colour 0.6/blur 0.35/trail 0.5；曲线 cubic-bezier(0.22,1,0.36,1)，rim (0.42,0,0.58,1)；总时长 = anticipation + max(travel×0.6, linger+rimFade, …, particleLife) | Sweep wave 样式（默认） |
| H4 | **Sweep 光带回退**：无 WebGL2 时彩虹光带以 view-transition mask 扫过换页（也是站点主题切换的现行样式） | glass-sweep.ts `BAND`（73-91）；src/site/theme.ts | 无 WebGL2 的 sweepPage；站点切主题 | 光带高斯峰 exp(−28d²)，两端落后中间 0.12 屏；soft 1.2（半宽柔边）、dusk 0.09；cosine 色带；主题切换参数：gather 620/hold 1/strike 1/snap 440/release 220/run 2700/tight 28/curve 0.12/alpha 1.1/brightness 1.15/dim 1.15/swell 0.15/tones 0 | Sweep 回退、站点主题 |
| H5 | **pullPage 拖动页面内吸**：滑 thumb 拖动时页面随 pull 量内吸，松手随 thumb 一起回；确认则 sweep 从该内吸续上 | glass-sweep.ts pullPage（文件头注释）；glass-slide-to-confirm.tsx `pull` | Slide thumb 拖动 | 拖满时 lean 0.2（endLean），curve 指数 3，haze 达 1；早放页面随 thumb 弹回；sweep 接续时 strike/ripple 继续 | GlassSlideToConfirm `pull` + sweep |

## S. docs 站点专有动效（非组件库，Libris 参考取舍）

出处：`src/styles.css`、`src/site/`、`src/routes/{-$locale}/index.tsx`。
lab 页（card/cohesion/light/menu/mirror/popover/popup/pull/search/select/
sweep/toast/wave/dialog/carousel-lab、tune）均为开发期调参页，生产 404，
只暴露/覆盖上述常量（慢动作、?pump 逐帧），**不引入新动效**——唯一例外是
`src/lab/popup-motion/` 一份实验副本，数值与 kit 不同，不作准。

| # | 动效 | 出处 | 触发 | 参数 | 适用 |
|---|---|---|---|---|---|
| S1 | 站点普通按压缩小 | styles.css `.press` | active | scale 0.96，150ms cubic-bezier(0.23,1,0.32,1)；reduced-motion 取消 | 站点导航/卡片/按钮 |
| S2 | 入场三件套（每会话一次）：rise/fade/wipe | styles.css keyframes rise-in/fade-in/wipe-in | 页面加载 | rise 1s cubic-bezier(.25,.1,.25,1)，自 opacity 0/blur 10px/translateY 20%；fade 1.2s；wipe 1.6s cubic-bezier(.22,1,.36,1) mask 位置 150%→0、opacity 0.2→1；`--d` 逐个延迟 | 落地页/文档页区块 |
| S3 | 顶栏导航高亮药丸滑动 | styles.css `.nav-highlight` | hover 导航项 | translate/width 220ms cubic-bezier(.32,.72,0,1)，opacity 150ms；instant 模式只淡 | 站点顶栏 |
| S4 | 顶栏下拉面板形变 + 内容方向滑入 | styles.css nav-viewport/nav-content keyframes | 开/关/切换导航菜单 | 宽高 220ms drawer 曲线、opacity/scale 180ms ease-out（起始 0.98）；关 120ms pop-out；内容自 start/end 滑 12px+blur 2px 220ms、向 side 淡出 120ms；chevron 转 180° 200ms | 站点顶栏 |
| S5 | 手机菜单 sheet 掉落 | styles.css sheet-in/out | 开/关移动菜单 | 入 300ms drawer 曲线（y−12px、blur 4px→0）；出 150ms | 站点移动端 |
| S6 | Disclosure 展开对焦 | styles.css details 规则 | 打开 details | 高度/opacity/filter 300ms ease-out，blur 2px→0；reduced 150ms 纯 fade | 文档 details |
| S7 | 复制图标互换 | styles.css `.swap-icon` | 复制成功 | opacity/scale/filter 200ms ease-out，藏态 scale 0.25、blur 4px | 代码块复制钮 |
| S8 | Gaza 彩带 marquee | styles.css `.gaza-track` | 常驻 | translateX −50%，48s linear 无限；hover/focus 暂停；reduced-motion 静止居中 | 站点横幅 |
| S9 | 目录指示条滑动 | src/site/toc.tsx（transition） | 滚动切换当前节 | translate/height 200ms ease-out | 文档 TOC |
| S10 | 小箭头/锚点 hover 位移 | styles.css 及 site 组件多处 | hover | 箭头 translateX +0.5 单位 150ms；chevron 转 90/180° 200ms；锚点图标 translateX −3px→0+opacity 150ms | changelog/赞助/组件网格/标题锚点 |
| S11 | NumberPop 数字弹跳（Counter 的站点轻量版） | src/components/ui/number-pop.tsx | 数值变化 | 旧位上出 155ms（scale→0.7+blur）；新位延迟 50ms、自下 0.52em 升、过冲 1.03、600ms 落定；末几位错开 40ms；150ms 内连改直接写；reduced fade 150ms | 站点数值展示 |
| S12 | 玻璃调参器 bezel lens 抬起 | src/site/tuner.tsx（lerp 0.18/帧） | 按住调参预览 | 抬起量指数趋近 0.18/帧；尺寸 +6%、zoom +0.16、rim shine 0.8→1 | 站点 tuner 预览 |

---

## 11. 「以为有、其实没有」与 docs/源码不一致

### 11.1 任务清单里点名、源码实际没有的

1. **按压压扁**：没有。玻璃按下长大到 1.08（A2）；压扁只在 Slide 撞起点墙
   （G4，≤20%）与 Slider 速度挤压（C5，≤4%）两处局部出现。
2. **指针 sheen 高光跟随**：没有。engine 明文「没有光跟随指针、静止悬停不点亮」。
   只有边缘光向光标方向倾斜 40%（A4）+ 按压光固定在落点（A5/A6）。
3. **hover 抬升/整体变亮**：玻璃 hover 是膨胀晃动（A1），不抬升、不整面变亮；
   变亮只发生在按压光。普通 CSS 按钮 hover 是 bg/brightness 变化（F3/S1）。
4. **搜索聚焦展开**：focus 本身不展开。空字段在 focus/指针下等满 2000ms 才出
   层液滴（E1）；展开成结果由打字触发（E3）。
5. **开关液态拉伸**：旋钮不沿轨道拉长（stretchX 恒 1），是整体胀成透镜穿越
   （C2）；液态拉伸感在 Slider 的速度挤压（C5）与 Slide（G2）。
6. **Card hover**：GlassCard 明确静止（注释「卡片在指针下不动」），无膨胀、
   无 cursor 光、色散 0；只有径向掰弯（中心内吸 6.5% 视口、衰减 (1−d/(0.7·半边))^12）、
   3px 霜、饱和 1.5，`live` 时逐帧重画背景。
7. **Switch/Slider/Checkbox 的 hover 膨胀**：controls/glass/physics.ts 定义了
   `HOVER_X/HOVER_Y` 常量但全仓无引用——三件控件没有 hover 膨胀，只有 cursor
   rim 光。照常量实现会多做一个不存在的动效。

### 11.2 docs 文字与源码不一致/易误读处

1. **README 组件表漏件**：GlassCarousel、GlassCounter 不在表内（Counter 只在
   index 脚注提及，Carousel 有完整文档页）；Accordion 只描述 tiles 形态，
   pills 形态（F4/F5）README 未提；Dropdown 的 `over` morph 形态 README 未提。
2. **安装说明**：docs 安装页称复制文件夹「什么都不需要、无 npm 包」，但多数
   组件实际依赖 `@ui-sdk/core` 与 `@ui-sdk/react`（各组件页自己也写了）——
   字面读法矛盾。
3. **Reduced-motion 简化说法**：docs 称弹簧静止、Badge 文字停；源码仍保留大量
   降级动效（0.15s fade、spinner 呼吸 A21、Dialog/Toast opacity 过渡等）。
4. **数值取整**：Dialog/Accordion/Toast 文档写霜 10px，源码 10.25px；Toast
   内吸文档「三分之一秒」源码 360ms、消散「七分之一秒」源码 150ms；
   Accordion tiles 文档「过冲约一成」源码注释 11%；Slider lensScale 下限
   文档 0.57 = 68/120≈0.567。
5. **Cohesion 距离说法**：Button 文档称间隙 <6px 开始熔、<3px 并体；源码
   软度 = clamp(1.2×较矮者高, 2, 6)px，只有够高的按钮才有 6px，小按钮
   熔合距离小得多。
6. **Pull 距离说法不全**：文档只说宽按钮最远 10px、≤72px 从落点跟随；
   小玻璃最远其实是 4+0.15×长边，72px 时达 14.8px。
7. **Stretch「两半都挨一下」**：文档称颈断时两半都 jolt，源码
   `triggerJolt=panelJolt=0`（D1），回弹弹簧在跑但位移为零；同类关着的
   数值：Morph 的 pinch=0、labelBlur=0（文档称标签「变柔」，实际只有 opacity）、
   morph gooey=0。
8. **站点 CSS 注释与关键帧矛盾**：styles.css 注释称导航菜单内容滑 40px，
   keyframes 实际 translate 12px（S4）。
9. **ActionButton 标签时长**：本地 LETTER 0.25s 与 CSS 变量默认 0.4s 并存，
   靠宿主恒挂 `data-glass-tempo="quick"` 才一致——实现时漏挂 tempo 会变慢。
10. **quick 时限的数学口径**：docs 称 quick「250ms 到位、200ms 关完」，源码是
    250ms 内进入 2% 误差、200ms 关到不可见，并非数学停稳；验收别按停稳量。
11. **Dialog「升起」是比喻**：源码注释明说只在中心缩放+淡入、永不滑动（F1）。
12. **Badge 速度参数未文档化**：hover 3.5 倍、加速 1.6/s（B7）只在源码。
13. **Sweep band 不是已删除的旧样式**：docs 以 wave 为现行外观，但 band 仍是
    无 WebGL2 回退、且站点主题切换明确用 band（H4）；实现时不能只做 wave。
14. **Carousel fade/bend 默认关**：docs 写明 opt-in，源码头注释 fade 自
    3.4.16 起默认关（G22）——别做成常开。
15. **子菜单不止淡入**：docs 称子菜单「淡入」，源码还有 scale 0.97→1、
    关闭 100ms（D8）。

---

## 12. 对照表模板（动效 → Libris 控件 → 验收触发法）

供总协调集成核对：逐项填「Libris 落点」（组件/文件）与状态；「不适用」须写
理由（如 Libris 无对应控件），不许默认跳过。验收触发法一列是最小可复现动作，
数值验收对本文各行参数（录屏慢放/逐帧或弹簧参数直读）。

| 动效组（本文编号） | 建议 Libris 控件 | 验收触发法 | Libris 落点 | 状态 |
|---|---|---|---|---|
| A1–A3 hover 膨胀/按压长大/光学形变 | 工具栏按钮、主/次按钮、图标按钮 | hover 进出各一次看错相晃动；按住不放看长大+阴影/斜面变化，松开回落 | | ☐ |
| A4 cursor rim 倾斜 | 同上 + 开关/滑杆/勾选 | 鼠标绕控件四周移动，看边缘亮边朝向光标；静止悬停确认无高光团 | | ☐ |
| A5–A9 LIGHT/GLOW 及变体 | 按钮类；列表行（A8）；弹层触发器（A9） | 单击、连击 3 次、按住拖出、Space 触发各一遍；小图标按钮看小半径；开弹层看光铺满表面 | | ☐ |
| A10–A11 pull 拖拽/回弹 | 按钮、弹层触发器（关闭态） | 按住拖出 30px 松手（界内）、拖到界外松手；小/大按钮各一 | | ☐ |
| A12 cohesion 熔合 | 相邻工具栏按钮组 | 两按钮间距调到 <6px（及小按钮 <2px）看结桥；pull 拉近看熔合与光流入 | | ☐ |
| A13–A14 rim 镜像/颜色渐变 | clear 玻璃按钮；主题切换 | 按钮旁放彩色块看边缘映色；切主题看 tint 平滑过渡 | | ☐ |
| A15–A16 液滴/液滴链 | 搜索清除钮、主操作按钮、搜索层、轮播式控件 | 打字/清字、点主操作、空搜索等 2s，逐个看分离/熔回与图标骑行 | | ☐ |
| A17–A23 pulse/标签切换/对勾/spinner/marquee/reveal | 主操作按钮、状态标签、工具栏图标钮 | 触发成功看膨胀+内容弯曲；改标签文字看逐字；hover 图标钮看词展开，触屏松手停 1.2s | | ☐ |
| A24–A25 tempo/reduced-motion | 全局设置 | 切 quick 复测弹层/搜索时限；开系统 reduced-motion 复测全部降级 | | ☐ |
| B1–B3 Action 按钮 | 下载/安装/确认类主按钮 | 成功、失败、resetAfter、resetKey 四路各一遍 | | ☐ |
| B4–B5 按钮组 | 工具栏分组、视图切换组 | hover 组内任一项看整组胀；reveal 项 hover/触摸 | | ☐ |
| B6–B7 Badge | 状态/版本徽章（若有） | 静置看流字；hover 父元素看加速到 3.5 倍 | | ☐ |
| B8–B10 Tabs lens | 页签/分段控件 | 点击切换、按住别项 100ms、拖 lens 松手、方向键切换 | | ☐ |
| B11–B12 Counter | 数值显示（滑杆值等） | 改值跨十位、快速连改、拖滑杆看鼓滚与落地 | | ☐ |
| C1–C3 Switch | 设置开关 | 点击、拖过半、甩动（快拖小距）、pointercancel | | ☐ |
| C4–C6 Slider | 设置滑杆 | 按住、慢拖、快拖看挤压、点轨道远处跳位、键盘改值 | | ☐ |
| C7–C8 Checkbox | 设置勾选/单选 | 勾选/取消看填充与勾自绘；按住看盖膨胀 | | ☐ |
| D1–D3 stretch 弹层 | Select/下拉菜单 | 打开看颈断、条目逐个升；中途关闭再重开；选中关闭看落座点头 | | ☐ |
| D4–D5 morph 弹层 | Popover/下拉（over） | 打开看抛掷+升入+对焦；关闭看滑回+标签逐字回归 | | ☐ |
| D6–D8 grow 菜单/子菜单 | 上下文菜单 | 四个方向各开一次；关闭中途重开；子菜单开/关 | | ☐ |
| D9–D10 表面光骑行/松手才开 | 全部弹层触发器 | 按住触发器拖走松手（不开）、界内松手（从拉到处开）；表面内按选项 | | ☐ |
| E1–E7 Search | 全局搜索框 | 空框 focus 等 2s 出滴；打字熔回+展开；清空软关；长 placeholder；arrive 召唤 | | ☐ |
| E8–E12 Input/校验 | 表单输入框 | 打字/清字看清除滴；提交非法值看抖动+错误药丸升入/停留/升走；连交两次看叠放 | | ☐ |
| F1–F3 Dialog | 确认/设置对话框 | 打开看 0.92 长大过冲+压暗；关闭看 150ms 沉降；内按钮按压缩小 | | ☐ |
| F4–F7 Accordion | 设置分组/FAQ 式折叠 | 药丸与瓦片两种形态开/关、上下步进、Escape | | ☐ |
| F8–F14 Toast | 通知 | 单条出现看内吸+涟漪；连发 3 条看堆叠；按堆展开、Show less、划走、超时、Clear | | ☐ |
| G1–G11 Slide 确认 | 危险操作滑动确认（若有） | 慢拖、快拖、早放、甩过半、到终点不松手、键盘 End/Space 按住、成功/失败/重置、空闲等 4.2s 轻推 | | ☐ |
| G12–G17 DateReel | 日期/时间选择（若有） | 拖、甩、滚轮、拖过末项、程序赋值、首次入场 | | ☐ |
| G18–G22 Carousel | 预览轮播（若有） | 拖/甩/点邻片/点圆点/自动轮换+悬停暂停、首次入场出芽、fade/bend 开关 | | ☐ |
| H1–H5 页面级 | 页面/视图转场、主题切换、滑动确认 pull | sweep 四向（top/center 等）、无 WebGL2 回退 band、切主题、拖 thumb 看页面内吸 | | ☐ |
| S1–S12 站点专有 | （参考）导航/入场/目录 | 逐项决定要不要；要则按 S 节参数验收 | | ☐ |
| 无 WebGL2 回退（A22/D 表面/F 表面） | 全部玻璃 | 禁用 WebGL2 后复测：表面类霜面、Badge marquee、弹层列表 0.16s fade、sweep 走 band | | ☐ |

### 计数复核

- A 25 + B 12 + C 8 + D 10 + E 12 + F 14 + G 22 + H 5 = **108 项**（组件库+页面级）
- S 12 项（站点专有）
- **合计 120 项**
