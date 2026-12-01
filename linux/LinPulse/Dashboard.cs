// LinPulse – the dashboard (Linux counterpart of Dashboard.swift), drawn with SkiaSharp.
using System;
using System.Collections.Generic;
using System.Linq;
using SkiaSharp;

namespace LinPulse;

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
    public static string Rpm(double v) => $"{v:N0} rpm";
}

sealed class Theme
{
    public static readonly SKColor Accent = new(0x0A, 0x84, 0xFF), Green = new(0x30, 0xD1, 0x58), Orange = new(0xFF, 0x9F, 0x0A),
        Red = new(0xFF, 0x45, 0x3A), Purple = new(0xBF, 0x5A, 0xF2), Teal = new(0x40, 0xC8, 0xE0), Cyan = new(0x64, 0xD2, 0xFF), Pink = new(0xFF, 0x37, 0x5F);

    public readonly SKColor Primary, Secondary, Tertiary, Track, CardFill, PanelFill, Border;
    public readonly bool Shadow;
    public Theme(string style)
    {
        bool clear = style.Equals("Clear", StringComparison.OrdinalIgnoreCase);
        bool blend = style.Equals("Blend", StringComparison.OrdinalIgnoreCase);
        Primary = new SKColor(255, 255, 255, 240);
        Secondary = new SKColor(235, 235, 245, (byte)(clear ? 205 : 160));
        Tertiary = new SKColor(235, 235, 245, (byte)(clear ? 150 : 95));
        Track = new SKColor(255, 255, 255, (byte)(clear ? 60 : 22));
        Shadow = clear || blend;
        PanelFill = clear ? SKColors.Transparent : blend ? new SKColor(0, 0, 0, 82) : new SKColor(30, 30, 34, 225);
        CardFill = clear ? SKColors.Transparent : blend ? new SKColor(0, 0, 0, 56) : new SKColor(255, 255, 255, 13);
        Border = clear || blend ? SKColors.Transparent : new SKColor(255, 255, 255, 26);
    }
    public static SKColor TempColor(double? v) => v is not double t ? SKColors.Gray : t < 60 ? Green : t < 80 ? Orange : Red;
    public static SKColor Load(double p) => p < 60 ? Accent : p < 85 ? Orange : Red;
}

/// Lays out and paints the dashboard. Drawing is skipped in measure mode so each card can be measured
/// first (to paint its background) and then drawn at the same coordinates.
sealed class Dashboard : IDisposable
{
    readonly float _k;
    readonly Theme _t;
    readonly bool _unlocked;
    SKCanvas _c = null!;
    bool _measure;
    readonly Dictionary<(float, int), SKFont> _fonts = new();
    readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
    readonly SKPaint _text = new() { IsAntialias = true };
    static readonly SKTypeface[] Faces = PickFaces();

    public const float Width = 640, Pad = 14, ColW = 300, Gap = 10;

    public Dashboard(float scale, string style, bool unlocked) { _k = scale; _t = new Theme(style); _unlocked = unlocked; }

    /// Regular / semibold / bold faces from the first installed family that has every glyph we draw.
    static SKTypeface[] PickFaces()
    {
        const string glyphs = "↓↑°·—…%";
        foreach (var fam in new[] { "Inter", "Noto Sans", "Cantarell", "Ubuntu", "DejaVu Sans", "Segoe UI", "Helvetica Neue", "Liberation Sans" })
        {
            var reg = SKFontManager.Default.MatchFamily(fam, SKFontStyle.Normal);
            if (reg == null || !reg.FamilyName.Equals(fam, StringComparison.OrdinalIgnoreCase)) continue;
            if (!glyphs.All(ch => reg.ContainsGlyph(ch))) continue;
            var semi = SKFontManager.Default.MatchFamily(fam, new SKFontStyle(SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright)) ?? reg;
            var bold = SKFontManager.Default.MatchFamily(fam, SKFontStyle.Bold) ?? semi;
            return new[] { reg, semi, bold };
        }
        var d = SKTypeface.Default;
        return new[] { d, SKTypeface.FromFamilyName(d.FamilyName, SKFontStyle.Bold), SKTypeface.FromFamilyName(d.FamilyName, SKFontStyle.Bold) };
    }

    SKFont Font(float size, int weight = 0)
    {
        if (!_fonts.TryGetValue((size, weight), out var f))
            _fonts[(size, weight)] = f = new SKFont(Faces[weight], size * _k * 1.06f) { Subpixel = true, Edging = SKFontEdging.Antialias };
        return f;
    }
    SKFont F(float s) => Font(s, 0);
    SKFont Semi(float s) => Font(s, 1);
    SKFont Bold(float s) => Font(s, 2);

