#!/usr/bin/env python3
"""Verify a finished Libris release package (zip or extracted dir).

This checks the packaged artifact itself, not the source tree, against
the installer's deployment checklist (installer/README.md "打包口径",
Installer.Common.ps1 Get-RequiredRuntimeFiles). ``payload/`` mirrors
the runtime directory ``System\\Libris\\<version>-pcb5\\``:

- deployment checklist, item by item, missing any one fails:
  ``payload/web/index.html``,
  ``payload/online/bin/easyeda2altium.exe``,
  ``payload/online/bin/webview2/WebView2Loader.dll`` and the net462 /
  netcore ``Microsoft.Web.WebView2.Core/WinForms.dll`` pairs (plus
  their LICENSE.txt / NOTICE.txt),
  ``payload/host/LibrarySearch-<version>-AD<major>.dll`` (>=1) and
  ``payload/host/LibrarySearch.Core-<version>*.dll`` (>=1);
- thin-host/core pairing: manifest.json ``hostCorePairs`` must cover
  exactly the packaged thin hosts, and the core each host loads by
  name (``HostRuntime.CoreFileName``) must be in ``payload/host/`` —
  a package with only the wrong-runtime core fails here (and in the
  installer), not later inside AD. The only exception is a declared
  placeholder core with no core packaged at all;
- no old layout leftovers (``payload/web/dist/``, ``payload/converter/``,
  ``payload/host/LibrisNext.Host.dll``, ``LibrisNext.ins.template``);
- every file in MANIFEST.sha256 / manifest.json exists and its SHA256
  matches, and there are no extra or missing files;
- the version agrees in all three places (manifest.json, VERSION.txt,
  installer/Release.psd1) and with the frozen host/core DLL names and
  the Release.psd1 runtime directory / patterns;
- every asset referenced by payload/web/index.html exists;
- host/core/converter/WebView2 binaries are real PE files (MZ header,
  non-empty), not renamed text;
- placeholder packages fail by default: any PLACEHOLDER.txt under
  payload/, a manifest placeholder flag, or a missing deployment part
  fails unless --allow-placeholders is given, and even then the
  manifest must honestly name exactly the missing parts;
- LICENSE and THIRD_PARTY_NOTICES.md are present, the notices cover
  WebView2, and manifest.json records the WebView2 provenance;
- installer entry points exist, Install.cmd launches
  installer/Install.ps1, and Libris.ins.template registers panel
  Libris with its placeholders intact.

Exit code 0 only when every check passes. A FAIL line always says what
is wrong; nothing fails silently.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import re
import sys
import tempfile
import zipfile
from pathlib import Path

MANIFEST_FILES = {"MANIFEST.sha256", "manifest.json"}
REQUIRED_FILES = [
    "Install.cmd",
    "Uninstall.cmd",
    "installer/Install.ps1",
    "installer/Uninstall.ps1",
    "installer/Installer.Common.ps1",
    "installer/Release.psd1",
    "installer/Libris.ins.template",
    "installer/README.md",
    "payload/web/index.html",
    "LICENSE",
    "THIRD_PARTY_NOTICES.md",
    "VERSION.txt",
    "MANIFEST.sha256",
    "manifest.json",
]
# Deployment checklist (runtime-mirroring payload), by placeholder part.
DEPLOYMENT_FILES = {
    "converter": ["payload/online/bin/easyeda2altium.exe"],
    "webview2": [
        "payload/online/bin/webview2/WebView2Loader.dll",
        "payload/online/bin/webview2/net462/Microsoft.Web.WebView2.Core.dll",
        "payload/online/bin/webview2/net462/Microsoft.Web.WebView2.WinForms.dll",
        "payload/online/bin/webview2/netcore/Microsoft.Web.WebView2.Core.dll",
        "payload/online/bin/webview2/netcore/Microsoft.Web.WebView2.WinForms.dll",
        "payload/online/bin/webview2/LICENSE.txt",
        "payload/online/bin/webview2/NOTICE.txt",
    ],
}
OLD_LAYOUT = [
    "payload/web/dist/index.html",
    "payload/converter",
    "payload/host/LibrisNext.Host.dll",
    "installer/LibrisNext.ins.template",
]


class Report:
    def __init__(self) -> None:
        self.rows: list[tuple[bool, str, str]] = []

    def check(self, ok: bool, name: str, detail: str = "") -> bool:
        self.rows.append((ok, name, detail))
        return ok

    @property
    def failures(self) -> int:
        return sum(1 for ok, _, _ in self.rows if not ok)

    def print(self) -> None:
        for ok, name, detail in self.rows:
            mark = "PASS" if ok else "FAIL"
            suffix = f" - {detail}" if detail else ""
            print(f"[{mark}] {name}{suffix}")
        print(f"verify_package: {len(self.rows) - self.failures}/{len(self.rows)} checks passed")


def sha256_of(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def is_pe(path: Path) -> bool:
    try:
        with path.open("rb") as handle:
            return handle.read(2) == b"MZ" and path.stat().st_size > 1024
    except OSError:
        return False


def open_package(path: Path, tmp: Path) -> Path:
    """Return the package root directory for a zip or a directory."""
    if path.is_dir():
        # Accept either the package root or its parent (single subfolder).
        if (path / "MANIFEST.sha256").is_file():
            return path
        subdirs = [p for p in path.iterdir() if p.is_dir()]
        if len(subdirs) == 1 and (subdirs[0] / "MANIFEST.sha256").is_file():
            return subdirs[0]
        return path
    if path.is_file() and zipfile.is_zipfile(path):
        with zipfile.ZipFile(path) as archive:
            names = archive.namelist()
            archive.extractall(tmp)
        tops = {name.split("/")[0] for name in names if name.strip("/")}
        if len(tops) == 1:
            root = tmp / tops.pop()
            if root.is_dir():
                return root
        return tmp
    raise SystemExit(f"verify_package: error: not a zip or directory: {path}")


def verify(root: Path, allow_placeholders: bool, report: Report) -> None:
    present = {
        p.relative_to(root).as_posix()
        for p in root.rglob("*") if p.is_file()
    }

    for rel in REQUIRED_FILES:
        report.check(rel in present, f"required file: {rel}")

    old = [rel for rel in OLD_LAYOUT
           if rel in present or any(p.startswith(rel + "/") for p in present)]
    report.check(not old, "no old-layout leftovers (web/dist, converter/, "
                          "LibrisNext.Host.dll, LibrisNext.ins.template)",
                 ", ".join(old))

    # --- manifest agreement: listed == present (minus manifests), hashes ok
    manifest: dict = {}
    manifest_path = root / "manifest.json"
    if manifest_path.is_file():
        try:
            manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
            report.check(True, "manifest.json parses")
        except (ValueError, UnicodeDecodeError) as exc:
            report.check(False, "manifest.json parses", str(exc))
    listed: dict[str, dict] = manifest.get("files", {}) if isinstance(manifest, dict) else {}

    sha_lines: dict[str, str] = {}
    sha_path = root / "MANIFEST.sha256"
    if sha_path.is_file():
        bad_lines = []
        for raw in sha_path.read_text(encoding="utf-8").splitlines():
            line = raw.strip()
            if not line or line.startswith("#"):
                continue
            match = re.match(r"^([0-9a-fA-F]{64})\s+\*?(.+)$", line)
            if match:
                sha_lines[match.group(2).strip()] = match.group(1).lower()
            else:
                bad_lines.append(line)
        report.check(not bad_lines, "MANIFEST.sha256 lines parse",
                     "; ".join(bad_lines[:3]))

    report.check(set(listed) == set(sha_lines),
                 "manifest.json and MANIFEST.sha256 list the same files",
                 f"json-only={sorted(set(listed) - set(sha_lines))[:3]} "
                 f"sha-only={sorted(set(sha_lines) - set(listed))[:3]}")
    report.check(set(listed) == present - MANIFEST_FILES,
                 "no extra or missing files vs manifest",
                 f"extra={sorted(present - MANIFEST_FILES - set(listed))[:5]} "
                 f"missing={sorted(set(listed) - present)[:5]}")

    mismatched = []
    for rel, info in listed.items():
        target = root / rel
        if not target.is_file():
            continue  # already reported as missing above
        actual = sha256_of(target)
        if actual != str(info.get("sha256", "")).lower() or actual != sha_lines.get(rel):
            mismatched.append(rel)
        elif target.stat().st_size != info.get("size"):
            mismatched.append(f"{rel} (size)")
    report.check(not mismatched, f"SHA256 of all {len(listed)} listed files match",
                 ", ".join(mismatched[:5]))

    # --- version agreement: manifest.json / VERSION.txt / Release.psd1
    version = str(manifest.get("version", "")) if isinstance(manifest, dict) else ""
    report.check(bool(version), "manifest.json carries a version", version or "empty")
    version_txt = (root / "VERSION.txt").read_text(encoding="utf-8", errors="replace") \
        if (root / "VERSION.txt").is_file() else ""
    report.check(bool(version) and version in version_txt,
                 "VERSION.txt matches manifest version",
                 version_txt.strip().splitlines()[0] if version_txt.strip() else "missing")
    release_psd1 = (root / "installer" / "Release.psd1").read_text(
        encoding="utf-8-sig", errors="replace") \
        if (root / "installer" / "Release.psd1").is_file() else ""

    def psd1(key: str) -> str | None:
        match = re.search(rf"{key}\s*=\s*'([^']+)'", release_psd1)
        return match.group(1) if match else None

    report.check(psd1("Version") == version and bool(version),
                 "installer/Release.psd1 Version matches",
                 psd1("Version") or "not found")
    revision = psd1("RuntimeRevision") or ""
    report.check(psd1("RuntimeDirectory") == f"{version}-{revision}" and bool(revision),
                 "Release.psd1 RuntimeDirectory is <version>-<revision>",
                 psd1("RuntimeDirectory") or "not found")
    report.check(psd1("PanelName") == "Libris" and psd1("InsFile") == "Libris.ins"
                 and psd1("RuntimeRoot") == "Libris",
                 "Release.psd1 same-name layout (panel Libris, Libris.ins, System\\Libris)",
                 f"PanelName={psd1('PanelName')} InsFile={psd1('InsFile')} "
                 f"RuntimeRoot={psd1('RuntimeRoot')}")
    report.check(psd1("HostDllPattern") == f"LibrarySearch-{version}-AD*.dll"
                 and psd1("CoreDllPattern") == f"LibrarySearch.Core-{version}*.dll",
                 "Release.psd1 host/core patterns match version",
                 f"{psd1('HostDllPattern')} / {psd1('CoreDllPattern')}")

    # --- web: payload/web/index.html plus every local asset it references
    index = root / "payload" / "web" / "index.html"
    if index.is_file():
        html = index.read_text(encoding="utf-8", errors="replace")
        refs = [r for r in re.findall(r'(?:src|href)="([^"]+)"', html)
                if not r.startswith(("http://", "https://", "data:", "#"))]
        missing = [r for r in refs
                   if not (index.parent / r.lstrip("./").lstrip("/")).is_file()]
        report.check(bool(refs) and not missing,
                     "web assets referenced by payload/web/index.html exist",
                     f"refs={refs} missing={missing}")

    # --- deployment checklist by part (placeholder-aware)
    placeholder_files = sorted(p for p in present
                               if p.startswith("payload/")
                               and p.rsplit("/", 1)[-1] == "PLACEHOLDER.txt")
    manifest_placeholder = bool(manifest.get("placeholder")) \
        if isinstance(manifest, dict) else False
    manifest_parts = sorted(manifest.get("placeholderParts") or []) \
        if isinstance(manifest, dict) else []

    missing_parts: list[str] = []
    for part, rels in DEPLOYMENT_FILES.items():
        for rel in rels:
            ok = rel in present
            if ok and rel.endswith((".dll", ".exe")):
                ok = is_pe(root / rel)
                report.check(ok, f"deployment: {rel}",
                             "present, PE" if ok else "present but not a PE binary")
            else:
                report.check(ok or allow_placeholders, f"deployment: {rel}",
                             "" if ok else "missing (placeholder part)"
                             if allow_placeholders else "missing")
            if not ok and part not in missing_parts:
                missing_parts.append(part)

    host_pattern = re.compile(rf"^payload/host/LibrarySearch-{re.escape(version)}-AD\d+\.dll$")
    core_pattern = re.compile(rf"^payload/host/LibrarySearch\.Core-{re.escape(version)}[^/]*\.dll$")
    hosts = sorted(p for p in present if host_pattern.match(p))
    cores = sorted(p for p in present if core_pattern.match(p))
    stray_host = sorted(p for p in present
                        if p.startswith("payload/host/")
                        and not host_pattern.match(p) and not core_pattern.match(p)
                        and not p.endswith("/PLACEHOLDER.txt"))
    report.check(not stray_host,
                 "payload/host holds only frozen-name host/core DLLs",
                 ", ".join(stray_host))
    for part, found, label in (
            ("host", hosts, f"payload/host/LibrarySearch-{version}-AD<major>.dll (>=1)"),
            ("core", cores, f"payload/host/LibrarySearch.Core-{version}*.dll (>=1)")):
        real = [p for p in found if is_pe(root / p)]
        ok = bool(real) and len(real) == len(found)
        report.check(ok or allow_placeholders, f"deployment: {label}",
                     ", ".join(found) if found else
                     "missing (placeholder part)" if allow_placeholders else "missing")
        if not ok:
            missing_parts.append(part)

    # --- thin-host/core pairing (manifest hostCorePairs vs payload)
    pairs = manifest.get("hostCorePairs") if isinstance(manifest, dict) else None
    report.check(isinstance(pairs, list),
                 "manifest.json carries hostCorePairs pairing table",
                 "missing/not a list - repackage with tools/package.py"
                 if not isinstance(pairs, list) else f"{len(pairs)} pair(s)")
    if isinstance(pairs, list):
        host_names = sorted(p.rsplit("/", 1)[-1] for p in hosts)
        core_names = sorted(p.rsplit("/", 1)[-1] for p in cores)
        paired: dict[str, str] = {}
        pair_problems: list[str] = []
        for entry in pairs:
            if not isinstance(entry, dict) or not entry.get("host") \
                    or not entry.get("core"):
                pair_problems.append(f"malformed entry {entry!r}")
                continue
            host_name, core_name = str(entry["host"]), str(entry["core"])
            if host_name in paired:
                pair_problems.append(f"duplicate pair for {host_name}")
            paired[host_name] = core_name
            if not re.match(rf"^LibrarySearch\.Core-{re.escape(version)}"
                            r"[^/]*\.dll$", core_name):
                pair_problems.append(
                    f"{host_name} paired with non-core name {core_name}")
        if sorted(paired) != host_names:
            pair_problems.append(
                f"pairing table hosts {sorted(paired)} != packaged "
                f"hosts {host_names}")
        # Paired core must be packaged. Sole exception: declared
        # placeholder core and no core packaged at all; cores present
        # but the wrong one is a hard failure even for sample packages.
        core_placeholder = "core" in manifest_parts and not core_names
        for host_name, core_name in sorted(paired.items()):
            if core_name not in core_names and not core_placeholder:
                pair_problems.append(
                    f"{host_name} loads {core_name}, which is not in "
                    f"payload/host/ (cores: {core_names or 'none'})")
        report.check(not pair_problems,
                     "every thin host's paired core is in the package",
                     "; ".join(pair_problems) if pair_problems else
                     ", ".join(f"{h} -> {c}" for h, c in sorted(paired.items()))
                     or "no thin host packaged (placeholder)")

    # --- placeholder honesty: flag, parts and files must agree
    report.check(manifest_placeholder == bool(manifest_parts),
                 "manifest placeholder flag matches placeholderParts",
                 f"placeholder={manifest_placeholder} parts={manifest_parts}")
    report.check(sorted(missing_parts) == manifest_parts,
                 "manifest placeholderParts names exactly the missing parts",
                 f"missing={sorted(missing_parts)} manifest={manifest_parts}")
    report.check(bool(placeholder_files) == manifest_placeholder,
                 "PLACEHOLDER.txt under payload/ matches manifest placeholder flag",
                 ", ".join(placeholder_files) or "none")
    if manifest_placeholder or placeholder_files or missing_parts:
        report.check(allow_placeholders, "placeholder gate (default: refuse)",
                     f"placeholder parts: {manifest_parts or sorted(missing_parts)}"
                     + (" (allowed by --allow-placeholders)" if allow_placeholders else ""))

    # --- licences, provenance and installer wiring
    for rel in ("LICENSE", "THIRD_PARTY_NOTICES.md"):
        target = root / rel
        report.check(target.is_file() and target.stat().st_size > 100,
                     f"{rel} present and non-empty")
    notices = (root / "THIRD_PARTY_NOTICES.md").read_text(
        encoding="utf-8", errors="replace") \
        if (root / "THIRD_PARTY_NOTICES.md").is_file() else ""
    report.check("WebView2" in notices and "NOTICE.txt" in notices,
                 "THIRD_PARTY_NOTICES.md covers WebView2 + NOTICE.txt")
    sources = manifest.get("sources") if isinstance(manifest, dict) else None
    webview2_source = sources.get("webview2") if isinstance(sources, dict) else None
    if "webview2" not in missing_parts:
        report.check(isinstance(webview2_source, dict)
                     and bool(webview2_source.get("origin"))
                     and bool(webview2_source.get("provenance")),
                     "manifest.json records WebView2 origin + provenance",
                     str(webview2_source.get("origin")) if isinstance(webview2_source, dict)
                     else "missing")
    install_cmd = (root / "Install.cmd").read_text(encoding="utf-8", errors="replace") \
        if (root / "Install.cmd").is_file() else ""
    report.check("installer\\Install.ps1" in install_cmd,
                 "Install.cmd launches installer\\Install.ps1")
    template = (root / "installer" / "Libris.ins.template").read_text(
        encoding="utf-8", errors="replace") \
        if (root / "installer" / "Libris.ins.template").is_file() else ""
    report.check("__HOST_DLL__" in template and "__PLUGIN_VERSION__" in template
                 and "EditorName = 'Libris'" in template
                 and "Name = 'Libris'" in template,
                 "Libris.ins.template registers panel Libris, placeholders intact")


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("package", type=Path, help="release .zip or extracted directory")
    parser.add_argument("--allow-placeholders", action="store_true",
                        help="accept a marked sample package whose missing "
                             "host/core/converter/webview2 parts are named "
                             "in manifest.json")
    args = parser.parse_args(argv)
    report = Report()
    with tempfile.TemporaryDirectory(prefix="libris-verify-") as tmp:
        root = open_package(args.package, Path(tmp))
        print(f"verifying {args.package} (root: {root.name})")
        verify(root, args.allow_placeholders, report)
    report.print()
    if report.failures:
        print("verify_package: FAILED - do not publish this package", file=sys.stderr)
        return 1
    print("verify_package: OK")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
