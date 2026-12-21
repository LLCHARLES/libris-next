// 液态玻璃控件层 + 全部动效（参数见 motion.ts / docs/motion-inventory.md）。
// 只上控制层，内容层不用玻璃、不叠玻璃。玻璃体 WebGL2 真折射渲染；
// 无 WebGL2 时 .glass-fallback 半透明实面 + rim。reduced-motion 全关动效。
import React, {
  useCallback, useEffect, useLayoutEffect, useRef, useState,
} from "react";
import { glassRenderer } from "./engine";
import { MOTION, reducedMotion, rubberBand, spring, stepSpring } from "./motion";

export function useDark(): boolean {
  const [dark, setDark] = useState(
    () => document.documentElement.dataset.theme === "dark",
  );
  useEffect(() => {
    const mo = new MutationObserver(() =>
      setDark(document.documentElement.dataset.theme === "dark"));
    mo.observe(document.documentElement, { attributes: true, attributeFilter: ["data-theme"] });
    return () => mo.disconnect();
  }, []);
  return dark;
}

// 全页共享光标光（A4）：所有玻璃面订阅同一光标位置，rim 向光标倾斜；
// 光标离开窗口后 0.5s 淡出（各面 cursorAmt 弹簧衰减）。
const cursorState = { x: -9999, y: -9999, active: false, leftAt: 0 };
const cursorSubs = new Set<() => void>();
let cursorRaf = 0;
function notifyCursor() {
  if (cursorRaf) return;
  cursorRaf = requestAnimationFrame(() => {
    cursorRaf = 0;
    cursorSubs.forEach((f) => f());
  });
}
if (typeof window !== "undefined") {
  window.addEventListener("pointermove", (e) => {
    cursorState.x = e.clientX;
    cursorState.y = e.clientY;
    cursorState.active = true;
    notifyCursor();
  }, { passive: true });
  document.addEventListener("pointerleave", () => {
    cursorState.active = false;
    cursorState.leftAt = performance.now();
    notifyCursor();
  });
}

interface GlassSurfaceProps {
  radius: number;
  tint?: number;
  className?: string;
  /** 按钮类：hover 异相膨胀 + press 生长 + pull 跟随拉伸 */
  swell?: boolean;
  /** GLOW 变体：normal / brief（页签落地）/ small（小图标钮） */
  glowVariant?: "normal" | "brief" | "small";
  /** 外部触发一次 GLOW（计数器变化即触发，如透镜落地） */
  glowBoost?: number;
}

/**
 * 玻璃体 canvas + 动效驱动：
 * - hover 膨胀：growX ω17/ζ0.42、growY ω12/ζ0.34 异相回弹（液滴晃动），
 *   目标 scale HOVER_SCALE 1.04（增量钳 MAX_GROW_PX 6px）
 * - press 生长：press/scale ω16/ζ0.6，目标 PRESS_SCALE 1.08；
 *   折射带宽/量随 press 增强（engine press uniform）
 * - LIGHT 按压点光：落点晕开，rise 0.24s 微过冲、fade 0.42s
 * - GLOW 按压闪光：riseSpeed 60 / fadeSpeed 5.5 / spreadSpeed 5
 * - PULL：按住拖离橡皮筋跟随（resistance 0.55）+ 沿拉伸/横变薄，
 *   松手 release 0.5s bounce 0.42 凝胶回弹
 * - rim 高光随指针位置倾斜（hover uniform + light 位置）
 */
