// 预览渲染核心：移植现版 plugin/ui/preview.js 纯逻辑
// （布局/交叉探测抄 LCSC Workbench ufuksimsek/lcsc-workbench，MIT）。
// 保留口径：符号层序 填充先画 → 引脚居中 → 线与主体边框最后；
// 分类只管颜色（passive 前缀无主体框、图形走蓝，其余最大矩形为主体）；
// 引脚交叉探测 pinTokens/pinsMatch；OVAL 焊盘胶囊形 r=min(w,h)/2；
// 3D 抽稀上限 60000 面（顶点聚类）。
import type {
  PadGeom, PreviewData, SymbolAppearance, SymbolUnit,
} from "../bridge";

export function pinTokens(value: string): string[] {
  return String(value || "").toUpperCase().split(/[,/\s]+/).filter(Boolean);
}

export function pinsMatch(a: string, b: string): boolean {
  const sa = String(a || "").trim().toUpperCase();
  const sb = String(b || "").trim().toUpperCase();
  if (!sa || !sb) return false;
  if (sa === sb) return true;
  const ta = pinTokens(sa);
  const tb = pinTokens(sb);
  return ta.some((x) => tb.indexOf(x) >= 0);
}

export interface PinIndex {
  byToken: Map<string, { pins: string[]; pads: string[] }>;
}

export function buildPinIndex(data: PreviewData): PinIndex {
  const byToken = new Map<string, { pins: string[]; pads: string[] }>();
  const entry = (t: string) => {
    let e = byToken.get(t);
    if (!e) { e = { pins: [], pads: [] }; byToken.set(t, e); }
    return e;
  };
  data.symbol.units.forEach((unit) =>
    unit.pins.forEach((pin) =>
      pinTokens(pin.number).forEach((t) => entry(t).pins.push(pin.number))));
  data.footprint.pads.forEach((pad) =>
    pinTokens(pad.number).forEach((t) => entry(t).pads.push(pad.number)));
  return { byToken };
}

export function probePin(index: PinIndex, number: string): { pins: string[]; pads: string[] } {
  const pins = new Set<string>();
  const pads = new Set<string>();
  pinTokens(number).forEach((t) => {
    const e = index.byToken.get(t);
    if (e) {
      e.pins.forEach((x) => pins.add(x));
      e.pads.forEach((x) => pads.add(x));
    }
  });
  return { pins: [...pins], pads: [...pads] };
}

const PASSIVE_PREFIXES = ["LED", "D", "ZD", "Q", "R", "C", "L", "F"];
export function isPassivePrefix(designator: string): boolean {
  const prefix = (designator.match(/^[A-Za-z]+/)?.[0] ?? "").toUpperCase();
  return PASSIVE_PREFIXES.includes(prefix);
}

export interface Bounds { minX: number; minY: number; maxX: number; maxY: number }
const emptyBounds = (): Bounds => ({ minX: Infinity, minY: Infinity, maxX: -Infinity, maxY: -Infinity });
function grow(b: Bounds, x: number, y: number) {
  b.minX = Math.min(b.minX, x); b.maxX = Math.max(b.maxX, x);
  b.minY = Math.min(b.minY, y); b.maxY = Math.max(b.maxY, y);
}

export function symbolBounds(unit: SymbolUnit): Bounds {
  const b = emptyBounds();
  unit.pins.forEach((pin) => {
    grow(b, pin.x, pin.y);
    const rad = (pin.angle * Math.PI) / 180;
    const ex = pin.endX ?? pin.x + Math.cos(rad) * pin.length;
    const ey = pin.endY ?? pin.y + Math.sin(rad) * pin.length;
    grow(b, ex, ey);
    // 引脚编号在外端外侧，预留文字宽度避免贴边裁切
    grow(b, pin.x - Math.cos(rad) * 1.2, pin.y - Math.sin(rad) * 1.2);
  });
  unit.rectangles.forEach((r) => { grow(b, r.x, r.y); grow(b, r.x + r.w, r.y + r.h); });
  unit.circles.forEach((c) => { grow(b, c.x - c.r, c.y - c.r); grow(b, c.x + c.r, c.y + c.r); });
  unit.lines.forEach((l) => l.points.forEach(([x, y]) => grow(b, x, y)));
  unit.texts.forEach((t) => {
    if (t.hidden) return;
    const sz = t.size ?? 2.6;
    grow(b, t.x, t.y + sz * 0.75);
    grow(b, t.x, t.y - sz * 0.35);
  });
  if (!Number.isFinite(b.minX)) return { minX: -10, minY: -10, maxX: 10, maxY: 10 };
  return b;
}

