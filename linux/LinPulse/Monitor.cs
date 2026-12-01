// LinPulse – samples every stat from /proc and /sys (Linux counterpart of Monitor.swift).
// Nothing here needs root, and a runtime-suspended NVIDIA GPU is never woken to be measured.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace LinPulse;

public sealed record NamedTemp(string Name, double Value);
public sealed record Fan(string Name, double Rpm, double Max);
public sealed record Gpu(string Name, string Kind, double? Util, ulong MemUsed, ulong MemTotal, double? Temp, bool Asleep);
public sealed record Volume(string Name, string Mount, long Total, long Free)
{
    public long Used => Math.Max(Total - Free, 0);
    public double UsedFraction => Total > 0 ? (double)Used / Total : 0;
}
public sealed record Drive(string Device, string Model, double? Temp);
public sealed record Battery(int Percent, bool Charging, bool PluggedIn, int? MinutesRemaining, double? Health, int? Cycles, double RateW, double? Temp);

public sealed class Snapshot
{
    public string Chip = "Linux", Model = "", OsVersion = "";
    public TimeSpan Uptime;
    public double[] Load = { 0, 0, 0 };

    public double CpuTotal, CpuGHz;
    public double[] CpuCores = Array.Empty<double>();
    public int PCores, ECores, PThreads, Cores;

    public ulong MemTotal, MemUsed, MemCached, MemCompressed, SwapUsed, SwapTotal;
    public int MemPressure = 1; // 1 normal, 2 warning, 4 critical

    public List<Gpu> Gpus = new();
    public double GpuUtil;

    public double? CpuTemp, CpuTempMax, GpuTemp, SsdTemp, BatteryTemp;
    public NamedTemp? Hottest;
    public int SensorCount;
    public List<Fan> Fans = new();

    public List<Volume> Volumes = new();
    public List<Drive> Drives = new();
    public double DiskRead, DiskWrite;

    public string NetName = "Network", NetAddress = "—", NetSsid = "";
    public double NetDown, NetUp;
    public ulong NetTotalDown, NetTotalUp;

    public Battery? Battery;

    public double[] CpuHistory = Array.Empty<double>(), GpuHistory = Array.Empty<double>(), MemHistory = Array.Empty<double>(),
                    DownHistory = Array.Empty<double>(), UpHistory = Array.Empty<double>(),
                    ReadHistory = Array.Empty<double>(), WriteHistory = Array.Empty<double>();

    public double MemFraction => MemTotal > 0 ? (double)MemUsed / MemTotal : 0;
    public Volume? RootVolume => Volumes.FirstOrDefault(v => v.Mount == "/") ?? Volumes.FirstOrDefault();
}

sealed class History
{
    readonly Queue<double> _q = new(); readonly int _n;
    public History(int n) { _n = n; }
    public double[] Push(double v) { _q.Enqueue(v); while (_q.Count > _n) _q.Dequeue(); return _q.ToArray(); }
}

public sealed class Monitor
{
    const int HistoryLength = 40;
    readonly Func<Settings> _settings;
    readonly History _cpuH = new(HistoryLength), _gpuH = new(HistoryLength), _memH = new(HistoryLength),
                     _downH = new(HistoryLength), _upH = new(HistoryLength), _readH = new(HistoryLength), _writeH = new(HistoryLength);
    readonly string _chip, _model, _os;
    readonly int[] _order; readonly int _p, _e, _pThreads, _cores;
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public Monitor(Func<Settings> settings)
    {
        _settings = settings;
        _chip = ShortCpuName(CpuInfoField("model name") ?? CpuInfoField("Model") ?? "Linux");
        string vendor = Read("/sys/class/dmi/id/sys_vendor")?.Trim() ?? "";
        string product = Read("/sys/class/dmi/id/product_name")?.Trim() ?? Environment.MachineName;
        _model = vendor.Length > 0 && !product.StartsWith(vendor.Split(' ')[0], StringComparison.OrdinalIgnoreCase) && vendor.Length < 20 ? $"{vendor.Split(' ')[0]} {product}" : product;
        _os = OsName();
        (_order, _p, _e, _pThreads, _cores) = Topology();
    }

