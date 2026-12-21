// 元件预览双框：符号（白底连续网格）/ 封装 2D·3D 切换。
// 滚轮缩放、拖动平移、双击复位；引脚↔焊盘 hover/点击锁定交叉探测；
// 工具钮玻璃；尺寸标注开关；多单元切换。3D 用 three（现版 preview3d 思路）。
import React, { useEffect, useMemo, useRef, useState } from "react";
import type { PreviewData, SymbolAppearance } from "../bridge";
import { GlassIconButton, GlassSlider } from "../liquid-glass/Glass";
import {
  buildPinIndex, buildSymbolNodes, decimateFaces, fitView, footprintBounds,
  padRadius, probePin, symbolBounds, symbolPalette, viewBoxFor, zoomViewAt,
  type View,
} from "./geometry";

function useStageSize() {
  const ref = useRef<HTMLDivElement>(null);
  const [size, setSize] = useState({ w: 320, h: 180 });
  useEffect(() => {
    const el = ref.current;
    if (!el) return;
    const ro = new ResizeObserver(() => {
      const r = el.getBoundingClientRect();
      if (r.width > 10 && r.height > 10) setSize({ w: r.width, h: r.height });
    });
    ro.observe(el);
    return () => ro.disconnect();
  }, []);
  return { ref, size };
}

function usePanZoom(fit: () => View, deps: unknown[]) {
  const [view, setView] = useState<View | null>(null);
  const drag = useRef<{ x: number; y: number; moved: boolean } | null>(null);
  useEffect(() => { setView(null); }, deps); // eslint-disable-line react-hooks/exhaustive-deps
  return { view, setView, drag, fit };
}

