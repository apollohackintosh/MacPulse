// WinPulse – the dashboard (Windows counterpart of Dashboard.swift).
// Drawn with GDI+ into a premultiplied bitmap and shown through a per-pixel-alpha layered window.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;

namespace WinPulse;

static class Fmt
{
    /// Decimal units like macOS's file-style ByteCountFormatter; memory uses binary units. Never "Zero KB".
    public static string Bytes(double v, bool memory = false)
    {
        double k = memory ? 1024 : 1000;
        string[] u = { "KB", "MB", "GB", "TB", "PB" };
        double x = Math.Max(v, 0) / k; int i = 0;
        while (x >= k && i < u.Length - 1) { x /= k; i++; }
        string n = i switch { 0 => x.ToString("0"), 1 => x.ToString("0.#"), _ => x.ToString("0.##") };
        return $"{n} {u[i]}";
    }
    public static string Rate(double v) => Bytes(v) + "/s";
    public static string Temp(double? v) => v is double t ? $"{Math.Round(t):0}°" : "—";
    public static string Pct(double v) => $"{Math.Round(v):0}%";
    public static string Uptime(TimeSpan t) => t.TotalDays >= 1 ? $"{(int)t.TotalDays}d {t.Hours}h" : t.TotalHours >= 1 ? $"{t.Hours}h {t.Minutes}m" : $"{t.Minutes}m";
}

sealed class Theme
{
    public static readonly Color Accent = C(0x0A84FF), Green = C(0x30D158), Orange = C(0xFF9F0A), Red = C(0xFF453A),
        Purple = C(0xBF5AF2), Teal = C(0x40C8E0), Cyan = C(0x64D2FF), Pink = C(0xFF375F);
    static Color C(int rgb) => Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);

    public readonly Color Primary, Secondary, Tertiary, Track, CardFill, PanelFill, Border;
    public readonly bool Shadow;
    public Theme(string style)
    {
        bool clear = style.Equals("Clear", StringComparison.OrdinalIgnoreCase);
        bool blend = style.Equals("Blend", StringComparison.OrdinalIgnoreCase);
        Primary = Color.FromArgb(240, 255, 255, 255);
        Secondary = Color.FromArgb(clear ? 205 : 160, 235, 235, 245);
        Tertiary = Color.FromArgb(clear ? 150 : 95, 235, 235, 245);
        Track = Color.FromArgb(clear ? 60 : 22, 255, 255, 255);
        Shadow = clear || blend;
        PanelFill = clear ? Color.Transparent : blend ? Color.FromArgb(82, 0, 0, 0) : Color.FromArgb(225, 30, 30, 34);
        CardFill = clear ? Color.Transparent : blend ? Color.FromArgb(56, 0, 0, 0) : Color.FromArgb(13, 255, 255, 255);
        Border = clear || blend ? Color.Transparent : Color.FromArgb(26, 255, 255, 255);
    }
    public static Color TempColor(double? v) => v is not double t ? Color.Gray : t < 60 ? Green : t < 80 ? Orange : Red;
    public static Color Load(double p) => p < 60 ? Accent : p < 85 ? Orange : Red;
}

/// Lays out and paints the dashboard. Every drawing call is skipped in measure mode, so cards can be
/// measured first (to paint their background) and then drawn at the same coordinates.
sealed class Dashboard : IDisposable
{
    readonly float _k;                 // DIP -> pixels
    readonly Theme _t;
    readonly bool _unlocked;
    Graphics _g = null!;
    bool _measure;
    readonly Dictionary<(float, FontStyle), Font> _fonts = new();
    readonly Dictionary<Color, SolidBrush> _brushes = new();
    readonly SolidBrush _shadow = new(Color.FromArgb(190, 0, 0, 0));
    static readonly StringFormat Fmt0 = MakeFmt();
    const string Family = "Segoe UI";

    public const float Width = 640, Pad = 14, ColW = 300, Gap = 10;

    public Dashboard(float scale, string style, bool unlocked) { _k = scale; _t = new Theme(style); _unlocked = unlocked; }

