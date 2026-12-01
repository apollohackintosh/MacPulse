// LinPulse – entry point, single-instance guard and the headless --snapshot test mode.
using System;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia;
using SkiaSharp;

namespace LinPulse;

static class Renderer
{
    public static SKBitmap Render(Snapshot s, Settings cfg, bool unlocked, float renderScaling)
    {
        float k = (float)(renderScaling * Math.Clamp(cfg.Scale, 0.5, 3));
        using var dash = new Dashboard(k, cfg.Style, unlocked);
        int w = (int)Math.Ceiling(Dashboard.Width * k) + 2;
        int h = dash.Measure(s) + 2;
        var bmp = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var c = new SKCanvas(bmp);
        c.Clear(SKColors.Transparent);
        dash.Paint(c, s);
        return bmp;
    }

    /// Renders one frame to a PNG over a wallpaper-like gradient. --demo uses made-up data (for layout work on any OS).
    public static int Run(string path, string style, bool demo, float scale)
    {
        Snapshot s;
        if (demo) s = Demo.Create();
        else
        {
            var m = new Monitor(() => new Settings());
            m.Sample(); Thread.Sleep(1500); s = m.Sample();
        }
        var cfg = new Settings { Style = style, Scale = 1 };
        using var fg = Render(s, cfg, false, scale);
        using var bg = new SKBitmap(fg.Width, fg.Height);
        using (var c = new SKCanvas(bg))
        {
            using var shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(fg.Width, fg.Height),
                new[] { new SKColor(58, 80, 110), new SKColor(120, 92, 80) }, SKShaderTileMode.Clamp);
            using var p = new SKPaint { Shader = shader };
            c.DrawRect(0, 0, fg.Width, fg.Height, p);
            c.DrawBitmap(fg, 0, 0);
        }
        using var img = SKImage.FromBitmap(bg);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
        Console.WriteLine($"wrote {path} ({fg.Width}x{fg.Height})");
        return 0;
    }
}

static class Demo
{
    public static Snapshot Create()
    {
        var r = new Random(7);
        double[] H(double b, double j) => Enumerable.Range(0, 40).Select(i => Math.Max(0, b + Math.Sin(i / 4.0) * j + r.NextDouble() * j)).ToArray();
        return new Snapshot
        {
            Chip = "AMD Ryzen 7 7840U w/ Radeon 780M", Model = "Framework Laptop 13", OsVersion = "Ubuntu 24.04.1 LTS", Uptime = TimeSpan.FromMinutes(76),
            Load = new[] { 1.24, 0.98, 0.87 }, CpuTotal = 14, CpuGHz = 2.84, Cores = 8, CpuCores = H(14, 20).Take(16).ToArray(),
            MemTotal = 32UL << 30, MemUsed = 12UL << 30, MemCached = 9UL << 30, MemCompressed = 300UL << 20, SwapTotal = 8UL << 30, SwapUsed = 0,
            Gpus = { new Gpu("Radeon 780M", "iGPU", 9, 1300UL << 20, 0, 48, false), new Gpu("RTX 4070", "eGPU", 0, 0, 0, null, true) }, GpuUtil = 9,
            CpuTemp = 58, CpuTempMax = 62, GpuTemp = 48, SsdTemp = 36, BatteryTemp = 31, SensorCount = 14, Hottest = new NamedTemp("k10temp Tctl", 62),
            Fans = { new Fan("Fan 1", 2300, 6000) },
            Volumes = { new Volume("System", "/", 1_000_000_000_000, 616_080_000_000), new Volume("data", "/mnt/data", 2_000_000_000_000, 1_400_000_000_000) },
            Drives = { new Drive("nvme0n1", "WD_BLACK SN850X 1000GB", 36) },
            DiskRead = 66_000, DiskWrite = 152_000, NetName = "Wi-Fi", NetAddress = "192.168.1.20", NetSsid = "Home", NetDown = 1_200_000, NetUp = 45_000,
            NetTotalDown = 330_000_000, NetTotalUp = 45_000_000,
            Battery = new Battery(80, false, true, null, 96.5, 46, 0, 31),
            CpuHistory = H(14, 8), GpuHistory = H(9, 6), MemHistory = H(37, 1), DownHistory = H(800_000, 500_000), UpHistory = H(30_000, 20_000),
            ReadHistory = H(60_000, 40_000), WriteHistory = H(120_000, 80_000),
        };
    }
}

static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        int i = Array.IndexOf(args, "--snapshot");
        if (i >= 0 && i + 1 < args.Length)
        {
            string style = args.Skip(i + 2).FirstOrDefault(a => !a.StartsWith("--")) ?? "Clear";
            return Renderer.Run(args[i + 1], style, args.Contains("--demo"), args.Contains("--hidpi") ? 2f : 1f);
        }

        // one copy per user
        string lockDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } rd ? rd : Path.GetTempPath();
        FileStream? lockFile;
        try { lockFile = new FileStream(Path.Combine(lockDir, "linpulse.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return 0; }

        using (lockFile)
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
}
