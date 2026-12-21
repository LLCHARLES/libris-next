// 宿主桥映射层：host/BRIDGE.md 的 result 为 PascalCase（现版 DTO），
// 前端内部模型为 camelCase。此文件把宿主 result 映射为内部形状，
// settings.set 时把内部设置合并回宿主全量对象（必须传全量，先 get 再改）。
import type {
  PartDetail, PartSummary, PreviewData, SearchResult, Settings,
} from "./bridge";
import { DEFAULT_SETTINGS } from "./bridge";

type Obj = Record<string, unknown>;
const o = (v: unknown): Obj => (v && typeof v === "object" ? (v as Obj) : {});
const arr = (v: unknown): Obj[] => (Array.isArray(v) ? (v as Obj[]) : []);
const str = (v: unknown, fallback = ""): string =>
  v == null ? fallback : String(v);
const num = (v: unknown, fallback = 0): number => {
  const n = Number(v);
  return Number.isFinite(n) ? n : fallback;
};
const parseNum = (v: unknown): number | null => {
  if (v == null || v === "") return null;
  const n = parseFloat(String(v).replace(/[^0-9.\-]/g, ""));
  return Number.isFinite(n) ? n : null;
};

function mapCandidate(c: Obj): PartSummary {
  return {
    code: str(c.Code),
    model: str(c.Model ?? c.Name ?? c.DisplayName),
    brand: str(c.Manufacturer),
    package: str(c.Package ?? c.PackageName ?? c.DisplayRelatedName),
    category: str(c.Catalog),
    description: str(c.Description),
    stock: parseNum(c.Stock),
    price: parseNum(c.Price),
    status: str(c.StatusLabel, "未下载"),
    designator: str(c.EffectiveDesignator ?? c.Designator, "U?"),
  };
}

export function mapSearch(r: Obj): SearchResult {
  const facets = o(r.Facets);
  const items = (v: unknown) => arr(v).map((x) => ({
    id: num(x.Id), label: str(x.Label ?? x.Value), count: num(x.Count),
  })).filter((x) => x.label);
  return {
    items: arr(r.Items).map(mapCandidate),
    total: num(r.Total),
    page: num(r.Page, 1),
    pageSize: num(r.PageSize, 20),
    warning: str(r.Warning),
    offlineFallback: r.OfflineFallback === true,
    facets: {
      categories: items(facets.Catalogs),
      packages: items(facets.Packages),
      brands: items(facets.Brands),
    },
  };
}

export function mapDetail(r: Obj): PartDetail {
  const base = mapCandidate(r);
  const images = Array.isArray(r.Images) ? r.Images : [];
  const tiers = arr(r.PriceTiers);
  return {
    ...base,
    feature: str(r.Highlight ?? r.ParamDescription ?? r.Description),
    tags: [str(r.PartClass), str(r.Catalog)].filter(Boolean),
    images: images.length ? images.map((x) => str(x)) : r.ImageUrl ? [str(r.ImageUrl)] : [],
    resources: arr(r.Resources).map((x) => ({
      key: str(x.Key), name: str(x.Name), state: str(x.State),
      localLabel: str(x.LocalLabel),
    })),
    downloadedRecords: arr(r.DownloadedRecords).map((x) => ({
      code: str(x.Code), name: str(x.Name), kindLabel: str(x.KindLabel),
      filePath: str(x.FilePath),
    })),
    imageCount: Math.max(1, images.length || (r.ImageUrl ? 1 : 1)),
    datasheetUrl: str(r.DatasheetUrl),
    shopUrl: str(r.ShopUrl),
    params: arr(r.Specs).map((s) => {
      const key = str(s.Key);
      const sep = key.indexOf(" · ");
      return {
        group: sep > 0 ? key.slice(0, sep) : "参数规格",
        name: sep > 0 ? key.slice(sep + 3) : key,
        value: s.Value == null || s.Value === "" ? null : str(s.Value),
      };
    }),
    stockRows: [
      {
        name: "在线商城库存",
        value: r.Stock ? `${str(r.Stock)}${r.StockUnit ? ` ${str(r.StockUnit)}` : ""}` : null,
      },
      { name: "当前单价", value: r.Price ? `¥${str(r.Price)}` : null },
      ...tiers.map((t) => ({ name: `阶梯价 ≥${str(t.Key)}`, value: `¥${str(t.Value)}` })),
      {
        name: "包装",
        value: num(r.PackageNumber) > 0
          ? `${num(r.PackageNumber)} ${str(r.PackageUnit)}`.trim() : null,
      },
      { name: "起订量", value: num(r.SplitRatio) > 0 ? String(num(r.SplitRatio)) : null },
    ],
    alternates: arr(r.Alternatives).map((a) => ({
      code: str(a.Code),
      model: str(a.Model),
      brand: str(a.Brand),
      package: str(a.Package),
      note: str(a.Description),
      stock: null, // 海外站替代料不展示库存价格（现版口径）
      price: null,
    })),
  };
}

