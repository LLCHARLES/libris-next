#!/usr/bin/env python3
"""Regression-sample check for the four preview samples Sato must retest.

Samples (from the Libris v0.1 preview fixes; rendering itself can only
be proven on Sato's machine inside Altium Designer):

    C660942    OVAL pad must preview as a capsule, plus 3D
    C601651    3D preview must not break up (face-cap decimation)
    C47817653  pad preview correct and 3D must not regress
    C20616763  pad preview plus 3D

What this script CAN check here, with read-only requests only, is the
data layer those previews are built from: the same Chinese LCSC/EasyEDA
search interface the current Libris uses
(``GET https://pro.lceda.cn/api/eda/product/search?keyword=<code>
&type=3&currPage=1&pageSize=10``, code searches use page size 10).
For each sample it verifies an exact code hit, ``hasDevice``, model /
package fields, and whether ``device_info.attributes`` carries the
Symbol / Footprint / 3D Model entries the preview renders from.

What it cannot check - actual pad shape, 3D rendering, placement - is
reported as pending real-machine test, never as passed.
"""
from __future__ import annotations

import argparse
import json
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

SEARCH_URL = "https://pro.lceda.cn/api/eda/product/search"
USER_AGENT = "Mozilla/5.0 LibrisNext/0.2.0 sample-check"

SAMPLES = [
    ("C660942", "OVAL 焊盘预览为胶囊形（真圆弧）+ 3D 正常"),
    ("C601651", "3D 预览不破洞/无鬼影（面数抽稀）"),
    ("C47817653", "焊盘预览正确且 3D 不回退"),
    ("C20616763", "焊盘预览 + 3D 正常"),
]


def search(code: str, timeout: float) -> dict:
    query = urllib.parse.urlencode(
        {"keyword": code, "type": 3, "currPage": 1, "pageSize": 10})
    request = urllib.request.Request(
        f"{SEARCH_URL}?{query}",
        headers={"User-Agent": USER_AGENT, "Accept": "application/json"})
    with urllib.request.urlopen(request, timeout=timeout) as response:
        return json.loads(response.read().decode("utf-8"))


def inspect(code: str, payload: dict) -> dict:
    """Extract the preview-relevant fields for one exact code hit."""
    result = payload.get("result") or {}
    rows = result.get("productList") or []
    hit = next((r for r in rows
                if str(r.get("code") or r.get("number") or "").upper() == code), None)
    if hit is None:
        return {"found": False, "rows": len(rows)}
    attrs = ((hit.get("device_info") or {}).get("attributes") or {})
    return {
        "found": True,
        "rows": len(rows),
        "model": hit.get("model") or hit.get("mpn") or "",
        "brand": hit.get("brandName") or hit.get("manufacturer") or "",
        "package": hit.get("standard") or hit.get("package") or "",
        "hasDevice": str(hit.get("hasDevice", "")).lower() not in ("", "false", "0"),
        "stock": hit.get("stockNumber", hit.get("stock", "")),
        "hasSymbol": bool(attrs.get("Symbol")),
        "hasFootprint": bool(attrs.get("Footprint")),
        "has3d": bool(attrs.get("3D Model")),
        "designator": attrs.get("Designator", ""),
    }


def _ensure_utf8_stdio() -> None:
    """Force UTF-8 output so Chinese text cannot crash on Windows.

    Windows consoles / CI runners may default stdout/stderr to a legacy
    code page (e.g. cp1252), where printing the Chinese sample table
    raises UnicodeEncodeError and exits 1. Reconfiguring to UTF-8 with
    errors="replace" makes output encoding-independent; replace (not
    strict) guarantees printing itself can never fail the check.
    """
    for stream in (sys.stdout, sys.stderr):
        reconfigure = getattr(stream, "reconfigure", None)
        if reconfigure is not None:
            try:
                reconfigure(encoding="utf-8", errors="replace")
            except (ValueError, OSError):
                pass


def main(argv: list[str] | None = None) -> int:
    _ensure_utf8_stdio()
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--offline", action="store_true",
                        help="skip network; print the sample table only")
    parser.add_argument("--timeout", type=float, default=25.0)
    parser.add_argument("--json", action="store_true", help="also dump raw results as JSON")
    args = parser.parse_args(argv)

    print("样本核查（数据层=pro.lceda.cn 中文搜索只读 GET；渲染层一律待实机）")
    print(f"{'输入':<12}{'期望（实机）':<34}{'实际（本机可验）'}")
    results: dict[str, dict] = {}
    hard_failures = 0
    for code, expected in SAMPLES:
        if args.offline:
            actual = "未联网核查；预览渲染待实机"
            results[code] = {"offline": True}
        else:
            try:
                info = inspect(code, search(code, args.timeout))
                results[code] = info
                if not info["found"]:
                    actual = f"接口可达但无精确命中（返回 {info['rows']} 条）"
                    hard_failures += 1
                else:
                    actual = (
                        f"精确命中 型号={info['model'] or '?'} 品牌={info['brand'] or '?'} "
                        f"封装={info['package'] or '?'} hasDevice={info['hasDevice']} "
                        f"Symbol={'有' if info['hasSymbol'] else '无'} "
                        f"Footprint={'有' if info['hasFootprint'] else '无'} "
                        f"3D={'有' if info['has3d'] else '无'} "
                        f"库存={info['stock']}；渲染待实机")
                    if not (info["hasDevice"] and info["model"] and info["package"]):
                        hard_failures += 1
            except (urllib.error.URLError, TimeoutError, ValueError, OSError) as exc:
                actual = f"接口不可达（{type(exc).__name__}: {exc}）；待联网/实机复核"
                results[code] = {"error": str(exc)}
            time.sleep(0.5)  # be polite: four sequential read-only requests
        print(f"{code:<12}{expected:<34}{actual}")

    print("\n说明：焊盘形状、3D 抽稀效果、列表下方空白 hover、放置结果"
          "只能在 Sato 实机 AD 内证明，本表不冒充已验。")
    if args.json:
        print(json.dumps(results, ensure_ascii=False, indent=2))
    if hard_failures:
        print(f"check_samples: {hard_failures} sample(s) missing expected data",
              file=sys.stderr)
        return 1
    print("check_samples: data-layer checks done (rendering pending real machine)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