export function footprintBounds(data: PreviewData): Bounds {
  const b = emptyBounds();
  data.footprint.pads.forEach((pad) => {
    grow(b, pad.x - pad.w / 2, pad.y - pad.h / 2);
    grow(b, pad.x + pad.w / 2, pad.y + pad.h / 2);
  });
  data.footprint.lines.forEach((l) => l.points.forEach(([x, y]) => grow(b, x, y)));
  data.footprint.tracks.forEach((l) => l.points.forEach(([x, y]) => grow(b, x, y)));
  data.footprint.rectangles.forEach((r) => { grow(b, r.x, r.y); grow(b, r.x + r.w, r.y + r.h); });
  data.footprint.texts.forEach((t) => grow(b, t.x, t.y + (t.size ?? 1) * 0.6));
  data.footprint.circles.forEach((c) => { grow(b, c.x - c.r, c.y - c.r); grow(b, c.x + c.r, c.y + c.r); });
  if (!Number.isFinite(b.minX)) return { minX: -5, minY: -5, maxX: 5, maxY: 5 };
  return b;
}

export interface View { cx: number; cy: number; scale: number } // scale: px per mm

export function fitView(bounds: Bounds, w: number, h: number, padPx?: number): View {
  // 留边随框高自适应：矮框不被固定边距吃掉，常规框仍留足边
  padPx = padPx ?? Math.max(8, Math.min(28, Math.min(w, h) * 0.09));
  const bw = Math.max(bounds.maxX - bounds.minX, 0.1);
  const bh = Math.max(bounds.maxY - bounds.minY, 0.1);
  const scale = Math.min((w - padPx * 2) / bw, (h - padPx * 2) / bh);
  return {
    cx: (bounds.minX + bounds.maxX) / 2,
    cy: (bounds.minY + bounds.maxY) / 2,
    scale: Math.max(scale, 0.1),
  };
}

export function viewBoxFor(view: View, w: number, h: number): string {
  const vw = w / view.scale;
  const vh = h / view.scale;
  // SVG Y 向下：世界 Y 向上取反
  return `${view.cx - vw / 2} ${-(view.cy + vh / 2)} ${vw} ${vh}`;
}

export function zoomViewAt(
  view: View, w: number, h: number, px: number, py: number, factor: number,
): View {
  const scale = Math.min(Math.max(view.scale * factor, 0.2), 400);
  const wx = view.cx + (px - w / 2) / view.scale;
  const wy = view.cy - (py - h / 2) / view.scale;
  return {
    scale,
    cx: wx - (px - w / 2) / scale,
    cy: wy + (py - h / 2) / scale,
  };
}

/** OVAL 是胶囊形（stadium）：圆角矩形 r=min(w,h)/2（现版口径）。 */
export function padRadius(pad: PadGeom): number {
  if (pad.shape === "OVAL") return Math.min(pad.w, pad.h) / 2;
  if (pad.shape === "ROUND") return Math.min(pad.w, pad.h) / 2;
  return Math.min(pad.w, pad.h) * 0.12;
}

export interface Palette {
  bodyFill: string;
  bodyStroke: string;
  graphicFill: string;
  graphicStroke: string;
  pin: string;
  pinNumber: string;
  text: string;
}

export function symbolPalette(appearance: SymbolAppearance): Palette {
  const c = appearance.colors;
  if (appearance.preset === "classic") {
    return {
      bodyFill: "#FFFFCC", bodyStroke: "#000080", graphicFill: "#000080",
      graphicStroke: "#000080", pin: "#FF0000", pinNumber: "#000080", text: "#000080",
    };
  }
  return {
    bodyFill: c.bodyFill, bodyStroke: c.bodyStroke,
    graphicFill: c.graphicFill, graphicStroke: c.graphicStroke,
    pin: c.pin, pinNumber: c.pinNumber, text: c.text,
  };
}