export function mapPreview(r: Obj): PreviewData {
  const symbol = o(r.Symbol);
  const fp = o(r.Footprint);
  const model3d = r.Model3d ? o(r.Model3d) : null;
  const pads = arr(fp.Pads).map((p) => ({
    number: str(p.Number),
    x: num(p.X),
    y: num(p.Y),
    w: Math.abs(num(p.Width)),
    h: Math.abs(num(p.Height)),
    shape: (str(p.Shape, "RECT").toUpperCase() === "OVAL" ? "OVAL"
      : str(p.Shape).toUpperCase() === "ROUND" ? "ROUND" : "RECT") as
      "RECT" | "OVAL" | "ROUND",
    rotation: num(p.Rotation),
    layer: num(p.Layer, 1),
    hole: num(p.HoleDiameter),
    holeLength: num(p.HoleLength),
    slotAngle: num(p.SlotAngle),
    plated: p.Plated !== false,
    points: Array.isArray(p.Points)
      ? (p.Points as unknown[]).map((pt) => {
          const a = pt as number[];
          return [num(a?.[0]), num(a?.[1])] as [number, number];
        })
      : null,
  }));
  const size = Array.isArray(model3d?.Size) ? (model3d.Size as number[]) : [];
  const padW = pads.length
    ? Math.max(...pads.map((p) => p.x + p.w / 2)) - Math.min(...pads.map((p) => p.x - p.w / 2))
    : 5;
  const padH = pads.length
    ? Math.max(...pads.map((p) => p.y + p.h / 2)) - Math.min(...pads.map((p) => p.y - p.h / 2))
    : 5;
  return {
    code: str(r.Code),
    model: str(symbol.Name ?? fp.Name),
    package: str(fp.Name),
    designator: "U?",
    symbol: {
      units: arr(symbol.Units).map((u) => ({
        prefix: str(u.Prefix, "U"),
        pins: arr(u.Pins).map((pin) => {
          const x = num(pin.X);
          const y = num(pin.Y);
          const endX = num(pin.EndX, x);
          const endY = num(pin.EndY, y);
          const dx = endX - x;
          const dy = endY - y;
          const len = num(pin.Length) || Math.hypot(dx, dy) || 2.54;
          return {
            number: str(pin.Number),
            name: str(pin.Name),
            x, y,
            length: len,
            angle: Math.hypot(dx, dy) > 0.001
              ? (Math.atan2(dy, dx) * 180) / Math.PI
              : num(pin.Rotation),
            hidden: pin.Visible === false,
            endX, endY,
            visible: pin.Visible !== false,
            nameVisible: pin.NameVisible !== false,
            numberVisible: pin.NumberVisible !== false,
            inverted: pin.Inverted === true,
            clock: pin.Clock === true,
          };
        }),
        rectangles: (() => {
          // 分类不只看 Fill：面积最大矩形为主体（哪怕带填充），
          // 其余带填充小矩形为图形、无填充为线框（body 色描边）
          const rects = arr(u.Rectangles);
          const areas = rects.map((rc) =>
            Math.abs(num(rc.Width)) * Math.abs(num(rc.Height)));
          const maxArea = Math.max(0, ...areas);
          return rects.map((rc, i) => ({
            x: num(rc.X), y: num(rc.Y),
            w: Math.abs(num(rc.Width)), h: Math.abs(num(rc.Height)),
            filled: rc.Fill === true,
            kind: (areas[i] >= maxArea && maxArea > 0
              ? "body" : rc.Fill ? "graphic" : "body") as "graphic" | "body",
          }));
        })(),
        circles: arr(u.Circles).map((c) => ({
          x: num(c.X), y: num(c.Y), r: Math.abs(num(c.Radius)),
          filled: c.Fill === true,
          // 大圆（主体轮廓）走 body，小填充圆（极性点等）走 graphic
          kind: (c.Fill && Math.abs(num(c.Radius)) < 2
            ? "graphic" : "body") as "graphic" | "body",
        })),
        ellipses: arr(u.Ellipses).map((e) => ({
          x: num(e.X), y: num(e.Y),
          rx: Math.abs(num(e.RadiusX)), ry: Math.abs(num(e.RadiusY)),
          filled: e.Fill === true,
          kind: (e.Fill && Math.max(Math.abs(num(e.RadiusX)), Math.abs(num(e.RadiusY))) < 2
            ? "graphic" : "body") as "graphic" | "body",
        })),
        lines: [...arr(u.Polylines), ...arr(u.Arcs)].map((l) => ({
          points: arr(l.Points).map((pt) => {
            const a = pt as unknown as number[];
            return [num(a?.[0]), num(a?.[1])] as [number, number];
          }),
          kind: "body" as const,
        })),
        texts: arr(u.Texts).map((t) => ({
          x: num(t.X), y: num(t.Y), text: str(t.Text),
          size: num(t.FontSize, 1.27) * 1.6,
          hidden: t.Hidden === true,
          kind: "body" as const,
        })),
      })),
    },
    footprint: {
      pads,
      lines: [],
      tracks: arr(fp.Tracks).map((t) => ({
        points: arr(t.Points).map((pt) => {
          const a = pt as unknown as number[];
          return [num(a?.[0]), num(a?.[1])] as [number, number];
        }),
        width: num(t.Width), layer: num(t.Layer),
        kind: "body" as const,
      })),
      rectangles: arr(fp.Rectangles).map((rc) => ({
        x: num(rc.X), y: num(rc.Y),
        w: Math.abs(num(rc.Width)), h: Math.abs(num(rc.Height)),
        kind: "body" as const,
      })),
      holes: arr(fp.Holes).map((h) => ({
        x: num(h.X), y: num(h.Y), diameter: num(h.Diameter ?? h.HoleDiameter),
        length: num(h.Length ?? h.HoleLength), angle: num(h.Angle ?? h.SlotAngle),
      })),
      regions: arr(fp.Regions).map((rg) => ({
        points: arr(rg.Points).map((pt) => {
          const a = pt as unknown as number[];
          return [num(a?.[0]), num(a?.[1])] as [number, number];
        }),
        layer: num(rg.Layer),
      })),
      circles: arr(fp.Circles).map((c) => ({
        x: num(c.X), y: num(c.Y), r: Math.abs(num(c.Radius)),
        kind: "graphic" as const,
      })),
      texts: arr(fp.Texts).map((t) => ({
        x: num(t.X), y: num(t.Y), text: str(t.Text),
        size: num(t.FontSize, 1), kind: "body" as const,
      })),
      body: {
        w: num(size[0]) || padW,
        h: num(size[1]) || padH,
        height: num(size[2]) || 1.6,
      },
    },
    has3d: !!model3d,
    model3d: model3d ? {
      name: str(model3d.Name),
      vertices: (Array.isArray(model3d.Vertices) ? model3d.Vertices : [])
        .map((v) => {
          const a = v as number[];
          return [num(a?.[0]), num(a?.[1]), num(a?.[2])] as [number, number, number];
        }),
      faces: (Array.isArray(model3d.Faces) ? model3d.Faces : [])
        .map((f) => (f as number[]).map((x) => num(x))),
      materials: (Array.isArray(model3d.Materials) ? model3d.Materials : [])
        .map((m) => (m as number[]).map((x) => num(x))),
      size: [num(size[0]), num(size[1]), num(size[2])],
      sourceFaceCount: num(model3d.SourceFaceCount),
      truncated: model3d.Truncated === true,
    } : null,
  };
}

