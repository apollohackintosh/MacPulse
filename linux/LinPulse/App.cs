// LinPulse – a live system dashboard that sits on the Linux desktop like a widget.
// Linux counterpart of MacPulse (App.swift). © 2026 AI Minds Lab
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using SkiaSharp;

namespace LinPulse;

/// Borderless transparent window that shows the rendered dashboard.
sealed class PulseWindow : Window
{
    readonly Image _img = new() { Stretch = Stretch.None };
    WriteableBitmap? _wb;
    Settings _cfg;
    public bool Unlocked { get; private set; }

    public PulseWindow(Settings cfg)
    {
        _cfg = cfg;
        Title = "LinPulse";
        SystemDecorations = SystemDecorations.None;
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        CanResize = false; ShowInTaskbar = false; ShowActivated = false; Focusable = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Content = _img;
        Opened += (_, _) => DispatcherTimer.RunOnce(ApplyX11, TimeSpan.FromMilliseconds(300));
        PointerPressed += (_, e) => { if (Unlocked) BeginMoveDrag(e); };
        PositionChanged += (_, _) => { if (Unlocked) { _cfg.X = Position.X; _cfg.Y = Position.Y; SettingsStore.Save(_cfg); } };
    }

    public void ApplySettings(Settings s) { _cfg = s; Topmost = s.AlwaysOnTop; ApplyX11(); }

    public void SetUnlocked(bool on) { Unlocked = on; ApplyX11(); }

    void ApplyX11()
    {
        var h = TryGetPlatformHandle();
        if (h != null && OperatingSystem.IsLinux()) X11.Apply(h.Handle, below: !_cfg.AlwaysOnTop, clickThrough: !Unlocked);
    }

    public void Show(SKBitmap bmp)
    {
        double scale = RenderScaling;
        var ps = new PixelSize(bmp.Width, bmp.Height);
        if (_wb == null || _wb.PixelSize != ps)
        {
            _wb?.Dispose();
            _wb = new WriteableBitmap(ps, new Vector(96 * scale, 96 * scale), PixelFormat.Bgra8888, AlphaFormat.Premul);
            _img.Source = _wb;
        }
        using (var fb = _wb.Lock())
        {
            unsafe
            {
                byte* src = (byte*)bmp.GetPixels(), dst = (byte*)fb.Address;
                int rowBytes = Math.Min(bmp.RowBytes, fb.RowBytes);
                for (int y = 0; y < bmp.Height; y++) Buffer.MemoryCopy(src + y * bmp.RowBytes, dst + y * fb.RowBytes, fb.RowBytes, rowBytes);
            }
        }
        _img.Width = ps.Width / scale; _img.Height = ps.Height / scale;
        _img.InvalidateVisual();
        Place(ps);
    }

    void Place(PixelSize ps)
    {
        var screen = Screens.Primary ?? Screens.All.FirstOrDefault();
        if (screen == null) return;
        var wa = screen.WorkingArea;
        int margin = (int)(20 * screen.Scaling);
        int x = _cfg.X ?? wa.Right - ps.Width - margin, y = _cfg.Y ?? wa.Y + margin;
        // keep it reachable if a monitor was unplugged
        if (!Screens.All.Any(sc => sc.WorkingArea.Intersects(new PixelRect(x + 60, y + 60, 100, 100)))) { x = wa.Right - ps.Width - margin; y = wa.Y + margin; _cfg.X = null; _cfg.Y = null; }
        if (!Unlocked && Position != new PixelPoint(x, y)) Position = new PixelPoint(x, y);
    }
}