    static StringFormat MakeFmt()
    {
        var f = (StringFormat)StringFormat.GenericTypographic.Clone();
        f.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
        return f;
    }

    Font F(float size, FontStyle st = FontStyle.Regular)
    {
        if (!_fonts.TryGetValue((size, st), out var f))
        {
            string fam = st.HasFlag(FontStyle.Bold) ? Family : size >= 14 ? "Segoe UI Semibold" : Family;
            _fonts[(size, st)] = f = new Font(fam, size * _k * 1.06f, st, GraphicsUnit.Pixel);
        }
        return f;
    }
    Font Semi(float size) { if (!_fonts.TryGetValue((size, (FontStyle)64), out var f)) _fonts[(size, (FontStyle)64)] = f = new Font("Segoe UI Semibold", size * _k * 1.06f, FontStyle.Regular, GraphicsUnit.Pixel); return f; }
    SolidBrush B(Color c) { if (!_brushes.TryGetValue(c, out var b)) _brushes[c] = b = new SolidBrush(c); return b; }

    float Measure(string s, Font f) => _g.MeasureString(s, f, PointF.Empty, Fmt0).Width / _k;

    // ------------------------------------------------------------ primitives (coordinates in DIP)
    void Text(string s, Font f, Color c, float x, float y, bool shadow = true)
    {
        if (_measure || string.IsNullOrEmpty(s)) return;
        if (shadow && _t.Shadow) _g.DrawString(s, f, _shadow, x * _k + _k, y * _k + _k, Fmt0);
        _g.DrawString(s, f, B(c), x * _k, y * _k, Fmt0);
    }
    void TextRight(string s, Font f, Color c, float right, float y) => Text(s, f, c, right - Measure(s, f), y);
    void TextCenter(string s, Font f, Color c, float cx, float y) => Text(s, f, c, cx - Measure(s, f) / 2, y);

    void RoundRect(float x, float y, float w, float h, float r, Color fill, Color? border = null)
    {
        if (_measure || (fill.A == 0 && (border?.A ?? 0) == 0)) return;
        using var p = RoundedPath(x * _k, y * _k, w * _k, h * _k, r * _k);
        if (fill.A > 0) _g.FillPath(B(fill), p);
        if (border is Color bc && bc.A > 0) { using var pen = new Pen(bc, _k); _g.DrawPath(pen, p); }
    }

