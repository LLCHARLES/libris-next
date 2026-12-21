// 液态玻璃动效参数（逐项出处见 web/docs/motion-inventory.md）。
// 参考 bilalgursen/liquid-glass（MIT）：engine.ts SPRINGS/GLOW/LIGHT/PULL、
// glass-layer.tsx PRESS_SCALE/HOVER_SCALE、controls/glass/physics.ts PRESS、
// glass-search.tsx SEARCH、glass-toast.tsx ARRIVE/LEAVE、glass-dialog.tsx、
// glass-input.tsx INPUT_SHAKE、glass-accordion.tsx 弹簧。
// prefers-reduced-motion 时全部关闭（唯一例外）。

export interface Spring { x: number; v: number }
export const spring = (x = 0): Spring => ({ x, v: 0 });

/** 阻尼弹簧解析步进（omega 速度 rad/s，zeta 阻尼比 <1 回弹）。返回是否仍在动。 */
export function stepSpring(
  s: Spring, target: number, omega: number, zeta: number, dt: number,
): boolean {
  const d = s.x - target;
  if (zeta > 0.9995) {
    const b = s.v + omega * d;
    const e = Math.exp(-omega * dt);
    s.x = target + (d + b * dt) * e;
    s.v = (s.v - omega * b * dt) * e;
  } else {
    const wd = omega * Math.sqrt(1 - zeta * zeta);
    const b = (s.v + zeta * omega * d) / wd;
    const e = Math.exp(-zeta * omega * dt);
    const cos = Math.cos(wd * dt);
    const sin = Math.sin(wd * dt);
    const x = (d * cos + b * sin) * e;
    s.x = target + x;
    s.v = e * wd * (b * cos - d * sin) - zeta * omega * x;
  }
  const settled = Math.abs(s.x - target) < 5e-4 * Math.max(1, Math.abs(target))
    && Math.abs(s.v) < 0.005;
  if (settled) { s.x = target; s.v = 0; }
  return !settled;
}

export const MOTION = {
  // engine.ts SPRINGS
  press: { omega: 16, zeta: 0.6 },
  hoverX: { omega: 17, zeta: 0.42 },
  hoverY: { omega: 12, zeta: 0.34 },
  dropletOut: { omega: 5, zeta: 0.72 },
  dropletIn: { omega: 13, zeta: 0.7 },
  budBody: { omega: 9, zeta: 0.6 },
  budOut: { omega: 10.8, zeta: 0.75 },
  budIn: { omega: 31.46, zeta: 1 },
  slide: { omega: 14, zeta: 0.75 },
  drag: { omega: 40, zeta: 0.999 },
  // glass-layer.tsx
  pressScale: 1.08,
  hoverScale: 1.04,
  hoverGrow: 0.08,
  maxGrowPx: 6,
  pulse: 0.16,
  pulseKick: { x: 24, y: 20 },
  // engine.ts LIGHT（按压点光）
  light: { strength: 0.3, strengthDark: 0.16, size: 0.9, sizeMin: 36, sizeMax: 180, rise: 0.24, riseBounce: 0.2, fade: 0.42 },
  // engine.ts GLOW（按压闪光）
  glow: { amount: 3.55, stack: 3, reach: 1.65, spread: 3, hold: 0.2, riseSpeed: 60, fadeSpeed: 5.5, spreadSpeed: 5 },
  glowBrief: { hold: 0.05, riseSpeed: 90, fadeSpeed: 11, spreadSpeed: 10 },
  // engine.ts PULL（按住拖拽跟随+拉伸）
  pull: {
    smallUntil: 72, smallReach: 4, smallReachPerPx: 0.15,
    reach: 3, reachPerPx: 0.04, reachMax: 10, resistance: 0.55,
    follow: 0.18, followPerPx: 5e-4, release: 0.5, releaseBounce: 0.42,
    stretch: 0.5, smallStretchMax: 0.2, stretchMax: 0.12,
  },
  // engine.ts COHESION（相邻玻璃熔合桥）
  cohesion: { reach: 1.2, reachMin: 2, reachMax: 6, light: 0.07 },
  // glass-search.tsx SEARCH / SEARCH_QUICK
  searchOpening: { mass: 7, stiffness: 586, damping: 132 },
  searchClosing: { mass: 4, stiffness: 307, damping: 132 },
  searchQuickOpening: { mass: 1, stiffness: 545, damping: 47 },
  searchQuickClosing: { mass: 1, stiffness: 841, damping: 58 },
  // glass-toast.tsx ARRIVE / LEAVE
  toastArrive: { wait: 0.5, from: 0.8, mass: 1, stiffness: 256, damping: 19.2 },
  toastLeave: { time: 0.15, blur: 10, scale: 1.03 },
  // glass-input.tsx
  inputShake: { x: [0, -2, 2, -2, 2, 0], ms: 200, ease: "cubic-bezier(.42,0,1,1)" },
  // glass-accordion.tsx
  accordion: { stiffness: 300, damping: 20 },
  accordionQuick: { stiffness: 545, bounce: 35, flat: 47 },
  // glass-action-button.tsx LETTER
  letter: { duration: 0.25, gap: 0.01 },
  // controls/Switch.tsx FLICK
  switchFlick: { speed: 0.11, window: 80 },
} as const;

/** mass/stiffness/damping → omega/zeta */
export function springFromMass(mass: number, stiffness: number, damping: number) {
  return {
    omega: Math.sqrt(stiffness / mass),
    zeta: damping / (2 * Math.sqrt(stiffness * mass)),
  };
}

export function reducedMotion(): boolean {
  return typeof window !== "undefined"
    && window.matchMedia("(prefers-reduced-motion: reduce)").matches;
}

/** 橡皮筋：短拉近 1:1，长拉趋近 limit（engine.ts rubberBand）。 */
export function rubberBand(pull: number, limit: number, resistance = 0.55): number {
  const sign = Math.sign(pull);
  const d = Math.abs(pull);
  return sign * (1 - 1 / ((d * resistance) / limit + 1)) * limit;
}
