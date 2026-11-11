using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text.Json;
using BatteryTracker.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace BatteryTracker.UI;

/// <summary>
/// Ana pencere: içinde WebView2 ile çizilen 3D arayüz.
/// Pencere gizlenince WebView2 tamamen kapatılır (tarayıcı + GPU işlemleri biter),
/// açılınca yeniden kurulur. Böylece tepsideyken uygulama sadece birkaç on MB kullanır.
/// </summary>
public sealed class MainWindow : Form
{
    const string Origin = "https://app.local/";
    static readonly TimeSpan UnloadAfter = TimeSpan.FromSeconds(15);

    WebView2? _web;
    CoreWebView2Environment? _env;
    bool _ready, _creating;
    string? _pending;
    readonly System.Windows.Forms.Timer _unloadTimer = new();

    public event Action<JsonElement>? MessageReceived;
    public event Action? Hidden;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool AllowClose { get; set; }

    public MainWindow()
    {
        Text = "BatteryTracker";
        BackColor = Color.FromArgb(9, 10, 14);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(720, 520);
        Size = new Size(1180, 760);
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
            if (s != null) Icon = new Icon(s);

        _unloadTimer.Interval = (int)UnloadAfter.TotalMilliseconds;
        _unloadTimer.Tick += (_, _) => { _unloadTimer.Stop(); if (!Visible || WindowState == FormWindowState.Minimized) DestroyWeb(); };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int on = 1;
        DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int));             // koyu başlık çubuğu
        int caption = 0x000E0A09;                                            // BGR: rgb(9,10,14)
        DwmSetWindowAttribute(Handle, 35, ref caption, sizeof(int));        // başlık rengi (Win11)
    }

    // ---------- WebView yaşam döngüsü ----------

    async Task CreateWebAsync()
    {
        if (_web != null || _creating) return;
        _creating = true;
        try
        {
            var web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(9, 10, 14) };
            Controls.Add(web);
            _env ??= await CoreWebView2Environment.CreateAsync(null, Path.Combine(Log.Dir, "WebView2"));
            await web.EnsureCoreWebView2Async(_env);
            _web = web;

            var core = web.CoreWebView2;
#if !DEBUG
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
#endif
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnResource;
            core.WebMessageReceived += OnWebMessage;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.Navigate(Origin + "index.html");
        }
        catch (Exception e)
        {
            Log.Write("WebView2 başlatılamadı: " + e);
            MessageBox.Show(this, "Arayüz başlatılamadı. Microsoft Edge WebView2 Runtime yüklü olmalı.\n\n" + e.Message,
                "BatteryTracker", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { _creating = false; }
    }

    void DestroyWeb()
    {
        if (_web == null) return;
        _ready = false;
        Controls.Remove(_web);
        _web.Dispose(); // tarayıcı, GPU ve sayfa işlemleri kapanır
        _web = null;
        _env = null;
        Memory.Trim();
        Log.Write("Arayüz bellekten kaldırıldı (pencere gizli).");
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) { _unloadTimer.Stop(); _ = CreateWebAsync(); }
        else _unloadTimer.Start();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (WindowState == FormWindowState.Minimized) _unloadTimer.Start();
        else if (Visible) { _unloadTimer.Stop(); _ = CreateWebAsync(); }
    }

    // ---------- mesajlaşma ----------

    void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement.Clone();
            if (root.TryGetProperty("type", out var t) && t.GetString() == "ready")
            {
                _ready = true;
                if (_pending != null) _web?.CoreWebView2.PostWebMessageAsJson(_pending);
            }
            MessageReceived?.Invoke(root);
        }
        catch (Exception ex) { Log.Write("Web mesajı hatası: " + ex.Message); }
    }

    public void Post(object message)
    {
        var json = JsonSerializer.Serialize(message, JsonOpts);
        if (message.GetType().GetProperty("type")?.GetValue(message) as string == "state") _pending = json;
        if (_ready && _web?.CoreWebView2 != null) _web.CoreWebView2.PostWebMessageAsJson(json);
    }

    public static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    // ---------- dosya sunumu ----------
    // app.local/...      -> exe içine gömülü arayüz dosyaları
    // app.local/models/  -> exe yanındaki Models klasörü (varsa optimize edilmiş kopya)
    void OnResource(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var path = new Uri(e.Request.Uri).AbsolutePath.TrimStart('/');
        Stream? stream = null;
        if (path.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
        {
            var file = ModelLibrary.Resolve(path["models/".Length..]);
            if (file != null)
            {
                var served = ModelOptimizer.Ready(file) ?? file;
                // Paylaşımlı aç: kullanıcı açıkken modeli değiştirebilsin/silebilsin.
                stream = new FileStream(served, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            }
        }
        else if (WebAssets.TryGetValue(Uri.UnescapeDataString(path), out var res))
        {
            stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(res);
        }

        var envr = _web!.CoreWebView2.Environment;
        e.Response = stream == null
            ? envr.CreateWebResourceResponse(null, 404, "Not Found", "")
            : envr.CreateWebResourceResponse(stream, 200, "OK", $"Content-Type: {Mime(path)}\r\nCache-Control: no-cache");
    }

    // Gömülü kaynak adları "web/lib\addons\x.js" gibi karışık ayraçlı olabilir; "lib/addons/x.js" -> kaynak adı.
    static readonly Dictionary<string, string> WebAssets = Assembly.GetExecutingAssembly()
        .GetManifestResourceNames()
        .Where(n => n.StartsWith("web/") || n.StartsWith("web\\"))
        .ToDictionary(n => n[4..].Replace('\\', '/'), n => n, StringComparer.OrdinalIgnoreCase);

    static string Mime(string p) => Path.GetExtension(p).ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".js" or ".mjs" => "text/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".json" or ".gltf" => "application/json",
        ".glb" => "model/gltf-binary",
        ".bin" => "application/octet-stream",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".webp" => "image/webp",
        ".svg" => "image/svg+xml",
        ".ktx2" => "image/ktx2",
        _ => "application/octet-stream",
    };

    // ---------- pencere ----------

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!AllowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true; // X'e basınca tepsiye küçül
            Hide();
            Hidden?.Invoke();
            return;
        }
        _unloadTimer.Dispose();
        base.OnFormClosing(e);
    }

    public void BringToFront2()
    {
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
    }

    /// <summary>Test için: sayfanın ekran görüntüsünü PNG olarak kaydeder.</summary>
    public async Task CaptureAsync(string file, int settleMs = 2500)
    {
        while (_web?.CoreWebView2 == null || !_ready) await Task.Delay(200);
        await Task.Delay(settleMs);
        await using var fs = File.Create(file);
        await _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}