export function GlassSurface({ radius, tint = 0, className, swell, glowVariant = "normal", glowBoost = 0 }: GlassSurfaceProps) {
  const ref = useRef<HTMLCanvasElement>(null);
  const dark = useDark();
  const st = useRef({
    press: spring(), growX: spring(), growY: spring(), scale: spring(1),
    light: spring(), glow: spring(),
    hovered: false, pressed: false,
    lightX: 0, lightY: 0,
    glowStack: 0, glowSpread: spring(0.25), glowHoldUntil: 0,
    cursorAmt: spring(),
    pullX: spring(), pullY: spring(),
    dragStart: null as { x: number; y: number } | null,
    raf: 0, last: 0,
  });

  const kickRef = useRef<() => void>(() => {});
  const draw = useCallback(() => {
    const canvas = ref.current;
    const parent = canvas?.parentElement;
    if (!canvas || !parent) return;
    const rect = parent.getBoundingClientRect();
    if (rect.width < 2 || rect.height < 2) return;
    const panel = parent.closest(".panel")?.getBoundingClientRect();
    const s = st.current;
    const cx = rect.left + rect.width / 2;
    const cy = rect.top + rect.height / 2;
    const dx = cursorState.x - cx;
    const dy = cursorState.y - cy;
    const dist = Math.hypot(dx, dy) || 1;
    // cohesion：光标在元素外 reach 内（相邻玻璃间）时朝光标侧结桥
    const reach = Math.min(MOTION.cohesion.reachMax,
      Math.max(MOTION.cohesion.reachMin, Math.max(rect.width, rect.height) * 0.12));
    const outside = Math.max(
      Math.abs(dx) - rect.width / 2, Math.abs(dy) - rect.height / 2, 0);
    const cohesion = cursorState.active && outside > 0 && outside < reach * 4
      ? (1 - outside / (reach * 4)) * 0.8 : 0;
    const ok = glassRenderer.render(canvas, {
      width: parent.offsetWidth || rect.width,
      height: parent.offsetHeight || rect.height,
      radius,
      originX: panel ? rect.left - panel.left : rect.left,
      originY: panel ? rect.top - panel.top : rect.top,
      dark,
      tint,
      press: Math.max(0, Math.min(1.15, s.press.x)),
      hover: Math.max(s.growX.x, s.growY.x),
      lightX: s.lightX,
      lightY: s.lightY,
      lightAmount: Math.max(0, s.light.x),
      glow: Math.max(0, s.glow.x),
      glowSpread: Math.max(0.05, s.glowSpread.x),
      cursorDirX: dx / dist,
      cursorDirY: dy / dist,
      cursorAmt: Math.max(0, Math.min(1, s.cursorAmt.x)),
      cohesion,
    });
    parent.classList.toggle("glass-fallback", !ok);
  }, [radius, tint, dark]);

  useEffect(() => {
    const parent = ref.current?.parentElement;
    if (!parent) return;
    const s = st.current;
    draw();
    const ro = new ResizeObserver(draw);
    ro.observe(parent);
    let scrollRaf = 0;
    const onScroll = () => {
      if (scrollRaf) return;
      scrollRaf = requestAnimationFrame(() => { scrollRaf = 0; draw(); });
    };
    window.addEventListener("resize", onScroll);
    document.addEventListener("scroll", onScroll, true);

    const applyTransform = () => {
      if (!swell) return;
      const w = parent.offsetWidth || 1;
      const maxScale = 1 + (2 * MOTION.maxGrowPx) / Math.max(w, 1);
      const base = Math.min(s.scale.x, maxScale);
      // hover 异相：X/Y 增量不同步 → 液滴晃动
      const sx = base * (1 + (s.growX.x - s.growY.x) * MOTION.hoverGrow * 0.5);
      const sy = base * (1 + (s.growY.x - s.growX.x) * MOTION.hoverGrow * 0.5);
      // pull 拉伸：沿拉方向 stretch、横向 sqrt 变薄
      const stretchX = 1 + Math.min(
        MOTION.pull.stretchMax,
        Math.abs(s.pullX.x) * MOTION.pull.stretch / Math.max(w, 1),
      );
      const stretchY = 1 + Math.min(
        MOTION.pull.stretchMax,
        Math.abs(s.pullY.x) * MOTION.pull.stretch / Math.max(parent.offsetHeight || 1, 1),
      );
      parent.style.transform =
        `translate(${s.pullX.x.toFixed(2)}px, ${s.pullY.x.toFixed(2)}px) `
        + `scale(${(sx * stretchX / Math.sqrt(stretchY)).toFixed(4)}, `
        + `${(sy * stretchY / Math.sqrt(stretchX)).toFixed(4)})`;
    };

    const tick = (now: number) => {
      const dt = Math.min(0.05, s.last ? (now - s.last) / 1000 : 1 / 60);
      s.last = now;
      const still = reducedMotion();
      let moving = false;
      if (still) {
        s.press.x = s.growX.x = s.growY.x = s.light.x = s.glow.x = 0;
        s.cursorAmt.x = cursorState.active ? 1 : 0;
        s.scale.x = 1; s.pullX.x = s.pullY.x = 0;
        applyTransform();
        draw();
        s.raf = 0;
        return;
      }
      const hov = s.hovered ? 1 : 0;
      const target = s.pressed ? MOTION.pressScale : s.hovered ? MOTION.hoverScale : 1;
      moving = stepSpring(s.press, s.pressed ? 1 : 0, MOTION.press.omega, MOTION.press.zeta, dt) || moving;
      moving = stepSpring(s.growX, hov, MOTION.hoverX.omega, MOTION.hoverX.zeta, dt) || moving;
      moving = stepSpring(s.growY, hov, MOTION.hoverY.omega, MOTION.hoverY.zeta, dt) || moving;
      moving = stepSpring(s.scale, target, MOTION.press.omega, MOTION.press.zeta, dt) || moving;
      // LIGHT：rise 0.24 bounce 0.2 → omega≈2π/(0.24×1.2)，zeta=0.8；fade 0.42 无回弹
      moving = stepSpring(
        s.light, s.pressed ? 1 : 0,
        s.pressed ? (2 * Math.PI) / (MOTION.light.rise * 1.2) : (2 * Math.PI) / (MOTION.light.fade * 1.2),
        s.pressed ? 1 - MOTION.light.riseBounce : 1, dt,
      ) || moving;
      // GLOW：连按叠加（stack≤3）、hold 停留后 fade、半径 spread 扩散；
      // brief/small 变体用 glowBrief 参数（rise90/fade11/spread10/hold.05）
      const brief = glowVariant !== "normal";
      const glowTarget = s.pressed || now < s.glowHoldUntil
        ? Math.min(MOTION.glow.stack, Math.max(1, s.glowStack)) : 0;
      if (glowTarget === 0 && s.glow.x < 0.02) s.glowStack = 0;
      moving = stepSpring(
        s.glow, glowTarget,
        glowTarget > s.glow.x
          ? (brief ? MOTION.glowBrief.riseSpeed : MOTION.glow.riseSpeed)
          : (brief ? MOTION.glowBrief.fadeSpeed : MOTION.glow.fadeSpeed),
        1, dt,
      ) || moving;
      moving = stepSpring(
        s.glowSpread, glowTarget > 0 ? MOTION.glow.reach : 0.25,
        brief ? MOTION.glowBrief.spreadSpeed : MOTION.glow.spreadSpeed, 1, dt,
      ) || moving;
      // 光标光淡入/离开 0.5s 淡出
      const cursorTarget = cursorState.active
        || now - cursorState.leftAt < 500 ? 1 : 0;
      moving = stepSpring(s.cursorAmt, cursorTarget, 8, 1, dt) || moving;
      if (!s.dragStart) {
        // PULL 松手凝胶回弹：release 0.5 bounce 0.42
        const omega = (2 * Math.PI) / (MOTION.pull.release * 1.2);
        const zeta = 1 - MOTION.pull.releaseBounce;
        moving = stepSpring(s.pullX, 0, omega, zeta, dt) || moving;
        moving = stepSpring(s.pullY, 0, omega, zeta, dt) || moving;
      }
      applyTransform();
      draw();
      s.raf = moving ? requestAnimationFrame(tick) : 0;
      if (!moving) s.last = 0;
    };
    const kick = () => {
      if (!s.raf) { s.last = 0; s.raf = requestAnimationFrame(tick); }
    };
    kickRef.current = kick;

    const pressGlow = () => {
      s.glowStack = Math.min(MOTION.glow.stack, s.glowStack + 1);
      s.glowSpread.x = Math.min(s.glowSpread.x, 0.35);
      const hold = glowVariant === "normal"
        ? MOTION.glow.hold : MOTION.glowBrief.hold;
      s.glowHoldUntil = performance.now() + hold * 1000;
    };
    const down = (e: PointerEvent) => {
      const rect = parent.getBoundingClientRect();
      s.lightX = e.clientX - rect.left;
      s.lightY = e.clientY - rect.top;
      s.pressed = true;
      s.dragStart = { x: e.clientX, y: e.clientY };
      pressGlow();
      kick();
    };
    // 键盘 Space/Enter 按压反馈：中心落点 LIGHT+GLOW；focus 膨胀同 hover
    const keyDown = (e: KeyboardEvent) => {
      if ((e.key === " " || e.key === "Enter") && !e.repeat) {
        const rect = parent.getBoundingClientRect();
        s.lightX = rect.width / 2;
        s.lightY = rect.height / 2;
        s.pressed = true;
        pressGlow();
        kick();
      }
    };
    const keyUp = (e: KeyboardEvent) => {
      if (e.key === " " || e.key === "Enter") { s.pressed = false; kick(); }
    };
    const focusIn = () => { s.hovered = true; kick(); };
    const focusOut = () => { s.hovered = false; kick(); };
    const move = (e: PointerEvent) => {
      const rect = parent.getBoundingClientRect();
      // A4：hover 不做高光跟随（教程明文没有）；rim 倾斜走共享光标光
      void rect;
      if (s.dragStart && swell) {
        const longer = Math.max(parent.offsetWidth, parent.offsetHeight);
        const limit = longer <= MOTION.pull.smallUntil
          ? MOTION.pull.smallReach + MOTION.pull.smallReachPerPx * longer
          : Math.min(MOTION.pull.reachMax, MOTION.pull.reach + MOTION.pull.reachPerPx * longer);
        s.pullX.x = rubberBand(e.clientX - s.dragStart.x, limit, MOTION.pull.resistance);
        s.pullY.x = rubberBand(e.clientY - s.dragStart.y, limit, MOTION.pull.resistance);
        kick();
      }
    };
    const up = () => {
      s.pressed = false;
      s.dragStart = null;
      kick();
    };
    const enter = () => { s.hovered = true; kick(); };
    const leave = () => { s.hovered = false; kick(); };
    parent.addEventListener("pointerdown", down);
    parent.addEventListener("pointermove", move);
    window.addEventListener("pointerup", up);
    parent.addEventListener("pointerenter", enter);
    parent.addEventListener("pointerleave", leave);
    parent.addEventListener("keydown", keyDown);
    parent.addEventListener("keyup", keyUp);
    parent.addEventListener("focusin", focusIn);
    parent.addEventListener("focusout", focusOut);
    const onCursor = () => kick();
    cursorSubs.add(onCursor);
    return () => {
      ro.disconnect();
      window.removeEventListener("resize", onScroll);
      document.removeEventListener("scroll", onScroll, true);
      window.removeEventListener("pointerup", up);
      parent.removeEventListener("pointerdown", down);
      parent.removeEventListener("pointermove", move);
      parent.removeEventListener("pointerenter", enter);
      parent.removeEventListener("pointerleave", leave);
      parent.removeEventListener("keydown", keyDown);
      parent.removeEventListener("keyup", keyUp);
      parent.removeEventListener("focusin", focusIn);
      parent.removeEventListener("focusout", focusOut);
      cursorSubs.delete(onCursor);
      cancelAnimationFrame(s.raf);
      cancelAnimationFrame(scrollRaf);
      if (swell) parent.style.transform = "";
    };
  }, [draw, swell, glowVariant]);

  // 外部 GLOW 触发（透镜落地 brief 闪）
  const boostSeen = useRef(glowBoost);
  useEffect(() => {
    if (glowBoost === boostSeen.current) return;
    boostSeen.current = glowBoost;
    const s = st.current;
    const parent = ref.current?.parentElement;
    if (parent) {
      const rect = parent.getBoundingClientRect();
      s.lightX = rect.width / 2;
      s.lightY = rect.height / 2;
    }
    s.glowStack = Math.min(MOTION.glow.stack, s.glowStack + 1);
    s.glowSpread.x = 0.3;
    s.glowHoldUntil = performance.now() + MOTION.glowBrief.hold * 1000;
    kickRef.current();
  }, [glowBoost]);

  return <canvas ref={ref} className={`glass-canvas ${className ?? ""}`} aria-hidden="true" />;
}