/**
 * 符号 SVG 元素序列（React 渲染用结构化描述）。
 * 层序：所有填充先画 → 引脚（居中）→ 线/无填充轮廓与主体边框最后 → 文字。
 */
export type SvgNode =
  | { kind: "rect"; x: number; y: number; w: number; h: number; fill: string; stroke: string; sw: number; rx: number }
  | { kind: "circle"; cx: number; cy: number; r: number; fill: string; stroke: string; sw: number }
  | { kind: "polyline"; points: string; stroke: string; sw: number; fill: string }
  | { kind: "ellipse"; cx: number; cy: number; rx: number; ry: number; fill: string; stroke: string; sw: number }
  | { kind: "pin"; number: string; name: string; x1: number; y1: number; x2: number; y2: number; highlighted: boolean; inverted: boolean; clock: boolean; angle: number }
  | { kind: "pintext"; number: string; name: string; nameX: number; nameY: number; numX: number; numY: number; anchor: "start" | "end" }
  | { kind: "text"; x: number; y: number; text: string; size: number; fill: string; anchor: "middle" | "start" | "end" };

export function buildSymbolNodes(
  unit: SymbolUnit,
  designator: string,
  appearance: SymbolAppearance,
  highlightPins: Set<string>,
): SvgNode[] {
  const pal = symbolPalette(appearance);
  const passive = isPassivePrefix(unit.prefix ?? designator);
  const lw = 0.28 * appearance.lineWidth;
  const nodes: SvgNode[] = [];
  // 主体 = 面积最大矩形（无源前缀无主体框）
  let bodyIdx = -1;
  let bodyArea = -1;
  if (!passive) {
    unit.rectangles.forEach((r, i) => {
      const a = r.w * r.h;
      if (a > bodyArea) { bodyArea = a; bodyIdx = i; }
    });
  }
  const rx = appearance.roundedBody ? appearance.cornerRadiusMil * 0.0254 : 0;

  // 1) 所有填充先画
  unit.rectangles.forEach((r, i) => {
    const isBody = i === bodyIdx;
    const fill = isBody
      ? (appearance.fillBody ? pal.bodyFill : "none")
      : r.filled ? (r.kind === "graphic" ? pal.graphicFill : pal.bodyFill) : "none";
    nodes.push({
      kind: "rect", x: r.x, y: -(r.y + r.h), w: r.w, h: r.h,
      fill, stroke: "none", sw: 0, rx: isBody ? rx : 0,
    });
  });
  unit.circles.forEach((c) => {
    nodes.push({
      kind: "circle", cx: c.x, cy: -c.y, r: c.r,
      fill: c.filled ? (c.kind === "graphic" ? pal.graphicFill : pal.bodyFill) : "none",
      stroke: "none", sw: 0,
    });
  });
  (unit.ellipses ?? []).forEach((e) => {
    nodes.push({
      kind: "ellipse", cx: e.x, cy: -e.y, rx: e.rx, ry: e.ry,
      fill: e.filled ? (e.kind === "graphic" ? pal.graphicFill : pal.bodyFill) : "none",
      stroke: "none", sw: 0,
    });
  });

  // 2) 内部线条（现版 local.54 层序）
  unit.lines.forEach((l) => {
    nodes.push({
      kind: "polyline",
      points: l.points.map(([x, y]) => `${x},${-y}`).join(" "),
      stroke: l.kind === "graphic" ? pal.graphicStroke : pal.bodyStroke,
      sw: lw, fill: "none",
    });
  });

  // 3) 引脚线居中
  const pinTexts: SvgNode[] = [];
  unit.pins.forEach((pin) => {
    if (pin.visible === false || pin.hidden) return;
    const rad = (pin.angle * Math.PI) / 180;
    const x2 = pin.x + Math.cos(rad) * pin.length;
    const y2 = pin.y + Math.sin(rad) * pin.length;
    const left = Math.cos(rad) < 0;
    nodes.push({
      kind: "pin", number: pin.number, name: pin.name,
      x1: pin.x, y1: -pin.y, x2, y2: -y2,
      highlighted: highlightPins.has(pin.number),
      inverted: pin.inverted === true,
      clock: pin.clock === true,
      angle: pin.angle,
    });
    pinTexts.push({
      kind: "pintext",
      number: pin.numberVisible === false ? "" : pin.number,
      name: pin.nameVisible === false ? "" : pin.name,
      nameX: x2 + (left ? -0.8 : 0.8), nameY: -y2,
      numX: pin.x + (left ? 0.5 : -0.5), numY: -pin.y - 0.85,
      anchor: left ? "end" : "start",
    });
  });

  // 4) 主体边框描边（压引脚线）
  unit.rectangles.forEach((r, i) => {
    const isBody = i === bodyIdx;
    nodes.push({
      kind: "rect", x: r.x, y: -(r.y + r.h), w: r.w, h: r.h,
      fill: "none",
      stroke: isBody || r.kind !== "graphic" ? pal.bodyStroke : pal.graphicStroke,
      sw: lw, rx: isBody ? rx : 0,
    });
  });
  unit.circles.forEach((c) => {
    nodes.push({
      kind: "circle", cx: c.x, cy: -c.y, r: c.r, fill: "none",
      stroke: c.kind === "graphic" ? pal.graphicStroke : pal.bodyStroke, sw: lw,
    });
  });
  (unit.ellipses ?? []).forEach((e) => {
    nodes.push({
      kind: "ellipse", cx: e.x, cy: -e.y, rx: e.rx, ry: e.ry, fill: "none",
      stroke: e.kind === "graphic" ? pal.graphicStroke : pal.bodyStroke, sw: lw,
    });
  });

  // 5) 引脚文字
  nodes.push(...pinTexts);

  // 6) 标注文字（型号显隐由 appearance.showModel 管，调用方过滤）
  unit.texts.forEach((t) => {
    if (t.hidden) return;
    nodes.push({
      kind: "text", x: t.x, y: -t.y, text: t.text,
      size: t.size ?? 2.6, fill: pal.text, anchor: "middle",
    });
  });
  return nodes;
}