export function SymbolPane({
  data, appearance, highlight, onProbe, unitIndex,
}: {
  data: PreviewData;
  appearance: SymbolAppearance;
  highlight: Set<string>;
  onProbe: (number: string | null, lock: boolean) => void;
  unitIndex: number;
}) {
  const { ref, size } = useStageSize();
  const unit = data.symbol.units[unitIndex] ?? data.symbol.units[0];
  const bounds = useMemo(() => symbolBounds(unit), [unit]);
  const { view, setView, drag } = usePanZoom(
    () => fitView(bounds, size.w, size.h), [data.code, unitIndex],
  );
  const v = view ?? fitView(bounds, size.w, size.h);
  const pal = symbolPalette(appearance);
  const nodes = useMemo(
    () => buildSymbolNodes(unit, data.designator, appearance, highlight),
    [unit, data.designator, appearance, highlight],
  );
  const fontScale = appearance.pinNameSize / 9;

  return (
    <div
      ref={ref}
      className="preview-stage symbol-stage"
      onWheel={(e) => {
        const rect = (e.currentTarget as HTMLDivElement).getBoundingClientRect();
        setView(zoomViewAt(v, size.w, size.h, e.clientX - rect.left, e.clientY - rect.top,
          e.deltaY < 0 ? 1.12 : 1 / 1.12));
      }}
      onPointerDown={(e) => {
        drag.current = { x: e.clientX, y: e.clientY, moved: false };
        (e.currentTarget as HTMLDivElement).setPointerCapture(e.pointerId);
      }}
      onPointerMove={(e) => {
        const d = drag.current;
        if (!d) return;
        const dx = e.clientX - d.x;
        const dy = e.clientY - d.y;
        if (Math.abs(dx) + Math.abs(dy) > 3) d.moved = true;
        if (d.moved) {
          setView({ ...v, cx: v.cx - dx / v.scale, cy: v.cy + dy / v.scale });
          drag.current = { x: e.clientX, y: e.clientY, moved: true };
        }
      }}
      onPointerUp={() => { drag.current = null; }}
      onDoubleClick={() => setView(null)}
    >
      <svg viewBox={viewBoxFor(v, size.w, size.h)} className="preview-svg" role="img"
        aria-label={`原理图符号 ${data.model}`}>
        {nodes.map((n, i) => {
          if (n.kind === "rect") return (
            <rect key={i} x={n.x} y={n.y} width={n.w} height={n.h} rx={n.rx}
              fill={n.fill} stroke={n.stroke} strokeWidth={n.sw} />
          );
          if (n.kind === "circle") return (
            <circle key={i} cx={n.cx} cy={n.cy} r={n.r}
              fill={n.fill} stroke={n.stroke} strokeWidth={n.sw} />
          );
          if (n.kind === "ellipse") return (
            <ellipse key={i} cx={n.cx} cy={n.cy} rx={n.rx} ry={n.ry}
              fill={n.fill} stroke={n.stroke} strokeWidth={n.sw} />
          );
          if (n.kind === "polyline") return (
            <polyline key={i} points={n.points} fill={n.fill}
              stroke={n.stroke} strokeWidth={n.sw} />
          );
          if (n.kind === "text") {
            const isModel = n.text === data.model;
            if (isModel && !appearance.showModel) return null;
            return (
              <text key={i} x={n.x} y={n.y} fontSize={n.size * (appearance.designatorSize / 10)}
                fill={n.fill} textAnchor={n.anchor} fontFamily={appearance.font}>{n.text}</text>
            );
          }
          if (n.kind === "pintext") {
            const hideName = appearance.hideSamePinName && n.name === n.number;
            return (
              <g key={i} className="pintext">
                {!hideName && (
                  <text x={n.nameX} y={n.nameY} fontSize={1.35 * fontScale}
                    fill={pal.text} textAnchor={n.anchor} dominantBaseline="middle"
                    fontFamily={appearance.font}>{n.name}</text>
                )}
                <text x={n.numX} y={n.numY} fontSize={1.15 * (appearance.pinNumberSize / 8)}
                  fill={pal.pinNumber} textAnchor={n.anchor}
                  fontFamily={appearance.font}>{n.number}</text>
              </g>
            );
          }
          // pin
          return (
            <g key={i}
              className={`pin${n.highlighted ? " hot" : ""}`}
              onPointerEnter={() => onProbe(n.number, false)}
              onPointerLeave={() => onProbe(null, false)}
              onClick={(e) => { e.stopPropagation(); onProbe(n.number, true); }}
            >
              <line x1={n.x1} y1={n.y1} x2={n.x2} y2={n.y2}
                stroke={n.highlighted ? "#C0392B" : pal.pin}
                strokeWidth={n.highlighted ? 0.55 : 0.3} />
              <circle cx={n.x1} cy={n.y1} r={0.55}
                fill={n.highlighted ? "#C0392B" : "none"}
                stroke={pal.pin} strokeWidth={0.22} />
              {n.inverted && (
                <circle cx={n.x2} cy={n.y2} r={0.85} fill="#FFF"
                  stroke={pal.pin} strokeWidth={0.26} />
              )}
              {n.clock && (
                <polygon
                  points={`${n.x2},${n.y2 - 1.1} ${n.x2},${n.y2 + 1.1} ${n.x2 + (Math.cos(n.angle * Math.PI / 180) < 0 ? 1.5 : -1.5)},${n.y2}`}
                  fill="none" stroke={pal.pin} strokeWidth={0.26} />
              )}
            </g>
          );
        })}
      </svg>
    </div>
  );
}

