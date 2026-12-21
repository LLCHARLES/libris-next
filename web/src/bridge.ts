// JS↔C# 桥：见 docs/bridge-protocol.md。无宿主（浏览器直开）时 ping 返回 offline。
type Reply = { id: number; ok: boolean; result?: unknown; error?: string };

declare global {
  interface Window {
    chrome?: { webview?: { postMessage: (m: unknown) => void; addEventListener: (t: string, f: (e: MessageEvent) => void) => void } };
  }
}

let seq = 0;
const pending = new Map<number, (r: Reply) => void>();

window.chrome?.webview?.addEventListener("message", (e: MessageEvent) => {
  const r = e.data as Reply;
  pending.get(r.id)?.(r);
  pending.delete(r.id);
});

export function callHost(type: string, payload?: unknown): Promise<Reply> {
  const id = ++seq;
  if (!window.chrome?.webview) return Promise.resolve({ id, ok: false, error: "offline" });
  return new Promise((resolve) => {
    pending.set(id, resolve);
    window.chrome!.webview!.postMessage({ id, type, payload });
  });
}
