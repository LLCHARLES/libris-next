// 示例数据层（demo）：无宿主时驱动同一套 UI。
// 数据为真实结构示例（标注 demo），形状与桥协议一致；
// 宿主在时本文件不参与。器件型号取自项目常用料与常见料，仅作演示。
import type { HostType, PartSummary, SearchRequest } from "./bridge";

interface Seed extends PartSummary {
  feature: string;
  pins: [string, string][]; // [号, 名]
  padShape: "RECT" | "OVAL" | "ROUND";
  bodyMm: [number, number, number];
  params: [string, string, string | null][];
  tiers: [number, number][];
  altCodes: string[];
}

const S = (
  code: string, model: string, brand: string, pkg: string, category: string,
  description: string, stock: number | null, price: number | null,
  status: string, designator: string, feature: string,
  pins: [string, string][], padShape: Seed["padShape"],
  bodyMm: [number, number, number],
  params: [string, string, string | null][],
  tiers: [number, number][], altCodes: string[],
): Seed => ({
  code, model, brand, package: pkg, category, description, stock, price,
  status, designator, feature, pins, padShape, bodyMm, params, tiers, altCodes,
});

const ic8: [string, string][] = [["1", "IN+"], ["2", "IN-"], ["3", "OUT"], ["4", "GND"], ["5", "NC"], ["6", "EN"], ["7", "FB"], ["8", "VCC"]];
const soic16: [string, string][] = Array.from({ length: 16 }, (_, i) => [
  String(i + 1),
  ["VDD1", "IN+", "IN-", "GND1", "GND1", "OUT", "VDD2", "GND2", "FAULT#", "RESET", "DESAT", "VEE", "VCC2", "GATE", "CLAMP", "GND2"][i],
]);

