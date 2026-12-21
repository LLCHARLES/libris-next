using System;
using System.IO;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LibrisNext.Host;

/// <summary>
/// AD 面板宿主骨架：一个 WebView2 承载全界面。
/// AD 注册（Panels / 冻结宿主 ABI）沿用现仓 Libris 做法，第 0 期实机接。
/// </summary>
public sealed class PanelForm : Form
{
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private readonly Bridge _bridge;

    public PanelForm()
    {
        Text = "Libris";
        Controls.Add(_web);
        _bridge = new Bridge(msg => _web.CoreWebView2?.PostWebMessageAsJson(msg));
        Load += async (_, _) => await InitAsync();
    }

    private async System.Threading.Tasks.Task InitAsync()
    {
        var userData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Libris", "WebView2");
        var env = await CoreWebView2Environment.CreateAsync(null, userData);
        await _web.EnsureCoreWebView2Async(env);

        var dist = Path.Combine(AppContext.BaseDirectory, "web");
        _web.CoreWebView2.SetVirtualHostNameToFolderMapping(
            "libris.local", dist, CoreWebView2HostResourceAccessKind.Allow);
        _web.CoreWebView2.WebMessageReceived += (_, e) =>
            _bridge.Handle(e.WebMessageAsJson);
        _web.CoreWebView2.Navigate("https://libris.local/index.html");
    }
}
