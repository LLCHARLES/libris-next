// JS↔C# 桥协议（Libris Next）。
// 宿主（WebView2）存在时走 window.chrome.webview.postMessage，
// 消息形状 {id,type,payload}，回复 {id,ok,result,error}。
// 无宿主（浏览器直开）时由 demo.ts 的示例数据层返回同形状数据，
// UI 代码路径完全一致，只在状态栏标注「浏览器预览（示例数据）」。

export type HostType =
  | "ping"
  | "search"
  | "detail"
  | "preview"
  | "place"
  | "download"
  | "settings.get"
  | "settings.set"
  | "history.get"
  | "history.clear"
  | "openExternal"
  | "log"
  | "library.open"
  | "library.delete"
  | "library.repair"
  | "library.detect"
  | "library.adopt"
  | "local.scan"
  | "dialog.folder"
  | "diagnostics.export"
  | "update.check";

export interface HostReply<T = unknown> {
  id: number;
  ok: boolean;
  result?: T;
  error?: string;
}

export type SourceTab = "online" | "local" | "downloaded";

export interface SearchFilters {
  source: SourceTab;
  kind?: "all" | "symbol" | "footprint";
  catalogId?: number;
  brandId?: number;
  category: string; // "" = 全部分类
  package: string;
  brand: string;
  inStock: boolean;
  sort: "relevance" | "stock" | "price" | "model";
}

export interface SearchRequest {
  query: string;
  page: number;
  pageSize: number;
  filters: SearchFilters;
}

export interface PartSummary {
  code: string; // 立创编号 Cxxxx
  model: string;
  brand: string;
  package: string;
  category: string;
  description: string;
  stock: number | null;
  price: number | null;
  /** 器件状态：已下载 / 本地库 / 未下载 / 需更新 */
  status: string;
  designator: string;
}

export interface FacetItem { id: number; label: string; count: number }
export interface SearchResult {
  items: PartSummary[];
  total: number;
  page: number;
  pageSize: number;
  warning: string;
  offlineFallback: boolean;
  facets: { categories: FacetItem[]; packages: FacetItem[]; brands: FacetItem[] };
}

export interface ParamRow {
  group: string;
  name: string;
  value: string | null; // null → UI 显示「—」
}

export interface StockRow {
  name: string;
  value: string | null;
}

export interface AltPart {
  code: string;
  model: string;
  brand: string;
  package: string;
  note: string;
  stock: number | null;
  price: number | null;
}

export interface PartDetail extends PartSummary {
  feature: string;
  tags: string[];
  imageCount: number;
  datasheetUrl: string;
  shopUrl: string;
  params: ParamRow[];
  stockRows: StockRow[];
  alternates: AltPart[]; // 空数组 → 不显示替代料页签
  images: string[]; // 真图 URL（契约 Images/ImageUrl），空则占位图
  resources: { key: string; name: string; state: string; localLabel: string }[];
  downloadedRecords: { code: string; name: string; kindLabel: string; filePath: string }[];
}

/** 预览几何（单位 mm，Y 向上），与现版 PreviewPane DTO 同口径。 */
export interface PinGeom {
  number: string;
  name: string;
  x: number;
  y: number;
  length: number;
  angle: number; // 度，0=向右
  hidden?: boolean;
  endX?: number;
  endY?: number;
  visible?: boolean;
  nameVisible?: boolean;
  numberVisible?: boolean;
  inverted?: boolean;
  clock?: boolean;
}
export interface RectGeom {
  x: number;
  y: number;
  w: number;
  h: number;
  fill?: string;
  stroke?: string;
  filled?: boolean;
  /** graphic=图形（蓝）/ body=主体（主体色）；分类只管颜色 */
  kind?: "graphic" | "body";
}
export interface CircleGeom {
  x: number;
  y: number;
  r: number;
  fill?: string;
  stroke?: string;
  filled?: boolean;
  kind?: "graphic" | "body";
}
export interface LineGeom {
  points: [number, number][];
  stroke?: string;
  kind?: "graphic" | "body";
}
export interface TextGeom {
  x: number;
  y: number;
  text: string;
  size?: number;
  hidden?: boolean;
  kind?: "graphic" | "body";
}
export interface EllipseGeom {
  x: number; y: number; rx: number; ry: number; kind?: "graphic" | "body";
  filled?: boolean;
}
export interface SymbolUnit {
  prefix?: string;
  pins: PinGeom[];
  rectangles: RectGeom[];
  circles: CircleGeom[];
  ellipses: EllipseGeom[];
  lines: LineGeom[];
  texts: TextGeom[];
}
export interface PadGeom {
  number: string;
  x: number;
  y: number;
  w: number;
  h: number;
  shape: "RECT" | "OVAL" | "ROUND";
  rotation?: number;
  layer?: number;
  hole?: number;
  holeLength?: number;
  slotAngle?: number;
  plated?: boolean;
  points?: [number, number][] | null;
}
export interface HoleGeom { x: number; y: number; diameter: number; length?: number; angle?: number }
export interface RegionGeom { points: [number, number][]; layer?: number }
export interface Model3dGeom {
  name: string;
  vertices: [number, number, number][];
  faces: number[][];
  materials: number[][];
  size: [number, number, number];
  sourceFaceCount: number;
  truncated: boolean;
}
export interface PreviewData {
  code: string;
  model: string;
  package: string;
  designator: string;
  symbol: { units: SymbolUnit[] };
  footprint: {
    pads: PadGeom[];
    lines: LineGeom[];
    tracks: (LineGeom & { width?: number; layer?: number })[];
    circles: CircleGeom[];
    rectangles: RectGeom[];
    holes: HoleGeom[];
    regions: RegionGeom[];
    texts: TextGeom[];
    body: { w: number; h: number; height: number };
  };
  has3d: boolean;
  model3d: Model3dGeom | null;
}