export function FootprintPane({
  data, highlight, onProbe, showDimensions,
}: {
  data: PreviewData;
  highlight: Set<string>;
  onProbe: (number: string | null, lock: boolean) => void;
  showDimensions: boolean;
}) {
  const { ref, size } = useStageSize();
  const bounds = useMemo(() => footprintBounds(data), [data]);
  const { view, setView, drag } = usePanZoom(
    () => fitView(bounds, size.w, size.h), [data.code],
  );
  const v = view ?? fitView(bounds, size.w, size.h);
  const fp = data.footprint;

  return (
    <div
      ref={ref}
      className="preview-stage footprint-stage"
      onWheel={(e) => {
        const rect = (e.currentTarget as HTMLDivElement).getBoundingClientRect();
        setView(zoomViewAt(v, size.w, size.h, e.clientX - rect.left, e.clientY - rect.top,
          e.deltaY < 0 ? 1.12 : 1 / 1.12));
      }}
      onPointerDown={(e) => {
        drag.current = { x: e.clientX, y: e.clientY, moved: false };
        (e.currentTarget as HTMLDivElement).setPointerCapture(e.pointerId);
      }}
      onPointerMove={(e) => {
        const d = drag.current;
        if (!d) return;
        const dx = e.clientX - d.x;
        const dy = e.clientY - d.y;
        if (Math.abs(dx) + Math.abs(dy) > 3) d.moved = true;
        if (d.moved) {
          setView({ ...v, cx: v.cx - dx / v.scale, cy: v.cy + dy / v.scale });
          drag.current = { x: e.clientX, y: e.clientY, moved: true };
        }
      }}
      onPointerUp={() => { drag.current = null; }}
      onDoubleClick={() => setView(null)}
    >
      <svg viewBox={viewBoxFor(v, size.w, size.h)} className="preview-svg" role="img"
        aria-label={`PCB 封装 ${data.package}`}>
        {fp.regions.map((rg, i) => (
          <polygon key={`rg${i}`}
            points={rg.points.map(([x, y]) => `${x},${-y}`).join(" ")}
            fill="rgba(155,196,226,0.18)" stroke="#9BC4E2" strokeWidth={0.06} />
        ))}
        {fp.rectangles.map((rc, i) => (
          <rect key={`rc${i}`} x={rc.x} y={-(rc.y + rc.h)} width={rc.w} height={rc.h}
            fill="none" stroke="#F5E814" strokeWidth={0.1} />
        ))}
        {fp.tracks.map((t, i) => (
          <polyline key={`tr${i}`} points={t.points.map(([x, y]) => `${x},${-y}`).join(" ")}
            fill="none" stroke={t.layer === 2 ? "#2E7DFF" : "#F5E814"}
            strokeWidth={Math.max(t.width ?? 0.12, 0.08)} />
        ))}
        {fp.lines.map((l, i) => (
          <polyline key={`l${i}`} points={l.points.map(([x, y]) => `${x},${-y}`).join(" ")}
            fill="none" stroke="#F5E814" strokeWidth={0.12} />
        ))}
        {fp.circles.map((c, i) => (
          <circle key={`c${i}`} cx={c.x} cy={-c.y} r={c.r}
            fill="none" stroke="#F5E814" strokeWidth={0.12} />
        ))}
        {fp.pads.map((pad, i) => {
          const hot = highlight.has(pad.number);
          return (
            <g key={`p${i}`} className={`pad${hot ? " hot" : ""}`}
              onPointerEnter={() => onProbe(pad.number, false)}
              onPointerLeave={() => onProbe(null, false)}
              onClick={(e) => { e.stopPropagation(); onProbe(pad.number, true); }}
            >
              {pad.points && pad.points.length > 2 ? (
                <polygon
                  points={pad.points.map(([x, y]) => `${x},${-y}`).join(" ")}
                  fill={hot ? "#E4572E" : "#FF2020"} stroke="#050607" strokeWidth={0.06} />
              ) : (
              <rect
                x={pad.x - pad.w / 2} y={-(pad.y + pad.h / 2)}
                width={pad.w} height={pad.h} rx={padRadius(pad)}
                fill={hot ? "#E4572E" : pad.layer === 2 ? "#2E7DFF" : (pad.hole ?? 0) > 0 ? "#D9B43B" : "#FF2020"}
                stroke={hot ? "#FFF" : "#050607"} strokeWidth={0.06}
                transform={pad.rotation ? `rotate(${pad.rotation} ${pad.x} ${-pad.y})` : undefined}
              />
              )}
              {(pad.hole ?? 0) > 0 && (
                <circle cx={pad.x} cy={-pad.y} r={(pad.hole ?? 0) / 2}
                  fill="#050607" stroke="#D9B43B" strokeWidth={0.06} />
              )}
              <text x={pad.x} y={-pad.y} fontSize={Math.min(pad.w, pad.h) * 0.62}
                fill="#FFF" stroke="#050607" strokeWidth={0.08} textAnchor="middle" dominantBaseline="middle">
                {pad.number}
              </text>
            </g>
          );
        })}
        {fp.holes.map((h, i) => (
          <g key={`h${i}`}>
            <circle cx={h.x} cy={-h.y} r={h.diameter / 2}
              fill="#050607" stroke="#D9B43B" strokeWidth={0.08} />
            {(h.length ?? 0) > h.diameter && (
              <rect x={h.x - (h.length ?? 0) / 2} y={-h.y - h.diameter / 2}
                width={h.length} height={h.diameter} rx={h.diameter / 2}
                fill="#050607" stroke="#D9B43B" strokeWidth={0.08}
                transform={h.angle ? `rotate(${-h.angle} ${h.x} ${-h.y})` : undefined} />
            )}
          </g>
        ))}
        {fp.texts.map((t, i) => (
          <text key={`t${i}`} x={t.x} y={-t.y} fontSize={t.size ?? 1.2}
            fill="#E8E4D8" textAnchor="middle">{t.text}</text>
        ))}
        {showDimensions && (
          <g className="dimensions" stroke="#9BC4E2" fill="#9BC4E2">
            <line x1={-fp.body.w / 2} y1={fp.body.h / 2 + 2.2}
              x2={fp.body.w / 2} y2={fp.body.h / 2 + 2.2} strokeWidth={0.08} />
            <text x={0} y={fp.body.h / 2 + 3.6} fontSize={1.15} stroke="none"
              textAnchor="middle">{fp.body.w.toFixed(2)} mm</text>
            <line x1={fp.body.w / 2 + 2.2} y1={-fp.body.h / 2}
              x2={fp.body.w / 2 + 2.2} y2={fp.body.h / 2} strokeWidth={0.08} />
            <text x={fp.body.w / 2 + 3.4} y={0} fontSize={1.15} stroke="none"
              textAnchor="middle"
              transform={`rotate(90 ${fp.body.w / 2 + 3.4} 0)`}>{fp.body.h.toFixed(2)} mm</text>
          </g>
        )}
      </svg>
    </div>
  );
}

