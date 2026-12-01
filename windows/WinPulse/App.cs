// WinPulse – a live system dashboard that sits on the Windows desktop like a widget.
// Windows counterpart of MacPulse (App.swift). © 2026 AI Minds Lab
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WinPulse;

/// Borderless, per-pixel-alpha desktop panel. Click-through unless "Unlock to move" is on.
sealed class PulseWindow : Form
{
    Settings _cfg;
    Snapshot? _last;
    IntPtr _memDc, _hbmp, _oldBmp, _bits; Bitmap? _bmp; int _bw, _bh, _contentH;
    public bool Unlocked { get; private set; }

    public PulseWindow(Settings cfg)
    {
        _cfg = cfg;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Text = "WinPulse";
        SystemEvents.DisplaySettingsChanged += (_, _) => BeginInvoke(() => { KeepOnScreen(); Redraw(); });
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= (int)(Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT);
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); ApplyZOrder(); }

    const int WM_NCHITTEST = 0x84, HTCAPTION = 2, WM_EXITSIZEMOVE = 0x232, WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCHITTEST && Unlocked) { m.Result = (IntPtr)HTCAPTION; return; }
        if (m.Msg == WM_MOUSEACTIVATE) { m.Result = (IntPtr)MA_NOACTIVATE; return; }
        if (m.Msg == WM_EXITSIZEMOVE) { _cfg.X = Left; _cfg.Y = Top; SettingsStore.Save(_cfg); }
        base.WndProc(ref m);
    }

    public void ApplySettings(Settings s) { _cfg = s; ApplyZOrder(); Redraw(); }

    public void SetUnlocked(bool on)
    {
        Unlocked = on;
        long ex = Native.GetWindowLongPtr(Handle, Native.GWL_EXSTYLE).ToInt64();
        ex = on ? ex & ~Native.WS_EX_TRANSPARENT : ex | Native.WS_EX_TRANSPARENT;
        Native.SetWindowLongPtr(Handle, Native.GWL_EXSTYLE, new IntPtr(ex));
        Redraw();
    }

    void ApplyZOrder()
    {
        if (!IsHandleCreated) return;
        const uint f = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE;
        if (_cfg.AlwaysOnTop)
        {
            Native.SetWindowLongPtr(Handle, Native.GWLP_HWNDPARENT, IntPtr.Zero);
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, f);
        }
        else
        {
            // Owned by the desktop (Progman): sits on the wallpaper behind every app and survives Win+D.
            Native.SetWindowLongPtr(Handle, Native.GWLP_HWNDPARENT, Native.FindWindow("Progman", null));
            Native.SetWindowPos(Handle, Native.HWND_NOTOPMOST, 0, 0, 0, 0, f);
            Native.SetWindowPos(Handle, Native.HWND_BOTTOM, 0, 0, 0, 0, f);
        }
    }

    float ScaleK => (float)(Native.GetDpiForSystem() / 96.0 * Math.Clamp(_cfg.Scale, 0.5, 3));

    public void Render(Snapshot s)
    {
        if (App.Redact)
        {
            if (s.NetSsid.Length > 0) s.NetSsid = "Home Wi-Fi";
            if (s.NetAddress != "—") s.NetAddress = "192.168.1.20";
        }
        _last = s; Redraw();
    }

    public void MoveTopRight() { _cfg.X = null; _cfg.Y = null; SettingsStore.Save(_cfg); Redraw(); }

    void KeepOnScreen()
    {
        if (_cfg.X is int x && _cfg.Y is int y)
        {
            var r = new Rectangle(x, y, Math.Max(_bw, 200), Math.Max(_contentH, 200));
            r.Inflate(-60, -60);
            if (!Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(r))) { _cfg.X = null; _cfg.Y = null; }
        }
    }

    void Redraw()
    {
        if (_last == null || !IsHandleCreated) return;
        float k = ScaleK;
        using var dash = new Dashboard(k, _cfg.Style, Unlocked);
        int w = (int)Math.Ceiling(Dashboard.Width * k) + 2;
        int maxH = (int)Math.Ceiling(1400 * k);
        if (_bw != w || _bh != maxH) AllocDib(w, maxH);

        using (var g = Graphics.FromImage(_bmp!))
        {
            g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
            g.Clear(Color.Transparent);
            g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceOver;
            _contentH = Math.Min(dash.Paint(g, _last) + 2, _bh);
        }

        KeepOnScreen();
        var wa = Screen.PrimaryScreen!.WorkingArea;
        int margin = (int)(20 * k);
        int left = _cfg.X ?? wa.Right - _bw - margin, top = _cfg.Y ?? wa.Top + margin;
        if (Unlocked && Capture) { left = Left; top = Top; }

        var ptDst = new Native.POINT { x = left, y = top };
        var size = new Native.SIZE { cx = _bw, cy = _contentH };
        var ptSrc = new Native.POINT();
        var blend = new Native.BLENDFUNCTION { SourceConstantAlpha = (byte)(Math.Clamp(_cfg.Opacity, 0.15, 1) * 255), AlphaFormat = 1 };
        IntPtr screen = Native.GetDC(IntPtr.Zero);
        Native.UpdateLayeredWindow(Handle, screen, ref ptDst, ref size, _memDc, ref ptSrc, 0, ref blend, 2);
        Native.ReleaseDC(IntPtr.Zero, screen);
        if (!_cfg.AlwaysOnTop) ApplyZOrder();
    }

    public void SavePng(string path)
    {
        if (_bmp == null) return;
        using var bg = new Bitmap(_bw, _contentH);
        using (var g = Graphics.FromImage(bg))
        {
            using var lg = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, _bw, _contentH), Color.FromArgb(58, 80, 110), Color.FromArgb(120, 92, 80), 60f);
            g.FillRectangle(lg, 0, 0, _bw, _contentH);
            g.DrawImage(_bmp, new Rectangle(0, 0, _bw, _contentH), new Rectangle(0, 0, _bw, _contentH), GraphicsUnit.Pixel);
        }
        bg.Save(path, ImageFormat.Png);
    }

    void AllocDib(int w, int h)
    {
        FreeDib();
        _bw = w; _bh = h;
        var bi = new Native.BITMAPINFOHEADER { biSize = (uint)Marshal.SizeOf<Native.BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        IntPtr screen = Native.GetDC(IntPtr.Zero);
        _memDc = Native.CreateCompatibleDC(screen);
        Native.ReleaseDC(IntPtr.Zero, screen);
        _hbmp = Native.CreateDIBSection(_memDc, ref bi, 0, out _bits, IntPtr.Zero, 0);
        _oldBmp = Native.SelectObject(_memDc, _hbmp);
        _bmp = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, _bits);
    }

    void FreeDib()
    {
        _bmp?.Dispose(); _bmp = null;
        if (_memDc != IntPtr.Zero) { Native.SelectObject(_memDc, _oldBmp); Native.DeleteDC(_memDc); _memDc = IntPtr.Zero; }
        if (_hbmp != IntPtr.Zero) { Native.DeleteObject(_hbmp); _hbmp = IntPtr.Zero; }
    }

    protected override void Dispose(bool disposing) { FreeDib(); base.Dispose(disposing); }
}