/** 宿主 settings 全量原始对象（set 时合并回传，不丢未知字段）。 */
let rawHostSettings: Obj | null = null;
let rawUpdateState: Obj | null = null;

const luminance = (hex: string): number => {
  const m = /^#?([0-9a-f]{6})$/i.exec(hex.trim());
  if (!m) return 1;
  const n = parseInt(m[1], 16);
  return (0.299 * (n >> 16) + 0.587 * ((n >> 8) & 255) + 0.114 * (n & 255)) / 255;
};

export function mapSettingsGet(r: Obj): Settings {
  const s = o(r.Settings ?? r);
  rawHostSettings = structuredClone(s);
  rawUpdateState = r.UpdateState ? structuredClone(o(r.UpdateState)) : null;
  const theme = o(s.Theme);
  const app = o(s.Appearance);
  const bg = str(theme.Background);
  const presetName = str(theme.Preset);
  const hasTheme = bg !== "" || presetName !== "";
  const dark = hasTheme
    ? presetName.includes("深") || (bg !== "" && luminance(bg) < 0.5)
    : typeof window !== "undefined"
      && window.matchMedia?.("(prefers-color-scheme: dark)").matches;
  const mode = str(app.Mode, "Modern").toLowerCase();
  const layout = o(s.Layout);
  const presetByName: Record<string, string> = {
    "石墨香槟": "graphite-champagne", "浅灰": "light-grey", "深灰": "dark-grey",
    "暖象牙": "warm-ivory", "鼠尾草": "sage", "墨黑": "ink",
  };
  const themeBgDefault = dark ? "#1B1B1D" : "#F4F4F1";
  const themeAccentDefault = dark ? "#E6D29B" : "#B08D4F";
  const rawBg = str(theme.Background);
  const rawAccent = str(theme.Accent);
  const localRoots = Array.isArray(s.LocalLibraryRoots)
    ? (s.LocalLibraryRoots as unknown[]).map((x) => str(x)).filter(Boolean) : [];
  return {
    theme: dark ? "dark" : "light",
    preset: presetByName[presetName] || presetName
      || (dark ? "graphite-champagne" : "light-grey"),
    // 自定义背景/强调色回填（与主题默认相同才置空=跟随预设），
    // 否则 settings.set 会用默认值覆盖用户在现版设的颜色
    background: rawBg && rawBg.toUpperCase() !== themeBgDefault ? rawBg : "",
    accent: rawAccent && rawAccent.toUpperCase() !== themeAccentDefault ? rawAccent : "",
    onlineFetch: s.OnlineFetch !== false,
    autoAdopt: s.AutoAdoptEdits !== false,
    saveDir: str(s.LibraryRoot),
    localDir: localRoots[0] ?? "",
    localDirs: localRoots,
    autoUpdate: rawUpdateState ? rawUpdateState.Automatic !== false : true,
    betaUpdate: rawUpdateState ? rawUpdateState.IncludeBeta === true : false,
    download3dByDefault: s.Download3dByDefault !== false,
    usageNoticeVersion: num(s.UsageNoticeVersion, 1),
    layout: {
      detailWidth: num(layout.DetailWidth, 54),
      previewHeight: num(layout.PreviewHeight, 28),
      previewCollapsed: layout.PreviewCollapsed === true,
      detailHeaderHeight: num(layout.DetailHeaderHeight, 52),
      detailImageWidth: num(layout.DetailImageWidth, 42),
      previewSplitWidth: num(layout.PreviewSplitWidth, 50),
    },
    appearance: {
      preset: mode === "classic" ? "classic" : mode === "custom" ? "custom" : "modern",
      showModel: app.ShowComment !== false,
      fillBody: app.FillBody !== false,
      roundedBody: app.RoundedCorners === true,
      hideSamePinName: app.HideDuplicatePinNames === true,
      colors: {
        bodyFill: str(app.BodyFill, DEFAULT_SETTINGS.appearance.colors.bodyFill),
        bodyStroke: str(app.BorderColor, DEFAULT_SETTINGS.appearance.colors.bodyStroke),
        graphicFill: str(app.GraphicFillColor, DEFAULT_SETTINGS.appearance.colors.graphicFill),
        graphicStroke: str(app.GraphicBorderColor, DEFAULT_SETTINGS.appearance.colors.graphicStroke),
        pin: str(app.PinColor, DEFAULT_SETTINGS.appearance.colors.pin),
        pinNumber: str(app.PinNumberColor, DEFAULT_SETTINGS.appearance.colors.pinNumber),
        text: str(app.TextColor, DEFAULT_SETTINGS.appearance.colors.text),
        polarity: str(app.AccentColor, DEFAULT_SETTINGS.appearance.colors.polarity),
      },
      font: str(app.FontFamily, DEFAULT_SETTINGS.appearance.font),
      designatorSize: num(app.LabelSize, 10),
      pinNameSize: num(app.PinNameSize, 9),
      pinNumberSize: num(app.PinNumberSize, 8),
      lineWidth: num(app.LineWidth, 1) || 1,
      cornerRadiusMil: num(app.CornerRadius, 20),
    },
  };
}