export function Model3DPane({ data, exposure }: { data: PreviewData; exposure: number }) {
  const ref = useRef<HTMLDivElement>(null);
  const [info, setInfo] = useState("");
  const exposureRef = useRef(exposure);
  exposureRef.current = exposure;

  useEffect(() => {
    let disposed = false;
    let cleanup = () => {};
    (async () => {
      try {
        const THREE = await import("three");
        const el = ref.current;
        if (!el || disposed) return;
        const renderer = new THREE.WebGLRenderer({ antialias: true, alpha: true });
        renderer.setPixelRatio(Math.min(window.devicePixelRatio, 2));
        el.appendChild(renderer.domElement);
        const scene = new THREE.Scene();
        const camera = new THREE.PerspectiveCamera(38, 1, 0.1, 500);
        const { w, h, height } = data.footprint.body;
        const dist = Math.max(w, h) * 1.85 + 4;
        let theta = -0.6;
        let phi = 0.95;
        const place = () => {
          camera.position.set(
            dist * Math.sin(phi) * Math.sin(theta),
            dist * Math.cos(phi),
            dist * Math.sin(phi) * Math.cos(theta),
          );
          camera.lookAt(0, height / 2, 0);
        };
        place();

        const group = new THREE.Group();
        scene.add(group);
        if (data.model3d && data.model3d.vertices.length > 0) {
          const pos: number[] = [];
          const verts = data.model3d.vertices;
          data.model3d.faces.forEach((f) => {
            const idx = f.slice(0, 3);
            if (idx.length === 3) {
              idx.forEach((vi) => {
                const v = verts[vi] ?? [0, 0, 0];
                pos.push(v[0], v[2], -v[1]);
              });
            }
          });
          const dec = decimateFaces(new Float32Array(pos));
          const geo = new THREE.BufferGeometry();
          geo.setAttribute("position", new THREE.BufferAttribute(dec.positions, 3));
          geo.computeVertexNormals();
          const mat = data.model3d.materials[0];
          const mesh = new THREE.Mesh(geo, new THREE.MeshStandardMaterial({
            color: mat ? new THREE.Color(mat[0], mat[1], mat[2]) : 0x242426,
            roughness: 0.62, metalness: 0.08,
          }));
          mesh.position.y = 0.12;
          group.add(mesh);
          setInfo(`3D · ${dec.facesAfter.toLocaleString()} 面（上限 60,000${data.model3d.truncated ? "，源已截断" : ""}）· 拖动旋转 · 滚轮缩放`);
        }
        // 本体：高细分盒体经抽稀（演示 60000 面上限路径）
        const bodyGeo = new THREE.BoxGeometry(w, height, h, 48, 12, 48);
        const hasModel = !!(data.model3d && data.model3d.vertices.length > 0);
        const nonIndexed = bodyGeo.toNonIndexed();
        const dec = decimateFaces(
          new Float32Array(nonIndexed.getAttribute("position").array),
        );
        const decGeo = new THREE.BufferGeometry();
        decGeo.setAttribute("position", new THREE.BufferAttribute(dec.positions, 3));
        decGeo.computeVertexNormals();
        const body = new THREE.Mesh(
          decGeo,
          new THREE.MeshStandardMaterial({ color: 0x242426, roughness: 0.62, metalness: 0.08 }),
        );
        body.position.y = height / 2 + 0.12;
        if (!hasModel) group.add(body);
        // 焊盘/引脚
        const padMat = new THREE.MeshStandardMaterial({
          color: 0xc9ccd1, roughness: 0.32, metalness: 0.85,
        });
        data.footprint.pads.forEach((pad) => {
          const g = pad.shape === "ROUND"
            ? new THREE.CylinderGeometry(pad.w / 2, pad.w / 2, 0.12, 24)
            : new THREE.BoxGeometry(pad.w, 0.12, pad.h);
          const m = new THREE.Mesh(g, padMat);
          m.position.set(pad.x, 0.06, -pad.y);
          group.add(m);
        });
        // 板面
        const board = new THREE.Mesh(
          new THREE.BoxGeometry(w * 1.9, 0.16, h * 1.9),
          new THREE.MeshStandardMaterial({ color: 0x1d3a2a, roughness: 0.8 }),
        );
        board.position.y = -0.08;
        group.add(board);
        // 丝印 1 脚点
        const dot = new THREE.Mesh(
          new THREE.CylinderGeometry(0.32, 0.32, 0.05, 20),
          new THREE.MeshStandardMaterial({ color: 0xe8e4d8 }),
        );
        dot.position.set(-w / 2 + 0.8, height + 0.15, -h / 2 + 0.8);
        group.add(dot);

        const ambient = new THREE.AmbientLight(0xffffff, 0.75);
        const key = new THREE.DirectionalLight(0xfff2d8, 2.2);
        key.position.set(8, 14, 6);
        const rim = new THREE.DirectionalLight(0xd8e4f0, 0.9);
        rim.position.set(-10, 6, -8);
        scene.add(ambient, key, rim);

        if (!hasModel) setInfo(`3D · ${dec.facesAfter.toLocaleString()} 面（上限 60,000）· 拖动旋转 · 滚轮缩放`);
        let raf = 0;
        const render = () => {
          const r = el.getBoundingClientRect();
          if (r.width > 10 && r.height > 10) {
            renderer.setSize(r.width, r.height);
            camera.aspect = r.width / r.height;
            camera.updateProjectionMatrix();
          }
          const ex = exposureRef.current;
          ambient.intensity = 0.75 * ex;
          key.intensity = 2.2 * ex;
          renderer.render(scene, camera);
          raf = requestAnimationFrame(render);
        };
        render();

        let dragState: { x: number; y: number } | null = null;
        const down = (e: PointerEvent) => { dragState = { x: e.clientX, y: e.clientY }; };
        const move = (e: PointerEvent) => {
          if (!dragState) return;
          theta -= (e.clientX - dragState.x) * 0.008;
          phi = Math.min(1.45, Math.max(0.15, phi - (e.clientY - dragState.y) * 0.008));
          dragState = { x: e.clientX, y: e.clientY };
          place();
        };
        const up = () => { dragState = null; };
        const wheel = (e: WheelEvent) => {
          e.preventDefault();
          camera.position.multiplyScalar(e.deltaY < 0 ? 0.92 : 1.08);
        };
        el.addEventListener("pointerdown", down);
        window.addEventListener("pointermove", move);
        window.addEventListener("pointerup", up);
        el.addEventListener("wheel", wheel, { passive: false });
        cleanup = () => {
          cancelAnimationFrame(raf);
          el.removeEventListener("pointerdown", down);
          window.removeEventListener("pointermove", move);
          window.removeEventListener("pointerup", up);
          el.removeEventListener("wheel", wheel);
          renderer.dispose();
          el.removeChild(renderer.domElement);
        };
      } catch (err) {
        if (!disposed) setInfo(`3D 不可用：${err instanceof Error ? err.message : String(err)}`);
      }
    })();
    return () => { disposed = true; cleanup(); };
  }, [data]);

  return (
    <div className="preview-stage model3d-stage">
      <div ref={ref} className="model3d-host" />
      <span className="preview-chip">{info || "3D 加载中…"}</span>
    </div>
  );
}