interface GlassButtonProps extends React.ButtonHTMLAttributes<HTMLButtonElement> {
  variant?: "primary" | "secondary" | "tab" | "tool" | "link";
  radius?: number;
}

export function GlassButton({
  variant = "secondary", radius, className, children, ...rest
}: GlassButtonProps) {
  const r = radius ?? (variant === "tab" || variant === "tool" ? 999 : 10);
  const tint = variant === "primary" ? 0.72
    : variant === "tab" && rest["aria-selected"] ? 0.62 : 0.1;
  return (
    <button
      type="button"
      {...rest}
      className={`glass-btn glass-${variant} ${className ?? ""}`}
      style={{ borderRadius: r, ...(rest.style ?? {}) }}
    >
      <GlassSurface radius={r} tint={tint} swell />
      <span className="glass-label">{children}</span>
    </button>
  );
}

export function GlassIconButton({
  label, children, className, ...rest
}: React.ButtonHTMLAttributes<HTMLButtonElement> & { label: string }) {
  return (
    <button
      type="button"
      aria-label={label}
      title={label}
      {...rest}
      className={`glass-btn glass-icon ${className ?? ""}`}
      data-label={label}
      style={{ borderRadius: 999, ...(rest.style ?? {}) }}
    >
      <GlassSurface radius={999} tint={0.1} swell glowVariant="small" />
      <span className="glass-label">{children}</span>
    </button>
  );
}

