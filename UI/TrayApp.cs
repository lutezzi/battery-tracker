using System.Text.Json;
using BatteryTracker.Core;
using Microsoft.Win32;

namespace BatteryTracker.UI;

public sealed class TrayApp : ApplicationContext
{
    readonly NotifyIcon _tray = new();
    readonly MainWindow _window = new();
    readonly DeviceMonitor _monitor = new();
    readonly Settings _settings = Settings.Load();
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 30_000 };
    readonly FileSystemWatcher? _modelWatcher;
    Icon? _icon;
    bool _polling, _hintShown;
    IReadOnlyList<DeviceState> _last = [];
    DateTime _lastAt;

    public TrayApp(bool startMinimized, string? screenshot = null)
    {
        ModelLibrary.EnsureFolder();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Aç", null, (_, _) => _window.BringToFront2());
        menu.Items.Add("Şimdi yenile", null, async (_, _) => await PollAsync());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Çıkış", null, (_, _) => ExitThread());
        _tray.ContextMenuStrip = menu;
        _tray.Text = "BatteryTracker – okunuyor…";
        SetIcon(null, false);
        _tray.Visible = true;
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) _window.BringToFront2(); };

        _window.MessageReceived += OnWebMessage;
        _window.Hidden += () =>
        {
            if (_hintShown) return;
            _hintShown = true;
            _tray.ShowBalloonTip(4000, "BatteryTracker arka planda", "Pilleri takip etmeye devam ediyorum. Kapatmak için tepsi ikonuna sağ tıkla → Çıkış.", ToolTipIcon.Info);
        };

        // Models klasörüne dosya eklenince arayüzü hemen güncelle.
        try
        {
            _modelWatcher = new FileSystemWatcher(ModelLibrary.Dir) { EnableRaisingEvents = true, IncludeSubdirectories = true };
            // Büyük dosya kopyalanırken onlarca olay gelir; son olaydan 1.5 sn sonra bir kez güncelle.
            var debounce = new System.Windows.Forms.Timer { Interval = 1500 };
            debounce.Tick += (_, _) => { debounce.Stop(); PushState(); };
            void Kick() => _window.BeginInvoke(() => { debounce.Stop(); debounce.Start(); });
            _modelWatcher.Created += (_, _) => Kick();
            _modelWatcher.Changed += (_, _) => Kick();
            _modelWatcher.Deleted += (_, _) => Kick();
            _modelWatcher.Renamed += (_, _) => Kick();
        }
        catch (Exception e) { Log.Write("Model izleyici başlatılamadı: " + e.Message); }

        _ = _window.Handle; // BeginInvoke için pencere tutamacı hazır olsun
        if (!startMinimized) _window.Show();

        // Pencere açıkken 5 sn'de bir, tepsideyken 30 sn'de bir oku.
        _timer.Interval = 5_000;
        _timer.Tick += async (_, _) =>
        {
            bool watching = _window.Visible && _window.WindowState != FormWindowState.Minimized;
            if (watching || DateTime.Now - _lastAt >= TimeSpan.FromSeconds(30)) await PollAsync();
        };
        _timer.Start();

        // Cihaz takılıp çıkarılınca (kablo, Bluetooth bağlantısı) beklemeden yeniden oku.
        var plugDebounce = new System.Windows.Forms.Timer { Interval = 1200 };
        plugDebounce.Tick += async (_, _) => { plugDebounce.Stop(); await PollAsync(); };
        HidSharp.DeviceList.Local.Changed += (_, _) =>
        {
            try { _window.BeginInvoke(() => { plugDebounce.Stop(); plugDebounce.Start(); }); } catch { }
        };
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        _ = PollAsync();

        if (screenshot != null)
            _ = Task.Run(async () =>
            {
                await Task.Delay(500);
                await (Task)_window.Invoke(() => _window.CaptureAsync(screenshot));
                _window.BeginInvoke(ExitThread);
            });
    }

    public void ShowWindow() => _window.BringToFront2();

    void OnWebMessage(JsonElement m)
    {
        switch (m.GetProperty("type").GetString())
        {
            case "ready": PushState(); break;
            case "refresh": _ = PollAsync(); break;
            case "setAutostart": Settings.Autostart = m.GetProperty("value").GetBoolean(); PushState(); break;
            case "setThreshold":
                _settings.LowThreshold = Math.Clamp(m.GetProperty("value").GetInt32(), 5, 50);
                _settings.Save();
                PushState();
                break;
            case "openModels":
                System.Diagnostics.Process.Start("explorer.exe", ModelLibrary.Dir);
                break;
        }
    }

    async void OnPowerModeChanged(object? s, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) { await Task.Delay(5000); await PollAsync(); }
    }

    async Task PollAsync()
    {
        if (_polling) return;
        _polling = true;
        _window.Post(new { type = "polling" });
        try
        {
            _last = await Task.Run(_monitor.Poll);
            _lastAt = DateTime.Now;
            UpdateTray();
            PushState();
        }
        catch (Exception e) { Log.Write("Okuma turu hatası: " + e); }
        finally { _polling = false; }
    }

    void PushState()
    {
        var devices = _last.Select(s =>
        {
            var model = ModelLibrary.Find(s.Info);
            bool preparing = false;
            if (model is { } found)
            {
                var full = Path.Combine(ModelLibrary.Dir, found.file);
                if (ModelOptimizer.Ready(full) == null)
                {
                    // İlk kez görülen büyük model: arka planda küçült, bitince arayüzü güncelle.
                    preparing = true;
                    model = null;
                    ModelOptimizer.Start(full, () => _window.BeginInvoke(PushState));
                }
            }
            return new
            {
                id = s.Info.Id,
                name = s.Info.Name,
                kind = s.Info.Kind.ToString().ToLowerInvariant(),
                percent = s.DisplayPercent,
                charging = s.Info.Charging,
                connected = s.Info.Connected,
                source = s.Info.Source,
                approximate = s.Info.Approximate,
                note = s.Info.Note,
                stale = s.IsStale,
                lastKnownAt = s.LastKnownAt?.ToString("o"),
                model = model is { } mm ? $"{ModelLibrary.ToUrl(mm.file)}?v={mm.version}" : null,
                modelTransform = model is { } mt ? ModelLibrary.ReadTransform(mt.file) : null,
                modelHint = ModelLibrary.CandidateKeys(s.Info).First() + ".glb",
                modelPreparing = preparing,
            };
        }).ToList();

        _window.Post(new
        {
            type = "state",
            updated = _lastAt == default ? null : _lastAt.ToString("o"),
            devices,
            settings = new { lowThreshold = _settings.LowThreshold, autostart = Settings.Autostart },
            modelsDir = ModelLibrary.Dir,
        });
    }

    void UpdateTray()
    {
        var connected = _last.Where(s => s.Info.Connected && s.DisplayPercent != null).ToList();
        var lowest = connected.MinBy(s => s.DisplayPercent);
        SetIcon(lowest?.DisplayPercent, lowest?.Info.Charging ?? false);

        var tip = connected.Count == 0
            ? "BatteryTracker – bağlı cihaz yok"
            : string.Join("\n", connected.Select(s => $"{Short(s.Info.Name)}: {(s.Info.Approximate ? "~" : "")}{s.DisplayPercent}%{(s.Info.Charging ? " ⚡" : "")}"));
        _tray.Text = tip.Length > 127 ? tip[..127] : tip;

        int th = _settings.LowThreshold;
        foreach (var s in _last)
        {
            var p = s.Info.Percent;
            if (p is null) continue;
            if (s.Info.Charging || p > th + 5) { s.LowNotified = false; continue; }
            if (p <= th && !s.LowNotified)
            {
                s.LowNotified = true;
                _tray.ShowBalloonTip(8000, "Pil azaldı", $"{s.Info.Name}: %{p} kaldı. Şarja takmayı unutma.", ToolTipIcon.Warning);
            }
        }
    }

    static string Short(string n) => n.Length > 22 ? n[..22] : n;

    void SetIcon(int? pct, bool charging)
    {
        var old = _icon;
        _icon = TrayIconRenderer.Render(pct, charging);
        _tray.Icon = _icon;
        old?.Dispose();
    }

    protected override void ExitThreadCore()
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _timer.Stop();
        _modelWatcher?.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _window.AllowClose = true;
        _window.Close();
        _window.Dispose();
        _icon?.Dispose();
        base.ExitThreadCore();
    }
}