static class App
{
    static Settings _cfg = new();
    static volatile bool _paused, _stop;
    static readonly AutoResetEvent Wake = new(false);
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    [STAThread]
    static void Main(string[] args)
    {
        // Test mode: --snapshot <png> [Clear|Blend|Panel] [--redact] renders one frame to a PNG and exits.
        // It can run next to a normal copy. --redact swaps the Wi-Fi name and IP address for placeholders,
        // for screenshots that will be shared.
        int snapIdx = Array.IndexOf(args, "--snapshot");
        bool snapshot = snapIdx >= 0 && snapIdx + 1 < args.Length;
        Redact = args.Contains("--redact");

        using var mutex = new Mutex(true, snapshot ? @"Local\WinPulse.Snapshot" : @"Local\WinPulse.SingleInstance", out bool created);
        if (!created) return;

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        _cfg = SettingsStore.Load();

        if (snapshot)
        {
            string? style = args.Skip(snapIdx + 2).FirstOrDefault(a => !a.StartsWith("--"));
            if (style != null) _cfg.Style = style;
            _cfg.Hidden = false; _cfg.AlwaysOnTop = false;
        }

        var win = new PulseWindow(_cfg);
        win.Show();
        if (_cfg.Hidden && !snapshot) { win.Hide(); _paused = true; }

        var monitor = new Monitor(() => _cfg);
        bool onBattery = false;
        Snapshot? latest = null;
        var worker = new Thread(() =>
        {
            while (!_stop)
            {
                if (!_paused)
                {
                    var sw = Stopwatch.StartNew();
                    var snap = monitor.Sample();
                    LastSampleMs = sw.Elapsed.TotalMilliseconds;
                    latest = snap;
                    onBattery = snap.Battery is { PluggedIn: false };
                    try { win.BeginInvoke(() => { var r = Stopwatch.StartNew(); win.Render(snap); LastRenderMs = r.Elapsed.TotalMilliseconds; UpdateTray(snap); }); } catch { }
                }
                Wake.WaitOne(Math.Max(500, onBattery ? _cfg.BatteryIntervalMs : _cfg.IntervalMs));
            }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "pulse" };
        worker.Start();

        SystemEvents.SessionSwitch += (_, e) =>
        {
            if (e.Reason == SessionSwitchReason.SessionLock) _paused = true;
            else if (e.Reason == SessionSwitchReason.SessionUnlock) { _paused = !win.Visible; Wake.Set(); }
        };

        // live settings reload
        Directory.CreateDirectory(SettingsStore.Dir);
        var debounce = new System.Windows.Forms.Timer { Interval = 400 };
        debounce.Tick += (_, _) => { debounce.Stop(); var keepX = _cfg.X; _cfg = SettingsStore.Load(); win.ApplySettings(_cfg); Wake.Set(); };
        var fsw = new FileSystemWatcher(SettingsStore.Dir, "settings.json") { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size, EnableRaisingEvents = true };
        fsw.Changed += (_, _) => win.BeginInvoke(() => { debounce.Stop(); debounce.Start(); });

        if (snapshot)
        {
            string path = args[snapIdx + 1];
            var t = new System.Windows.Forms.Timer { Interval = 6500 };
            t.Tick += (_, _) =>
            {
                t.Stop();
                win.SavePng(path);
                File.WriteAllText(Path.ChangeExtension(path, ".txt"), $"sample {LastSampleMs:0.0} ms, render {LastRenderMs:0.0} ms, window {win.Left},{win.Top}");
                Application.Exit();
            };
            t.Start();
        }

        _tray = BuildTray(win);
        Application.Run();

        _stop = true; Wake.Set();
        _tray.Visible = false; _tray.Dispose();
        monitor.Dispose();
    }

    public static double LastSampleMs, LastRenderMs;
    public static bool Redact;

    // ------------------------------------------------------------ tray (the Windows equivalent of the menu bar item)
    static NotifyIcon _tray = null!;
    static IntPtr _iconHandle;
    static int _lastIconPct = -1;

    static void UpdateTray(Snapshot s)
    {
        int pct = (int)Math.Round(s.CpuTotal);
        string tip = $"WinPulse – CPU {pct}% · GPU {s.GpuUtil:0}% · RAM {s.MemFraction * 100:0}%";
        _tray.Text = tip.Length > 63 ? tip[..63] : tip;
        if (pct == _lastIconPct) return;
        _lastIconPct = pct;
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            var c = pct < 60 ? Theme.Accent : pct < 85 ? Theme.Orange : Theme.Red;
            using var pen = new Pen(Color.FromArgb(90, 255, 255, 255), 3);
            g.DrawEllipse(pen, 2, 2, 28, 28);
            using var arc = new Pen(c, 3.5f) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
            if (pct > 0) g.DrawArc(arc, 2, 2, 28, 28, -90, pct * 3.6f);
            using var f = new Font("Segoe UI Semibold", pct >= 100 ? 9 : 12, GraphicsUnit.Pixel);
            var sz = g.MeasureString(pct.ToString(), f);
            g.DrawString(pct.ToString(), f, Brushes.White, 16 - sz.Width / 2, 16 - sz.Height / 2);
        }
        IntPtr h = bmp.GetHicon();
        var old = _tray.Icon;
        _tray.Icon = Icon.FromHandle(h);
        old?.Dispose();
        if (_iconHandle != IntPtr.Zero) Native.DestroyIcon(_iconHandle);
        _iconHandle = h;
    }