/**
 * 分段/页签滑动透镜：指示器以 slide 弹簧 ω14/ζ0.75 滑到选中项，
 * 途中按速度拉伸（液态形变），落点 GLOW_BRIEF 闪光。
 */
export function Segmented<T extends string>({
  options, value, onChange, ariaLabel, variant = "seg",
}: {
  options: { value: T; label: string }[];
  value: T;
  onChange: (v: T) => void;
  ariaLabel: string;
  variant?: "seg" | "tabs";
}) {
  const wrapRef = useRef<HTMLDivElement>(null);
  const itemRefs = useRef(new Map<T, HTMLButtonElement>());
  const lens = useRef({
    x: spring(), w: spring(), raf: 0, last: 0, ready: false, wasMoving: false,
  });
  const [glowBoost, setGlowBoost] = useState(0);
  const [, force] = useState(0);

  const place = useCallback((animate: boolean) => {
    const wrap = wrapRef.current;
    const item = itemRefs.current.get(value);
    if (!wrap || !item) return;
    const x = item.offsetLeft;
    const w = item.offsetWidth;
    const L = lens.current;
    if (!animate || !L.ready || reducedMotion()) {
      L.x.x = x; L.w.x = w; L.x.v = 0; L.w.v = 0; L.ready = true;
      force((n) => n + 1);
      return;
    }
    const tick = (now: number) => {
      const dt = Math.min(0.05, L.last ? (now - L.last) / 1000 : 1 / 60);
      L.last = now;
      const a = stepSpring(L.x, x, MOTION.slide.omega, MOTION.slide.zeta, dt);
      const b = stepSpring(L.w, w, MOTION.slide.omega, MOTION.slide.zeta, dt);
      force((n) => n + 1);
      if ((a || b)) L.wasMoving = true;
      else if (L.wasMoving) {
        L.wasMoving = false;
        setGlowBoost((g) => g + 1); // 落地 GLOW_BRIEF
      }
      L.raf = a || b ? requestAnimationFrame(tick) : 0;
      if (!L.raf) L.last = 0;
    };
    cancelAnimationFrame(L.raf);
    L.last = 0;
    L.raf = requestAnimationFrame(tick);
  }, [value]);

  useLayoutEffect(() => { place(true); }, [place]);
  useEffect(() => {
    const onResize = () => place(false);
    window.addEventListener("resize", onResize);
    return () => window.removeEventListener("resize", onResize);
  }, [place]);

  const L = lens.current;
  const stretch = Math.min(0.35, Math.abs(L.x.v) / 900);
  const speed = Math.min(1, Math.abs(L.x.v) / 700);
  const lensTint = 0.6 - speed * 0.38; // 途中胀成 clear 透镜
  return (
    <div ref={wrapRef} className={variant === "seg" ? "glass-seg" : "glass-tabs"}
      role={variant === "tabs" ? "tablist" : "group"} aria-label={ariaLabel}>
      {variant === "seg" && <GlassSurface radius={999} tint={0.06} />}
      {L.ready && (
        <span
          className="glass-lens"
          aria-hidden="true"
          style={{
            transform: `translateX(${L.x.x.toFixed(1)}px) scaleX(${(1 + stretch).toFixed(3)}) scaleY(${(1 + speed * 0.35).toFixed(3)})`,
            width: L.w.x,
          }}
        >
          <GlassSurface radius={999} tint={lensTint} glowVariant="brief"
            glowBoost={glowBoost} />
        </span>
      )}
      {options.map((o) => (
        <button
          key={o.value}
          ref={(el) => {
            if (el) itemRefs.current.set(o.value, el);
            else itemRefs.current.delete(o.value);
          }}
          type="button"
          role={variant === "tabs" ? "tab" : undefined}
          aria-selected={variant === "tabs" ? value === o.value : undefined}
          aria-pressed={variant === "seg" ? value === o.value : undefined}
          className={`glass-seg-item${value === o.value ? " on" : ""}`}
          onClick={() => onChange(o.value)}
        >
          <span className="glass-label">{o.label}</span>
        </button>
      ))}
    </div>
  );
}