export const DEMO_PARTS: Seed[] = [
  S("C5248547", "AP64352QSP-13", "Diodes Incorporated", "SOIC-8-EP", "电源管理",
    "同步降压转换器 40V/3.5A AEC-Q100 Grade 1", 12840, 4.62, "已下载", "U?",
    "3.8–40V 输入，500kHz 可调，同步整流，车规 Grade 1",
    [["1", "BST"], ["2", "VIN"], ["3", "EN"], ["4", "RT"], ["5", "FB"], ["6", "SS"], ["7", "GND"], ["8", "SW"]],
    "RECT", [5, 6, 1.75],
    [["电气特性", "输入电压范围", "3.8–40V"], ["电气特性", "输出电流", "3.5A"], ["电气特性", "开关频率", "可调，最高 2.2MHz"], ["电气特性", "静态电流", null], ["其他参数", "工作温度", "-40–125°C"], ["其他参数", "认证", "AEC-Q100 Grade 1"], ["其他参数", "RoHS", "是"]],
    [[1, 4.62], [10, 4.31], [100, 3.98], [1000, 3.55]], ["C1849490"]),
  S("C1849490", "SN6505BQDBVRQ1", "Texas Instruments", "SOT-23-6", "电源管理",
    "隔离电源驱动器 420kHz 车规 Q1", 8620, 3.87, "已下载", "U?",
    "2.25–5.5V 输入，420kHz 固定频率，推挽驱动隔离变压器",
    [["1", "D1"], ["2", "VCC"], ["3", "D2"], ["4", "GND"], ["5", "EN"], ["6", "CLK"]],
    "RECT", [2.9, 1.6, 1.1],
    [["电气特性", "输入电压", "2.25–5.5V"], ["电气特性", "开关频率", "420kHz（B 版）"], ["电气特性", "限流", "1.7A 固定"], ["其他参数", "认证", "AEC-Q100 Q1"]],
    [[1, 3.87], [100, 3.42], [1000, 3.05]], ["C5248547"]),
  S("C2981755", "BD733L2FP3-CE2", "ROHM", "SOT-223-4F", "电源管理",
    "LDO 3.3V/200mA AEC-Q100 Grade 1", 15300, 1.24, "本地库", "U?",
    "3.3V 输出 200mA，低压差，车规 Grade 1；引脚 1 VCC/2 GND/3 VOUT",
    [["1", "VCC"], ["2", "GND"], ["3", "VOUT"], ["4", "FIN/GND"]],
    "RECT", [6.5, 3.5, 1.6],
    [["电气特性", "输出电压", "3.3V"], ["电气特性", "输出电流", "200mA"], ["电气特性", "压差", "0.35V typ"], ["其他参数", "认证", "AEC-Q100 Grade 1"]],
    [[1, 1.24], [100, 1.05], [1000, 0.89]], []),
  S("C5343012", "750342879", "Würth Elektronik", "1209", "磁性元件",
    "隔离变压器 1:3.5 200µH 5kVrms 加强绝缘", 2140, 18.6, "已下载", "T?",
    "栅极驱动隔离电源变压器，爬电 ≥9.2mm，加强绝缘",
    [["1", "P1"], ["2", "CT"], ["3", "P2"], ["4", "S1"], ["5", "SCT"], ["6", "S2"]],
    "RECT", [12.7, 9.5, 6.2],
    [["电气特性", "匝比", "1:3.5"], ["电气特性", "电感量", "200µH"], ["电气特性", "试验电压", "5000V RMS"], ["其他参数", "爬电距离", "≥9.2mm"]],
    [[1, 18.6], [10, 17.2], [100, 15.8]], ["C5122699"]),
  S("C5122699", "750315240", "Würth Elektronik", "1512", "磁性元件",
    "隔离变压器 1:1.1 440µH 5kVrms", 980, 21.4, "未下载", "T?",
    "AMC 采样隔离电源变压器，爬电/间隙 ≥11mm",
    [["1", "P1"], ["2", "CT"], ["3", "P2"], ["4", "S1"], ["5", "SCT"], ["6", "S2"]],
    "RECT", [15.2, 12.5, 7.0],
    [["电气特性", "匝比", "1:1.1"], ["电气特性", "电感量", "440µH"], ["电气特性", "试验电压", "5000V RMS"], ["其他参数", "爬电距离", "≥11mm"]],
    [[1, 21.4], [10, 19.9]], ["C5343012"]),
  S("C6089513", "744770156", "Würth Elektronik", "12×12×8mm", "磁性元件",
    "功率电感 WE-PD 56µH Isat 2.9A AEC-Q200", 0, 6.35, "未下载", "L?",
    "56µH，额定 2.4A，饱和 2.9A，屏蔽式功率电感",
    [["1", "1"], ["2", "2"]], "RECT", [12, 12, 8],
    [["电气特性", "电感量", "56µH ±20%"], ["电气特性", "饱和电流", "2.9A"], ["电气特性", "直流电阻", null], ["其他参数", "认证", "AEC-Q200"]],
    [[1, 6.35], [100, 5.6]], []),
  S("C48997970", "JW222M400VACP7.5", "JURCC", "插件 P7.5", "电容",
    "Y1 安规电容 2.2nF/400Vac 脚距 7.5mm", 46000, 0.42, "未下载", "C?",
    "Y1 类，400Vac，四证齐全，机壳缓接用",
    [["1", "1"], ["2", "2"]], "ROUND", [9, 4, 11],
    [["电气特性", "容值", "2.2nF ±20%"], ["电气特性", "额定电压", "400Vac"], ["其他参数", "安规类别", "Y1"]],
    [[1, 0.42], [100, 0.35], [1000, 0.28]], ["C240866", "C332369"]),
  S("C240866", "Q09F1D222MN0B0S0N0", "STE", "插件 P10", "电容",
    "Y 电容 2.2nF 脚距 10mm", 8200, 0.51, "未下载", "C?",
    "2.2nF 安规电容，脚距 10mm",
    [["1", "1"], ["2", "2"]], "ROUND", [10, 4, 11],
    [["电气特性", "容值", "2.2nF"], ["其他参数", "脚距", "10mm"]],
    [[1, 0.51], [100, 0.44]], ["C48997970"]),
  S("C332369", "Y16F1D222M", "Hongzhi", "插件 P10", "电容",
    "Y1 电容 2.2nF/400Vac 脚距 10mm", 6100, 0.48, "本地库", "C?",
    "Y1 类 2.2nF，脚距 10mm",
    [["1", "1"], ["2", "2"]], "ROUND", [10, 4, 11],
    [["电气特性", "容值", "2.2nF"], ["电气特性", "额定电压", "400Vac"]],
    [[1, 0.48], [100, 0.41]], ["C48997970"]),
  S("C95204", "RT0603BRD0710KL", "YAGEO 国巨", "0603", "电阻",
    "厚膜电阻 10kΩ ±0.1% 0603", 980000, 0.018, "已下载", "R?",
    "10kΩ ±0.1%，100ppm/°C，0603",
    [["1", "1"], ["2", "2"]], "RECT", [1.6, 0.8, 0.45],
    [["电气特性", "阻值", "10kΩ"], ["电气特性", "精度", "±0.1%"], ["电气特性", "功率", "100mW"]],
    [[1, 0.018], [1000, 0.011], [10000, 0.008]], []),
  S("C5449000", "TCC1206X7R106K500HT", "三环 CCTC", "1206", "电容",
    "陶瓷电容 10µF/50V X7R 1206", 210000, 0.36, "已下载", "C?",
    "10µF ±10% 50V X7R，1206",
    [["1", "1"], ["2", "2"]], "RECT", [3.2, 1.6, 1.15],
    [["电气特性", "容值", "10µF ±10%"], ["电气特性", "耐压", "50V"], ["电气特性", "介质", "X7R"]],
    [[1, 0.36], [1000, 0.29]], []),
  S("C481536", "HOVB4026-5W-2mR-1%", "Milliohm", "4026", "电阻",
    "分流电阻 2mΩ 5W ±1% 4026", 3400, 2.85, "已下载", "RS?",
    "2mΩ 电流采样，5W，低温度系数",
    [["1", "1"], ["2", "2"]], "OVAL", [10.2, 6.4, 2.2],
    [["电气特性", "阻值", "2mΩ ±1%"], ["电气特性", "功率", "5W"], ["电气特性", "温漂", "±50ppm/°C"]],
    [[1, 2.85], [100, 2.5]], []),
  S("C51450", "PESD3V3L1BA,115", "Nexperia 安世", "SOD-323", "保护器件",
    "ESD 保护二极管 双向 3.3V 500W", 56000, 0.22, "本地库", "D?",
    "双向 3.3V，峰值功率 500W，钳位 26V@18A，101pF",
    [["1", "A"], ["2", "K"]], "RECT", [1.7, 1.25, 0.95],
    [["电气特性", "反向截止电压", "3.3V"], ["电气特性", "峰值功率", "500W"], ["电气特性", "结电容", "101pF"]],
    [[1, 0.22], [1000, 0.17]], []),
  S("C900001", "ADuM4135BRWZ", "Analog Devices", "SOIC-16W", "隔离驱动",
    "隔离栅极驱动器 5kVrms DESAT 保护", 1750, 32.8, "未下载", "U?",
    "单通道隔离栅极驱动，DESAT/米勒钳位，SOIC_W 宽体",
    soic16, "RECT", [10.3, 10.3, 2.65],
    [["电气特性", "隔离电压", "5000V RMS"], ["电气特性", "峰值驱动电流", "4A"], ["电气特性", "传播延迟", null], ["其他参数", "封装", "SOIC-16W"]],
    [[1, 32.8], [10, 30.5], [100, 28.1]], ["C900002"]),
  S("C900002", "AMC1300BDWVR", "Texas Instruments", "SOIC-8", "隔离采样",
    "隔离放大器 ±250mV 输入 5kVrms", 2940, 26.4, "未下载", "U?",
    "±250mV 差分输入，增益 8.2，隔离采样",
    ic8, "RECT", [5, 6, 2.65],
    [["电气特性", "输入范围", "±250mV"], ["电气特性", "增益", "8.2"], ["电气特性", "隔离电压", "5000V RMS"]],
    [[1, 26.4], [10, 24.7]], ["C900001"]),
  S("C900003", "AFGB40T65SQDN", "onsemi 安森美", "TO-247", "功率器件",
    "IGBT 650V/40A 场截止型", 10, 28.9, "需更新", "Q?",
    "650V 40A IGBT，低导通压降",
    [["1", "G"], ["2", "C"], ["3", "E"]], "OVAL", [16, 20, 5],
    [["电气特性", "耐压", "650V"], ["电气特性", "集电极电流", "40A"], ["电气特性", "Vce(sat)", "1.65V typ"]],
    [[1, 28.9], [10, 26.8]], []),
];