    readonly SKPaint _measurePaint = new() { IsAntialias = true, SubpixelText = true };
    float Measure(string s, SKFont f)
    {
        _measurePaint.Typeface = f.Typeface; _measurePaint.TextSize = f.Size;
        return _measurePaint.MeasureText(s) / _k;
    }

    // ------------------------------------------------------------ primitives (coordinates in DIP; y = top of text)
    void Text(string s, SKFont f, SKColor c, float x, float y)
    {
        if (_measure || string.IsNullOrEmpty(s)) return;
        float baseline = y * _k - f.Metrics.Ascent;
        if (_t.Shadow)
        {
            _text.Color = new SKColor(0, 0, 0, 190);
            _c.DrawText(s, x * _k + _k, baseline + _k, f, _text);
        }
        _text.Color = c;
        _c.DrawText(s, x * _k, baseline, f, _text);
    }
    void TextRight(string s, SKFont f, SKColor c, float right, float y) => Text(s, f, c, right - Measure(s, f), y);
    void TextCenter(string s, SKFont f, SKColor c, float cx, float y) => Text(s, f, c, cx - Measure(s, f) / 2, y);

    void RoundRect(float x, float y, float w, float h, float r, SKColor fill, SKColor? border = null)
    {
        if (_measure) return;
        var rect = new SKRect(x * _k, y * _k, (x + w) * _k, (y + h) * _k);
        if (fill.Alpha > 0) { _fill.Color = fill; _c.DrawRoundRect(rect, r * _k, r * _k, _fill); }
        if (border is SKColor b && b.Alpha > 0) { _stroke.Color = b; _stroke.StrokeWidth = _k; _c.DrawRoundRect(rect, r * _k, r * _k, _stroke); }
    }

    void Bar(float x, float y, float w, double fraction, SKColor tint)
    {
        RoundRect(x, y, w, 6, 3, _t.Track);
        float fw = (float)(w * Math.Clamp(fraction, 0, 1));
        if (fw > 0.5f) RoundRect(x, y, Math.Max(fw, 6), 6, 3, tint);
    }

    void Sparkline(float x, float y, float w, float h, double[] values, double max, SKColor tint)
    {
        if (_measure || values.Length < 2) return;
        double top = Math.Max(max, 0.0001);
        float step = w / (values.Length - 1);
        var pts = values.Select((v, i) => new SKPoint((x + i * step) * _k, (y + h * (1 - (float)Math.Clamp(v / top, 0, 1))) * _k)).ToArray();
        using var area = new SKPath();
        area.MoveTo(pts[0].X, (y + h) * _k);
        foreach (var p in pts) area.LineTo(p);
        area.LineTo(pts[^1].X, (y + h) * _k);
        area.Close();
        _fill.Color = tint.WithAlpha(46);
        _c.DrawPath(area, _fill);
        using var line = new SKPath();
        line.MoveTo(pts[0]);
        foreach (var p in pts.Skip(1)) line.LineTo(p);
        _stroke.Color = tint; _stroke.StrokeWidth = 1.4f * _k; _stroke.StrokeJoin = SKStrokeJoin.Round; _stroke.StrokeCap = SKStrokeCap.Butt;
        _c.DrawPath(line, _stroke);
    }

    void Ring(float cx, float y, string title, double pct, string detail, SKColor tint)
    {
        const float d = 64, sw = 7;
        if (!_measure)
        {
            var r = new SKRect((cx - d / 2 + sw / 2) * _k, (y + sw / 2) * _k, (cx + d / 2 - sw / 2) * _k, (y + d - sw / 2) * _k);
            _stroke.StrokeWidth = sw * _k; _stroke.StrokeCap = SKStrokeCap.Round;
            _stroke.Color = _t.Track; _c.DrawOval(r, _stroke);
            float sweep = (float)(Math.Clamp(pct, 0, 100) / 100 * 360);
            if (sweep > 0.5f) { _stroke.Color = tint; using var arc = new SKPath(); arc.AddArc(r, -90, sweep); _c.DrawPath(arc, _stroke); }
            _stroke.StrokeCap = SKStrokeCap.Butt;
        }
        TextCenter(Fmt.Pct(pct), Semi(14), _t.Primary, cx, y + d / 2 - 10.5f);
        TextCenter(title, Semi(11), _t.Primary, cx, y + d + 4);
        TextCenter(detail, F(9), _t.Secondary, cx, y + d + 20);
    }

    float KV(float x, float y, float w, string key, string value, SKColor? color = null)
    {
        Text(key, F(11), _t.Secondary, x, y);
        TextRight(value, F(11), color ?? _t.Primary, x + w, y);
        return y + 18;
    }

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