/** 内部设置 → 宿主全量 payload（合并进 raw，未知字段原样保留）。 */
export function mapSettingsSet(s: Settings): Obj {
  const raw: Obj = rawHostSettings ? structuredClone(rawHostSettings) : {};
  const app = o(raw.Appearance);
  const theme = o(raw.Theme);
  raw.AutoAdoptEdits = s.autoAdopt;
  raw.Download3dByDefault = s.download3dByDefault;
  raw.UsageNoticeVersion = s.usageNoticeVersion;
  raw.Layout = {
    ...o(raw.Layout),
    DetailWidth: s.layout.detailWidth,
    PreviewHeight: s.layout.previewHeight,
    PreviewCollapsed: s.layout.previewCollapsed,
    DetailHeaderHeight: s.layout.detailHeaderHeight,
    DetailImageWidth: s.layout.detailImageWidth,
    PreviewSplitWidth: s.layout.previewSplitWidth,
  };
  if (s.saveDir) raw.LibraryRoot = s.saveDir;
  // 多本地库目录不砍成一个：未改动保留 raw 全量；UI 改首个目录时
  // 只替换首个、其余保留；localDirs 显式给出时以它为准
  const rawRoots = Array.isArray(raw.LocalLibraryRoots)
    ? (raw.LocalLibraryRoots as unknown[]).map((x) => str(x)).filter(Boolean) : [];
  if (s.localDirs && s.localDirs.length > 0
    && JSON.stringify(s.localDirs) !== JSON.stringify(rawRoots)) {
    raw.LocalLibraryRoots = s.localDirs;
  } else if (!s.localDir || s.localDir === rawRoots[0]) {
    raw.LocalLibraryRoots = rawRoots;
  } else {
    raw.LocalLibraryRoots = [s.localDir, ...rawRoots.slice(1)];
  }
  theme.Background = s.background
    || (s.theme === "dark" ? "#1B1B1D" : "#F4F4F1");
  theme.Accent = s.accent || (s.theme === "dark" ? "#E6D29B" : "#B08D4F");
  const presetNames: Record<string, string> = {
    "graphite-champagne": "石墨香槟", "light-grey": "浅灰", "dark-grey": "深灰",
    "warm-ivory": "暖象牙", sage: "鼠尾草", ink: "墨黑",
  };
  theme.Preset = presetNames[s.preset] ?? s.preset;
  raw.Theme = theme;
  app.Mode = s.appearance.preset === "classic" ? "Classic"
    : s.appearance.preset === "custom" ? "Custom" : "Modern";
  app.ShowComment = s.appearance.showModel;
  app.FillBody = s.appearance.fillBody;
  app.RoundedCorners = s.appearance.roundedBody;
  app.HideDuplicatePinNames = s.appearance.hideSamePinName;
  app.BodyFill = s.appearance.colors.bodyFill;
  app.BorderColor = s.appearance.colors.bodyStroke;
  app.GraphicFillColor = s.appearance.colors.graphicFill;
  app.GraphicBorderColor = s.appearance.colors.graphicStroke;
  app.PinColor = s.appearance.colors.pin;
  app.PinNumberColor = s.appearance.colors.pinNumber;
  app.TextColor = s.appearance.colors.text;
  app.AccentColor = s.appearance.colors.polarity;
  app.FontFamily = s.appearance.font;
  app.LabelSize = s.appearance.designatorSize;
  app.PinNameSize = s.appearance.pinNameSize;
  app.PinNumberSize = s.appearance.pinNumberSize;
  app.LineWidth = s.appearance.lineWidth;
  app.CornerRadius = s.appearance.cornerRadiusMil;
  raw.Appearance = app;
  return {
    settings: raw,
    updateState: {
      ...(rawUpdateState ?? {}),
      Automatic: s.autoUpdate,
      IncludeBeta: s.betaUpdate,
    },
  };
}