const byCode = new Map(DEMO_PARTS.map((p) => [p.code, p]));

// 以下全部返回宿主形状 DTO（PascalCase），经 bridge 适配层转内部模型，
// 与真宿主同路。示例数据标注 demo。
function candidate(p: Seed) {
  return {
    Code: p.code, Model: p.model, Manufacturer: p.brand, Package: p.package,
    Description: p.description, Catalog: p.category,
    Stock: p.stock == null ? "" : String(p.stock), StockUnit: "件",
    Price: p.price == null ? "" : String(p.price),
    Highlight: p.feature, ImageUrl: "", Images: demoImages(p),
    DatasheetUrl: `https://www.lcsc.com/datasheet/${p.code}.pdf`,
    HasLibrary: p.status === "已下载", ProductId: p.code.slice(1),
    PackageUnit: "编带", Designator: p.designator, DesignatorOverride: null,
    EffectiveDesignator: p.designator, PartClass: "工业级",
    ParamDescription: p.feature,
    Specs: p.params.map(([g, name, value]) => ({
      Key: `${g} · ${name}`, Value: value ?? "",
    })),
    PriceTiers: p.tiers.map(([k, v]) => ({ Key: k, Value: String(v) })),
    PackageNumber: 1000, SplitRatio: 1,
    CatalogId: DEMO_PARTS.findIndex((x) => x.category === p.category) + 1,
    BrandId: DEMO_PARTS.findIndex((x) => x.brand === p.brand) + 1,
    Status: p.status === "已下载" ? "Downloaded"
      : p.status === "本地库" ? "InLocalLibrary"
      : p.status === "需更新" ? "UpdateOrConflict" : "NotDownloaded",
    StatusLabel: p.status,
    LocalState: p.status === "已下载" ? "Downloaded"
      : p.status === "本地库" ? "InLocalLibrary" : "None",
  };
}

