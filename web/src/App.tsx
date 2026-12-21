import { useEffect, useState } from "react";
import { callHost } from "./bridge";

// 第一期骨架：三大块（搜索筛选固定 / 列表详情内部滚动 / 元件预览固定底部）、
// E 内凹槽面分界、顶部宽窄切换（窄屏 440）、单击大抓手折叠预览。
// 液态玻璃控制层第 4 期接入（bilalgursen/liquid-glass，MIT，复制文件 verbatim）。
export default function App() {
  const [narrow, setNarrow] = useState(false);
  const [folded, setFolded] = useState(false);
  const [host, setHost] = useState("连接宿主中…");

  useEffect(() => {
    callHost("ping").then((r) => setHost(r.ok ? `宿主已连接 ${String(r.result ?? "")}` : "浏览器预览（无宿主）"));
  }, []);

  return (
    <div className={`panel${narrow ? " narrow" : ""}`}>
      <header className="tabs">
        <nav>
          <button className="on">在线库</button>
          <button>本地库</button>
          <button>已下载</button>
        </nav>
        <div className="seg" role="group" aria-label="布局">
          <button className={narrow ? "" : "on"} onClick={() => setNarrow(false)}>宽屏</button>
          <button className={narrow ? "on" : ""} onClick={() => setNarrow(true)}>窄屏</button>
        </div>
        <button className="plain">设置</button>
      </header>

      <section className="search">
        <input placeholder="搜索型号 / C 编号" aria-label="搜索" />
      </section>

      <main className="body">
        <div className="list">列表（第 1 期接后端）</div>
        <div className="detail">详情（参数 / 库存 / 替代料）</div>
      </main>

      <div
        className="grip"
        title="单击折叠/展开预览"
        aria-expanded={!folded}
        onClick={() => setFolded((f) => !f)}
      >
        <span className="dots" />
      </div>

      {!folded && (
        <section className="preview">
          <figure>符号预览</figure>
          <figure>封装预览</figure>
        </section>
      )}

      <footer className="status">{host}</footer>
    </div>
  );
}