    public Snapshot Sample()
    {
        var s = new Snapshot { Chip = _chip, Model = _model, OsVersion = _os, PCores = _p, ECores = _e, PThreads = _pThreads, Cores = _cores };
        void Safe(Action a) { try { a(); } catch { } }
        Safe(() => { var up = Read("/proc/uptime")!.Split(' ')[0]; s.Uptime = TimeSpan.FromSeconds(double.Parse(up, Inv)); });
        Safe(() => { var l = Read("/proc/loadavg")!.Split(' '); s.Load = new[] { D(l[0]), D(l[1]), D(l[2]) }; });
        Safe(() => SampleCpu(s));
        Safe(() => SampleMemory(s));
        Safe(() => SampleSensors(s));
        Safe(() => SampleGpu(s));
        Safe(() => SampleStorage(s));
        Safe(() => SampleNetwork(s));
        Safe(() => s.Battery = SampleBattery());
        if (s.Battery?.Temp is double bt) s.BatteryTemp = bt;

        s.CpuHistory = _cpuH.Push(s.CpuTotal);
        s.GpuHistory = _gpuH.Push(s.GpuUtil);
        s.MemHistory = _memH.Push(s.MemFraction * 100);
        s.DownHistory = _downH.Push(s.NetDown);
        s.UpHistory = _upH.Push(s.NetUp);
        s.ReadHistory = _readH.Push(s.DiskRead);
        s.WriteHistory = _writeH.Push(s.DiskWrite);
        return s;
    }

    // ------------------------------------------------------------ helpers
    static string? Read(string path) { try { return File.ReadAllText(path); } catch { return null; } }
    static long? ReadLong(string path) => long.TryParse(Read(path)?.Trim(), NumberStyles.Integer, Inv, out long v) ? v : null;
    static double D(string s) => double.Parse(s, Inv);

