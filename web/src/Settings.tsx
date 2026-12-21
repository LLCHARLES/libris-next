// 设置页：左竖排导航（库目录/外观/更新/帮助），行式开关，
// 主题色块直选即时应用，背景/强调独立自定义多预设，
// 符号外观内嵌展开即时保存（含显示型号开关），总库维护弱化分组。
// 设置页无分割抓手。改动即时经 settings.set 保存。
import React, { useState } from "react";
import { callHost, type Settings as SettingsType } from "./bridge";
import { GlassButton, GlassSelect, GlassSlider, GlassSwitch, Segmented } from "./liquid-glass/Glass";

export const THEME_PRESETS = [
  { id: "graphite-champagne", name: "石墨香槟", theme: "dark" as const, bg: "#1B1B1D", accent: "#E6D29B" },
  { id: "light-grey", name: "浅灰", theme: "light" as const, bg: "#F4F4F1", accent: "#B08D4F" },
  { id: "dark-grey", name: "深灰", theme: "dark" as const, bg: "#222224", accent: "#C9C9C4" },
  { id: "ink", name: "墨黑", theme: "dark" as const, bg: "#141415", accent: "#D8C98A" },
];

const APPEARANCE_COLORS: [string, string][] = [
  ["bodyFill", "主体填充"], ["bodyStroke", "主体边框"],
  ["graphicFill", "图形填充"], ["graphicStroke", "图形边框"],
  ["pin", "引脚"], ["pinNumber", "引脚编号"],
  ["text", "名称与正文"], ["polarity", "极性文字"],
];

function Row({
  title, desc, children, muted,
}: {
  title: string; desc?: string; children: React.ReactNode; muted?: boolean;
}) {
  return (
    <div className={`setting-row${muted ? " muted" : ""}`}>
      <div className="setting-row-text">
        <span className="setting-row-title">{title}</span>
        {desc && <span className="setting-row-desc">{desc}</span>}
      </div>
      <div className="setting-row-control">{children}</div>
    </div>
  );
}

function GroupTitle({ children }: { children: React.ReactNode }) {
  return <h3 className="setting-group-title">{children}</h3>;
}