/**
 * 开关：拨动 slide 弹簧 ω14/ζ0.75，途中旋钮液态拉伸（scaleX 峰值 1.45），
 * 按压 press 弹簧生长；FLICK 快速拨动（speed 0.11/window 80ms）同路。
 */
export function GlassSwitch({
  checked, onChange, label,
}: {
  checked: boolean;
  onChange: (v: boolean) => void;
  label: string;
}) {
  const knob = useRef({
    x: spring(checked ? 1 : 0), press: spring(), raf: 0, last: 0,
    dragging: false, dragStartX: 0, dragStartVal: 0, moved: false,
    samples: [] as { t: number; x: number }[],
  });
  const [, force] = useState(0);
  const tickRef = useRef<() => void>(() => {});
  useEffect(() => {
    const K = knob.current;
    const tick = (now: number) => {
      const dt = Math.min(0.05, K.last ? (now - K.last) / 1000 : 1 / 60);
      K.last = now;
      if (reducedMotion()) {
        K.x.x = checked ? 1 : 0; K.press.x = 0;
        force((n) => n + 1); K.raf = 0; return;
      }
      const a = K.dragging ? true
        : stepSpring(K.x, checked ? 1 : 0, 15, 0.7, dt);
      const b = stepSpring(K.press, K.dragging ? 1 : 0,
        MOTION.press.omega, MOTION.press.zeta, dt);
      force((n) => n + 1);
      K.raf = a || b ? requestAnimationFrame(tick) : 0;
      if (!K.raf) K.last = 0;
    };
    const kick = () => {
      if (!K.raf) { K.last = 0; K.raf = requestAnimationFrame(tick); }
    };
    tickRef.current = kick;
    kick();
    return () => cancelAnimationFrame(K.raf);
  }, [checked]);
  const K = knob.current;
  // 旋钮整体胀成透镜（均匀 scale，无 scaleX 拉伸——教程 stretchX 恒 1）
  const swell = 1 + K.press.x * 0.28 + Math.min(0.18, Math.abs(K.x.v) * 0.05);
  const tint = 0.08 + Math.max(0, Math.min(1, K.x.x)) * 0.62;
  return (
    <button
      type="button"
      role="switch"
      aria-checked={checked}
      aria-label={label}
      className={`glass-switch${checked ? " on" : ""}`}
      onPointerDown={(e) => {
        K.dragging = true; K.moved = false;
        K.dragStartX = e.clientX; K.dragStartVal = K.x.x;
        K.samples = [{ t: performance.now(), x: e.clientX }];
        (e.currentTarget as HTMLButtonElement).setPointerCapture(e.pointerId);
        tickRef.current();
      }}
      onPointerMove={(e) => {
        if (!K.dragging) return;
        const dx = e.clientX - K.dragStartX;
        if (Math.abs(dx) > 3) K.moved = true;
        K.x.x = Math.max(0, Math.min(1, K.dragStartVal + dx / 20));
        K.samples.push({ t: performance.now(), x: e.clientX });
        K.samples = K.samples.filter(
          (sm) => performance.now() - sm.t <= MOTION.switchFlick.window);
        force((n) => n + 1);
      }}
      onPointerUp={() => {
        if (!K.dragging) return;
        K.dragging = false;
        // FLICK：80ms 窗口内速度 >0.11px/ms 按方向甩动，否则按位置
        const sm = K.samples;
        let flick = 0;
        if (sm.length > 1) {
          const dtMs = Math.max(1, sm[sm.length - 1].t - sm[0].t);
          const vel = (sm[sm.length - 1].x - sm[0].x) / dtMs;
          if (Math.abs(vel) > MOTION.switchFlick.speed) flick = Math.sign(vel);
        }
        const next = flick !== 0 ? flick > 0 : K.x.x > 0.5;
        if (K.moved) {
          if (next !== checked) onChange(next);
          else tickRef.current();
        }
        tickRef.current();
      }}
      onClick={() => { if (!K.moved) onChange(!checked); K.moved = false; }}
    >
      <GlassSurface radius={999} tint={tint} />
      <span
        className="glass-switch-knob"
        style={{
          transform: `translateX(${(K.x.x * 20).toFixed(2)}px) scale(${swell.toFixed(3)})`,
        }}
      />
    </button>
  );
}