function demoImages(p: Seed): string[] {
  // 示例产品图（内联 SVG data URI，标注示例）；真宿主为 Images 真图 URL
  return [0, 1, 2, 3].map((i) => {
    const svg = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 200 150">`
      + `<rect width="200" height="150" fill="${i % 2 ? "#EFEDE6" : "#F7F5EF"}"/>`
      + `<rect x="58" y="18" width="84" height="114" rx="5" fill="#2A2A2C"/>`
      + `<circle cx="72" cy="32" r="4" fill="#E8E4D8"/>`
      + `<text x="100" y="72" text-anchor="middle" fill="#E8E4D8" font-size="11" font-family="monospace">${p.model.slice(0, 16)}</text>`
      + `<text x="100" y="90" text-anchor="middle" fill="#A8A8A3" font-size="8" font-family="monospace">${p.package}</text>`
      + `<text x="100" y="140" text-anchor="middle" fill="#73736E" font-size="8">${p.code} 示例图 ${i + 1}/4</text></svg>`;
    return `data:image/svg+xml;utf8,${encodeURIComponent(svg)}`;
  });
}

function record(p: Seed) {
  return {
    Code: p.code, Name: p.model, Kind: "Symbol", KindLabel: "原理图符号",
    DisplayName: p.model, DisplayRelatedName: p.package, RelatedName: p.package,
    Description: p.description, ShortDescription: p.description,
    PackageName: p.package, FilePath: `Documents\\Libris\\Libris.SchLib`,
    SourcePath: null, LibraryRoot: "Documents\\Libris", ValidationError: null,
    Downloaded: p.status === "已下载", Model3dStatus: "embedded",
    Model3dLabel: "含 3D", SymbolName: p.model, FootprintName: p.package,
    DesignatorOverride: null,
    // Record 无品牌/库存/价格字段，适配层给 null 显示「—」
    Manufacturer: p.brand, Catalog: p.category, StatusLabel: p.status,
    EffectiveDesignator: p.designator,
  };
}