/** 3D 抽稀：面数上限 60000，超限顶点聚类（现版口径）。 */
export const MAX_FACES_3D = 60000;

export function decimateFaces(
  positions: Float32Array,
  maxFaces = MAX_FACES_3D,
): { positions: Float32Array; facesBefore: number; facesAfter: number } {
  const facesBefore = Math.floor(positions.length / 9);
  if (facesBefore <= maxFaces) {
    return { positions, facesBefore, facesAfter: facesBefore };
  }
  // 顶点聚类：按网格量化合并顶点，退化面剔除，逐级加大格子直到达标
  let cell = 0.01;
  for (let attempt = 0; attempt < 24; attempt++) {
    const map = new Map<string, [number, number, number]>();
    const keyOf = (x: number, y: number, z: number) =>
      `${Math.round(x / cell)},${Math.round(y / cell)},${Math.round(z / cell)}`;
    const out: number[] = [];
    for (let f = 0; f < facesBefore; f++) {
      const verts: [number, number, number][] = [];
      const keys: string[] = [];
      for (let v = 0; v < 3; v++) {
        const o = f * 9 + v * 3;
        const x = positions[o], y = positions[o + 1], z = positions[o + 2];
        const k = keyOf(x, y, z);
        keys.push(k);
        let rep = map.get(k);
        if (!rep) { rep = [x, y, z]; map.set(k, rep); }
        verts.push(rep);
      }
      if (keys[0] === keys[1] || keys[1] === keys[2] || keys[0] === keys[2]) continue;
      verts.forEach(([x, y, z]) => out.push(x, y, z));
    }
    const facesAfter = out.length / 9;
    if (facesAfter <= maxFaces) {
      return { positions: new Float32Array(out), facesBefore, facesAfter };
    }
    cell *= 1.6;
  }
  // 兜底：均匀抽面
  const step = Math.ceil(facesBefore / maxFaces);
  const out: number[] = [];
  for (let f = 0; f < facesBefore; f += step) {
    for (let i = 0; i < 9; i++) out.push(positions[f * 9 + i]);
  }
  return { positions: new Float32Array(out), facesBefore, facesAfter: out.length / 9 };
}