    // ------------------------------------------------------------ dashboard
    /// Height in pixels of the dashboard for this snapshot.
    public int Measure(Snapshot s) { _measure = true; return (int)Math.Ceiling(Layout(s) * _k); }

    public void Paint(SKCanvas c, Snapshot s)
    {
        _c = c;
        _measure = true;
        float total = Layout(s);
        _measure = false;
        RoundRect(0.5f, 0.5f, Width - 1, total - 1, 20, _t.PanelFill, _t.Border);
        if (_unlocked) RoundRect(0.5f, 0.5f, Width - 1, total - 1, 20, new SKColor(10, 132, 255, 70), new SKColor(10, 132, 255, 200));
        Layout(s);
    }

    float Layout(Snapshot s)
    {
        float y = Pad;
        Text(s.Chip, Bold(15), _t.Primary, Pad + 2, y);
        Text($"{s.Model}  ·  {s.OsVersion}  ·  up {Fmt.Uptime(s.Uptime)}", F(10), _t.Secondary, Pad + 2, y + 21);
        string live = _unlocked ? "DRAG TO MOVE" : "LIVE";
        float lw = Measure(live, Bold(9));
        TextRight(live, Bold(9), _t.Secondary, Width - Pad - 2, y + 4);
        if (!_measure)
        {
            _fill.Color = _unlocked ? Theme.Accent : Theme.Green;
            _c.DrawCircle((Width - Pad - 2 - lw - 7) * _k, (y + 10.5f) * _k, 3 * _k, _fill);
        }
        y += 44;

        float cw = (Width - 2 * Pad) / 4;
        var disk = s.RootVolume;
        string cores = s.Cores > 0 ? $"{s.Cores} cores" : $"{s.CpuCores.Length} threads";
        Ring(Pad + cw * 0.5f, y, "CPU", s.CpuTotal, s.CpuTemp != null ? $"{cores} · {Fmt.Temp(s.CpuTemp)}" : $"{cores} · {s.CpuGHz:0.0} GHz", Theme.Load(s.CpuTotal));
        Ring(Pad + cw * 1.5f, y, "GPU", s.GpuUtil, s.Gpus.Count > 1 ? $"{s.Gpus.Count} GPUs · {Fmt.Temp(s.GpuTemp)}" : Fmt.Temp(s.GpuTemp), Theme.Load(s.GpuUtil));
        Ring(Pad + cw * 2.5f, y, "Memory", s.MemFraction * 100, $"{Fmt.Bytes(s.MemUsed, true)} of {Fmt.Bytes(s.MemTotal, true)}",
             s.MemPressure >= 4 ? Theme.Red : s.MemPressure >= 2 ? Theme.Orange : Theme.Purple);
        Ring(Pad + cw * 3.5f, y, "Disk", (disk?.UsedFraction ?? 0) * 100, disk != null ? $"{Fmt.Bytes(disk.Free)} free" : "—",
             (disk?.UsedFraction ?? 0) > 0.9 ? Theme.Red : Theme.Teal);
        y += 104;

        float left = Pad, right = Pad + ColW + Gap, ly = y, ry = y;
        ly = Temperatures(s, left, ly);
        ly = Cpu(s, left, ly);
        ly = Memory(s, left, ly);
        ry = GpuCard(s, right, ry);
        ry = Storage(s, right, ry);
        ry = Network(s, right, ry);
        if (s.Battery != null) ry = BatteryCard(s, s.Battery, right, ry);
        return Math.Max(ly, ry) - Gap + Pad;
    }

    void TempTile(float mid, float y, string label, double? v, string? sub)
    {
        TextCenter(Fmt.Temp(v), Semi(17), Theme.TempColor(v), mid, y);
        TextCenter(label, F(9), _t.Secondary, mid, y + 25);
        if (sub != null) TextCenter(sub, F(8), _t.Tertiary, mid, y + 38);
    }

    float Temperatures(Snapshot s, float x, float y) =>
        Card(x, y, ColW, "Temperatures", $"{s.SensorCount} sensors", (cx, cy, w) =>
        {
            var tiles = new List<(string, double?, string?)> { ("CPU", s.CpuTemp, s.CpuTempMax is double m ? $"max {Fmt.Temp(m)}" : null), ("GPU", s.GpuTemp, null), ("SSD", s.SsdTemp, null) };
            if (s.Battery != null) tiles.Add(("Battery", s.BatteryTemp, null));
            float tw = w / tiles.Count;
            for (int i = 0; i < tiles.Count; i++) TempTile(cx + tw * (i + 0.5f), cy, tiles[i].Item1, tiles[i].Item2, tiles[i].Item3);
            cy += s.CpuTempMax != null ? 54 : 44;
            if (s.Fans.Count == 0) cy = KV(cx, cy, w, "Fans", "None / passive");
            for (int i = 0; i < s.Fans.Count; i++)
            {
                var f = s.Fans[i];
                cy = KV(cx, cy, w, s.Fans.Count > 1 ? $"Fan {i + 1}" : "Fan", f.Rpm < 1 ? "Off" : Fmt.Rpm(f.Rpm));
                Bar(cx, cy - 1, w, f.Rpm / f.Max, Theme.Cyan);
                cy += 9;
            }
            if (s.Hottest is NamedTemp h) cy = KV(cx, cy, w, "Hottest sensor", $"{h.Name}  {Fmt.Temp(h.Value)}", Theme.TempColor(h.Value));
            return cy;
        });