export interface SymbolAppearance {
  preset: "modern" | "classic" | "custom";
  showModel: boolean;
  fillBody: boolean;
  roundedBody: boolean;
  hideSamePinName: boolean;
  colors: Record<string, string>;
  font: string;
  designatorSize: number;
  pinNameSize: number;
  pinNumberSize: number;
  lineWidth: number;
  cornerRadiusMil: number;
}

export interface Settings {
  theme: "light" | "dark";
  preset: string;
  background: string; // "" = 跟随预设
  accent: string;
  onlineFetch: boolean;
  autoAdopt: boolean;
  saveDir: string;
  localDir: string;
  localDirs: string[];
  autoUpdate: boolean;
  betaUpdate: boolean;
  download3dByDefault: boolean;
  usageNoticeVersion: number;
  layout: {
    detailWidth: number;
    previewHeight: number;
    previewCollapsed: boolean;
    detailHeaderHeight: number;
    detailImageWidth: number;
    previewSplitWidth: number;
  };
  appearance: SymbolAppearance;
}

export const DEFAULT_SETTINGS: Settings = {
  theme: "light",
  preset: "light-grey",
  background: "",
  accent: "",
  onlineFetch: true,
  autoAdopt: true,
  saveDir: "",
  localDir: "",
  localDirs: [],
  autoUpdate: true,
  betaUpdate: false,
  download3dByDefault: true,
  usageNoticeVersion: 1,
  layout: {
    detailWidth: 54, previewHeight: 23, previewCollapsed: false,
    detailHeaderHeight: 50, detailImageWidth: 34, previewSplitWidth: 50,
  },
  appearance: {
    preset: "modern",
    showModel: true,
    fillBody: true,
    roundedBody: true,
    hideSamePinName: false,
    colors: {
      bodyFill: "#FFF7E0",
      bodyStroke: "#8A6D35",
      graphicFill: "#2E5FA3",
      graphicStroke: "#2E5FA3",
      pin: "#8A1F1F",
      pinNumber: "#555550",
      text: "#26261F",
      polarity: "#8A1F1F",
    },
    font: "Microsoft YaHei UI",
    designatorSize: 10,
    pinNameSize: 9,
    pinNumberSize: 8,
    lineWidth: 1,
    cornerRadiusMil: 20,
  },
};

declare global {
  interface Window {
    chrome?: {
      webview?: {
        postMessage: (m: unknown) => void;
        addEventListener: (t: string, f: (e: MessageEvent) => void) => void;
      };
    };
  }
}

let seq = 0;
const pending = new Map<number, (r: HostReply) => void>();
let hostChecked: boolean | null = null;

if (typeof window !== "undefined") {
  window.chrome?.webview?.addEventListener("message", (e: MessageEvent) => {
    const r = e.data as HostReply;
    if (r && typeof r.id === "number") {
      pending.get(r.id)?.(r);
      pending.delete(r.id);
    }
  });
}

export function hasHost(): boolean {
  return typeof window !== "undefined" && !!window.chrome?.webview;
}

/** 统一入口：有宿主走桥，无宿主走 demo 数据层（同形状）。 */
export async function callHost<T = unknown>(
  type: HostType,
  payload?: unknown,
): Promise<HostReply<T>> {
  const id = ++seq;
  if (hasHost()) {
    hostChecked = true;
    const { mapHostResult, mapSettingsSet } = await import("./hostmap");
    const wirePayload = type === "settings.set"
      ? mapSettingsSet((payload as { settings: Settings }).settings)
      : payload;
    return new Promise<HostReply<T>>((resolve) => {
      const timer = window.setTimeout(() => {
        pending.delete(id);
        resolve({ id, ok: false, error: "宿主响应超时" });
      }, 30000);
      pending.set(id, (r) => {
        window.clearTimeout(timer);
        // 宿主 result 为 PascalCase，映射为内部 camel 形状
        resolve({
          ...r,
          result: r.ok ? mapHostResult(type, r.result) : r.result,
        } as HostReply<T>);
      });
      window.chrome!.webview!.postMessage({ id, type, payload: wirePayload });
    });
  }
  hostChecked = false;
  const { demoCall } = await import("./demo");
  const { mapHostResult, mapSettingsSet } = await import("./hostmap");
  try {
    // demo 返回宿主形状 DTO，走同一适配层（与真宿主同路）
    const wirePayload = type === "settings.set"
      ? mapSettingsSet((payload as { settings: Settings }).settings)
      : payload;
    const raw = await demoCall(type, wirePayload);
    return { id, ok: true, result: mapHostResult(type, raw) as T };
  } catch (err) {
    return { id, ok: false, error: err instanceof Error ? err.message : String(err) };
  }
}

export function isDemoMode(): boolean {
  return hostChecked === false || !hasHost();
}