function search(req: SearchRequest) {
  const q = req.query.trim().toLowerCase();
  let items = DEMO_PARTS.filter((p) => {
    if (req.filters.source === "local" && p.status !== "本地库") return false;
    if (req.filters.source === "downloaded" && p.status !== "已下载") return false;
    if (req.filters.category && p.category !== req.filters.category) return false;
    if (req.filters.package && p.package !== req.filters.package) return false;
    if (req.filters.brand && p.brand !== req.filters.brand) return false;
    if (req.filters.inStock && !(p.stock && p.stock > 0)) return false;
    if (!q) return true;
    return [p.code, p.model, p.brand, p.package, p.description, p.category]
      .some((x) => x.toLowerCase().includes(q));
  });
  const sort = req.filters.sort;
  if (sort === "stock") items = [...items].sort((a, b) => (b.stock ?? -1) - (a.stock ?? -1));
  if (sort === "price") items = [...items].sort((a, b) => (a.price ?? 1e9) - (b.price ?? 1e9));
  if (sort === "model") items = [...items].sort((a, b) => a.model.localeCompare(b.model));
  const total = items.length;
  const local = req.filters.source !== "online";
  const pageSize = local ? Math.max(total, 1) : req.pageSize;
  const page = local ? 1
    : Math.max(1, Math.min(req.page, Math.max(1, Math.ceil(total / req.pageSize))));
  const slice = local ? items.slice(0, 500)
    : items.slice((page - 1) * req.pageSize, page * req.pageSize);
  const facet = (f: (p: Seed) => string) => {
    const counts = new Map<string, number>();
    DEMO_PARTS.forEach((p) => counts.set(f(p), (counts.get(f(p)) ?? 0) + 1));
    return [...counts.entries()].map(([label, count], i) => ({
      Id: i + 1, Label: label, Value: label, Count: count,
    }));
  };
  return {
    Source: req.filters.source, Query: req.query, Page: page, PageSize: pageSize,
    Total: total, TotalPages: Math.max(1, Math.ceil(total / pageSize)),
    HasPreviousPage: page > 1, HasNextPage: page * pageSize < total,
    Items: slice.map((p) => (local ? record(p) : candidate(p))),
    Facets: local ? null : {
      Catalogs: facet((p) => p.category),
      Packages: facet((p) => p.package),
      Brands: facet((p) => p.brand),
    },
    Warning: "", OfflineFallback: false,
  };
}

function detail(code: string) {
  const p = byCode.get(code);
  if (!p) throw new Error(`未找到器件 ${code}`);
  return {
    ...candidate(p),
    Alternatives: p.altCodes.map((c) => byCode.get(c)).filter(Boolean).map((a) => ({
      Code: a!.code, Model: a!.model, Brand: a!.brand, Package: a!.package,
      Description: a!.description, Catalog: a!.category,
    })),
    Resources: [
      { Key: "symbol", Name: "原理图符号", State: p.status === "已下载" ? "InLibrary" : "None", LocalLabel: p.status, Update: null, Error: false, Folder: "" },
      { Key: "footprint", Name: "PCB 封装", State: p.status === "已下载" ? "InLibrary" : "None", LocalLabel: p.status, Update: null, Error: false, Folder: "" },
      { Key: "model3d", Name: "3D 模型", State: "Cached", LocalLabel: "含 3D", Update: null, Error: false, Folder: "" },
      { Key: "datasheet", Name: "数据手册", State: "None", LocalLabel: "在线", Update: null, Error: false, Folder: "" },
    ],
    DownloadedRecords: p.status === "已下载" ? [record(p)] : [],
    ShopUrl: `https://www.lcsc.com/product-detail/${p.code}.html`,
  };
}