    static string? CpuInfoField(string field)
    {
        var m = Regex.Match(Read("/proc/cpuinfo") ?? "", $@"^{Regex.Escape(field)}\s*:\s*(.+)$", RegexOptions.Multiline);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    static string ShortCpuName(string n)
    {
        n = Regex.Replace(n, @"\(R\)|\(TM\)|\bCPU\b|@.*$|\d+-Core Processor|Processor", "", RegexOptions.IgnoreCase);
        n = Regex.Replace(n, @"^\d+(th|st|nd|rd) Gen\s+", "", RegexOptions.IgnoreCase);
        return Regex.Replace(n, @"\s+", " ").Trim();
    }

    static string OsName()
    {
        var m = Regex.Match(Read("/etc/os-release") ?? "", "^PRETTY_NAME=\"?([^\"\n]+)", RegexOptions.Multiline);
        return m.Success ? m.Groups[1].Value : "Linux";
    }

    static int[] ParseCpuList(string? list)
    {
        var r = new List<int>();
        foreach (var part in (list ?? "").Trim().Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var ab = part.Split('-');
            if (ab.Length == 2 && int.TryParse(ab[0], out int a) && int.TryParse(ab[1], out int b)) for (int i = a; i <= b; i++) r.Add(i);
            else if (int.TryParse(part, out int x)) r.Add(x);
        }
        return r.ToArray();
    }

    /// Hybrid Intel CPUs expose P- and E-core lists in /sys/devices/cpu_core and cpu_atom.
    static (int[] order, int p, int e, int pThreads, int cores) Topology()
    {
        int n = Environment.ProcessorCount;
        int CountCores(IEnumerable<int> cpus) => cpus.Select(c => Read($"/sys/devices/system/cpu/cpu{c}/topology/core_id")?.Trim() + ":" +
                                                                       Read($"/sys/devices/system/cpu/cpu{c}/topology/physical_package_id")?.Trim()).Distinct().Count();
        var all = Enumerable.Range(0, n).ToArray();
        int cores = CountCores(all);
        var pc = ParseCpuList(Read("/sys/devices/cpu_core/cpus"));
        var ec = ParseCpuList(Read("/sys/devices/cpu_atom/cpus"));
        if (pc.Length > 0 && ec.Length > 0)
            return (pc.Concat(ec).ToArray(), CountCores(pc), CountCores(ec), pc.Length, cores);
        return (all, 0, 0, 0, cores);
    }

    // ------------------------------------------------------------ CPU
    readonly Dictionary<string, (ulong busy, ulong total)> _cpuPrev = new();

    void SampleCpu(Snapshot s)
    {
        var per = new Dictionary<int, double>();
        foreach (var line in File.ReadLines("/proc/stat"))
        {
            if (!line.StartsWith("cpu")) break;
            var f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            ulong[] v = f.Skip(1).Select(x => ulong.Parse(x, Inv)).ToArray();
            ulong idle = v[3] + (v.Length > 4 ? v[4] : 0);
            ulong total = v.Take(Math.Min(v.Length, 8)).Aggregate(0UL, (a, b) => a + b);
            ulong busy = total - idle;
            double pct = 0;
            if (_cpuPrev.TryGetValue(f[0], out var p) && total > p.total) pct = 100.0 * (busy - Math.Min(busy, p.busy)) / (total - p.total);
            _cpuPrev[f[0]] = (busy, total);
            if (f[0] == "cpu") s.CpuTotal = Math.Clamp(pct, 0, 100);
            else if (int.TryParse(f[0][3..], out int idx)) per[idx] = Math.Clamp(pct, 0, 100);
        }
        s.CpuCores = _order.Select(i => per.GetValueOrDefault(i)).ToArray();
        var freqs = _order.Select(i => ReadLong($"/sys/devices/system/cpu/cpu{i}/cpufreq/scaling_cur_freq")).Where(x => x.HasValue).Select(x => x!.Value).ToList();
        if (freqs.Count > 0) s.CpuGHz = freqs.Average() / 1e6;
        else if (double.TryParse(CpuInfoField("cpu MHz"), NumberStyles.Float, Inv, out double mhz)) s.CpuGHz = mhz / 1000;
    }

    // ------------------------------------------------------------ memory
    void SampleMemory(Snapshot s)
    {
        var m = new Dictionary<string, ulong>();
        foreach (var line in File.ReadLines("/proc/meminfo"))
        {
            int c = line.IndexOf(':'); if (c < 0) continue;
            var parts = line[(c + 1)..].Trim().Split(' ');
            if (ulong.TryParse(parts[0], out ulong kb)) m[line[..c]] = kb * 1024;
        }
        s.MemTotal = m.GetValueOrDefault("MemTotal");
        s.MemUsed = s.MemTotal - m.GetValueOrDefault("MemAvailable");
        s.MemCached = m.GetValueOrDefault("Cached") + m.GetValueOrDefault("Buffers") + m.GetValueOrDefault("SReclaimable");
        s.MemCompressed = m.GetValueOrDefault("Zswap");
        s.SwapTotal = m.GetValueOrDefault("SwapTotal");
        s.SwapUsed = s.SwapTotal - m.GetValueOrDefault("SwapFree");
        // Pressure stall information: share of time tasks waited on memory in the last 10 s.
        var psi = Regex.Match(Read("/proc/pressure/memory") ?? "", @"some avg10=([\d.]+)");
        double avail = s.MemTotal > 0 ? (double)m.GetValueOrDefault("MemAvailable") / s.MemTotal : 1;
        double stall = psi.Success ? D(psi.Groups[1].Value) : 0;
        s.MemPressure = stall > 30 || avail < 0.05 ? 4 : stall > 5 || avail < 0.12 ? 2 : 1;
    }

    // ------------------------------------------------------------ temperatures and fans (hwmon)
    readonly Dictionary<string, string> _nvmeHwmon = new(); // hwmon dir -> block device

    void SampleSensors(Snapshot s)
    {
        var all = new List<NamedTemp>();
        double? cpuPkg = null, cpuMax = null, gpu = null, ssd = null;
        foreach (var dir in Directory.EnumerateDirectories("/sys/class/hwmon"))
        {
            string name = Read(Path.Combine(dir, "name"))?.Trim() ?? "";
            foreach (var input in Directory.EnumerateFiles(dir, "temp*_input"))
            {
                if (ReadLong(input) is not long mc || mc <= -40000 || mc > 150000) continue;
                double t = mc / 1000.0;
                string label = Read(input.Replace("_input", "_label"))?.Trim() ?? name;
                all.Add(new NamedTemp(label == name ? name : $"{name} {label}", t));
                switch (name)
                {
                    case "coretemp":
                        if (label.StartsWith("Package")) cpuPkg = Math.Max(cpuPkg ?? 0, t);
                        cpuMax = Math.Max(cpuMax ?? 0, t);
                        break;
                    case "k10temp" or "zenpower":
                        if (label is "Tctl" or "Tdie") cpuPkg = Math.Max(cpuPkg ?? 0, t);
                        cpuMax = Math.Max(cpuMax ?? 0, t);
                        break;
                    case "cpu_thermal" or "soc_thermal":
                        cpuPkg ??= t; cpuMax = Math.Max(cpuMax ?? 0, t);
                        break;
                    case "amdgpu" or "nouveau" or "radeon":
                        if (label is "edge" or "amdgpu" or "nouveau" or "radeon" || gpu == null) gpu = Math.Max(gpu ?? 0, t);
                        break;
                    case "nvme" or "drivetemp":
                        if (label is "Composite" or "drivetemp" or "nvme") ssd = Math.Max(ssd ?? 0, t);
                        break;
                }
            }
            foreach (var input in Directory.EnumerateFiles(dir, "fan*_input"))
            {
                if (ReadLong(input) is not long rpm || rpm < 0) continue;
                string label = Read(input.Replace("_input", "_label"))?.Trim() ?? $"Fan {s.Fans.Count + 1}";
                double max = ReadLong(input.Replace("_input", "_max")) ?? 0;
                s.Fans.Add(new Fan(label, rpm, max > 0 ? max : 6000));
            }
        }
        s.CpuTemp = cpuPkg ?? cpuMax; s.CpuTempMax = cpuMax;
        s.GpuTemp = gpu; s.SsdTemp = ssd;
        s.SensorCount = all.Count;
        s.Hottest = all.Count > 0 ? all.MaxBy(t => t.Value) : null;
    }

    // ------------------------------------------------------------ GPU
    sealed record Card(string Path, string Name, string Kind, string Vendor, string PciPath);
    List<Card>? _cards;
    readonly Dictionary<string, (long rc6, long ms)> _rc6Prev = new();
    readonly Dictionary<string, (DateTime at, double util, ulong used, ulong total, double? temp)> _nvCache = new();

    void SampleGpu(Snapshot s)
    {
        _cards ??= FindCards();
        foreach (var c in _cards)
        {
            double? util = null, temp = null; ulong used = 0, total = 0; bool asleep = false;
            string dev = Path.Combine(c.Path, "device");
            switch (c.Vendor)
            {
                case "0x1002": // AMD
                    util = ReadLong(Path.Combine(dev, "gpu_busy_percent"));
                    used = (ulong)(ReadLong(Path.Combine(dev, "mem_info_vram_used")) ?? 0);
                    total = (ulong)(ReadLong(Path.Combine(dev, "mem_info_vram_total")) ?? 0);
                    if (c.Kind == "iGPU") { used = (ulong)(ReadLong(Path.Combine(dev, "mem_info_gtt_used")) ?? (long)used); total = 0; }
                    break;
                case "0x8086": // Intel: busy = 100 % minus the share of time the GPU spent in RC6 sleep
                    util = IntelBusy(c);
                    break;
                case "0x10de": // NVIDIA: only ask the driver while the GPU is already awake
                    string rs = Read(Path.Combine(dev, "power", "runtime_status"))?.Trim() ?? "active";
                    if (rs == "suspended") { asleep = true; util = 0; break; }
                    (util, used, total, temp) = NvidiaSmi(c.PciPath);
                    break;
            }
            if (c.Vendor == "0x1002" && c.Kind != "iGPU" && s.GpuTemp is double gt) temp = gt;
            s.Gpus.Add(new Gpu(c.Name, c.Kind, util, used, total, temp, asleep));
        }
        s.GpuUtil = s.Gpus.Select(g => g.Util ?? 0).DefaultIfEmpty(0).Max();
        if (s.GpuTemp == null) s.GpuTemp = s.Gpus.Select(g => g.Temp).FirstOrDefault(t => t.HasValue);
    }

    double? IntelBusy(Card c)
    {
        string[] candidates =
        {
            Path.Combine(c.Path, "gt", "gt0", "rc6_residency_ms"),
            Path.Combine(c.Path, "power", "rc6_residency_ms"),
            Path.Combine(c.Path, "device", "tile0", "gt0", "gtidle", "idle_residency_ms"),
        };
        string? file = candidates.FirstOrDefault(File.Exists);
        if (file == null || ReadLong(file) is not long rc6) return null;
        long now = Environment.TickCount64;
        double? busy = null;
        if (_rc6Prev.TryGetValue(c.Path, out var p) && now > p.ms)
            busy = Math.Clamp(100 - 100.0 * (rc6 - p.rc6) / (now - p.ms), 0, 100);
        _rc6Prev[c.Path] = (rc6, now);
        return busy ?? 0;
    }

    (double?, ulong, ulong, double?) NvidiaSmi(string pci)
    {
        if (_nvCache.TryGetValue(pci, out var c) && (DateTime.UtcNow - c.at).TotalSeconds < 4) return (c.util, c.used, c.total, c.temp);
        try
        {
            var psi = new ProcessStartInfo("nvidia-smi", "--query-gpu=pci.bus_id,utilization.gpu,memory.used,memory.total,temperature.gpu --format=csv,noheader,nounits")
            { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            using var pr = Process.Start(psi)!;
            string o = pr.StandardOutput.ReadToEnd(); pr.WaitForExit(2000);
            foreach (var line in o.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var f = line.Split(',').Select(x => x.Trim()).ToArray();
                if (f.Length < 5 || !f[0].EndsWith(pci[^7..], StringComparison.OrdinalIgnoreCase)) continue;
                var r = (DateTime.UtcNow, D(f[1]), (ulong)(D(f[2]) * 1048576), (ulong)(D(f[3]) * 1048576), (double?)D(f[4]));
                _nvCache[pci] = r;
                return (r.Item2, r.Item3, r.Item4, r.Item5);
            }
        }
        catch { }
        _nvCache[pci] = (DateTime.UtcNow, 0, 0, 0, null);
        return (null, 0, 0, null);
    }

    static List<Card> FindCards()
    {
        var list = new List<Card>();
        var names = PciNames();
        foreach (var dir in Directory.EnumerateDirectories("/sys/class/drm", "card*").Where(d => Regex.IsMatch(Path.GetFileName(d), @"^card\d+$")).OrderBy(d => d))
        {
            string dev = Path.Combine(dir, "device");
            string vendor = Read(Path.Combine(dev, "vendor"))?.Trim() ?? "";
            string device = Read(Path.Combine(dev, "device"))?.Trim() ?? "";
            if (vendor is not ("0x8086" or "0x1002" or "0x10de")) continue;
            string pci = "";
            try { pci = Path.GetFileName(new DirectoryInfo(dev).ResolveLinkTarget(true)?.FullName ?? ""); } catch { }
            string full = "";
            try { full = new DirectoryInfo(dev).ResolveLinkTarget(true)?.FullName ?? ""; } catch { }
            bool boot = Read(Path.Combine(dev, "boot_vga"))?.Trim() == "1";
            bool removable = Read(Path.Combine(dev, "removable"))?.Trim() == "removable" || full.Contains("thunderbolt", StringComparison.OrdinalIgnoreCase);
            string kind = removable ? "eGPU" : vendor == "0x8086" && !Regex.IsMatch(names.GetValueOrDefault((vendor, device)) ?? "", "Arc A|Arc B", RegexOptions.IgnoreCase) ? "iGPU"
                        : vendor == "0x1002" && boot ? "iGPU" : "dGPU";
            string name = names.GetValueOrDefault((vendor, device)) ?? vendor switch { "0x8086" => "Intel Graphics", "0x1002" => "AMD Radeon", _ => "NVIDIA GPU" };
            list.Add(new Card(dir, ShortGpuName(name), kind, vendor, pci));
        }
        return list.OrderBy(c => c.Kind == "iGPU" ? 0 : c.Kind == "dGPU" ? 1 : 2).ToList();
    }

    /// Device names from the system's pci.ids database (hwdata), when it's installed.
    static Dictionary<(string, string), string> PciNames()
    {
        var map = new Dictionary<(string, string), string>();
        string? path = new[] { "/usr/share/hwdata/pci.ids", "/usr/share/misc/pci.ids", "/usr/share/pci.ids" }.FirstOrDefault(File.Exists);
        if (path == null) return map;
        string? vendor = null;
        foreach (var line in File.ReadLines(path))
        {
            if (line.Length < 6 || line[0] == '#') continue;
            if (line[0] != '\t') { var v = line[..4]; vendor = v is "8086" or "1002" or "10de" ? "0x" + v : null; continue; }
            if (vendor != null && line.Length > 7 && line[1] != '\t')
            {
                string id = "0x" + line.Substring(1, 4);
                map.TryAdd((vendor, id), line[7..].Trim());
            }
        }
        return map;
    }

    static string ShortGpuName(string n)
    {
        var bracket = Regex.Match(n, @"\[([^\]]+)\]");
        if (bracket.Success && !bracket.Groups[1].Value.Contains("AMD/ATI")) n = bracket.Groups[1].Value;
        n = Regex.Replace(n, @"\b(NVIDIA|GeForce|Intel|Corporation|Graphics|Laptop GPU|Mobile|Max-Q)\b", "", RegexOptions.IgnoreCase);
        n = Regex.Replace(n, @"\(.*?\)", "");
        n = Regex.Replace(n, @"\s+", " ").Trim(' ', '/', '-');
        return n.Length == 0 ? "GPU" : n;
    }

    // ------------------------------------------------------------ storage
    readonly Dictionary<string, (ulong r, ulong w)> _ioPrev = new();
    long _ioStamp;

    void SampleStorage(Snapshot s)
    {
        // Volumes: real block-device mounts only, each device once.
        var seen = new HashSet<string>();
        foreach (var line in File.ReadLines("/proc/mounts"))
        {
            var f = line.Split(' ');
            if (f.Length < 3 || !f[0].StartsWith("/dev/") || f[0].StartsWith("/dev/loop")) continue;
            string mount = f[1].Replace("\\040", " ");
            if (f[2] is "squashfs" or "iso9660" or "vfat" && mount.StartsWith("/boot")) continue;
            if (mount.StartsWith("/boot") || mount.StartsWith("/snap") || mount.StartsWith("/var/snap") || mount.StartsWith("/run/") && !mount.StartsWith("/run/media")) continue;
            if (!seen.Add(f[0])) continue;
            try
            {
                var di = new DriveInfo(mount);
                if (di.TotalSize < 1_000_000_000) continue;
                string name = mount == "/" ? "System" : mount == "/home" ? "Home" : Path.GetFileName(mount.TrimEnd('/'));
                s.Volumes.Add(new Volume(name, mount, di.TotalSize, di.AvailableFreeSpace));
            }
            catch { }
        }
        s.Volumes = s.Volumes.OrderBy(v => v.Mount == "/" ? 0 : 1).ThenBy(v => v.Mount).ToList();

        // Throughput over whole disks.
        var disks = Directory.EnumerateDirectories("/sys/block").Select(Path.GetFileName).Where(d => d != null && !Regex.IsMatch(d, @"^(loop|ram|zram|dm-|md|sr|fd)")).ToHashSet();
        long now = Stopwatch.GetTimestamp();
        double dt = _ioStamp == 0 ? 0 : (now - _ioStamp) / (double)Stopwatch.Frequency;
        _ioStamp = now;
        double rd = 0, wr = 0;
        foreach (var line in File.ReadLines("/proc/diskstats"))
        {
            var f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 10 || !disks.Contains(f[2])) continue;
            ulong r = ulong.Parse(f[5], Inv) * 512, w = ulong.Parse(f[9], Inv) * 512;
            if (_ioPrev.TryGetValue(f[2], out var p) && dt > 0) { rd += (r - Math.Min(r, p.r)) / dt; wr += (w - Math.Min(w, p.w)) / dt; }
            _ioPrev[f[2]] = (r, w);
        }
        s.DiskRead = rd; s.DiskWrite = wr;

        foreach (var d in disks.Where(d => d!.StartsWith("nvme") || d.StartsWith("sd") || d.StartsWith("mmcblk") || d.StartsWith("vd")).OrderBy(d => d))
        {
            string model = Read($"/sys/block/{d}/device/model")?.Trim() ?? d!;
            if (Read($"/sys/block/{d}/removable")?.Trim() == "1") continue;
            double? temp = null;
            foreach (var hw in SafeDirs($"/sys/block/{d}/device/hwmon").Concat(SafeDirs($"/sys/block/{d}/device/device/hwmon")))
                if (ReadLong(Path.Combine(hw, "temp1_input")) is long mc) { temp = mc / 1000.0; break; }
            s.Drives.Add(new Drive(d!, Regex.Replace(model, @"\s+", " "), temp));
        }
    }

    static IEnumerable<string> SafeDirs(string path) { try { return Directory.Exists(path) ? Directory.EnumerateDirectories(path).ToList() : Enumerable.Empty<string>(); } catch { return Enumerable.Empty<string>(); } }

    // ------------------------------------------------------------ network
    readonly Dictionary<string, (ulong rx, ulong tx)> _netPrev = new();
    long _netStamp; ulong _totDown, _totUp;
    string? _ssid; DateTime _lastSsid = DateTime.MinValue; volatile bool _ssidBusy;

    void SampleNetwork(Snapshot s)
    {
        string? defIf = null;
        foreach (var line in File.ReadLines("/proc/net/route").Skip(1))
        {
            var f = line.Split('\t', StringSplitOptions.RemoveEmptyEntries);
            if (f.Length > 2 && f[1] == "00000000") { defIf = f[0]; break; }
        }
        long now = Stopwatch.GetTimestamp();
        double dt = _netStamp == 0 ? 0 : (now - _netStamp) / (double)Stopwatch.Frequency;
        _netStamp = now;
        foreach (var line in File.ReadLines("/proc/net/dev").Skip(2))
        {
            int c = line.IndexOf(':'); if (c < 0) continue;
            string ifn = line[..c].Trim();
            if (ifn != defIf) continue;
            var f = line[(c + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            ulong rx = ulong.Parse(f[0], Inv), tx = ulong.Parse(f[8], Inv);
            if (_netPrev.TryGetValue(ifn, out var p) && dt > 0)
            {
                ulong dr = rx - Math.Min(rx, p.rx), ds = tx - Math.Min(tx, p.tx);
                s.NetDown = dr / dt; s.NetUp = ds / dt; _totDown += dr; _totUp += ds;
            }
            _netPrev[ifn] = (rx, tx);
        }
        s.NetTotalDown = _totDown; s.NetTotalUp = _totUp;
        if (defIf == null) return;
        bool wifi = Directory.Exists($"/sys/class/net/{defIf}/wireless");
        s.NetName = wifi ? "Wi-Fi" : defIf.StartsWith("en") || defIf.StartsWith("eth") ? "Ethernet" : defIf;
        try
        {
            var ni = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Name == defIf);
            s.NetAddress = ni?.GetIPProperties().UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString() ?? "—";
        }
        catch { }
        if (wifi)
        {
            s.NetSsid = _ssid ?? "";
            if (!_ssidBusy && (DateTime.UtcNow - _lastSsid).TotalSeconds > 30) RefreshSsid(defIf);
        }
    }

    void RefreshSsid(string ifn)
    {
        _ssidBusy = true; _lastSsid = DateTime.UtcNow;
        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                foreach (var (cmd, args, rx) in new[] { ("nmcli", "-t -f active,ssid dev wifi", @"^yes:(.+)$"), ("iwgetid", "-r", @"^(.+)$") })
                {
                    try
                    {
                        var psi = new ProcessStartInfo(cmd, args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                        using var pr = Process.Start(psi)!;
                        string o = pr.StandardOutput.ReadToEnd(); pr.WaitForExit(3000);
                        var m = Regex.Match(o, rx, RegexOptions.Multiline);
                        if (m.Success) { _ssid = m.Groups[1].Value.Trim(); return; }
                    }
                    catch { }
                }
            }
            finally { _ssidBusy = false; }
        });
    }

