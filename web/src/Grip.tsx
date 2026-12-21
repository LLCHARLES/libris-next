// 分割抓手（五条，尺寸按角色保留差异）：
// 1 列表↔详情 竖 8px；2 主体↔预览 横大 20px（单击折叠）；
// 3 详情图头↔页签内容 横 8px；4 产品图↔信息列 竖 8px；5 符号↔封装 竖 8px。
// 淡色圈全模糊渐变 rgba 直写（大常态 13/悬停 19、小 7，三点清晰），
// 命中区外扩 ±6px；拖动实时布局、双击复位、方向键 1%/Shift 5%、Esc 取消。
import React, { useRef } from "react";

export interface GripProps {
  orientation: "vertical" | "horizontal";
  large?: boolean;
  label: string;
  /** 拖动增量（px，沿分割方向；竖条 dx、横条 dy） */
  onDrag: (deltaPx: number) => void;
  onReset: () => void;
  /** 大抓手单击（位移 ≤4px）折叠/展开 */
  onClickToggle?: () => void;
  expanded?: boolean;
  onDragStart?: () => void;
}

export function Grip({
  orientation, large, label, onDrag, onReset, onClickToggle, expanded, onDragStart,
}: GripProps) {
  const state = useRef<{
    startX: number; startY: number; last: number; moved: boolean; cancelled: boolean;
  } | null>(null);

  const pos = (e: React.PointerEvent) => (orientation === "vertical" ? e.clientX : e.clientY);

  return (
    <div
      className={`grip ${orientation}${large ? " large" : ""}`}
      role="separator"
      aria-label={label}
      aria-orientation={orientation}
      aria-expanded={large ? expanded : undefined}
      tabIndex={0}
      title={large ? "单击折叠/展开预览 · 拖动调高度 · 双击复位" : "拖动调整 · 双击复位"}
      onPointerDown={(e) => {
        state.current = {
          startX: e.clientX, startY: e.clientY, last: pos(e),
          moved: false, cancelled: false,
        };
        (e.currentTarget as HTMLDivElement).setPointerCapture(e.pointerId);
        onDragStart?.();
      }}
      onPointerMove={(e) => {
        const s = state.current;
        if (!s || s.cancelled) return;
        const dist = Math.hypot(e.clientX - s.startX, e.clientY - s.startY);
        if (dist > 4) s.moved = true;
        if (s.moved) {
          const now = pos(e);
          onDrag(now - s.last);
          s.last = now;
        }
      }}
      onPointerUp={() => {
        const s = state.current;
        state.current = null;
        if (s && !s.moved && onClickToggle) onClickToggle();
      }}
      onDoubleClick={(e) => {
        e.preventDefault();
        onReset();
      }}
      onKeyDown={(e) => {
        const step = e.shiftKey ? 24 : 6;
        if (e.key === "Escape") {
          if (state.current) state.current.cancelled = true;
          onReset();
        } else if (orientation === "vertical" && e.key === "ArrowLeft") { onDrag(-step); e.preventDefault(); }
        else if (orientation === "vertical" && e.key === "ArrowRight") { onDrag(step); e.preventDefault(); }
        else if (orientation === "horizontal" && e.key === "ArrowUp") { onDrag(-step); e.preventDefault(); }
        else if (orientation === "horizontal" && e.key === "ArrowDown") { onDrag(step); e.preventDefault(); }
        else if (large && (e.key === "Enter" || e.key === " ")) {
          onClickToggle?.();
          e.preventDefault();
        }
      }}
    >
      <span className="grip-halo" aria-hidden="true" />
      <span className="grip-dots" aria-hidden="true">
        <i /><i /><i />
      </span>
    </div>
  );
}
