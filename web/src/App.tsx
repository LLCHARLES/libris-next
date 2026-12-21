// Libris Next 主界面：三大块（搜索筛选固定 / 列表详情内部滚动 /
// 元件预览固定底部）、E 内凹槽面唯一分界、五抓手、液态玻璃控制层。
// URL 参数（截图直达）：?theme=dark|light&view=settings&section=appearance
//   &state=empty|loading|detail|params|stock|alt|folded|3d&narrow=1&q=关键词
import React, {
  useCallback, useEffect, useMemo, useRef, useState,
} from "react";
import {
  callHost, isDemoMode,
  type PartDetail, type PartSummary, type PreviewData, type SearchFilters,
  type Settings as SettingsType, type SourceTab,
} from "./bridge";
import { DEFAULT_SETTINGS } from "./bridge";
import { Grip } from "./Grip";
import {
  GlassButton, GlassCheckbox, GlassIconButton, GlassSelect, GlassSurface,
  GlassToastStack, MorphLabel, Segmented, type ToastItem,
} from "./liquid-glass/Glass";
import { PreviewBlock } from "./preview/Preview";
import { SettingsPage } from "./Settings";

const params = new URLSearchParams(window.location.search);
const PAGE_SIZE = 20; // 现版口径每页 20

function ProductImage({ detail, index }: { detail: PartDetail; index: number }) {
  const src = detail.images[index];
  if (src) {
    return <img src={src} alt={`${detail.model} 产品图 ${index + 1}/${detail.imageCount}`}
      className="product-img" draggable={false} />;
  }
  // 无真图时占位示意，页码与箭头叠图下
  const hues = ["#2A2A2C", "#33302A", "#26282A", "#2E2A26"];
  return (
    <svg viewBox="0 0 200 150" className="product-svg" role="img"
      aria-label={`${detail.model} 产品图 ${index + 1}/${detail.imageCount}`}>
      <rect width="200" height="150" fill={index % 2 ? "#EFEDE6" : "#F7F5EF"} />
      <g>
        {Array.from({ length: 8 }, (_, i) => (
          <rect key={`l${i}`} x={38} y={28 + i * 12} width={22} height={5} rx={2} fill="#C9CCD1" />
        ))}
        {Array.from({ length: 8 }, (_, i) => (
          <rect key={`r${i}`} x={140} y={28 + i * 12} width={22} height={5} rx={2} fill="#C9CCD1" />
        ))}
        <rect x={58} y={18} width={84} height={114} rx={5} fill={hues[index % hues.length]} />
        <circle cx={72} cy={32} r={4} fill="#E8E4D8" opacity={0.85} />
        <text x={100} y={72} textAnchor="middle" fill="#E8E4D8" fontSize={11}
          fontFamily="Consolas, monospace">{detail.model.slice(0, 16)}</text>
        <text x={100} y={90} textAnchor="middle" fill="#A8A8A3" fontSize={8}
          fontFamily="Consolas, monospace">{detail.package}</text>
        <text x={100} y={140} textAnchor="middle" fill="#73736E" fontSize={8}>
          {detail.code} · 示例图
        </text>
      </g>
    </svg>
  );
}