/**
 * 滑杆：拖动 press 弹簧（ω16/ζ0.6）旋钮生长为透镜（scale 峰值 1.5），
 * 值跟随 drag 弹簧 ω40/ζ0.999 平滑，填充高光随拖动增强。
 */
export function GlassSlider({
  value, min, max, step = 1, onChange, label, format, width,
}: {
  value: number;
  min: number;
  max: number;
  step?: number;
  onChange: (v: number) => void;
  label: string;
  format?: (v: number) => string;
  width?: number;
}) {
  const [pressed, setPressed] = useState(false);
  // 值弹簧（drag ω40）平滑跟随 + 速度挤压旋钮
  const disp = useRef({ s: spring(value), raf: 0, last: 0 });
  const [, force] = useState(0);
  useEffect(() => {
    const D = disp.current;
    if (reducedMotion()) { D.s.x = value; force((n) => n + 1); return; }
    const tick = (now: number) => {
      const dt = Math.min(0.05, D.last ? (now - D.last) / 1000 : 1 / 60);
      D.last = now;
      const moving = stepSpring(D.s, value, MOTION.drag.omega, MOTION.drag.zeta, dt);
      force((n) => n + 1);
      D.raf = moving ? requestAnimationFrame(tick) : 0;
      if (!D.raf) D.last = 0;
    };
    cancelAnimationFrame(D.raf);
    D.last = 0;
    D.raf = requestAnimationFrame(tick);
    return () => cancelAnimationFrame(D.raf);
  }, [value]);
  const shown = disp.current.s.x;
  const pct = Math.max(0, Math.min(100, ((shown - min) / (max - min)) * 100));
  const squeeze = Math.min(0.3, Math.abs(disp.current.s.v) / Math.max(max - min, 1) * 0.6);
  return (
    <span className="glass-slider-wrap">
      <span className={`glass-slider-track${pressed ? " pressed" : ""}`}
        style={{ ...(width ? { width } : {}),
          "--thumb-squeeze": squeeze.toFixed(3) } as React.CSSProperties}>
        <GlassSurface radius={999} tint={pressed ? 0.35 : 0.15} />
        <span className="glass-slider-fill" style={{ width: `${pct}%` }} />
        <input
          type="range"
          aria-label={label}
          min={min}
          max={max}
          step={step}
          value={value}
          onPointerDown={() => setPressed(true)}
          onPointerUp={() => setPressed(false)}
          onPointerLeave={() => setPressed(false)}
          onChange={(e) => onChange(Number(e.target.value))}
        />
      </span>
      <span className="glass-slider-value">{format ? format(value) : value}</span>
    </span>
  );
}