function preview(code: string) {
  const p = byCode.get(code) ?? DEMO_PARTS[0];
  const n = p.pins.length;
  const half = Math.ceil(n / 2);
  // 示例符号按真实比例：引脚距 2.54mm、引脚长 2.54mm、主体宽 10.16mm
  const pitch = 2.54;
  const bodyW = 10.16;
  const bodyH = Math.max(5.08, half * pitch + pitch);
  const pins = p.pins.map(([number, name], i) => {
    const left = i < half;
    const idx = left ? i : i - half;
    const x = left ? -(bodyW / 2 + pitch) : bodyW / 2 + pitch;
    const y = bodyH / 2 - pitch - idx * pitch;
    return {
      Number: number, Name: name, X: x, Y: y,
      EndX: left ? -bodyW / 2 : bodyW / 2, EndY: y,
      Rotation: left ? 180 : 0, Length: pitch,
      Visible: true, NameVisible: true, NumberVisible: true,
      Inverted: false, Clock: false,
    };
  });
  const [bw, bh, height] = p.bodyMm;
  const padW = Math.min(1.8, bw * 0.3);
  const padPitch = bh / Math.max(half, 1);
  const padH = Math.min(0.9, Math.max(0.45, padPitch * 0.45));
  const pads = p.pins.map(([number], i) => {
    if (n <= 3) {
      return {
        Number: number, Shape: p.padShape, X: (i - (n - 1) / 2) * bw * 0.36, Y: 0,
        Width: padW * 1.4, Height: padH * 2.2, Rotation: 0,
        HoleDiameter: p.padShape === "ROUND" ? 0.8 : 0, HoleLength: 0,
        SlotAngle: 0, Layer: 1, Plated: true, Points: null,
      };
    }
    const left = i < half;
    const idx = left ? i : i - half;
    const rows = left ? half : n - half;
    return {
      Number: number, Shape: p.padShape,
      X: left ? -bw / 2 + padW / 2 : bw / 2 - padW / 2,
      Y: rows > 1 ? bh / 2 - padH - idx * ((bh - padH * 2) / (rows - 1)) : 0,
      Width: padW, Height: padH, Rotation: 0,
      HoleDiameter: 0, HoleLength: 0, SlotAngle: 0, Layer: 1,
      Plated: true, Points: null,
    };
  });
  // 示例 3D 本体盒（Vertices/Faces/Materials 契约形状）
  const hw = bw / 2, hh = bh / 2;
  const vertices: [number, number, number][] = [
    [-hw, -hh, 0], [hw, -hh, 0], [hw, hh, 0], [-hw, hh, 0],
    [-hw, -hh, height], [hw, -hh, height], [hw, hh, height], [-hw, hh, height],
  ];
  const faces = [
    [0, 1, 2, 0], [0, 2, 3, 0], [4, 6, 5, 0], [4, 7, 6, 0],
    [0, 4, 5, 0], [0, 5, 1, 0], [1, 5, 6, 0], [1, 6, 2, 0],
    [2, 6, 7, 0], [2, 7, 3, 0], [3, 7, 4, 0], [3, 4, 0, 0],
  ];
  return {
    Version: 1, Code: p.code, Unit: "mm", YAxis: "up",
    Symbol: {
      Name: p.model,
      Units: [{
        Prefix: p.designator.replace(/[^A-Za-z]/g, "") || "U",
        Pins: pins,
        Rectangles: [{ X: -bodyW / 2, Y: -bodyH / 2, Width: bodyW, Height: bodyH, StrokeWidth: 0.28, Layer: 0, Fill: false }],
        Circles: [{ X: -bodyW / 2 + 1.27, Y: bodyH / 2 - 1.27, Radius: 0.55, StrokeWidth: 0.22, Layer: 0, Fill: true }],
        Ellipses: [],
        Polylines: [],
        Arcs: [],
        Texts: [
          { X: 0, Y: bodyH / 2 + 1.2, Text: p.designator, FontSize: 1.4, Hidden: false, Anchor: "middle", Rotation: 0 },
          { X: 0, Y: -bodyH / 2 - 1.7, Text: p.model, FontSize: 1.27, Hidden: false, Anchor: "middle", Rotation: 0 },
        ],
      }],
    },
    Footprint: {
      Name: p.package,
      Pads: pads,
      Tracks: [{
        Points: [[-bw / 2, -bh / 2], [bw / 2, -bh / 2], [bw / 2, bh / 2], [-bw / 2, bh / 2], [-bw / 2, -bh / 2]],
        Width: 0.12, Layer: 3,
      }],
      Circles: [{ X: -bw / 2 + 1, Y: bh / 2 - 1, Radius: 0.45, Layer: 3 }],
      Arcs: [], Rectangles: [],
      Texts: [{ X: 0, Y: bh / 2 + 1.0, Text: p.designator, FontSize: 1.4, Layer: 3 }],
      Holes: [], Regions: [],
    },
    Model3d: {
      Name: p.model, Vertices: vertices, Faces: faces,
      Materials: [[0.14, 0.14, 0.15, 1]], Size: [bw, bh, height],
      SourceFaceCount: faces.length, Truncated: false,
    },
  };
}