export function PreviewBlock({
  data, appearance, mode, setMode, grip5, stacked, exposure, setExposure,
}: {
  data: PreviewData | null;
  appearance: SymbolAppearance;
  mode: "2d" | "3d";
  setMode: (m: "2d" | "3d") => void;
  grip5: React.ReactNode;
  stacked: boolean;
  exposure: number;
  setExposure: (v: number) => void;
}) {
  const [unitIndex, setUnitIndex] = useState(0);
  const [showDims, setShowDims] = useState(false);
  const [hoverPin, setHoverPin] = useState<string | null>(null);
  const [lockedPin, setLockedPin] = useState<string | null>(null);
  useEffect(() => { setUnitIndex(0); setLockedPin(null); setHoverPin(null); }, [data?.code]);

  const index = useMemo(() => (data ? buildPinIndex(data) : null), [data]);
  const active = hoverPin ?? lockedPin;
  const probed = useMemo(
    () => (index && active ? probePin(index, active) : { pins: [], pads: [] }),
    [index, active],
  );
  const onProbe = (number: string | null, lock: boolean) => {
    if (lock) setLockedPin((cur) => (cur === number ? null : number));
    else setHoverPin(number);
  };

  if (!data) {
    return <div className="preview-empty">选择器件后在此预览符号与封装</div>;
  }
  const units = data.symbol.units.length;
  return (
    <div className={`preview-block${stacked ? " stacked" : ""}`}>
      <figure className="preview-figure">
        <figcaption>
          <span>原理图 · {data.model}</span>
          {units > 1 && (
            <span className="unit-switch">
              <GlassIconButton label="上一单元"
                onClick={() => setUnitIndex((unitIndex - 1 + units) % units)}>‹</GlassIconButton>
              <span>{unitIndex + 1}/{units}</span>
              <GlassIconButton label="下一单元"
                onClick={() => setUnitIndex((unitIndex + 1) % units)}>›</GlassIconButton>
            </span>
          )}
        </figcaption>
        <SymbolPane data={data} appearance={appearance} unitIndex={unitIndex}
          highlight={new Set(probed.pins)} onProbe={onProbe} />
        <span className="preview-chip left">
          {active ? `引脚 ${active} ↔ 焊盘 ${probed.pads.join(", ") || "—"}${lockedPin ? "（已锁定）" : ""}` : "悬停引脚交叉探测"}
        </span>
      </figure>
      {grip5}
      <figure className="preview-figure">
        <figcaption>
          <span>PCB 封装 · {data.package}</span>
          <span className="preview-tools">
            <GlassIconButton label={showDims ? "隐藏尺寸" : "显示尺寸"}
              aria-pressed={showDims} onClick={() => setShowDims(!showDims)}>
              <svg viewBox="0 0 24 24" width="15" height="15" fill="none" stroke="currentColor" strokeWidth="2">
                <path d="M3 17 17 3l4 4L7 21l-4-4Z" /><path d="m8 16 2-2M11 13l2-2M14 10l2-2" />
              </svg>
            </GlassIconButton>
            <GlassIconButton label={mode === "3d" ? "切换 2D" : "切换 3D"}
              aria-pressed={mode === "3d"}
              onClick={() => setMode(mode === "3d" ? "2d" : "3d")}>
              <span className="tool-3d">{mode === "3d" ? "2D" : "3D"}</span>
            </GlassIconButton>
          </span>
        </figcaption>
        {mode === "3d" ? (
          <>
            <Model3DPane data={data} exposure={exposure} />
            <span className="exposure-row">
              <span>曝光</span>
              <GlassSlider label="3D 曝光" min={0.4} max={1.8} step={0.05}
                value={exposure} width={96}
                format={(v) => v.toFixed(2)}
                onChange={setExposure} />
            </span>
          </>
        ) : (
          <FootprintPane data={data} highlight={new Set(probed.pads)}
            onProbe={onProbe} showDimensions={showDims} />
        )}
        {mode === "2d" && (
          <span className="preview-chip right">
            {data.has3d ? "含 3D 模型" : "无 3D 模型"} · {data.code}
          </span>
        )}
      </figure>
    </div>
  );
}