/** Toast：ARRIVE 弹簧（mass1/k256/c19.2，从 scale 0.8 过冲落位），
 *  离开 LEAVE 0.15s blur10 scale1.03（CSS .glass-toast.leaving）。 */
export function GlassToast({ message }: { message: string }) {
  const [shown, setShown] = useState("");
  const [leaving, setLeaving] = useState(false);
  useEffect(() => {
    if (message) {
      setShown(message);
      setLeaving(false);
    } else if (shown) {
      setLeaving(true);
      const t = window.setTimeout(() => { setShown(""); setLeaving(false); }, 160);
      return () => window.clearTimeout(t);
    }
  }, [message, shown]);
  if (!shown) return null;
  return (
    <div className={`glass-toast${leaving ? " leaving" : ""}`} role="status">
      <GlassSurface radius={999} tint={0.25} />
      <span className="glass-label">{shown}</span>
    </div>
  );
}

/** 逐字 morph 标签（Action Button LETTER：0.25s/字、间隔 0.01s、blur 入场）。 */
export function MorphLabel({ text }: { text: string }) {
  const first = useRef(true);
  useEffect(() => { first.current = false; }, []);
  if (first.current) return <span className="morph-label">{text}</span>;
  return (
    <span className="morph-label" aria-label={text}>
      {Array.from(text).map((ch, i) => (
        <span key={`${text}-${i}`} aria-hidden="true"
          style={{ animationDelay: `${i * MOTION.letter.gap}s` }}>
          {ch}
        </span>
      ))}
    </span>
  );
}

/** Toast 堆叠：最多 3 条，每条 arrive 重播、划走消散、页面内吸涟漪。 */
export interface ToastItem { id: number; message: string; leaving?: boolean }

export function GlassToastStack({
  toasts, onDismiss,
}: {
  toasts: ToastItem[];
  onDismiss: (id: number) => void;
}) {
  if (toasts.length === 0) return null;
  return (
    <div className="glass-toast-stack" role="status" aria-live="polite">
      {toasts.slice(-3).map((t) => (
        <GlassToastOne key={t.id} toast={t} onDismiss={onDismiss} />
      ))}
    </div>
  );
}

function GlassToastOne({
  toast, onDismiss,
}: {
  toast: ToastItem;
  onDismiss: (id: number) => void;
}) {
  const drag = useRef<{ x: number; dx: number } | null>(null);
  const [dx, setDx] = useState(0);
  return (
    <div
      className={`glass-toast${toast.leaving ? " leaving" : ""}`}
      style={dx ? {
        transform: `translateX(${dx}px)`,
        opacity: Math.max(0.25, 1 - Math.abs(dx) / 160),
      } : undefined}
      onPointerDown={(e) => {
        drag.current = { x: e.clientX, dx: 0 };
        (e.currentTarget as HTMLDivElement).setPointerCapture(e.pointerId);
      }}
      onPointerMove={(e) => {
        if (!drag.current) return;
        drag.current.dx = e.clientX - drag.current.x;
        setDx(drag.current.dx);
      }}
      onPointerUp={() => {
        const d = drag.current?.dx ?? 0;
        drag.current = null;
        if (Math.abs(d) > 56) onDismiss(toast.id);
        else setDx(0);
      }}
    >
      <GlassSurface radius={999} tint={0.25} />
      <span className="glass-label">{toast.message}</span>
    </div>
  );
}

/**
 * 玻璃下拉（替代原生 select）：stretch 胀出弹层 + 条目 bud 逐个升起 +
 * 倒放关闭；键盘上下/Enter/Esc；点击外部关闭。
 */