export function SettingsPage({
  settings, onChange, onBack, notify, section: sectionProp,
}: {
  settings: SettingsType;
  onChange: (s: SettingsType) => void;
  onBack: () => void;
  notify: (msg: string) => void;
  section?: string;
}) {
  const [section, setSection] = useState(sectionProp ?? "library");
  const [appearanceOpen, setAppearanceOpen] = useState(true);
  const set = (patch: Partial<SettingsType>) => onChange({ ...settings, ...patch });
  const act = async (type: Parameters<typeof callHost>[0], payload: unknown, okMsg: string) => {
    const r = await callHost(type, payload);
    if (!r.ok) { notify(`失败：${r.error ?? "未知错误"}`); return null; }
    const res = r.result as Record<string, unknown>;
    notify(String(res?.message ?? okMsg));
    return res;
  };
  const pickFolder = async (field: "saveDir" | "localDir") => {
    const res = await act("dialog.folder", { description: "选择目录" }, "");
    if (res && res.cancelled !== true && res.path) set({ [field]: String(res.path) });
  };
  const setApp = (patch: Partial<SettingsType["appearance"]>) =>
    onChange({ ...settings, appearance: { ...settings.appearance, ...patch } });

  const nav = [
    ["library", "库目录"], ["appearance", "外观"], ["update", "更新"], ["help", "帮助"],
  ] as const;

  return (
    <div className="settings">
      <div className="settings-head">
        <GlassButton variant="secondary" onClick={onBack}>‹ 返回</GlassButton>
        <h2>设置</h2>
      </div>
      <div className="settings-body">
        <nav className="settings-nav" aria-label="设置分区">
          {nav.map(([id, label]) => (
            <button key={id} type="button"
              className={section === id ? "on" : ""}
              aria-current={section === id ? "page" : undefined}
              onClick={() => setSection(id)}>
              {label}
            </button>
          ))}
        </nav>
        <div className="settings-content">
          {section === "library" && (
            <>
              <GroupTitle>在线获取</GroupTitle>
              <div className="setting-card">
                <Row title="在线搜索获取器件" desc="从立创在线库搜索并下载符号、封装与 3D 模型。">
                  <GlassSwitch label="在线搜索获取器件" checked={settings.onlineFetch}
                    onChange={(v) => set({ onlineFetch: v })} />
                </Row>
                <Row title="自动采纳总库修改"
                  desc="开启后，改好工程总库或已下载总库，下一次放置时自动采纳修改，不用再点下面的按钮；关闭则恢复手动采纳。">
                  <GlassSwitch label="自动采纳总库修改" checked={settings.autoAdopt}
                    onChange={(v) => set({ autoAdopt: v })} />
                </Row>
              </div>
              <GroupTitle>目录</GroupTitle>
              <div className="setting-card">
                <Row title="元件保存位置" desc={settings.saveDir || "尚未选择保存目录"}>
                  <GlassButton onClick={() => void pickFolder("saveDir")}>选择…</GlassButton>
                </Row>
                <Row title="本地元件库" desc={settings.localDir || "尚未选择本地库目录"}>
                  <GlassButton onClick={() => void pickFolder("localDir")}>选择…</GlassButton>
                </Row>
                <Row title="刷新已下载元件" desc="重新扫描保存目录，更新已下载元件列表。">
                  <GlassButton onClick={async () => {
                    const res = await act("local.scan", { force: true }, "已刷新");
                    if (res) notify(`扫描完成：${String(res.scannedFiles ?? 0)} 个文件`);
                  }}>刷新</GlassButton>
                </Row>
              </div>
              <GroupTitle>总库维护</GroupTitle>
              <div className="setting-card maintenance">
                <Row muted title="修复已下载总库…" desc="总库文件损坏或与缓存不一致时使用。">
                  <GlassButton onClick={() => void act("library.repair", {}, "已修复已下载总库")}>修复…</GlassButton>
                </Row>
                <Row muted title="采纳总库修改…">
                  <GlassButton onClick={() => void act("library.adopt", { scope: "global" }, "已采纳总库修改")}>采纳…</GlassButton>
                </Row>
                <Row muted title="检测总库修改…" desc="检测手工修改与基线差异。">
                  <GlassButton onClick={async () => {
                    const res = await act("library.detect", { scope: "global" }, "检测完成");
                    if (res) notify(`修改 ${String(res.modified ?? 0)} · 缺失 ${String(res.missing ?? 0)}`);
                  }}>检测…</GlassButton>
                </Row>
                <Row muted title="采纳工程总库修改…">
                  <GlassButton onClick={() => void act("library.adopt", { scope: "project" }, "已采纳工程总库修改")}>采纳…</GlassButton>
                </Row>
              </div>
            </>
          )}

          {section === "appearance" && (
            <>
              <GroupTitle>界面主题</GroupTitle>
              <div className="preset-grid">
                {THEME_PRESETS.map((p) => (
                  <button key={p.id} type="button"
                    className={`preset-card${settings.preset === p.id ? " on" : ""}`}
                    aria-pressed={settings.preset === p.id}
                    onClick={() => set({
                      preset: p.id, theme: p.theme, background: "", accent: "",
                    })}>
                    <span className="preset-preview" style={{ background: p.bg }}>
                      <i style={{ background: p.accent }} />
                      <b style={{ background: p.theme === "dark" ? "#333" : "#DDD" }} />
                      <b style={{ background: p.theme === "dark" ? "#2A2A2C" : "#E8E8E2" }} />
                    </span>
                    <span>{p.name}</span>
                  </button>
                ))}
              </div>
              <div className="setting-card">
                <Row title="深浅模式" desc="深浅统一口径，只换色阶，布局与尺寸不变。">
                  <Segmented ariaLabel="深浅模式"
                    options={[{ value: "light", label: "浅色" }, { value: "dark", label: "深色" }]}
                    value={settings.theme}
                    onChange={(v) => set({ theme: v })} />
                </Row>
                <Row title="背景色" desc="独立自定义，留空跟随预设。">
                  <span className="color-field">
                    <input type="color" aria-label="背景色"
                      value={settings.background || (settings.theme === "dark" ? "#1B1B1D" : "#F4F4F1")}
                      onChange={(e) => set({ background: e.target.value })} />
                    <code>{settings.background || "跟随预设"}</code>
                    {settings.background && (
                      <GlassButton onClick={() => set({ background: "" })}>恢复</GlassButton>
                    )}
                  </span>
                </Row>
                <Row title="强调色" desc="独立自定义，留空跟随预设。">
                  <span className="color-field">
                    <input type="color" aria-label="强调色"
                      value={settings.accent || (settings.theme === "dark" ? "#E6D29B" : "#B08D4F")}
                      onChange={(e) => set({ accent: e.target.value })} />
                    <code>{settings.accent || "跟随预设"}</code>
                    {settings.accent && (
                      <GlassButton onClick={() => set({ accent: "" })}>恢复</GlassButton>
                    )}
                  </span>
                </Row>
                <Row title="恢复默认主题">
                  <GlassButton onClick={() => set({
                    preset: "graphite-champagne", background: "", accent: "",
                  })}>恢复默认</GlassButton>
                </Row>
              </div>

              <GroupTitle>符号外观</GroupTitle>
              <div className="setting-card">
                <Row title="外观方案"
                  desc="外观应用于之后下载的元件与搜索预览的原理图符号（经典 AD 为官方原图）。改动即时保存。">
                  <Segmented ariaLabel="外观方案"
                    options={[
                      { value: "modern", label: "现代浅色" },
                      { value: "classic", label: "经典 AD" },
                      { value: "custom", label: "自定义" },
                    ]}
                    value={settings.appearance.preset}
                    onChange={(v) => setApp({ preset: v })} />
                </Row>
                <Row title="展开符号外观细项" desc="颜色、开关、字体与字号滑杆，内嵌展开即时保存。">
                  <GlassSwitch label="展开符号外观细项" checked={appearanceOpen}
                    onChange={setAppearanceOpen} />
                </Row>
                {appearanceOpen && (
                  <div className="appearance-detail accordion-in">
                    <div className="appearance-colors">
                      {APPEARANCE_COLORS.map(([key, label]) => (
                        <label key={key} className="appearance-color">
                          <span>{label}</span>
                          <input type="color" aria-label={label}
                            value={settings.appearance.colors[key]}
                            onChange={(e) => setApp({
                              preset: "custom",
                              colors: { ...settings.appearance.colors, [key]: e.target.value },
                            })} />
                          <code>{settings.appearance.colors[key]}</code>
                        </label>
                      ))}
                    </div>
                    <Row title="显示型号" desc="符号下方显示 Comment 型号文字。">
                      <GlassSwitch label="显示型号" checked={settings.appearance.showModel}
                        onChange={(v) => setApp({ showModel: v })} />
                    </Row>
                    <Row title="填充主体">
                      <GlassSwitch label="填充主体" checked={settings.appearance.fillBody}
                        onChange={(v) => setApp({ fillBody: v })} />
                    </Row>
                    <Row title="矩形主体圆角">
                      <GlassSwitch label="矩形主体圆角" checked={settings.appearance.roundedBody}
                        onChange={(v) => setApp({ roundedBody: v })} />
                    </Row>
                    <Row title="隐藏与编号相同引脚名称">
                      <GlassSwitch label="隐藏与编号相同引脚名称"
                        checked={settings.appearance.hideSamePinName}
                        onChange={(v) => setApp({ hideSamePinName: v })} />
                    </Row>
                    <Row title="字体">
                      <GlassSelect label="符号字体" value={settings.appearance.font}
                        options={["Microsoft YaHei UI", "Segoe UI", "Arial", "SimSun", "Consolas"]
                          .map((f) => ({ value: f, label: f }))}
                        onChange={(v) => setApp({ font: v })} />
                    </Row>
                    <Row title="位号字号">
                      <GlassSlider label="位号字号" min={6} max={16}
                        value={settings.appearance.designatorSize}
                        onChange={(v) => setApp({ designatorSize: v })} />
                    </Row>
                    <Row title="引脚名称字号">
                      <GlassSlider label="引脚名称字号" min={6} max={14}
                        value={settings.appearance.pinNameSize}
                        onChange={(v) => setApp({ pinNameSize: v })} />
                    </Row>
                    <Row title="引脚编号字号">
                      <GlassSlider label="引脚编号字号" min={5} max={12}
                        value={settings.appearance.pinNumberSize}
                        onChange={(v) => setApp({ pinNumberSize: v })} />
                    </Row>
                    <Row title="图形线宽">
                      <GlassSlider label="图形线宽" min={0.5} max={2.5} step={0.1}
                        value={settings.appearance.lineWidth}
                        format={(v) => v.toFixed(1)}
                        onChange={(v) => setApp({ lineWidth: v })} />
                    </Row>
                    <Row title="圆角半径">
                      <GlassSlider label="圆角半径" min={0} max={60} step={2}
                        value={settings.appearance.cornerRadiusMil}
                        format={(v) => `${v} mil`}
                        onChange={(v) => setApp({ cornerRadiusMil: v })} />
                    </Row>
                  </div>
                )}
              </div>
            </>
          )}

          {section === "update" && (
            <>
              <GroupTitle>版本更新</GroupTitle>
              <div className="setting-card">
                <Row title="每天自动检查更新">
                  <GlassSwitch label="每天自动检查更新" checked={settings.autoUpdate}
                    onChange={(v) => set({ autoUpdate: v })} />
                </Row>
                <Row title="接收预览版更新" desc="预览版包含尚未正式发布的功能，可能不稳定。">
                  <GlassSwitch label="接收预览版更新" checked={settings.betaUpdate}
                    onChange={(v) => set({ betaUpdate: v })} />
                </Row>
                <Row title="当前版本" desc="Libris Next（WebView2 前端）· 安装更新前请保存工程并关闭 AD。">
                  <GlassButton onClick={async () => {
                    const res = await act("update.check", {}, "检查完成");
                    if (res) notify(res.available
                      ? `有新版本 ${String((res.release as { version?: string })?.version ?? "")}`
                      : "已是最新版本");
                  }}>检查更新</GlassButton>
                </Row>
              </div>
            </>
          )}

          {section === "help" && (
            <>
              <GroupTitle>帮助与反馈</GroupTitle>
              <div className="setting-card">
                <Row title="使用前请核对元件"
                  desc="请根据器件数据手册核对引脚与焊盘编号、尺寸、极性。符号、封装和 3D 模型来自嘉立创 EDA / EasyEDA，在线数据转换可能存在差异，请确认后用于设计。">
                  <GlassButton onClick={() => { set({ usageNoticeVersion: 0 }); notify("下次启动重新显示核对提示"); }}>重新查看</GlassButton>
                </Row>
                <Row title="反馈问题" desc="在 GitHub 仓库提交 Issue。">
                  <GlassButton onClick={() => void callHost("openExternal", { url: "https://github.com/LLCHARLES/libris-next/issues" })}>打开</GlassButton>
                </Row>
                <Row title="导出诊断包" desc="导出反馈 ZIP（日志与设置）。">
                  <GlassButton onClick={async () => {
                    const res = await act("diagnostics.export", {}, "已导出诊断包");
                    if (res?.path) notify(`诊断包：${String(res.path)}`);
                  }}>导出…</GlassButton>
                </Row>
                <Row title="清空搜索历史">
                  <GlassButton onClick={async () => {
                    await callHost("history.clear");
                    notify("已清空搜索历史");
                  }}>清空</GlassButton>
                </Row>
                <Row title="下载时包含 3D 模型">
                  <GlassSwitch label="下载时包含 3D 模型" checked={settings.download3dByDefault}
                    onChange={(v) => set({ download3dByDefault: v })} />
                </Row>
                <Row title="关于" desc="Libris — 安静地找器件、看器件、放器件。">
                  <span className="faint">v0.2.0-dev</span>
                </Row>
              </div>
            </>
          )}
        </div>
      </div>
    </div>
  );
}