    float Cpu(Snapshot s, float x, float y)
    {
        string split = s.PCores > 0 ? $"{s.PCores}P + {s.ECores}E" : $"{s.Cores} cores";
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
                    if (s.PThreads > 0 && i >= s.PThreads && c == Theme.Accent) c = Theme.Teal;
                    RoundRect(cx + i * (bw + gap), cy + 30 - h, bw, h, 1.5f, c);
                }
            }
            cy += 36;
            Sparkline(cx, cy, w, 28, s.CpuHistory, 100, Theme.Accent);
            cy += 34;
            cy = KV(cx, cy, w, "Usage", Fmt.Pct(s.CpuTotal), Theme.Load(s.CpuTotal));
            cy = KV(cx, cy, w, "Speed", $"{s.CpuGHz:0.00} GHz");
            return KV(cx, cy, w, "Load average", string.Join("  ", s.Load.Select(l => l.ToString("0.00"))));
        });
    }

    float Memory(Snapshot s, float x, float y)
    {
        var (label, color) = s.MemPressure >= 4 ? ("Critical", Theme.Red) : s.MemPressure >= 2 ? ("Warning", Theme.Orange) : ("Normal", Theme.Green);
        return Card(x, y, ColW, "Memory", Fmt.Bytes(s.MemTotal, true), (cx, cy, w) =>
        {
            Bar(cx, cy, w, s.MemFraction, color);
            cy += 12;
            Sparkline(cx, cy, w, 22, s.MemHistory, 100, Theme.Purple);
            cy += 28;
            cy = KV(cx, cy, w, "Used", Fmt.Bytes(s.MemUsed, true));
            cy = KV(cx, cy, w, "Cached", Fmt.Bytes(s.MemCached, true));
            if (s.MemCompressed > 0) cy = KV(cx, cy, w, "Compressed", Fmt.Bytes(s.MemCompressed, true));
            cy = KV(cx, cy, w, "Swap", $"{Fmt.Bytes(s.SwapUsed, true)} of {Fmt.Bytes(s.SwapTotal, true)}");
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
                string val = g.Asleep ? "asleep" : g.Util is double u ? Fmt.Pct(u) : "—";
                if (g.MemTotal > 0) val += $"  ·  {Fmt.Bytes(g.MemUsed, true)} of {Fmt.Bytes(g.MemTotal, true)}";
                else if (g.MemUsed > 0) val += $"  ·  {Fmt.Bytes(g.MemUsed, true)}";
                cy = KV(cx, cy, w, $"{g.Kind}  {g.Name}", val, g.Kind == "eGPU" ? Theme.Orange : g.Asleep ? _t.Tertiary : null);
            }
            return KV(cx, cy, w, "Temperature", Fmt.Temp(s.GpuTemp), Theme.TempColor(s.GpuTemp));
        });
    }

    float Storage(Snapshot s, float x, float y) =>
        Card(x, y, ColW, "Storage", s.Drives.FirstOrDefault()?.Model ?? "", (cx, cy, w) =>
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
            foreach (var d in s.Drives.Take(3))
                cy = KV(cx, cy, w, d.Model.Length > 24 ? d.Model[..24] : d.Model, Fmt.Temp(d.Temp), Theme.TempColor(d.Temp));
            return cy;
        });

    float Network(Snapshot s, float x, float y) =>
        Card(x, y, ColW, "Network", $"{s.NetName} · {s.NetAddress}", (cx, cy, w) =>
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

    float BatteryCard(Snapshot s, Battery b, float x, float y)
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
            if (s.BatteryTemp != null) cy = KV(cx, cy, w, "Temperature", Fmt.Temp(s.BatteryTemp), Theme.TempColor(s.BatteryTemp));
            return cy;
        });
    }

    public void Dispose()
    {
        foreach (var f in _fonts.Values) f.Dispose();
        _fill.Dispose(); _stroke.Dispose(); _text.Dispose();
    }
}