    static NotifyIcon BuildTray(PulseWindow win)
    {
        var menu = new ContextMenuStrip();
        var show = new ToolStripMenuItem("Show Dashboard") { Checked = !_cfg.Hidden };
        show.Click += (_, _) =>
        {
            if (win.Visible) { win.Hide(); _paused = true; _cfg.Hidden = true; }
            else { win.Show(); _paused = false; _cfg.Hidden = false; Wake.Set(); win.ApplySettings(_cfg); }
            show.Checked = !_cfg.Hidden; SettingsStore.Save(_cfg);
        };

        var top = new ToolStripMenuItem("Keep Above Other Windows") { Checked = _cfg.AlwaysOnTop };
        top.Click += (_, _) => { _cfg.AlwaysOnTop = !_cfg.AlwaysOnTop; top.Checked = _cfg.AlwaysOnTop; SettingsStore.Save(_cfg); win.ApplySettings(_cfg); };

        var style = new ToolStripMenuItem("Look");
        foreach (var (name, label) in new[] { ("Clear", "Clear (text and graphs only)"), ("Blend", "Blend with Desktop (tinted)"), ("Panel", "Dark Panel") })
        {
            var it = new ToolStripMenuItem(label) { Checked = _cfg.Style.Equals(name, StringComparison.OrdinalIgnoreCase), Tag = name };
            it.Click += (_, _) =>
            {
                _cfg.Style = name; SettingsStore.Save(_cfg); win.ApplySettings(_cfg);
                foreach (ToolStripMenuItem i in style.DropDownItems) i.Checked = (string)i.Tag! == name;
            };
            style.DropDownItems.Add(it);
        }

        var size = new ToolStripMenuItem("Size");
        foreach (var sc in new[] { 0.8, 0.9, 1.0, 1.15, 1.3 })
        {
            var it = new ToolStripMenuItem($"{sc * 100:0}%") { Checked = Math.Abs(_cfg.Scale - sc) < 0.01, Tag = sc };
            it.Click += (_, _) =>
            {
                _cfg.Scale = sc; SettingsStore.Save(_cfg); win.ApplySettings(_cfg);
                foreach (ToolStripMenuItem i in size.DropDownItems) i.Checked = Math.Abs((double)i.Tag! - sc) < 0.01;
            };
            size.DropDownItems.Add(it);
        }

        var unlock = new ToolStripMenuItem("Unlock to Move");
        unlock.Click += (_, _) => { win.SetUnlocked(!win.Unlocked); unlock.Checked = win.Unlocked; };

        var reset = new ToolStripMenuItem("Move to Top Right");
        reset.Click += (_, _) => { win.MoveTopRight(); if (!win.Visible) show.PerformClick(); };

        var taskmgr = new ToolStripMenuItem("Open Task Manager");
        taskmgr.Click += (_, _) => { try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); } catch { } };

        var startup = new ToolStripMenuItem("Start with Windows") { Checked = IsAutostart() };
        startup.Click += (_, _) => { SetAutostart(!IsAutostart()); startup.Checked = IsAutostart(); };

        var settings = new ToolStripMenuItem("Edit Settings…");
        settings.Click += (_, _) => { SettingsStore.Save(_cfg); Process.Start(new ProcessStartInfo("notepad.exe", $"\"{SettingsStore.File}\"") { UseShellExecute = true }); };

        var quit = new ToolStripMenuItem("Quit WinPulse");
        quit.Click += (_, _) => Application.Exit();

        menu.Items.AddRange(new ToolStripItem[] { show, top, style, size, unlock, reset, new ToolStripSeparator(), taskmgr, startup, settings, new ToolStripSeparator(), quit });
        var ni = new NotifyIcon { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? SystemIcons.Application, Text = "WinPulse", ContextMenuStrip = menu, Visible = true };
        ni.DoubleClick += (_, _) => show.PerformClick();
        return ni;
    }

    static bool IsAutostart() { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("WinPulse") is string; }

    public static void SetAutostart(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) k.SetValue("WinPulse", $"\"{Environment.ProcessPath}\"");
        else k.DeleteValue("WinPulse", false);
    }
}