public sealed class App : Application
{
    Settings _cfg = new();
    PulseWindow? _win;
    Monitor? _monitor;
    TrayIcon? _tray;
    volatile bool _paused, _stop;
    readonly AutoResetEvent _wake = new(false);
    int _lastIconPct = -1; DateTime _lastIcon = DateTime.MinValue;

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _cfg = SettingsStore.Load();
            _win = new PulseWindow(_cfg) { Topmost = _cfg.AlwaysOnTop };
            if (!_cfg.Hidden) _win.Show(); else _paused = true;
            _monitor = new Monitor(() => _cfg);
            BuildTray(desktop);
            WatchSettings();
            new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "pulse" }.Start();
            desktop.Exit += (_, _) => { _stop = true; _wake.Set(); if (_tray != null) _tray.IsVisible = false; };
        }
        base.OnFrameworkInitializationCompleted();
    }

    void Loop()
    {
        bool onBattery = false;
        while (!_stop)
        {
            if (!_paused && _monitor != null)
            {
                var snap = _monitor.Sample();
                onBattery = snap.Battery is { PluggedIn: false };
                var bmp = Renderer.Render(snap, _cfg, _win?.Unlocked ?? false, (float)(_win?.RenderScaling ?? 1));
                Dispatcher.UIThread.Post(() => { _win?.Show(bmp); bmp.Dispose(); UpdateTray(snap); });
            }
            _wake.WaitOne(Math.Max(500, onBattery ? _cfg.BatteryIntervalMs : _cfg.IntervalMs));
        }
    }

    void WatchSettings()
    {
        System.IO.Directory.CreateDirectory(SettingsStore.Dir);
        var fsw = new FileSystemWatcher(SettingsStore.Dir, "settings.json") { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size, EnableRaisingEvents = true };
        IDisposable? debounce = null;
        fsw.Changed += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            debounce?.Dispose();
            debounce = DispatcherTimer.RunOnce(() => { _cfg = SettingsStore.Load(); _win?.ApplySettings(_cfg); _wake.Set(); }, TimeSpan.FromMilliseconds(400));
        });
    }

    // ------------------------------------------------------------ tray (the counterpart of the Mac menu bar item)
    void UpdateTray(Snapshot s)
    {
        if (_tray == null) return;
        int pct = (int)Math.Round(s.CpuTotal);
        _tray.ToolTipText = $"LinPulse – CPU {pct}%{(s.CpuTemp is double t ? $" {t:0}°" : "")} · GPU {s.GpuUtil:0}% · RAM {s.MemFraction * 100:0}%";
        if (pct == _lastIconPct || (DateTime.UtcNow - _lastIcon).TotalSeconds < 5) return;
        _lastIconPct = pct; _lastIcon = DateTime.UtcNow;
        _tray.Icon = TrayIconImage(pct);
    }

    static WindowIcon TrayIconImage(int pct)
    {
        using var bmp = new SKBitmap(64, 64, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(SKColors.Transparent);
            using var track = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 7, Color = new SKColor(255, 255, 255, 90) };
            c.DrawCircle(32, 32, 27, track);
            using var arc = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 8, StrokeCap = SKStrokeCap.Round, Color = Theme.Load(pct) };
            using (var p = new SKPath()) { p.AddArc(new SKRect(5, 5, 59, 59), -90, Math.Max(pct, 1) * 3.6f); c.DrawPath(p, arc); }
            using var txt = new SKPaint { IsAntialias = true, Color = SKColors.White, TextAlign = SKTextAlign.Center,
                                          Typeface = SKTypeface.FromFamilyName(null, SKFontStyle.Bold), TextSize = pct >= 100 ? 20 : 26 };
            c.DrawText(pct.ToString(), 32, 41, txt);
        }
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return new WindowIcon(new MemoryStream(data.ToArray()));
    }

    void BuildTray(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var menu = new NativeMenu();
        NativeMenuItem Item(string header, Action click, bool? check = null)
        {
            var it = new NativeMenuItem(header);
            if (check != null) { it.ToggleType = NativeMenuItemToggleType.CheckBox; it.IsChecked = check.Value; }
            it.Click += (_, _) => click();
            return it;
        }

        NativeMenuItem show = null!, top = null!, unlock = null!, startup = null!;
        show = Item("Show Dashboard", () =>
        {
            if (_win!.IsVisible) { _win.Hide(); _paused = true; _cfg.Hidden = true; }
            else { _win.Show(); _paused = false; _cfg.Hidden = false; _wake.Set(); _win.ApplySettings(_cfg); }
            show.IsChecked = !_cfg.Hidden; SettingsStore.Save(_cfg);
        }, !_cfg.Hidden);
        top = Item("Keep Above Other Windows", () => { _cfg.AlwaysOnTop = !_cfg.AlwaysOnTop; top.IsChecked = _cfg.AlwaysOnTop; SettingsStore.Save(_cfg); _win!.ApplySettings(_cfg); }, _cfg.AlwaysOnTop);

        var look = new NativeMenuItem("Look") { Menu = new NativeMenu() };
        foreach (var (name, label) in new[] { ("Clear", "Clear (text and graphs only)"), ("Blend", "Blend with Desktop (tinted)"), ("Panel", "Dark Panel") })
        {
            var it = new NativeMenuItem(label) { ToggleType = NativeMenuItemToggleType.Radio, IsChecked = _cfg.Style.Equals(name, StringComparison.OrdinalIgnoreCase) };
            it.Click += (_, _) => { _cfg.Style = name; SettingsStore.Save(_cfg); foreach (var m in look.Menu!.Items.OfType<NativeMenuItem>()) m.IsChecked = m == it; _wake.Set(); };
            look.Menu.Items.Add(it);
        }
        var size = new NativeMenuItem("Size") { Menu = new NativeMenu() };
        foreach (var sc in new[] { 0.8, 0.9, 1.0, 1.15, 1.3 })
        {
            var it = new NativeMenuItem($"{sc * 100:0}%") { ToggleType = NativeMenuItemToggleType.Radio, IsChecked = Math.Abs(_cfg.Scale - sc) < 0.01 };
            it.Click += (_, _) => { _cfg.Scale = sc; SettingsStore.Save(_cfg); foreach (var m in size.Menu!.Items.OfType<NativeMenuItem>()) m.IsChecked = m == it; _wake.Set(); };
            size.Menu.Items.Add(it);
        }
        unlock = Item("Unlock to Move", () => { _win!.SetUnlocked(!_win.Unlocked); unlock.IsChecked = _win.Unlocked; _wake.Set(); }, false);
        var reset = Item("Move to Top Right", () => { _cfg.X = null; _cfg.Y = null; SettingsStore.Save(_cfg); _wake.Set(); });
        var monitorApp = Item("Open System Monitor", OpenSystemMonitor);
        startup = Item("Start at Login", () => { SettingsStore.SetAutostart(!SettingsStore.IsAutostart()); startup.IsChecked = SettingsStore.IsAutostart(); }, SettingsStore.IsAutostart());
        var quit = Item("Quit LinPulse", () => desktop.Shutdown());

        foreach (var it in new NativeMenuItemBase[] { show, top, look, size, unlock, reset, new NativeMenuItemSeparator(), monitorApp, startup, new NativeMenuItemSeparator(), quit })
            menu.Items.Add(it);

        _tray = new TrayIcon { Icon = TrayIconImage(0), ToolTipText = "LinPulse", Menu = menu, IsVisible = true };
        _tray.Clicked += (_, _) => show.IsChecked = show.IsChecked; // left click opens the menu on most desktops
        TrayIcon.SetIcons(this, new TrayIcons { _tray });
    }

    static void OpenSystemMonitor()
    {
        foreach (var app in new[] { "gnome-system-monitor", "plasma-systemmonitor", "ksysguard", "xfce4-taskmanager", "mate-system-monitor", "lxtask" })
        {
            try { Process.Start(new ProcessStartInfo(app) { UseShellExecute = false }); return; } catch { }
        }
    }
}