export function GlassSelect({
  label, value, options, onChange, className,
}: {
  label: string;
  value: string;
  options: { value: string; label: string }[];
  onChange: (v: string) => void;
  className?: string;
}) {
  const [open, setOpen] = useState(false);
  const [closing, setClosing] = useState(false);
  const [active, setActive] = useState(0);
  const wrapRef = useRef<HTMLSpanElement>(null);
  const current = options.find((o) => o.value === value) ?? options[0];
  const close = useCallback(() => {
    setClosing(true);
    window.setTimeout(() => { setOpen(false); setClosing(false); }, 150);
  }, []);
  useEffect(() => {
    if (!open) return;
    const onDoc = (e: PointerEvent) => {
      if (!wrapRef.current?.contains(e.target as Node)) close();
    };
    document.addEventListener("pointerdown", onDoc);
    return () => document.removeEventListener("pointerdown", onDoc);
  }, [open, close]);
  const pick = (v: string) => { onChange(v); close(); };
  return (
    <span ref={wrapRef} className={`glass-select-wrap ${className ?? ""}`}>
      <button
        type="button"
        className="glass-select-btn"
        aria-label={label}
        aria-haspopup="listbox"
        aria-expanded={open}
        onClick={() => {
          if (open) close();
          else {
            setActive(Math.max(0, options.findIndex((o) => o.value === value)));
            setOpen(true);
          }
        }}
        onKeyDown={(e) => {
          if (!open && (e.key === "ArrowDown" || e.key === "ArrowUp")) {
            e.preventDefault();
            setActive(Math.max(0, options.findIndex((o) => o.value === value)));
            setOpen(true);
          } else if (open && e.key === "ArrowDown") {
            e.preventDefault();
            setActive((a) => Math.min(options.length - 1, a + 1));
          } else if (open && e.key === "ArrowUp") {
            e.preventDefault();
            setActive((a) => Math.max(0, a - 1));
          } else if (open && e.key === "Enter") {
            e.preventDefault();
            if (options[active]) pick(options[active].value);
          } else if (open && e.key === "Escape") {
            e.preventDefault();
            close();
          }
        }}
      >
        <GlassSurface radius={8} tint={0.08} swell />
        <span className="glass-label glass-select-label">{current?.label ?? ""}</span>
        <svg className={`glass-select-chev${open ? " open" : ""}`}
          viewBox="0 0 24 24" width="13" height="13" fill="none"
          stroke="currentColor" strokeWidth="2.4" aria-hidden="true">
          <path d="m5 9 7 7 7-7" />
        </svg>
      </button>
      {open && (
        <span className={`glass-select-pop${closing ? " closing" : ""}`}
          role="listbox" aria-label={label}>
          <GlassSurface radius={12} tint={0.1} />
          <span className="glass-select-list">
            {options.map((o, i) => (
              <button
                key={o.value || `empty-${i}`}
                type="button"
                role="option"
                aria-selected={o.value === value}
                className={`glass-select-item${o.value === value ? " on" : ""}${i === active ? " active" : ""}`}
                style={{ animationDelay: `${i * 24}ms` }}
                onPointerEnter={() => setActive(i)}
                onClick={() => pick(o.value)}
              >
                <span>{o.label}</span>
                {o.value === value && (
                  <svg viewBox="0 0 24 24" width="14" height="14" fill="none"
                    stroke="currentColor" strokeWidth="2.6" aria-hidden="true">
                    <path className="check-draw" d="m4 12.5 5 5L20 6.5" />
                  </svg>
                )}
              </button>
            ))}
          </span>
        </span>
      )}
    </span>
  );
}

/** 玻璃复选框：玻璃盖 + 填充 + 对勾自绘（stroke-dash）。 */
export function GlassCheckbox({
  checked, onChange, label,
}: {
  checked: boolean;
  onChange: (v: boolean) => void;
  label: string;
}) {
  return (
    <button
      type="button"
      role="checkbox"
      aria-checked={checked}
      aria-label={label}
      className={`glass-checkbox${checked ? " on" : ""}`}
      onClick={() => onChange(!checked)}
    >
      <span className="glass-checkbox-box">
        <GlassSurface radius={6} tint={checked ? 0.75 : 0.08} swell />
        <svg viewBox="0 0 24 24" width="13" height="13" fill="none"
          stroke="#26200F" strokeWidth="3" aria-hidden="true">
          <path className={`check-draw${checked ? " drawn" : ""}`}
            d="m4 12.5 5 5L20 6.5" />
        </svg>
      </span>
      <span>{label}</span>
    </button>
  );
}