    static GraphicsPath RoundedPath(float x, float y, float w, float h, float r)
    {
        var p = new GraphicsPath(); r = Math.Min(r, Math.Min(w, h) / 2); float d = r * 2;
        if (d <= 0) { p.AddRectangle(new RectangleF(x, y, w, h)); return p; }
        p.AddArc(x, y, d, d, 180, 90); p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90); p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }

    void Bar(float x, float y, float w, double fraction, Color tint)
    {
        RoundRect(x, y, w, 6, 3, _t.Track);
        float fw = (float)(w * Math.Clamp(fraction, 0, 1));
        if (fw > 0.5f) RoundRect(x, y, Math.Max(fw, 6), 6, 3, tint);
    }

    void Sparkline(float x, float y, float w, float h, double[] values, double max, Color tint)
    {
        if (_measure || values.Length < 2) return;
        double top = Math.Max(max, 0.0001);
        float step = w / (values.Length - 1);
        var pts = values.Select((v, i) => new PointF((x + i * step) * _k, (y + h * (1 - (float)Math.Clamp(v / top, 0, 1))) * _k)).ToArray();
        using var area = new GraphicsPath();
        area.AddLine(pts[0].X, (y + h) * _k, pts[0].X, pts[0].Y);
        area.AddLines(pts);
        area.AddLine(pts[^1].X, pts[^1].Y, pts[^1].X, (y + h) * _k);
        area.CloseFigure();
        _g.FillPath(B(Color.FromArgb(46, tint)), area);
        using var pen = new Pen(tint, 1.4f * _k) { LineJoin = LineJoin.Round };
        _g.DrawLines(pen, pts);
    }

    void Ring(float cx, float y, string title, double pct, string detail, Color tint)
    {
        const float d = 64, sw = 7;
        float x = cx - d / 2;
        if (!_measure)
        {
            var r = new RectangleF((x + sw / 2) * _k, (y + sw / 2) * _k, (d - sw) * _k, (d - sw) * _k);
            using (var track = new Pen(_t.Track, sw * _k)) _g.DrawEllipse(track, r);
            float sweep = (float)(Math.Clamp(pct, 0, 100) / 100 * 360);
            if (sweep > 0.5f)
            {
                using var arc = new Pen(tint, sw * _k) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                _g.DrawArc(arc, r, -90, sweep);
            }
        }
        var pf = Semi(14);
        TextCenter(Fmt.Pct(pct), pf, _t.Primary, cx, y + d / 2 - 10.5f);
        TextCenter(title, Semi(11), _t.Primary, cx, y + d + 4);
        TextCenter(detail, F(9), _t.Secondary, cx, y + d + 20);
    }

    /// A key/value row like MacPulse's KV view. Returns the next y.
    float KV(float x, float y, float w, string key, string value, Color? color = null)
    {
        Text(key, F(11), _t.Secondary, x, y);
        TextRight(value, F(11), color ?? _t.Primary, x + w, y);
        return y + 18;
    }

    /// Draws a card: measures the body, paints the background, then paints the body. Returns the next y.
    float Card(float x, float y, float w, string title, string trailing, Func<float, float, float, float> body)
    {
        const float p = 10;
        bool outer = _measure;
        _measure = true;
        float end = body(x + p, y + p + 20, w - 2 * p);
        _measure = outer;
        float h = end - y + p - 4;
        RoundRect(x, y, w, h, 12, _t.CardFill);
        Text(title, Semi(11), _t.Secondary, x + p, y + p);
        if (!string.IsNullOrEmpty(trailing))
        {
            string tr = trailing; var tf = F(10);
            while (tr.Length > 4 && Measure(tr, tf) > w - 2 * p - Measure(title, Semi(11)) - 12) tr = tr[..^2] + "…";
            TextRight(tr, tf, _t.Tertiary, x + w - p, y + p + 1);
        }
        body(x + p, y + p + 20, w - 2 * p);
        return y + h + Gap;
    }

    // ------------------------------------------------------------ the dashboard
    /// Paints the whole dashboard into g and returns its height in pixels.
    public int Paint(Graphics g, Snapshot s, bool measureOnly = false)
    {
        _g = g;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        // total height first so the panel background can be painted underneath
        _measure = true;
        float total = Layout(s);
        _measure = measureOnly;
        if (!measureOnly)
        {
            RoundRect(0.5f, 0.5f, Width - 1, total - 1, 20, _t.PanelFill, _t.Border);
            if (_unlocked)
            {
                RoundRect(0.5f, 0.5f, Width - 1, total - 1, 20, Color.FromArgb(70, 10, 132, 255), Color.FromArgb(200, 10, 132, 255));
            }
            Layout(s);
        }
        return (int)Math.Ceiling(total * _k);
    }

    float Layout(Snapshot s)
    {
        float y = Pad;
        // Header
        Text(s.Chip, F(15, FontStyle.Bold), _t.Primary, Pad + 2, y);
        Text($"{s.Model}  ·  {s.OsVersion}  ·  up {Fmt.Uptime(s.Uptime)}", F(10), _t.Secondary, Pad + 2, y + 21);
        string live = _unlocked ? "DRAG TO MOVE" : "LIVE";
        float lw = Measure(live, F(9, FontStyle.Bold));
        TextRight(live, F(9, FontStyle.Bold), _t.Secondary, Width - Pad - 2, y + 4);
        if (!_measure)
        {
            float dx = (Width - Pad - 2 - lw - 10) * _k, dy = (y + 7.5f) * _k;
            _g.FillEllipse(B(_unlocked ? Theme.Accent : Theme.Green), dx, dy, 6 * _k, 6 * _k);
        }
        y += 44;

        // Gauges
        float cw = (Width - 2 * Pad) / 4;
        var disk = s.RootVolume;
        string cores = s.PCores > 0 ? $"{s.PCores + s.ECores} cores" : $"{s.CpuCores.Length} threads";
        Ring(Pad + cw * 0.5f, y, "CPU", s.CpuTotal, $"{cores} · {s.CpuGHz:0.0} GHz", Theme.Load(s.CpuTotal));
        Ring(Pad + cw * 1.5f, y, "GPU", s.GpuUtil, s.Gpus.Count > 1 ? $"{s.Gpus.Count} GPUs · {Fmt.Bytes(s.GpuMemory, true)}" : Fmt.Bytes(s.GpuMemory, true), Theme.Load(s.GpuUtil));
        Ring(Pad + cw * 2.5f, y, "Memory", s.MemFraction * 100, $"{Fmt.Bytes(s.MemUsed, true)} of {Fmt.Bytes(s.MemTotal, true)}",
             s.MemLoad >= 95 ? Theme.Red : s.MemLoad >= 85 ? Theme.Orange : Theme.Purple);
        Ring(Pad + cw * 3.5f, y, "Disk", (disk?.UsedFraction ?? 0) * 100, disk != null ? $"{Fmt.Bytes(disk.Free)} free" : "—",
             (disk?.UsedFraction ?? 0) > 0.9 ? Theme.Red : Theme.Teal);
        y += 64 + 40;

        float left = Pad, right = Pad + ColW + Gap;
        float ly = y, ry = y;
        ly = Temperatures(s, left, ly);
        ly = Cpu(s, left, ly);
        ly = Memory(s, left, ly);
        ry = GpuCard(s, right, ry);
        ry = Storage(s, right, ry);
        ry = Network(s, right, ry);
        if (s.Battery != null) ry = BatteryCard(s.Battery, right, ry);
        return Math.Max(ly, ry) - Gap + Pad;
    }

    float Temperatures(Snapshot s, float x, float y)
    {
        var temps = s.Ssds.Where(d => d.TempC.HasValue).ToList();
        return Card(x, y, ColW, "Temperatures", $"{temps.Count} sensors", (cx, cy, w) =>
        {
            if (temps.Count == 0) return KV(cx, cy, w, "Sensors", "None readable");
            float tw = w / Math.Max(temps.Count, 2);
            for (int i = 0; i < temps.Count; i++)
            {
                float mid = cx + tw * (i + 0.5f);
                TextCenter(Fmt.Temp(temps[i].TempC), Semi(17), Theme.TempColor(temps[i].TempC), mid, cy);
                TextCenter($"SSD {temps[i].Letters.Split(' ')[0]}", F(9), _t.Secondary, mid, cy + 25);
            }
            cy += 44;
            var hot = temps.MaxBy(t => t.TempC)!;
            cy = KV(cx, cy, w, "Hottest sensor", $"{hot.Model}  {Fmt.Temp(hot.TempC)}", Theme.TempColor(hot.TempC));
            Text("CPU and GPU sensors need a kernel driver on this PC", F(9), _t.Tertiary, cx, cy);
            return cy + 14;
        });
    }

    float Cpu(Snapshot s, float x, float y)
    {
        string split = s.PCores > 0 ? $"{s.PCores}P + {s.ECores}E" : $"{s.CpuCores.Length} threads";
        return Card(x, y, ColW, "CPU", split, (cx, cy, w) =>
        {
            int n = s.CpuCores.Length;
            if (n > 0 && !_measure)
            {
                float gap = 2, bw = (w - gap * (n - 1)) / n;
                for (int i = 0; i < n; i++)
                {
                    double v = s.CpuCores[i];
                    float h = Math.Max(2, 30 * (float)v / 100);
                    var c = Theme.Load(v);
                    if (s.PThreads > 0 && i >= s.PThreads && c == Theme.Accent) c = Theme.Teal; // E-cores in teal
                    RoundRect(cx + i * (bw + gap), cy + 30 - h, bw, h, 1.5f, c);
                }
            }
            cy += 36;
            Sparkline(cx, cy, w, 28, s.CpuHistory, 100, Theme.Accent);
            cy += 34;
            cy = KV(cx, cy, w, "Usage", Fmt.Pct(s.CpuTotal), Theme.Load(s.CpuTotal));
            cy = KV(cx, cy, w, "Speed", $"{s.CpuGHz:0.00} GHz");
            cy = KV(cx, cy, w, "Processes", $"{s.Processes}  ·  {s.Threads:N0} threads");
            return KV(cx, cy, w, "Run queue", $"{s.Queue}");
        });
    }

    float Memory(Snapshot s, float x, float y)
    {
        var (label, color) = s.MemLoad >= 90 ? ("Critical", Theme.Red) : s.MemLoad >= 80 ? ("Warning", Theme.Orange) : ("Normal", Theme.Green);
        return Card(x, y, ColW, "Memory", Fmt.Bytes(s.MemTotal, true), (cx, cy, w) =>
        {
            Bar(cx, cy, w, s.MemFraction, color);
            cy += 12;
            Sparkline(cx, cy, w, 22, s.MemHistory, 100, Theme.Purple);
            cy += 28;
            cy = KV(cx, cy, w, "Used", Fmt.Bytes(s.MemUsed, true));
            cy = KV(cx, cy, w, "Cached", Fmt.Bytes(s.MemCached, true));
            cy = KV(cx, cy, w, "Compressed", Fmt.Bytes(s.MemCompressed, true));
            cy = KV(cx, cy, w, "Committed", $"{Fmt.Bytes(s.CommitUsed, true)} of {Fmt.Bytes(s.CommitLimit, true)}");
            return KV(cx, cy, w, "Pressure", label, color);
        });
    }

    float GpuCard(Snapshot s, float x, float y)
    {
        var main = s.Gpus.FirstOrDefault(g => g.Kind != "iGPU") ?? s.Gpus.FirstOrDefault();
        return Card(x, y, ColW, "GPU", main?.Name ?? "", (cx, cy, w) =>
        {
            Sparkline(cx, cy, w, 28, s.GpuHistory, 100, Theme.Pink);
            cy += 34;
            cy = KV(cx, cy, w, "Usage", Fmt.Pct(s.GpuUtil), Theme.Load(s.GpuUtil));
            foreach (var g in s.Gpus)
            {
                string mem = g.DedTotal > 600_000_000 ? $"{Fmt.Bytes(g.DedUsed, true)} of {Fmt.Bytes(g.DedTotal, true)}" : $"{Fmt.Bytes(g.Shared, true)} shared";
                string val = $"{Fmt.Pct(g.Util)}{(g.Util >= 1 ? " " + g.Engine : "")}  ·  {mem}";
                cy = KV(cx, cy, w, $"{g.Kind}  {g.Name}", val, g.Kind == "eGPU" ? Theme.Orange : Theme.Load(g.Util) == Theme.Accent ? null : Theme.Load(g.Util));
            }
            return cy;
        });
    }

    float Storage(Snapshot s, float x, float y)
    {
        var primary = s.Ssds.FirstOrDefault(d => d.Letters.Contains("C:")) ?? s.Ssds.FirstOrDefault();
        return Card(x, y, ColW, "Storage", primary?.Model ?? "", (cx, cy, w) =>
        {
            foreach (var v in s.Volumes.Take(4))
            {
                Text(v.Name, Semi(11), _t.Primary, cx, cy);
                TextRight($"{Fmt.Bytes(v.Free)} free of {Fmt.Bytes(v.Total)}", F(10), _t.Secondary, cx + w, cy + 1);
                Bar(cx, cy + 19, w, v.UsedFraction, v.UsedFraction > 0.9 ? Theme.Red : Theme.Teal);
                cy += 32;
            }
            double top = Math.Max(Math.Max(s.ReadHistory.DefaultIfEmpty().Max(), s.WriteHistory.DefaultIfEmpty().Max()), 1);
            Sparkline(cx, cy, w, 24, s.ReadHistory, top, Theme.Teal);
            Sparkline(cx, cy, w, 24, s.WriteHistory, top, Theme.Orange);
            cy += 30;
            float half = (w - 12) / 2;
            KV(cx, cy, half, "Read", Fmt.Rate(s.DiskRead), Theme.Teal);
            cy = KV(cx + half + 12, cy, half, "Write", Fmt.Rate(s.DiskWrite), Theme.Orange);
            foreach (var d in s.Ssds)
            {
                cy += 4;
                Text($"{d.Model}", Semi(11), _t.Primary, cx, cy);
                TextRight(d.Letters, F(10), _t.Tertiary, cx + w, cy + 1);
                cy += 18;
                if (d.PercentUsed is int used)
                    cy = KV(cx, cy, w, "SSD health", $"{Math.Max(100 - used, 0)}% left{(d.Passed == false ? " · FAILING" : "")}",
                            d.Passed == false ? Theme.Red : used > 80 ? Theme.Orange : Theme.Green);
                if (d.TbWritten is double tw) cy = KV(cx, cy, w, "Written / read", $"{tw:0.0} TB / {d.TbRead ?? 0:0.0} TB");
                if (d.PowerOnHours is ulong h) cy = KV(cx, cy, w, "Power-on hours", $"{h:N0} h");
                if (d.Spare is int sp) cy = KV(cx, cy, w, "Spare blocks", $"{sp}%");
                cy = KV(cx, cy, w, "SSD temperature", Fmt.Temp(d.TempC), Theme.TempColor(d.TempC));
            }
            return cy;
        });
    }

    float Network(Snapshot s, float x, float y)
    {
        string trailing = $"{s.NetName} · {s.NetAddress}";
        return Card(x, y, ColW, "Network", trailing, (cx, cy, w) =>
        {
            Text("↓ " + Fmt.Rate(s.NetDown), Semi(14), Theme.Cyan, cx, cy);
            TextRight("↑ " + Fmt.Rate(s.NetUp), Semi(14), Theme.Pink, cx + w, cy);
            Text("Download", F(9), _t.Secondary, cx, cy + 21);
            TextRight("Upload", F(9), _t.Secondary, cx + w, cy + 21);
            cy += 38;
            double top = Math.Max(Math.Max(s.DownHistory.DefaultIfEmpty().Max(), s.UpHistory.DefaultIfEmpty().Max()), 1024);
            Sparkline(cx, cy, w, 28, s.DownHistory, top, Theme.Cyan);
            Sparkline(cx, cy, w, 28, s.UpHistory, top, Theme.Pink);
            cy += 34;
            if (!string.IsNullOrEmpty(s.NetSsid)) cy = KV(cx, cy, w, "Wi-Fi network", s.NetSsid);
            return KV(cx, cy, w, "Since start", $"↓ {Fmt.Bytes(s.NetTotalDown)}   ↑ {Fmt.Bytes(s.NetTotalUp)}");
        });
    }

    float BatteryCard(Battery b, float x, float y)
    {
        string status = b.Charging ? "Charging" : b.PluggedIn ? "Plugged in" : "On battery";
        return Card(x, y, ColW, "Battery", status, (cx, cy, w) =>
        {
            Bar(cx, cy, w, b.Percent / 100.0, b.Percent <= 20 ? Theme.Red : Theme.Green);
            cy += 14;
            cy = KV(cx, cy, w, "Charge", $"{b.Percent}%");
            if (b.MinutesRemaining is int m) cy = KV(cx, cy, w, b.Charging ? "Until full" : "Remaining", $"{m / 60}h {m % 60}m");
            if (Math.Abs(b.RateW) >= 0.5) cy = KV(cx, cy, w, b.RateW > 0 ? "Charging at" : "Drawing", $"{Math.Abs(b.RateW):0.0} W", b.RateW < -25 ? Theme.Orange : null);
            if (b.Health is double hl) cy = KV(cx, cy, w, "Health", Fmt.Pct(hl), hl < 80 ? Theme.Orange : Theme.Green);
            if (b.Cycles is int c) cy = KV(cx, cy, w, "Cycles", $"{c}");
            return cy;
        });
    }

    public void Dispose()
    {
        foreach (var f in _fonts.Values) f.Dispose();
        foreach (var b in _brushes.Values) b.Dispose();
        _shadow.Dispose();
    }
}