    // ------------------------------------------------------------ battery
    static Battery? SampleBattery()
    {
        string? bat = SafeDirs("/sys/class/power_supply").FirstOrDefault(d => Read(Path.Combine(d, "type"))?.Trim() == "Battery" && Read(Path.Combine(d, "scope"))?.Trim() != "Device");
        if (bat == null) return null;
        bool ac = SafeDirs("/sys/class/power_supply").Any(d => Read(Path.Combine(d, "type"))?.Trim() is "Mains" or "USB" && Read(Path.Combine(d, "online"))?.Trim() == "1");
        string status = Read(Path.Combine(bat, "status"))?.Trim() ?? "";
        long? L(string f) => ReadLong(Path.Combine(bat, f));
        double volt = (L("voltage_now") ?? 0) / 1e6;
        // energy_* in µWh, or charge_* in µAh (convert with voltage)
        double? now = L("energy_now"), full = L("energy_full"), design = L("energy_full_design"), power = L("power_now");
        if (now == null && L("charge_now") is long cn)
        {
            double v = volt > 0 ? volt : 11.4;
            now = cn * v; full = L("charge_full") * v; design = L("charge_full_design") * v;
            power = L("current_now") is long cur ? cur * v : null;
        }
        int pct = (int)(L("capacity") ?? (full > 0 ? (long)(100 * now! / full!) : 0));
        double watts = (power ?? 0) / 1e6;
        bool charging = status == "Charging";
        int? mins = null;
        if (watts > 0.5 && now is double n && full is double fu)
            mins = charging ? (int)((fu - n) / 1e6 / watts * 60) : status == "Discharging" ? (int)(n / 1e6 / watts * 60) : null;
        double? health = design > 0 && full > 0 ? Math.Min(100, 100 * full!.Value / design!.Value) : null;
        int? cycles = L("cycle_count") is long cc && cc > 0 ? (int)cc : null;
        double? temp = L("temp") is long t ? t / 10.0 : null;
        return new Battery(Math.Clamp(pct, 0, 100), charging, ac, mins is > 0 and < 48 * 60 ? mins : null, health, cycles, charging ? watts : -watts, temp);
    }
}