const DEMO_HOST_SETTINGS = {
  UsageNoticeVersion: 1, Download3dByDefault: true, AutoAdoptEdits: true,
  Appearance: {
    Mode: "Modern", Background: "#FFFFFF", BodyFill: "#FFF7E0",
    BorderColor: "#8A6D35", PinColor: "#8A1F1F", GraphicBorderColor: "#2E5FA3",
    GraphicFillColor: "#2E5FA3", TextColor: "#26261F", PinNumberColor: "#555550",
    AccentColor: "#8A1F1F", FontFamily: "Microsoft YaHei UI",
    PinNameSize: 9, PinNumberSize: 8, LabelSize: 10, LineWidth: 1,
    CornerRadius: 20, FillBody: true, RoundedCorners: true,
    HideDuplicatePinNames: false, ShowComment: true, Label: "现代浅色",
  },
  Theme: { Background: "#F4F4F1", Accent: "#B08D4F", Preset: "浅灰" },
  Toolbar: { Order: ["kind-all", "kind-symbol", "kind-footprint", "catalog", "package", "brand", "stock", "sort"], Hidden: [] },
  Layout: {
    DetailWidth: 54, PreviewHeight: 23, PreviewCollapsed: false,
    DetailHeaderHeight: 50, DetailImageWidth: 34, DetailResourceHeight: 18,
    PreviewSplitWidth: 50,
  },
  LibraryRoot: "Documents\\Libris", LocalIndex: "", LocalLibraryRoots: [] as string[],
  Designators: {}, SearchHistory: [] as string[],
};

let demoRawSettings: typeof DEMO_HOST_SETTINGS = (() => {
  try {
    const raw = localStorage.getItem("libris-next-demo-host-settings");
    if (raw) return JSON.parse(raw);
  } catch { /* ignore */ }
  return structuredClone(DEMO_HOST_SETTINGS);
})();
let demoUpdateState = { Automatic: true, IncludeBeta: false, LastAttemptUtc: "", NotifiedVersion: "" };
let demoHistory = ["AP64352", "SN6505B", "10kΩ 0603", "750342879", "Y1 2.2nF", "BD733L2", "分流 2mΩ"];

