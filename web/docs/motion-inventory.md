# 液态玻璃动效清单（逐项枚举，实述版）

来源：bilalgursen/liquid-glass 仓库源码与 liquidglass.onemorethink.dev/docs。
参数照教程数值，实现于 `src/liquid-glass/motion.ts` + `Glass.tsx` +
`engine.ts` + `styles.css`。本表按代码实况写：CSS 曲线近似的标「近似」，
未实现的标「未实现」，不以参数表里定义了冒充已接上。
`prefers-reduced-motion`：弹簧 snap、CSS 动效关、spinner 改呼吸明暗、
toast/dialog/下拉改 0.15s fade。

验证：`?motion=demo` 分视图自动轮播（主视图：搜索按压→来源页签→
宽窄分段→搜索聚焦/失焦→筛选下拉开/选→有库存复选→详情三页签→
放置→大抓手折叠/展开→切设置；设置视图：开关拨动→外观分区→滑杆→
返回主视图），不存在的步骤自动跳过不空转。录帧打开该参数即可。

| # | 动效 | 参数/机制 | 落点与实况 |
|---|---|---|---|
| 1 | 按压生长 | press ω16 ζ0.6，scale→1.08 增量钳 6px；阴影随 press 加深 | 玻璃按钮/图标钮；键盘 Space/Enter 同步按压量+中心落点；focus 膨胀同 hover |
| 2 | hover 膨胀异相 | X ω17 ζ0.42、Y ω12 ζ0.34，scale→1.04 | 同上（每轴额外胀以差值近似） |
| 3 | 按压光学形变 | 斜面带宽×(1+.35press)，折射变弱×(1-.16press)（教程 44→37） | shader uniform；blur8/折射16/带宽18/色散0.3 基准 |
| 4 | rim 向光标倾斜 | 全页共享光标光，rim 方向向光标倾斜 40%，离开 0.5s 淡出；无 hover 高光跟随 | shader uCursorDir/uCursorAmt |
| 5 | LIGHT 按压点光 | strength .30/深.16，半径 .9×长边钳 36–180，rise .24 bounce .2，fade .42 | 按压落点；键盘落点取中心 |
| 6 | GLOW 闪光 | 连按叠加≤3、hold .2s、spread 扩散、只提亮已有色 L^(1/(1+amount))；brief/small 用 glowBrief 参数 | 按压；页签透镜落地 brief；小图标钮 small |
| 7 | PULL 拖拽跟随 | rubberBand resistance .55，reach 公式，沿拉伸/横 sqrt 变薄，release .5 bounce .42 | 玻璃按钮按住拖离（跟随为瞬时，教程跟随延迟未做） |
| 8 | 页签透镜滑动 | slide ω14 ζ0.75，途中 scaleX 拉伸+胀高 35%+tint 变 clear，落地 GLOW_BRIEF；整组 hover swell，无单项压扁 | 来源/详情页签、宽窄与设置分段（透镜不可拖、按住不开玻璃，未实现） |
| 9 | 开关 | 位置 ω15 ζ0.7，旋钮整体胀透镜（均匀 scale，无 scaleX 拉伸），填充 tint 随位置渐变，press 可见；拖拽+FLICK speed.11/window80 | 设置全部开关 |
| 10 | 滑杆 | 值弹簧 drag ω40 ζ0.999，速度挤压旋钮，press 旋钮 scale→1.5，填充高亮 | 设置五滑杆、3D 曝光（玻璃滑杆） |
| 11 | 复选框 | 玻璃盖+填充 tint+对勾 stroke 自绘 | 有库存 |
| 12 | 筛选下拉 | stretch 胀出弹层+条目 bud 错峰 24ms+倒放关闭 150ms，键盘上下/Enter/Esc | 5 筛选+排序+字体（颈部桥形变未做，CSS 近似） |
| 13 | 搜索 | 空框聚焦 2s 液滴出芽提示、打字熔回；清除滴 bud 出；空提交 INPUT_SHAKE x[0,-2,2,-2,2,0] 200ms；focus 横向生长为 Libris 自创（非教程高度生长，保留待 Sato 定）；placeholder 跑马灯未实现 | 搜索胶囊 |
| 14 | 历史下拉 | gooey 生长+条目 bud 错峰，关闭倒放 150ms | 历史搜索（主体回缩/桥未做，CSS 近似） |
| 15 | Toast | arrive 弹簧采样过冲、堆叠≤3、新消息重播、划走消散、页面内吸迎合；超时 2.4s（教程默认 5s，Libris 取舍） | toast 堆叠（落地涟漪以面板迎合近似） |
| 16 | Dialog | 压暗 200ms 淡入、卡片弹簧升起、关闭 160ms 缩小淡走 | 产品图放大 |
| 17 | 放置成功 | pulse scale 踢+对勾自绘+toast 同步（内容弯曲 bend 未做） | 放置原理图符号 |
| 18 | cohesion 熔合 | 光标在相邻玻璃间时朝光标侧边缘结桥光（shader 近似，非真几何桥） | 全部玻璃面 |
| 19 | 逐字 morph | .25s/字 gap.01s blur10+rise，首次渲染不播 | 搜索↔搜索中 |
| 20 | 图标 reveal | hover/focus 展开词标签 | 图标钮 |
| 21 | 手风琴/分区 | 设置分区 section-in、符号外观展开 accordion-in（CSS 近似，非高度弹簧） | 设置页 |
| 22 | 结果 gather | fade+blur+rise 错峰 24ms（CSS） | 列表行 |
| 23 | 主题 sweep | 700ms 光带扫过（真波前内吸/粒子未实现） | 深浅切换 |
| 24 | 抓手反馈 | halo 大 13/悬停 19/按下 23、小 7/11，三点 scale1.35（Sato 定版 13/19 全模糊渐变） | 五抓手 |
| 25 | 预览折叠/展开 | 高度弹簧曲线双向动画（折叠方向亦播） | 大抓手 |
| 26 | spinner | 0.8s 旋转；reduced-motion 呼吸明暗 | 搜索中 |
| 27 | 未实现（明示） | rim 镜像邻居色、tempo 双速、marquee、错误药丸、页面级 gather/sweep 真波前、透镜拖拽 | 无对应落点或排后；参数表中对应项仅作数值记录 |
| 28 | 不适用 | 计数器/日期轮/轮播/滑动确认/徽章流字 | Libris 无对应控件 |

注：参数为读教程源码数值后在本仓独立实现，出处与 MIT 见
`src/liquid-glass/LICENSE` 与 `SOURCE.md`。
