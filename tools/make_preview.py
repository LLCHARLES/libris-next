#!/usr/bin/env python3
"""Build a single-file downloadable frontend preview (inline JS/CSS).
Usage: python3 tools/make_preview.py [out.html]
Runs vite with inlineDynamicImports into web/dist-preview, then inlines assets."""
import pathlib, re, subprocess, sys
root = pathlib.Path(__file__).resolve().parent.parent
web = root / "web"
cfg = web / "vite.preview.config.ts"
cfg.write_text(
    'import { defineConfig } from "vite";\nimport react from "@vitejs/plugin-react";\n'
    'export default defineConfig({ plugins: [react()], base: "./",\n'
    '  build: { outDir: "dist-preview", assetsInlineLimit: 100000000,\n'
    '    rollupOptions: { output: { inlineDynamicImports: true } } } });\n')
try:
    subprocess.run(["npx", "vite", "build", "--config", "vite.preview.config.ts"],
                   cwd=web, check=True)
finally:
    cfg.unlink(missing_ok=True)
dist = web / "dist-preview"
html = (dist / "index.html").read_text()
for m in re.finditer(r'<script[^>]*src="\./(assets/[^"]+)"[^>]*></script>', html):
    js = (dist / m.group(1)).read_text().replace("</script", "<\\/script")
    html = html.replace(m.group(0), f'<script type="module">\n{js}\n</script>')
for m in re.finditer(r'<link[^>]*href="\./(assets/[^"]+)"[^>]*>', html):
    css = (dist / m.group(1)).read_text()
    html = html.replace(m.group(0), f"<style>\n{css}\n</style>")
out = pathlib.Path(sys.argv[1]) if len(sys.argv) > 1 else root / "dist" / "Libris-frontend-preview.html"
out.parent.mkdir(parents=True, exist_ok=True)
out.write_text(html)
print("preview:", out, len(html), "bytes")