export function mapHostResult(type: string, result: unknown): unknown {
  const r = o(result);
  switch (type) {
    case "ping":
      return str(r.DisplayVersion ?? r.Version, "已连接");
    case "search":
      return mapSearch(r);
    case "detail":
      return mapDetail(r);
    case "preview":
      return mapPreview(r);
    case "place": {
      const adopted = Array.isArray(r.AutoAdoptedCodes) ? r.AutoAdoptedCodes : [];
      return {
        placed: r.Placed === true,
        autoAdoptedCodes: adopted,
        message: str(r.Message, "已放置"),
      };
    }
    case "download":
      return {
        downloaded: true,
        model3dLabel: str(r.Model3dLabel),
        message: [str(r.Warning),
          `已下载 ${str(r.SymbolName)} / ${str(r.FootprintName)}${r.Model3dLabel ? ` · ${str(r.Model3dLabel)}` : ""}`]
          .filter(Boolean).join("；"),
      };
    case "settings.get":
    case "settings.set":
      return mapSettingsGet(r);
    case "history.get":
    case "history.clear":
      return { items: Array.isArray(r.Items) ? (r.Items as string[]) : [] };
    case "openExternal":
      return { opened: r.Opened === true, url: str(r.Url) };
    case "log":
      return { logged: r.Logged === true };
    case "library.open":
      return {
        opened: r.Opened === true, code: str(r.Code), kind: str(r.Kind),
        filePath: str(r.FilePath), message: str(r.Message),
      };
    case "library.delete":
      return {
        deletedCodes: (r.DeletedCodes as string[]) ?? [],
        failedCodes: (r.FailedCodes as string[]) ?? [],
        errors: (r.Errors as string[]) ?? [],
        residualPaths: (r.ResidualPaths as string[]) ?? [],
        versions: (r.Versions as string[]) ?? [],
        cancelled: r.Cancelled === true,
        unifiedError: r.UnifiedError == null ? null : str(r.UnifiedError),
      };
    case "library.repair":
      return { backupPath: str(r.BackupPath), message: str(r.Message) };
    case "library.detect":
      return {
        scope: str(r.Scope), modified: num(r.Modified), missing: num(r.Missing),
        changes: arr(r.Changes).map((c) => ({
          code: str(c.Code), symbolName: str(c.SymbolName),
          footprintName: str(c.FootprintName), status: str(c.Status),
          symbolChanged: c.SymbolChanged === true,
          footprintChanged: c.FootprintChanged === true,
        })),
      };
    case "library.adopt":
      return {
        scope: str(r.Scope),
        adoptedCodes: (r.AdoptedCodes as string[]) ?? [],
        message: str(r.Message),
      };
    case "local.scan":
      return {
        cancelled: r.Cancelled === true,
        roots: (r.Roots as string[]) ?? [],
        indexPath: str(r.IndexPath),
        records: arr(r.Records).map(mapCandidate),
        scannedFiles: num(r.ScannedFiles), cacheHits: num(r.CacheHits),
        warnings: (r.Warnings as string[]) ?? [],
      };
    case "dialog.folder":
    case "diagnostics.export":
      return { cancelled: r.Cancelled === true, path: str(r.Path) };
    case "update.check": {
      const rel = r.Release ? o(r.Release) : null;
      return {
        available: r.Available === true, version: str(r.Version),
        release: rel ? {
          version: str(rel.Version), date: str(rel.Date),
          channel: str(rel.Channel), notes: str(rel.Notes),
          fileName: str(rel.FileName), downloadUrl: str(rel.DownloadUrl),
          size: num(rel.Size), sha256: str(rel.SHA256),
          minAdMajor: num(rel.MinAdMajor), maxAdMajor: num(rel.MaxAdMajor),
        } : null,
      };
    }
    default:
      return result;
  }
}