export default function App() {
  const [settings, setSettings] = useState<SettingsType>(
    () => structuredClone(DEFAULT_SETTINGS),
  );
  // ?theme= 为会话级权威覆盖：只影响显示，不写回设置存储，
  // 避免截图/预览的深色污染后续默认（demo 默认浅色）。
  const urlTheme = params.get("theme");
  const [themeOverride, setThemeOverride] = useState<"dark" | "light" | null>(
    urlTheme === "dark" || urlTheme === "light" ? urlTheme : null,
  );
  const effectiveTheme = themeOverride ?? settings.theme;
  const [view, setView] = useState<"main" | "settings">(
    params.get("view") === "settings" ? "settings" : "main",
  );
  const [narrow, setNarrow] = useState(params.get("narrow") === "1");
  const [panelWidth, setPanelWidth] = useState(900);
  const panelRef = useRef<HTMLDivElement>(null);

  const [source, setSource] = useState<SourceTab>("online");
  const [query, setQuery] = useState(params.get("q") ?? "");
  const [history, setHistory] = useState<string[]>([]);
  const [historyOpen, setHistoryOpen] = useState(false);
  const [historyClosing, setHistoryClosing] = useState(false);
  const [searchFocused, setSearchFocused] = useState(false);
  const [droplet, setDroplet] = useState(false);
  const [filters, setFilters] = useState<Omit<SearchFilters, "source">>({
    category: "", package: "", brand: "", inStock: false, sort: "relevance",
  });
  const [facets, setFacets] = useState<{
    categories: { id: number; label: string; count: number }[];
    packages: { id: number; label: string; count: number }[];
    brands: { id: number; label: string; count: number }[];
  }>({ categories: [], packages: [], brands: [] });
  const [items, setItems] = useState<PartSummary[]>([]);
  const [total, setTotal] = useState(0);
  const [page, setPage] = useState(1);
  const [loading, setLoading] = useState(false);
  const [selected, setSelected] = useState<PartSummary | null>(null);
  const [detail, setDetail] = useState<PartDetail | null>(null);
  const [preview, setPreview] = useState<PreviewData | null>(null);
  const [detailTab, setDetailTab] = useState<"params" | "stock" | "alt">("params");
  const [designator, setDesignator] = useState("");
  const [imageIndex, setImageIndex] = useState(0);
  const [imageZoom, setImageZoom] = useState(false);
  const [zoomClosing, setZoomClosing] = useState(false);
  const closeZoom = useCallback(() => {
    setZoomClosing(true);
    window.setTimeout(() => { setImageZoom(false); setZoomClosing(false); }, 160);
  }, []);
  const [previewMode, setPreviewMode] = useState<"2d" | "3d">(
    params.get("state") === "3d" ? "3d" : "2d",
  );
  const [exposure, setExposure] = useState(1);
  const [toasts, setToasts] = useState<ToastItem[]>([]);
  const toastSeq = useRef(0);
  const [summary, setSummary] = useState("");
  const [status, setStatus] = useState("连接宿主中…");
  const [countdown, setCountdown] = useState<number | null>(null);
  const [placedCheck, setPlacedCheck] = useState(false);
  const [scrollHint, setScrollHint] = useState(false);
  const updateScrollHint = useCallback(() => {
    const el = panelRef.current;
    if (!el) return;
    setScrollHint(el.scrollHeight - el.scrollTop - el.clientHeight > 24);
  }, []);
  useEffect(() => {
    updateScrollHint();
    const t = window.setTimeout(updateScrollHint, 350);
    return () => window.clearTimeout(t);
  });

  // 布局比例（抓手拖动，选完宽窄照常拉、比例保留）
  const [listRatio, setListRatio] = useState(0.46);
  const [previewH, setPreviewH] = useState(164);
  const [folded, setFolded] = useState(params.get("state") === "folded");
  const [previewMounted, setPreviewMounted] = useState(params.get("state") !== "folded");
  const [previewClosing, setPreviewClosing] = useState(false);
  useEffect(() => {
    if (!folded) { setPreviewMounted(true); setPreviewClosing(false); return; }
    if (!previewMounted) return;
    setPreviewClosing(true);
    const t = window.setTimeout(() => {
      setPreviewMounted(false);
      setPreviewClosing(false);
    }, 340);
    return () => window.clearTimeout(t);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [folded]);
  const [headerRatio, setHeaderRatio] = useState(0.5);
  const [imageRatio, setImageRatio] = useState(0.34);
  const [symbolRatio, setSymbolRatio] = useState(0.5);
  const bodyRef = useRef<HTMLDivElement>(null);
  const layoutReady = useRef(false);
  const layoutTouched = useRef(false);
  const touchLayout = useCallback(() => { layoutTouched.current = true; }, []);
  const layoutTimer = useRef(0);
  useEffect(() => {
    if (!layoutReady.current || !layoutTouched.current) return;
    window.clearTimeout(layoutTimer.current);
    layoutTimer.current = window.setTimeout(() => {
      setSettings((cur) => {
        const next = {
          ...cur,
          layout: {
            detailWidth: Math.round((1 - listRatio) * 100),
            previewHeight: Math.round(previewH / 7),
            previewCollapsed: folded,
            detailHeaderHeight: Math.round(headerRatio * 100),
            detailImageWidth: Math.round(imageRatio * 100),
            previewSplitWidth: Math.round(symbolRatio * 100),
          },
        };
        void callHost("settings.set", { settings: next });
        return next;
      });
    }, 600);
  }, [listRatio, previewH, folded, headerRatio, imageRatio, symbolRatio]);
  const detailRef = useRef<HTMLDivElement>(null);

  const mode = panelWidth >= 720 ? "wide" : panelWidth >= 480 ? "narrow" : "stack";
  const stacked = mode !== "wide"; // 560 档同 440 上下堆叠，不硬并排
  const detailOpen = !!selected;
  const dismissToast = useCallback((id: number) => {
    setToasts((ts) => ts.map((t) => (t.id === id ? { ...t, leaving: true } : t)));
    window.setTimeout(
      () => setToasts((ts) => ts.filter((t) => t.id !== id)), 160);
  }, []);
  const notify = useCallback((msg: string) => {
    const id = ++toastSeq.current;
    setToasts((ts) => [...ts.slice(-2), { id, message: msg }]);
    // 页面内吸：面板轻微迎合 toast 落地
    panelRef.current?.animate(
      [{ transform: "scale(1)" }, { transform: "scale(.996)" }, { transform: "scale(1)" }],
      { duration: 420, easing: "cubic-bezier(.22,1,.36,1)" },
    );
    window.setTimeout(() => dismissToast(id), 2400);
  }, [dismissToast]);

  const themeInit = useRef(true);
  // 主题令牌应用（切换带 sweep 波前扫过）
  useEffect(() => {
    document.documentElement.dataset.theme = effectiveTheme;
    if (!themeInit.current && panelRef.current) {
      const el = panelRef.current;
      el.classList.remove("theme-sweep");
      void el.offsetWidth;
      el.classList.add("theme-sweep");
      window.setTimeout(() => el.classList.remove("theme-sweep"), 750);
    }
    themeInit.current = false;
    const root = document.documentElement.style;
    if (settings.background && !themeOverride) root.setProperty("--bg-custom", settings.background);
    else root.removeProperty("--bg-custom");
    if (settings.accent && !themeOverride) root.setProperty("--accent-custom", settings.accent);
    else root.removeProperty("--accent-custom");
  }, [effectiveTheme, settings.background, settings.accent]);

  // 面板宽度（容器断点，非窗口）
  useEffect(() => {
    const el = panelRef.current;
    if (!el) return;
    const ro = new ResizeObserver(() => setPanelWidth(el.getBoundingClientRect().width));
    ro.observe(el);
    return () => ro.disconnect();
  }, []);

  const saveSettings = useCallback((sIn: SettingsType) => {
    // 覆盖期内改其他设置不把覆盖主题写回存储；显式切深浅才解除覆盖
    let s = sIn;
    if (themeOverride && s.theme === themeOverride) {
      s = { ...s, theme: settings.theme };
    } else if (themeOverride) {
      setThemeOverride(null);
    }
    setSettings(s);
    void callHost("settings.set", { settings: s });
  }, [settings.theme, themeOverride]);

  const runSearch = useCallback(async (
    q: string, p: number, src: SourceTab,
    f: Omit<SearchFilters, "source">,
  ) => {
    setLoading(true);
    const r = await callHost("search", {
      query: q, page: p, pageSize: PAGE_SIZE, filters: { ...f, source: src },
    });
    setLoading(false);
    if (!r.ok || !r.result) {
      setSummary(`搜索失败：${r.error ?? "未知错误"}`);
      return;
    }
    const res = r.result as {
      items: PartSummary[]; total: number; page: number;
      warning: string; offlineFallback: boolean;
      facets: typeof facets;
    };
    setItems(res.items);
    setTotal(res.total);
    setPage(res.page);
    setFacets(res.facets);
    setSummary(
      res.warning
      || (res.offlineFallback ? "在线搜索失败，已显示本机已下载条目" : ""),
    );
  }, []);

  const openDetail = useCallback(async (part: PartSummary, tab?: typeof detailTab) => {
    setSelected(part);
    setImageIndex(0);
    setCountdown(null);
    if (tab) setDetailTab(tab);
    const [d, pv] = await Promise.all([
      callHost("detail", { code: part.code }),
      callHost("preview", { code: part.code }),
    ]);
    if (d.ok && d.result) {
      const det = d.result as PartDetail;
      setDetail(det);
      setDesignator(det.designator);
      if (det.alternates.length === 0 && detailTab === "alt") setDetailTab("params");
    } else {
      setSummary(`详情加载失败：${d.error ?? "未知错误"}`);
    }
    if (pv.ok && pv.result) setPreview(pv.result as PreviewData);
  }, [detailTab]);

  // 初始化：ping / 设置 / 历史 / 首搜（含 URL state 直达）
  useEffect(() => {
    (async () => {
      const ping = await callHost("ping");
      setStatus(isDemoMode()
        ? "浏览器预览（示例数据）"
        : ping.ok ? `宿主已连接 ${String(ping.result ?? "")}` : "宿主未响应");
      const s = await callHost("settings.get");
      if (s.ok && s.result) {
        const loaded = s.result as SettingsType;
        setSettings(loaded);
        // 布局比例接契约 Layout 持久化（拉过的比例保留）
        setListRatio(Math.min(0.75, Math.max(0.22, 1 - loaded.layout.detailWidth / 100)));
        setPreviewH(Math.min(460, Math.max(120, loaded.layout.previewHeight * 7)));
        const st = params.get("state");
        if (st === "folded") setFolded(true);
        else if (st === "detail" || st === "params" || st === "stock"
          || st === "alt" || st === "3d") setFolded(false);
        else setFolded(loaded.layout.previewCollapsed);
        setHeaderRatio(loaded.layout.detailHeaderHeight / 100);
        setImageRatio(loaded.layout.detailImageWidth / 100);
        setSymbolRatio(loaded.layout.previewSplitWidth / 100);
        layoutReady.current = true;
      }
      const h = await callHost("history.get");
      const hItems = (h.result as { items?: string[] })?.items;
      if (h.ok && Array.isArray(hItems)) setHistory(hItems.slice(0, 20));
      const state = params.get("state");
      if (state === "empty") {
        setQuery("不存在的器件XYZ");
        await runSearch("不存在的器件XYZ", 1, "online", filters);
        return;
      }
      if (state === "loading") {
        // 截图直达搜索中态：保持 loading（正常使用无此参数）
        setLoading(true);
        return;
      }
      await runSearch(query, 1, "online", filters);
      if (state === "detail" || state === "params" || state === "stock"
        || state === "alt" || state === "3d" || state === "folded") {
        const r = await callHost("search", {
          query: "", page: 1, pageSize: PAGE_SIZE,
          filters: { ...filters, source: "online" },
        });
        const first = (r.result as { items: PartSummary[] })?.items?.[0];
        // alt 态选有替代料的器件（首条即有）
        if (first) {
          await openDetail(first,
            state === "stock" ? "stock" : state === "alt" ? "alt" : "params");
        }
      }
    })();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  // 放置后详情无操作 10 秒倒计时关闭
  useEffect(() => {
    if (countdown === null) return;
    if (countdown <= 0) {
      setSelected(null);
      setDetail(null);
      setCountdown(null);
      return;
    }
    const t = window.setTimeout(() => setCountdown(countdown - 1), 1000);
    return () => window.clearTimeout(t);
  }, [countdown]);

  // Search 层液滴：空框聚焦 2s 出芽提示滴，打字/失焦熔回
  useEffect(() => {
    if (!searchFocused || query) { setDroplet(false); return; }
    const t = window.setTimeout(() => setDroplet(true), 2000);
    return () => window.clearTimeout(t);
  }, [searchFocused, query]);

  const submitSearch = (q: string) => {
    setHistoryOpen(false);
    if (!q.trim() && source === "online") {
      // INPUT_SHAKE：空搜抖动提示（x [0,-2,2,-2,2,0] 200ms）
      const capsule = document.querySelector(".search-capsule") as HTMLElement | null;
      capsule?.animate(
        [{ transform: "translateX(0)" }, { transform: "translateX(-2px)" },
         { transform: "translateX(2px)" }, { transform: "translateX(-2px)" },
         { transform: "translateX(2px)" }, { transform: "translateX(0)" }],
        { duration: 200, easing: "cubic-bezier(.42,0,1,1)" },
      );
    }
    const trimmed = q.trim();
    if (trimmed) {
      setHistory((h) => [trimmed, ...h.filter((x) => x !== trimmed)].slice(0, 20));
    }
    void runSearch(q, 1, source, filters);
  };

  const changeFilters = (patch: Partial<Omit<SearchFilters, "source">>) => {
    const next = { ...filters, ...patch };
    setFilters(next);
    void runSearch(query, 1, source, next);
  };

  const clearFilters = () => {
    const next = {
      category: "", package: "", brand: "", inStock: false,
      sort: "relevance" as const, kind: "all" as const,
      catalogId: undefined, brandId: undefined,
    };
    setFilters(next);
    void runSearch(query, 1, source, next);
  };

  const place = async (kind: "symbol" | "footprint") => {
    if (!detail) return;
    const r = await callHost("place", {
      code: detail.code, kind, designator: designator || detail.designator,
    });
    if (r.ok) {
      notify((r.result as { message?: string })?.message ?? "已放置");
      setPlacedCheck(true);
      window.setTimeout(() => setPlacedCheck(false), 1400);
      setCountdown(10);
    } else {
      setSummary(`放置失败：${r.error ?? "未知错误"}`);
    }
  };

  const copyValue = async (value: string) => {
    try {
      await navigator.clipboard.writeText(value);
      notify(`已复制 ${value}`);
    } catch {
      notify(value);
    }
  };

  // ?motion=demo：分视图自动轮播触发动效（供录帧验证）。
  // 主视图步骤跑完切设置视图跑开关/滑杆，再返回；空步骤自动跳过不空转。
  useEffect(() => {
    if (params.get("motion") !== "demo") return;
    const press = (el: Element | null): boolean => {
      if (!el) return false;
      const r = el.getBoundingClientRect();
      const opts = {
        bubbles: true, clientX: r.left + r.width / 2, clientY: r.top + r.height / 2,
        pointerId: 1,
      };
      el.dispatchEvent(new PointerEvent("pointerenter", opts));
      el.dispatchEvent(new PointerEvent("pointerdown", opts));
      window.setTimeout(() => {
        window.dispatchEvent(new PointerEvent("pointerup", opts));
        (el as HTMLElement).click();
      }, 260);
      return true;
    };
    const mainSteps: (() => boolean)[] = [
      () => press(document.querySelector(".search-submit")),
      () => press(document.querySelectorAll(".source-tabs .glass-seg-item")[1]),
      () => press(document.querySelectorAll(".source-tabs .glass-seg-item")[0]),
      () => press(document.querySelectorAll(".topbar-right .glass-seg-item")[1]),
      () => press(document.querySelectorAll(".topbar-right .glass-seg-item")[0]),
      () => {
        const input = document.querySelector<HTMLInputElement>(".search-capsule input");
        if (!input) return false;
        input.focus();
        return true;
      },
      () => {
        const input = document.querySelector<HTMLInputElement>(".search-capsule input");
        if (!input) return false;
        input.blur();
        return true;
      },
      () => press(document.querySelector(".glass-select-btn")),
      () => press(document.querySelector(".glass-select-item:nth-child(2)")),
      () => press(document.querySelector(".glass-checkbox")),
      () => press(document.querySelector(".glass-checkbox")),
      () => press(document.querySelectorAll(".detail-tabs .glass-seg-item")[1]),
      () => press(document.querySelectorAll(".detail-tabs .glass-seg-item")[2]),
      () => press(document.querySelectorAll(".detail-tabs .glass-seg-item")[0]),
      () => press(document.querySelector(".detail-actions .glass-primary")),
      () => press(document.querySelector(".grip.large")),
      () => press(document.querySelector(".grip.large")),
      // 切设置视图
      () => press(document.querySelector('.topbar-right .glass-icon')),
    ];
    const settingsSteps: (() => boolean)[] = [
      () => press(document.querySelector('[role="switch"]')),
      () => press(document.querySelector('[role="switch"]')),
      () => press(document.querySelectorAll(".settings-nav button")[1]),
      () => {
        const slider = document.querySelector<HTMLInputElement>('.glass-slider-track input');
        if (!slider) return false;
        slider.focus();
        slider.value = String(Number(slider.value) + 2);
        slider.dispatchEvent(new Event("input", { bubbles: true }));
        slider.dispatchEvent(new Event("change", { bubbles: true }));
        return true;
      },
      () => press(document.querySelectorAll(".settings-nav button")[0]),
      () => press(document.querySelector(".settings-head .glass-btn")),
    ];
    let phase: "main" | "settings" = params.get("view") === "settings"
      ? "settings" : "main";
    let i = 0;
    const timer = window.setInterval(() => {
      const steps = phase === "main" ? mainSteps : settingsSteps;
      // 跳过当前视图不存在的步骤，避免空转
      for (let guard = 0; guard < steps.length; guard++) {
        if (i >= steps.length) {
          phase = phase === "main" ? "settings" : "main";
          i = 0;
          break;
        }
        const acted = steps[i]();
        i += 1;
        if (acted) break;
      }
    }, 1100);
    return () => window.clearInterval(timer);
  }, []);

  const totalPages = Math.max(1, Math.ceil(total / PAGE_SIZE));
  const showExtraCols = !detailOpen && mode === "wide";
  const effectiveListRatio = showExtraCols ? Math.max(listRatio, 0.64)
    : mode === "narrow" && !detailOpen ? Math.max(listRatio, 0.58) : listRatio;
  const bodyWidth = bodyRef.current?.getBoundingClientRect().width ?? 800;

  const grip1 = (
    <Grip orientation="vertical" label="列表与详情分割"
      onDrag={(d) => { touchLayout(); setListRatio((r) =>
        Math.min(0.75, Math.max(0.22, r + d / Math.max(bodyWidth, 1)))); }}
      onReset={() => { touchLayout(); setListRatio(0.46); }} />
  );
  const grip5 = (
    <Grip orientation={stacked ? "horizontal" : "vertical"} label="符号与封装分割"
      onDrag={(d) => { touchLayout(); setSymbolRatio((r) =>
        Math.min(0.8, Math.max(0.2, r + d / Math.max(panelWidth - 32, 1)))); }}
      onReset={() => { touchLayout(); setSymbolRatio(0.5); }} />
  );

  const basicRows: [string, string][] = detail ? [
    ["立创编号", detail.code],
    ["品牌", detail.brand],
    ["型号", detail.model],
    ["封装", detail.package],
    ["描述", detail.description],
  ] : [];

  return (
    <div
      ref={panelRef}
      className={`panel mode-${mode}${narrow ? " force-narrow" : ""}`}
      data-theme={effectiveTheme}
      onScroll={updateScrollHint}
    >
      <div className="ambient" aria-hidden="true" />
      {view === "settings" ? (
        <SettingsPage
          settings={{ ...settings, theme: effectiveTheme }}
          onChange={saveSettings}
          onBack={() => setView("main")}
          notify={notify}
          section={params.get("section") ?? undefined}
        />
      ) : (
        <>
          {/* 顶部：来源页签 + 宽窄切换（面板顶部）+ 设置入口 */}
          <header className="topbar">
            <nav className="source-tabs" aria-label="器件来源">
              <Segmented variant="tabs" ariaLabel="器件来源"
                options={[
                  { value: "online" as SourceTab, label: "在线库" },
                  { value: "local" as SourceTab, label: "本地库" },
                  { value: "downloaded" as SourceTab, label: "已下载" },
                ]}
                value={source}
                onChange={(id) => {
                  setSource(id);
                  void runSearch(query, 1, id, filters);
                }} />
            </nav>
            <div className="topbar-right">
              <Segmented ariaLabel="布局宽窄"
                options={[{ value: "wide", label: "宽屏" }, { value: "narrow", label: "窄屏" }]}
                value={narrow || panelWidth < 720 ? "narrow" : "wide"}
                onChange={(v) => setNarrow(v === "narrow")} />
              <GlassIconButton label="设置" onClick={() => setView("settings")}>
                <svg viewBox="0 0 24 24" width="17" height="17" fill="none" stroke="currentColor" strokeWidth="2">
                  <circle cx="12" cy="12" r="3.2" />
                  <path d="M19 12a7 7 0 0 0-.1-1.2l2-1.6-2-3.4-2.4 1a7 7 0 0 0-2-1.2L14 3h-4l-.5 2.6a7 7 0 0 0-2 1.2l-2.4-1-2 3.4 2 1.6A7 7 0 0 0 5 12c0 .4 0 .8.1 1.2l-2 1.6 2 3.4 2.4-1a7 7 0 0 0 2 1.2L10 21h4l.5-2.6a7 7 0 0 0 2-1.2l2.4 1 2-3.4-2-1.6c.1-.4.1-.8.1-1.2Z" />
                </svg>
              </GlassIconButton>
            </div>
          </header>

          {/* 第一块：搜索与筛选（固定） */}
          <section className="block-search" aria-label="搜索与筛选">
            <div className="search-row">
              <div className="search-capsule">
                <GlassSurface radius={999} tint={0.08} />
                <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true">
                  <circle cx="11" cy="11" r="7" /><path d="m20 20-3.5-3.5" />
                </svg>
                <input
                  value={query}
                  placeholder="搜索型号 / C 编号 / 品牌"
                  aria-label="搜索"
                  onChange={(e) => setQuery(e.target.value)}
                  onFocus={() => { setHistoryOpen(true); setSearchFocused(true); }}
                  onBlur={() => {
                    setSearchFocused(false);
                    setDroplet(false);
                    setHistoryClosing(true);
                    window.setTimeout(() => {
                      setHistoryOpen(false);
                      setHistoryClosing(false);
                    }, 150);
                  }}
                  onKeyDown={(e) => { if (e.key === "Enter") submitSearch(query); }}
                />
                {query && (
                  <button type="button" className="search-clear-droplet"
                    aria-label="清除搜索" title="清除"
                    onMouseDown={(e) => { e.preventDefault(); setQuery(""); }}>
                    ✕
                  </button>
                )}
                {loading && <span className="search-spinner" aria-label="搜索中" />}
                {droplet && !history.length && (
                  <span className="search-droplet" aria-hidden="true">
                    输入型号 / C 编号开始搜索
                  </span>
                )}
                {historyOpen && history.length > 0 && (
                  <div className={`history-dropdown${historyClosing ? " closing" : ""}`} role="listbox" aria-label="历史搜索">
                    <span className="history-title">
                      最近搜索
                      <button type="button" className="history-clear"
                        onMouseDown={async (e) => {
                          e.preventDefault();
                          await callHost("history.clear");
                          setHistory([]);
                        }}>
                        清空
                      </button>
                    </span>
                    {history.slice(0, 20).map((h) => (
                      <button key={h} type="button" role="option" aria-selected="false"
                        onMouseDown={(e) => { e.preventDefault(); setQuery(h); submitSearch(h); }}>
                        {h}
                      </button>
                    ))}
                  </div>
                )}
              </div>
              <GlassButton variant="primary" className="search-submit"
                onClick={() => submitSearch(query)}>
                <MorphLabel text={loading ? "搜索中" : "搜索"} />
              </GlassButton>
            </div>
            <div className="filter-row">
              <GlassSelect label="分类筛选" value={filters.category}
                options={[{ value: "", label: "全部分类" },
                  ...facets.categories.map((c) => ({
                    value: c.label, label: `${c.label}（${c.count}）`,
                  }))]}
                onChange={(v) => {
                  const f = facets.categories.find((x) => x.label === v);
                  changeFilters({ category: v, catalogId: f?.id });
                }} />
              <GlassSelect label="封装筛选" value={filters.package}
                options={[{ value: "", label: "全部封装" },
                  ...facets.packages.map((c) => ({
                    value: c.label, label: `${c.label}（${c.count}）`,
                  }))]}
                onChange={(v) => changeFilters({ package: v })} />
              <GlassSelect label="品牌筛选" value={filters.brand}
                options={[{ value: "", label: "全部品牌" },
                  ...facets.brands.map((c) => ({
                    value: c.label, label: `${c.label}（${c.count}）`,
                  }))]}
                onChange={(v) => {
                  const f = facets.brands.find((x) => x.label === v);
                  changeFilters({ brand: v, brandId: f?.id });
                }} />
              {source !== "online" && (
                <GlassSelect label="类型筛选" value={filters.kind ?? "all"}
                  options={[
                    { value: "all", label: "全部类型" },
                    { value: "symbol", label: "原理图符号" },
                    { value: "footprint", label: "PCB 封装" },
                  ]}
                  onChange={(v) => changeFilters({
                    kind: v as "all" | "symbol" | "footprint",
                  })} />
              )}
              <GlassSelect label="排序" value={filters.sort}
                options={[
                  { value: "relevance", label: "相关性排序" },
                  { value: "stock", label: "库存从高到低（本页）" },
                  { value: "price", label: "价格从低到高（本页）" },
                  { value: "model", label: "型号排序（本页）" },
                ]}
                onChange={(v) => changeFilters({
                  sort: v as SearchFilters["sort"],
                })} />
              <GlassCheckbox label="有库存" checked={filters.inStock}
                onChange={(v) => changeFilters({ inStock: v })} />
              <GlassButton onClick={clearFilters}>清除</GlassButton>
              <GlassIconButton label="在线筛选与工具栏设置"
                onClick={() => notify("筛选类别与工具栏配置（宿主执行）")}>
                <svg viewBox="0 0 24 24" width="15" height="15" fill="none" stroke="currentColor" strokeWidth="2">
                  <path d="M3 5h18l-7 8v5l-4 2v-7L3 5Z" />
                </svg>
              </GlassIconButton>
            </div>
          </section>

          {/* 第二块：列表与详情（E 内凹槽面，内部滚动） */}
          <main className="block-body" ref={bodyRef}>
            <section
              className="list-pane"
              style={stacked ? undefined : { flex: `0 0 calc(${(effectiveListRatio * 100).toFixed(2)}% - 4px)` }}
              aria-label="搜索结果"
            >
              <div className="list-scroll">
                <table className={`result-table${showExtraCols ? "" : " compact"}`}>
                  <colgroup>
                    <col className="col-model" /><col className="col-brand" />
                    <col className="col-package" />
                    {showExtraCols && <><col className="col-status" /><col className="col-code" /></>}
                  </colgroup>
                  <thead>
                    <tr>
                      <th>型号</th><th>品牌</th><th>封装</th>
                      {showExtraCols && <><th>器件状态</th><th>立创编号</th></>}
                    </tr>
                  </thead>
                  <tbody>
                    {loading && (
                      <tr><td colSpan={5} className="list-state">搜索中…</td></tr>
                    )}
                    {!loading && items.length === 0 && (
                      <tr><td colSpan={5} className="list-state">没有找到元件</td></tr>
                    )}
                    {items.map((item) => (
                      <tr key={item.code}
                        className={selected?.code === item.code ? "on" : ""}
                        aria-selected={selected?.code === item.code}
                        onClick={() => void openDetail(item)}
                        onDoubleClick={() => {
                          void openDetail(item).then(() => place("symbol"));
                        }}>
                        <td className="model" title={item.model}>{item.model}</td>
                        <td className="brand" title={item.brand}>{item.brand}</td>
                        <td className="package" title={item.package}>{item.package}</td>
                        {showExtraCols && (
                          <>
                            <td><span className={`status-tag s-${item.status}`}>{item.status}</span></td>
                            <td className="code">{item.code}</td>
                          </>
                        )}
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
              <div className="paging">
                <GlassButton disabled={page <= 1 || loading}
                  onClick={() => void runSearch(query, page - 1, source, filters)}>
                  上一页
                </GlassButton>
                <span className="paging-text">
                  第 {page} / {totalPages} 页 · 共 {total} 个结果
                </span>
                <GlassButton disabled={page >= totalPages || loading}
                  onClick={() => void runSearch(query, page + 1, source, filters)}>
                  下一页
                </GlassButton>
              </div>
            </section>

            {!stacked && grip1}

            <section
              className={`detail-pane${detailOpen ? "" : " empty"}`}
              ref={detailRef}
              aria-label="器件详情"
              onPointerDown={() => { if (countdown !== null) setCountdown(10); }}
              onKeyDown={() => { if (countdown !== null) setCountdown(10); }}
            >
              {!detail ? (
                <div className="detail-empty">
                  <p>{stacked ? "从上方列表选择器件查看详情" : "从左侧列表选择器件查看详情"}</p>
                  <p className="faint">参数规格、库存价格、替代料</p>
                </div>
              ) : (
                <>
                  <div className="detail-header"
                    style={{ flex: `0 1 ${(headerRatio * 100).toFixed(1)}%` }}>
                    <div className="detail-title-row">
                      <div className="detail-title-text">
                        <h2>{detail.model}</h2>
                        <p className="detail-meta">
                          {detail.brand} · {detail.package}
                        </p>
                      </div>
                      {countdown !== null && (
                        <span className="countdown" role="timer">
                          {countdown}s 后关闭详情
                        </span>
                      )}
                      <GlassIconButton label="关闭详情"
                        onClick={() => { setSelected(null); setDetail(null); setCountdown(null); }}>
                        ✕
                      </GlassIconButton>
                    </div>
                    <div className="detail-head-body">
                      <div className="detail-image"
                        style={{ flex: `0 0 ${(imageRatio * 100).toFixed(1)}%` }}>
                        <button type="button" className="image-main"
                          aria-label="器件图片（点击放大）"
                          onClick={() => setImageZoom(true)}>
                          <ProductImage detail={detail} index={imageIndex} />
                        </button>
                        <div className="image-nav">
                          <GlassIconButton label="上一张产品图"
                            onClick={() => setImageIndex(
                              (imageIndex - 1 + detail.imageCount) % detail.imageCount)}>
                            ‹
                          </GlassIconButton>
                          <span className="image-page">{imageIndex + 1}/{detail.imageCount}</span>
                          <GlassIconButton label="下一张产品图"
                            onClick={() => setImageIndex((imageIndex + 1) % detail.imageCount)}>
                            ›
                          </GlassIconButton>
                        </div>
                      </div>
                      <Grip orientation="vertical" label="产品图与信息列分割"
                        onDrag={(d) => { touchLayout(); setImageRatio((r) =>
                          Math.min(0.7, Math.max(0.2, r + d / Math.max(panelWidth * 0.5, 1)))); }}
                        onReset={() => { touchLayout(); setImageRatio(0.34); }} />
                      <div className="detail-info">
                        <dl className="basic-grid">
                          {basicRows.map(([label, value]) => (
                            <React.Fragment key={label}>
                              <dt>{label}</dt>
                              <dd>
                                <button type="button" className={`copy-value${label === "描述" ? " wrap" : ""}`}
                                  title="点击复制" onClick={() => void copyValue(value)}>
                                  {value}
                                </button>
                              </dd>
                            </React.Fragment>
                          ))}
                          <dt>Designator</dt>
                          <dd className="designator-row">
                            <input
                              aria-label="Designator（可编辑）"
                              value={designator}
                              onChange={(e) => setDesignator(e.target.value)}
                              onBlur={() => {
                                if (!designator.trim()) setDesignator(detail.designator);
                                else notify(`Designator 已改为 ${designator}，放置时生效`);
                              }}
                              onKeyDown={(e) => {
                                if (e.key === "Enter") (e.target as HTMLInputElement).blur();
                              }}
                            />
                            <span className="faint">来源 {detail.designator}</span>
                          </dd>
                        </dl>
                        <p className="feature-text">{detail.feature}</p>
                        <p className="tag-row">{detail.tags.join("，")}</p>
                        {/* 数据手册/立创商城：现版位置——基本信息下方两块平分 */}
                        {detail.resources.length > 0 && (
                          <p className="resource-row">
                            {detail.resources.map((r) => (
                              <span key={r.key} className="resource-tag"
                                title={`${r.name}：${r.state}`}>
                                {r.name} · {r.localLabel || r.state}
                              </span>
                            ))}
                          </p>
                        )}
                        <div className="link-row">
                          <GlassButton variant="link"
                            disabled={!detail.datasheetUrl}
                            onClick={() => void callHost("openExternal", { url: detail.datasheetUrl })}>
                            ▤ 数据手册
                          </GlassButton>
                          <GlassButton variant="link"
                            disabled={!detail.shopUrl}
                            onClick={() => void callHost("openExternal", { url: detail.shopUrl })}>
                            ↗ 立创商城
                          </GlassButton>
                        </div>
                      </div>
                    </div>
                  </div>

                  <Grip orientation="horizontal" label="详情图头与页签内容分割"
                    onDrag={(d) => { touchLayout(); setHeaderRatio((r) =>
                      Math.min(0.8, Math.max(0.28, r + d / 420))); }}
                    onReset={() => { touchLayout(); setHeaderRatio(0.5); }} />

                  <div className="detail-tabs">
                    <Segmented variant="tabs" ariaLabel="详情页签"
                      options={[
                        { value: "params" as const, label: "参数规格" },
                        { value: "stock" as const, label: "库存与价格" },
                        ...(detail.alternates.length > 0
                          ? [{ value: "alt" as const, label: "替代料" }] : []),
                      ]}
                      value={detailTab}
                      onChange={setDetailTab} />
                  </div>

                  <div className="detail-tab-body">
                    {detailTab === "params" && (
                      <table className="spec-table">
                        <tbody>
                          {detail.params.map((row, i) => (
                            <React.Fragment key={i}>
                              {(i === 0 || detail.params[i - 1].group !== row.group) && (
                                <tr className="group-row"><td colSpan={2}>{row.group}</td></tr>
                              )}
                              <tr>
                                <th>{row.name}</th>
                                <td>{row.value ?? "—"}</td>
                              </tr>
                            </React.Fragment>
                          ))}
                        </tbody>
                      </table>
                    )}
                    {detailTab === "stock" && (
                      <table className="spec-table">
                        <tbody>
                          {detail.stockRows.map((row, i) => (
                            <tr key={i}>
                              <th>{row.name}</th>
                              <td>{row.value ?? "—"}</td>
                            </tr>
                          ))}
                        </tbody>
                      </table>
                    )}
                    {detailTab === "alt" && (
                      <table className="spec-table alt-table">
                        <thead>
                          <tr><th>型号</th><th>品牌</th><th>封装</th><th>库存</th><th>单价</th></tr>
                        </thead>
                        <tbody>
                          {detail.alternates.map((alt) => (
                            <tr key={alt.code} title="双击查看替代料"
                              onDoubleClick={() => {
                                setQuery(alt.code);
                                void runSearch(alt.code, 1, source, filters);
                                void openDetail({
                                  code: alt.code, model: alt.model, brand: alt.brand,
                                  package: alt.package, category: detail.category,
                                  description: alt.note, stock: alt.stock,
                                  price: alt.price, status: "未下载",
                                  designator: detail.designator,
                                });
                              }}>
                              <td className="model">{alt.model}</td>
                              <td>{alt.brand}</td>
                              <td>{alt.package}</td>
                              <td>{alt.stock?.toLocaleString() ?? "—"}</td>
                              <td>{alt.price != null ? `¥${alt.price}` : "—"}</td>
                            </tr>
                          ))}
                        </tbody>
                      </table>
                    )}
                  </div>

                  <div className="detail-actions">
                    <GlassButton variant="primary"
                      className={placedCheck ? "pulse-check" : ""}
                      onClick={() => void place("symbol")}>
                      {placedCheck ? (
                        <span className="placed-check">
                          <svg viewBox="0 0 24 24" width="15" height="15" fill="none"
                            stroke="currentColor" strokeWidth="2.8" aria-hidden="true">
                            <path className="check-draw drawn" d="m4 12.5 5 5L20 6.5" />
                          </svg>
                          已放置
                        </span>
                      ) : "放置原理图符号"}
                    </GlassButton>
                    <GlassButton onClick={() => void place("footprint")}>
                      放置 PCB 封装
                    </GlassButton>
                    <GlassButton onClick={async () => {
                      const r = await callHost("library.open", { code: detail.code, kind: "symbol" });
                      notify(r.ok
                        ? String((r.result as { message?: string })?.message ?? "已打开库")
                        : `打开失败：${r.error}`);
                    }}>
                      打开库
                    </GlassButton>
                    <GlassButton onClick={async () => {
                      const r = await callHost("download", { code: detail.code });
                      notify(r.ok
                        ? ((r.result as { message?: string })?.message ?? "已下载")
                        : `下载失败：${r.error}`);
                    }}>
                      下载器件
                    </GlassButton>
                  </div>
                </>
              )}
            </section>
          </main>

          {/* 大抓手：单击折叠/展开，拖动调预览高，折叠态拖动自动展开 */}
          <Grip orientation="horizontal" large label="主体与预览分割"
            expanded={!folded}
            onClickToggle={() => { touchLayout(); setFolded((f) => !f); }}
            onDrag={(d) => {
              touchLayout();
              if (folded) setFolded(false);
              setPreviewH((h) => Math.min(460, Math.max(120, h - d)));
            }}
            onReset={() => { touchLayout(); setPreviewH(164); setFolded(false); }} />

          {/* 第三块：元件预览（固定底部） */}
          {previewMounted && (
            <section className={`block-preview${previewClosing ? " folding" : ""}`} aria-label="元件预览"
              style={{ height: previewClosing ? 0
                : stacked ? previewH * 1.7 : previewH }}>
              <div className="preview-head">
                <span>元件预览{preview ? ` · ${preview.code}` : ""}</span>
                <span className="faint">滚轮缩放 · 拖动平移 · 双击复位</span>
              </div>
              <div className="preview-frames"
                style={{ "--symbol-ratio": symbolRatio } as React.CSSProperties}>
                <PreviewBlock
                  data={preview}
                  appearance={settings.appearance}
                  mode={previewMode}
                  setMode={setPreviewMode}
                  grip5={grip5}
                  stacked={stacked}
                  exposure={exposure}
                  setExposure={setExposure}
                />
              </div>
            </section>
          )}

          {/* summary：无文字整行收起，有提示才占 24px */}
          {summary && <div className="summary" role="status">{summary}</div>}
          <footer className="statusbar">
            <span>{status}</span>
            <span className="faint">
              {loading ? "搜索中…" : `共 ${total} 个结果`}
            </span>
          </footer>
        </>
      )}

      {imageZoom && detail && (
        <div className={`image-zoom${zoomClosing ? " closing" : ""}`} role="dialog" aria-label="产品图放大"
          onClick={closeZoom}>
          <div className="image-zoom-card" onClick={(e) => e.stopPropagation()}>
            <ProductImage detail={detail} index={imageIndex} />
            <div className="image-nav">
              <GlassIconButton label="上一张"
                onClick={() => setImageIndex(
                  (imageIndex - 1 + detail.imageCount) % detail.imageCount)}>‹</GlassIconButton>
              <span>{imageIndex + 1}/{detail.imageCount}</span>
              <GlassIconButton label="下一张"
                onClick={() => setImageIndex((imageIndex + 1) % detail.imageCount)}>›</GlassIconButton>
              <GlassButton onClick={closeZoom}>关闭</GlassButton>
            </div>
          </div>
        </div>
      )}

      {scrollHint && stacked && (
        <div className="scroll-hint" aria-hidden="true">
          <span>{view === "settings" ? "向下滚动查看更多设置" : "向下滚动查看详情与预览"}</span>
          <svg viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" strokeWidth="2.4">
            <path d="m5 9 7 7 7-7" />
          </svg>
        </div>
      )}
      <GlassToastStack toasts={toasts} onDismiss={dismissToast} />
    </div>
  );
}