function settingsWrapper(extra: Record<string, unknown> = {}) {
  return {
    Settings: structuredClone(demoRawSettings),
    UpdateState: { ...demoUpdateState },
    Version: "0.2.0", DisplayVersion: "0.2",
    HostTarget: "浏览器预览（示例数据）", AdMajor: 0,
    ProfileRoot: "", DefaultLibraryRoot: "Documents\\Libris",
    DistributionRoot: "", Warning: "", ...extra,
  };
}

export async function demoCall(type: HostType, payload: unknown): Promise<unknown> {
  if (type === "search") await new Promise((r) => setTimeout(r, 260));
  const p = (payload ?? {}) as Record<string, unknown>;
  switch (type) {
    case "ping":
      return { Pong: true, Version: "0.2.0", DisplayVersion: "0.2（示例）", HostTarget: "demo", AdMajor: 0 };
    case "search": return search(payload as SearchRequest);
    case "detail": return detail(String(p.code));
    case "preview": return preview(String(p.code));
    case "place":
      return {
        Placed: true, Code: p.code, Kind: p.kind === "symbol" ? "Symbol" : "Footprint",
        Name: byCode.get(String(p.code))?.model ?? "",
        AutoAdoptedCodes: [],
        Message: `已放置${p.kind === "symbol" ? "原理图符号" : "PCB 封装"} ${String(p.designator ?? "")}（示例），在画布点击位置；按 Esc 结束放置。`,
      };
    case "download": {
      const part = byCode.get(String(p.code));
      return {
        Code: p.code, Reused: false, Records: part ? [record(part)] : [],
        SymbolName: part?.model ?? "", FootprintName: part?.package ?? "",
        Model3dStatus: "embedded", Model3dLabel: "含 3D", Warning: "",
      };
    }
    case "settings.get": return settingsWrapper();
    case "settings.set": {
      // payload 已是宿主全量形状（bridge 映射层产出）
      demoRawSettings = structuredClone(p.settings) as typeof DEMO_HOST_SETTINGS;
      if (p.updateState) demoUpdateState = { ...demoUpdateState, ...(p.updateState as object) };
      try {
        localStorage.setItem("libris-next-demo-host-settings", JSON.stringify(demoRawSettings));
      } catch { /* ignore */ }
      return settingsWrapper({ LibraryRootChanged: false, LocalRootsChanged: false });
    }
    case "history.get": return { Items: [...demoHistory] };
    case "history.clear": demoHistory = []; return { Items: [] };
    case "openExternal":
      window.open(String(p.url), "_blank", "noopener");
      return { Opened: true, Url: p.url };
    case "log": return { Logged: true };
    case "library.open":
      return { Opened: true, Code: p.code, Kind: p.kind, FilePath: "Documents\\Libris\\Libris.SchLib", Message: "已在 AD 打开库（示例）" };
    case "library.delete":
      return { DeletedCodes: p.codes ?? [], FailedCodes: [], Errors: [], ResidualPaths: [], Versions: [], Cancelled: false, UnifiedError: null };
    case "library.repair":
      return { BackupPath: "Documents\\Libris\\backup（示例）", Message: "已备份并重建已下载总库（示例）" };
    case "library.detect":
      return { Scope: p.scope, Changes: [], Modified: 0, Missing: 0 };
    case "library.adopt":
      return { Scope: p.scope, AdoptedCodes: [], Message: "无待采纳修改（示例）" };
    case "local.scan":
      return { Cancelled: false, Roots: [], IndexPath: "", Records: [], ScannedFiles: 0, CacheHits: 0, Warnings: [] };
    case "dialog.folder":
      return { Cancelled: true, Path: "" };
    case "diagnostics.export":
      return { Cancelled: false, Path: "Libris-diagnostics.zip（示例）" };
    case "update.check":
      return { Available: false, Version: "0.2.0", Release: null };
    default: throw new Error(`未知请求 ${type}`);
  }
}
