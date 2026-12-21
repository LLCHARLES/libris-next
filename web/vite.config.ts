import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

// 产物由 C# 宿主以虚拟主机名映射加载，相对路径避免 file:// 限制。
export default defineConfig({
  plugins: [react()],
  base: "./",
  build: { outDir: "dist" },
});
