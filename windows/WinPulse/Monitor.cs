// WinPulse – samples every stat on a background thread (Windows counterpart of Monitor.swift).
// Everything here works without admin rights and never wakes a sleeping discrete GPU.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace WinPulse;

// ============================================================ snapshot
public sealed record Gpu(string Name, string Kind, double Util, string Engine, ulong DedUsed, ulong DedTotal, ulong Shared);
public sealed record Volume(string Name, string Letter, long Total, long Free, int DiskIndex)
{
    public long Used => Math.Max(Total - Free, 0);
    public double UsedFraction => Total > 0 ? (double)Used / Total : 0;
}
public sealed record SsdHealth(int Index, string Model, string Letters, int? PercentUsed, int? Spare, double? TbWritten, double? TbRead, ulong? PowerOnHours, bool? Passed, double? TempC);
public sealed record Battery(int Percent, bool Charging, bool PluggedIn, int? MinutesRemaining, double? Health, int? Cycles, double RateW);

public sealed class Snapshot
{
    public string Chip = "PC", Model = "", OsVersion = "";
    public TimeSpan Uptime;

    public double CpuTotal, CpuGHz;
    public double[] CpuCores = Array.Empty<double>();   // ordered P-cores first, then E-cores
    public int PCores, ECores, PThreads, Processes, Threads, Queue;

    public ulong MemTotal, MemUsed, MemCached, MemCompressed, CommitUsed, CommitLimit;
    public int MemLoad;

    public List<Gpu> Gpus = new();
    public double GpuUtil;
    public ulong GpuMemory;

    public List<Volume> Volumes = new();
    public double DiskRead, DiskWrite;
    public List<SsdHealth> Ssds = new();

    public string NetName = "Network", NetAddress = "—", NetSsid = "";
    public double NetDown, NetUp;
    public ulong NetTotalDown, NetTotalUp;

    public Battery? Battery;

    public double[] CpuHistory = Array.Empty<double>(), GpuHistory = Array.Empty<double>(), MemHistory = Array.Empty<double>(),
                    DownHistory = Array.Empty<double>(), UpHistory = Array.Empty<double>(),
                    ReadHistory = Array.Empty<double>(), WriteHistory = Array.Empty<double>();

    public double MemFraction => MemTotal > 0 ? (double)MemUsed / MemTotal : 0;
    public Volume? RootVolume => Volumes.FirstOrDefault(v => v.Letter == "C:") ?? Volumes.FirstOrDefault();
    public IEnumerable<double> Temps => Ssds.Where(s => s.TempC.HasValue).Select(s => s.TempC!.Value);
}

sealed class History
{
    readonly Queue<double> _q = new(); readonly int _n;
    public History(int n) { _n = n; }
    public double[] Push(double v) { _q.Enqueue(v); while (_q.Count > _n) _q.Dequeue(); return _q.ToArray(); }
}

// ============================================================ sampler
public sealed class Monitor : IDisposable
{
    const int HistoryLength = 40;
    readonly Func<Settings> _settings;
    readonly History _cpuH = new(HistoryLength), _gpuH = new(HistoryLength), _memH = new(HistoryLength),
                     _downH = new(HistoryLength), _upH = new(HistoryLength), _readH = new(HistoryLength), _writeH = new(HistoryLength);

    // static info
    readonly string _chip, _model, _os;
    readonly int[] _coreOrder = Array.Empty<int>(); // logical index list, P first
    readonly int _pCores, _eCores, _pThreads;
    readonly double _baseMHz;

    public Monitor(Func<Settings> settings)
    {
        _settings = settings;
        _chip = ShortCpuName(Reg(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString") ?? "PC");
        _model = (Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName", null) as string)?.Trim() ?? Environment.MachineName;
        _os = OsName();
        try { _baseMHz = Convert.ToDouble(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "~MHz", 0)); } catch { }
        (_coreOrder, _pCores, _eCores, _pThreads) = CpuTopology();
        EnumerateGpus();
        NetworkChange.NetworkAddressChanged += (_, _) => _netDirty = true;
        NetworkChange.NetworkAvailabilityChanged += (_, _) => _netDirty = true;
        _procBuf = Marshal.AllocHGlobal(_procLen);
    }

    public Snapshot Sample()
    {
        var s = new Snapshot { Chip = _chip, Model = _model, OsVersion = _os, Uptime = TimeSpan.FromMilliseconds(Environment.TickCount64),
                               PCores = _pCores, ECores = _eCores, PThreads = _pThreads };
        void Safe(Action a) { try { a(); } catch { } }
        Safe(() => SampleCpu(s));
        Safe(() => SampleMemory(s));
        Safe(() => SampleProcesses(s));
        Safe(() => SampleGpu(s));
        Safe(() => SampleDisks(s));
        Safe(() => SampleNetwork(s));
        Safe(() => s.Battery = SampleBattery());

        s.CpuHistory = _cpuH.Push(s.CpuTotal);
        s.GpuHistory = _gpuH.Push(s.GpuUtil);
        s.MemHistory = _memH.Push(s.MemFraction * 100);
        s.DownHistory = _downH.Push(s.NetDown);
        s.UpHistory = _upH.Push(s.NetUp);
        s.ReadHistory = _readH.Push(s.DiskRead);
        s.WriteHistory = _writeH.Push(s.DiskWrite);
        return s;
    }

    // ------------------------------------------------------------ static info
    static string? Reg(string key, string name) => Registry.GetValue(@"HKEY_LOCAL_MACHINE\" + key, name, null) as string;

    static string ShortCpuName(string n)
    {
        n = Regex.Replace(n, @"\(R\)|\(TM\)|CPU|@.*$", "", RegexOptions.IgnoreCase);
        n = Regex.Replace(n, @"^\d+(th|st|nd|rd) Gen\s+", "", RegexOptions.IgnoreCase);
        return Regex.Replace(n, @"\s+", " ").Trim();
    }

    static string OsName()
    {
        var k = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        int.TryParse(Reg(k, "CurrentBuild"), out int build);
        string ver = Reg(k, "DisplayVersion") ?? "";
        return $"Windows {(build >= 22000 ? "11" : "10")} {ver}".Trim();
    }

    /// Returns logical processor order (P-cores' threads first) and the P/E core split from the efficiency classes.
    static (int[] order, int p, int e, int pThreads) CpuTopology()
    {
        int len = 0;
        Native.GetLogicalProcessorInformationEx(0, IntPtr.Zero, ref len);
        if (len == 0) return (Enumerable.Range(0, Environment.ProcessorCount).ToArray(), 0, 0, 0);
        IntPtr buf = Marshal.AllocHGlobal(len);
        var cls = new SortedDictionary<int, List<int>>(); // efficiency class -> logical indices
        int maxClass = 0, p = 0, e = 0;
        var coreClass = new List<int>();
        try
        {
            if (!Native.GetLogicalProcessorInformationEx(0, buf, ref len)) throw new Exception();
            int off = 0;
            while (off < len)
            {
                int size = Marshal.ReadInt32(buf, off + 4);
                byte eff = Marshal.ReadByte(buf, off + 9);
                ulong mask = (ulong)Marshal.ReadInt64(buf, off + 32);
                coreClass.Add(eff);
                if (!cls.TryGetValue(eff, out var list)) cls[eff] = list = new();
                for (int i = 0; i < 64; i++) if ((mask & (1UL << i)) != 0) list.Add(i);
                maxClass = Math.Max(maxClass, eff);
                off += size;
            }
        }
        catch { return (Enumerable.Range(0, Environment.ProcessorCount).ToArray(), 0, 0, 0); }
        finally { Marshal.FreeHGlobal(buf); }
        if (cls.Count > 1) { p = coreClass.Count(c => c == maxClass); e = coreClass.Count - p; }
        int pThreads = cls.Count > 1 ? cls[maxClass].Count : 0;
        var order = cls.OrderByDescending(kv => kv.Key).SelectMany(kv => kv.Value.OrderBy(i => i)).ToArray();
        return (order, p, e, pThreads);
    }

    // ------------------------------------------------------------ CPU
    readonly Dictionary<string, CounterSample> _cpuPrev = new();

    void SampleCpu(Snapshot s)
    {
        var cat = new PerformanceCounterCategory("Processor Information").ReadCategory();
        var util = cat["% processor utility"]; var perf = cat["% processor performance"];
        var cores = new Dictionary<int, double>();
        foreach (InstanceData inst in util.Values)
        {
            string name = inst.InstanceName;
            double v = Calc("u" + name, inst.Sample);
            if (name.Equals("_total", StringComparison.OrdinalIgnoreCase)) s.CpuTotal = Math.Clamp(v, 0, 100);
            else if (name.StartsWith("0,") && int.TryParse(name[2..], out int idx)) cores[idx] = Math.Clamp(v, 0, 100);
        }
        if (perf?["_total"] is InstanceData pt) s.CpuGHz = _baseMHz * Calc("p", pt.Sample) / 100_000.0;
        s.CpuCores = _coreOrder.Select(i => cores.GetValueOrDefault(i)).ToArray();
        try { _queue ??= new PerformanceCounter("System", "Processor Queue Length", true); s.Queue = (int)_queue.NextValue(); } catch { }
    }
    PerformanceCounter? _queue;

    double Calc(string key, CounterSample cur)
    {
        double v = 0;
        if (_cpuPrev.TryGetValue(key, out var old)) v = CounterSample.Calculate(old, cur);
        _cpuPrev[key] = cur;
        return v;
    }

    // ------------------------------------------------------------ memory
    PerformanceCounter? _standby0, _standby1, _standby2, _modified;

    void SampleMemory(Snapshot s)
    {
        var m = new Native.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
        if (!Native.GlobalMemoryStatusEx(ref m)) return;
        s.MemTotal = m.ullTotalPhys; s.MemUsed = m.ullTotalPhys - m.ullAvailPhys;
        s.CommitLimit = m.ullTotalPageFile; s.CommitUsed = m.ullTotalPageFile - m.ullAvailPageFile;
        s.MemLoad = (int)m.dwMemoryLoad;
        try
        {
            _standby0 ??= new PerformanceCounter("Memory", "Standby Cache Core Bytes", true);
            _standby1 ??= new PerformanceCounter("Memory", "Standby Cache Normal Priority Bytes", true);
            _standby2 ??= new PerformanceCounter("Memory", "Standby Cache Reserve Bytes", true);
            _modified ??= new PerformanceCounter("Memory", "Modified Page List Bytes", true);
            s.MemCached = (ulong)(_standby0.RawValue + _standby1.RawValue + _standby2.RawValue + _modified.RawValue);
        }
        catch { }
    }

    // ------------------------------------------------------------ processes (one syscall; also gives "Memory Compression")
    IntPtr _procBuf; int _procLen = 1 << 20;

    unsafe void SampleProcesses(Snapshot s)
    {
        int status;
        while ((status = Native.NtQuerySystemInformation(5, _procBuf, _procLen, out int need)) == unchecked((int)0xC0000004))
        {
            Marshal.FreeHGlobal(_procBuf); _procLen = Math.Max(need + 65536, _procLen * 2); _procBuf = Marshal.AllocHGlobal(_procLen);
        }
        if (status != 0) return;
        byte* p = (byte*)_procBuf;
        int procs = 0, threads = 0;
        while (true)
        {
            uint next = *(uint*)p;
            threads += *(int*)(p + 4);
            procs++;
            ushort nameLen = *(ushort*)(p + 56);
            if (nameLen == 36) // "Memory Compression"
            {
                string name = new string(*(char**)(p + 64), 0, nameLen / 2);
                if (name == "Memory Compression") s.MemCompressed = *(ulong*)(p + 144);
            }
            if (next == 0) break;
            p += next;
        }
        s.Processes = procs; s.Threads = threads;
    }

    // ------------------------------------------------------------ GPU (Windows counters; vendor-neutral, eGPU aware)
    sealed record Adapter(string Key, string Name, string Kind, ulong DedTotal);
    List<Adapter> _adapters = new();
    DateTime _lastEnum = DateTime.MinValue;
    readonly Dictionary<string, CounterSample> _gpuPrev = new();
    static readonly Regex LuidRx = new(@"luid_0x([0-9a-fA-F]{8})_0x([0-9a-fA-F]{8})", RegexOptions.Compiled);
    static readonly Regex EngRx = new(@"engtype_(\w+?)(?:_\d+)?$", RegexOptions.Compiled);

    void EnumerateGpus()
    {
        _lastEnum = DateTime.UtcNow;
        var list = new List<Adapter>();
        try
        {
            var iid = typeof(Native.IDXGIFactory1).GUID;
            if (Native.CreateDXGIFactory1(ref iid, out var f) != 0) return;
            for (uint i = 0; f.EnumAdapters1(i, out var a) == 0 && a != null; i++)
            {
                if (a.GetDesc1(out var d) == 0 && (d.Flags & 2) == 0)
                    list.Add(new Adapter($"{(uint)d.LuidHigh:X8}_{d.LuidLow:X8}", ShortGpuName(d.Description), Classify(d.Description), d.DedicatedVideoMemory.ToUInt64()));
                Marshal.ReleaseComObject(a);
            }
            Marshal.ReleaseComObject(f);
        }
        catch { }
        _adapters = list;
    }

    string Classify(string name)
    {
        foreach (var kv in _settings().GpuKindOverrides)
            if (name.Contains(kv.Key, StringComparison.OrdinalIgnoreCase)) return kv.Value;
        if (Regex.IsMatch(name, @"Iris|UHD|HD Graphics|Radeon\(TM\) Graphics|Radeon Graphics|Arc\(TM\) Graphics", RegexOptions.IgnoreCase)) return "iGPU";
        if (Regex.IsMatch(name, @"Laptop|Mobile|Max-Q", RegexOptions.IgnoreCase)) return "dGPU";
        return "eGPU";
    }

    static string EngineName(string e) => e switch
    {
        "3D" => "3D", "VIDEOPROCESSING" => "video", "VIDEODECODE" => "decode", "VIDEOENCODE" => "encode",
        "COPY" => "copy", "COMPUTE" => "compute", "SECURITY" => "security", _ => e.ToLowerInvariant(),
    };

    static string ShortGpuName(string n) => Regex.Replace(n.Replace("NVIDIA ", "").Replace("GeForce ", "").Replace("Intel(R) ", "")
        .Replace("(R)", "").Replace("(TM)", "").Replace(" Laptop GPU", "").Replace("AMD ", "").Replace(" Graphics", ""), @"\s+", " ").Trim();

    void SampleGpu(Snapshot s)
    {
        var util = new Dictionary<string, Dictionary<string, double>>();
        var seen = new HashSet<string>();
        var cat = new PerformanceCounterCategory("GPU Engine").ReadCategory();
        var col = cat["utilization percentage"];
        var live = new HashSet<string>();
        foreach (InstanceData inst in col.Values)
        {
            var m = LuidRx.Match(inst.InstanceName); if (!m.Success) continue;
            string luid = (m.Groups[1].Value + "_" + m.Groups[2].Value).ToUpperInvariant();
            seen.Add(luid); live.Add(inst.InstanceName);
            if (_gpuPrev.TryGetValue(inst.InstanceName, out var old))
            {
                double v = CounterSample.Calculate(old, inst.Sample);
                if (v > 0)
                {
                    var em = EngRx.Match(inst.InstanceName);
                    string eng = em.Success ? em.Groups[1].Value.ToUpperInvariant() : "?";
                    if (!util.TryGetValue(luid, out var d)) util[luid] = d = new();
                    d[eng] = d.GetValueOrDefault(eng) + v;
                }
            }
            _gpuPrev[inst.InstanceName] = inst.Sample;
        }
        foreach (var k in _gpuPrev.Keys.Where(k => !live.Contains(k)).ToList()) _gpuPrev.Remove(k);

        var mem = new Dictionary<string, (ulong ded, ulong sh)>();
        try
        {
            var mc = new PerformanceCounterCategory("GPU Adapter Memory").ReadCategory();
            var ded = mc["dedicated usage"]; var sh = mc["shared usage"];
            foreach (InstanceData inst in ded.Values)
            {
                var m = LuidRx.Match(inst.InstanceName); if (!m.Success) continue;
                mem[(m.Groups[1].Value + "_" + m.Groups[2].Value).ToUpperInvariant()] = ((ulong)inst.RawValue, (ulong)(sh?[inst.InstanceName]?.RawValue ?? 0));
            }
        }
        catch { }

        if (seen.Any(l => _adapters.All(a => a.Key != l)) && (DateTime.UtcNow - _lastEnum).TotalSeconds > 20) EnumerateGpus();

        foreach (var a in _adapters.OrderBy(a => a.Kind == "iGPU" ? 0 : a.Kind == "dGPU" ? 1 : 2))
        {
            if (!seen.Contains(a.Key) && !mem.ContainsKey(a.Key)) continue; // unplugged eGPU
            double u = 0; string eng = "";
            if (util.TryGetValue(a.Key, out var engs) && engs.Count > 0) { var best = engs.MaxBy(kv => kv.Value); u = Math.Min(100, best.Value); eng = EngineName(best.Key); }
            var (dd, ss) = mem.GetValueOrDefault(a.Key);
            s.Gpus.Add(new Gpu(a.Name, a.Kind, u, eng, dd, a.DedTotal, ss));
        }
        s.GpuUtil = s.Gpus.Count > 0 ? s.Gpus.Max(g => g.Util) : 0;
        s.GpuMemory = (ulong)s.Gpus.Sum(g => (double)(g.DedUsed + g.Shared));
    }

    // ------------------------------------------------------------ storage + SSD health (NVMe SMART log, no admin)
    readonly Dictionary<string, CounterSample> _diskPrev = new();
    readonly Dictionary<int, string> _models = new();
    List<SsdHealth> _health = new();
    DateTime _lastHealth = DateTime.MinValue;

    void SampleDisks(Snapshot s)
    {
        var cat = new PerformanceCounterCategory("PhysicalDisk").ReadCategory();
        var rd = cat["disk read bytes/sec"]; var wr = cat["disk write bytes/sec"];
        var diskLetters = new Dictionary<int, string>();
        foreach (InstanceData inst in rd.Values)
        {
            string name = inst.InstanceName;
            if (name.Equals("_total", StringComparison.OrdinalIgnoreCase))
            {
                s.DiskRead = Rate("r", inst.Sample);
                s.DiskWrite = Rate("w", wr[name].Sample);
                continue;
            }
            var parts = name.Split(' ', 2);
            if (int.TryParse(parts[0], out int idx)) diskLetters[idx] = parts.Length > 1 ? parts[1].Trim().ToUpperInvariant() : "";
        }

        foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
        {
            string letter = d.Name[..2].ToUpperInvariant();
            int disk = diskLetters.FirstOrDefault(kv => kv.Value.Split(' ').Contains(letter), new KeyValuePair<int, string>(-1, "")).Key;
            if (disk < 0) continue; // not on a physical disk (Google Drive, Proton Drive, RAM disks…)
            string label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Local Disk" : d.VolumeLabel;
            s.Volumes.Add(new Volume($"{label} ({letter})", letter, d.TotalSize, d.AvailableFreeSpace, disk));
        }

        if ((DateTime.UtcNow - _lastHealth).TotalSeconds > 30)
        {
            _lastHealth = DateTime.UtcNow;
            var list = new List<SsdHealth>();
            foreach (var (idx, letters) in diskLetters.OrderBy(kv => kv.Key))
            {
                if (letters.Length == 0) continue; // unmounted (e.g. a VHD)
                if (!_models.ContainsKey(idx)) _models[idx] = DiskModel(idx);
                list.Add(NvmeHealth(idx, _models[idx], letters));
            }
            _health = list;
        }
        s.Ssds = _health;
    }

    double Rate(string key, CounterSample cur)
    {
        double v = 0;
        if (_diskPrev.TryGetValue(key, out var old)) v = CounterSample.Calculate(old, cur);
        _diskPrev[key] = cur;
        return Math.Max(0, v);
    }

    static string DiskModel(int idx)
    {
        try
        {
            using var h = Native.CreateFile($@"\\.\PhysicalDrive{idx}", 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            var q = new byte[12]; var o = new byte[1024];
            if (h.IsInvalid || !Native.DeviceIoControl(h, Native.IOCTL_STORAGE_QUERY_PROPERTY, q, 12, o, o.Length, out _, IntPtr.Zero)) return $"Disk {idx}";
            int off = BitConverter.ToInt32(o, 16);
            int end = Array.IndexOf(o, (byte)0, off);
            string m = Regex.Replace(Encoding.ASCII.GetString(o, off, (end < 0 ? o.Length : end) - off), @"\s+", " ").Trim();
            return m switch { "CT2000P2SSD8" => "Crucial P2 2TB", "PC801 NVMe SK hynix 1TB" => "SK hynix PC801 1TB", "" => $"Disk {idx}", _ => m };
        }
        catch { return $"Disk {idx}"; }
    }

    static SsdHealth NvmeHealth(int idx, string model, string letters)
    {
        try
        {
            using var h = Native.CreateFile($@"\\.\PhysicalDrive{idx}", 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            const int psd = 40, len = 512;
            var q = new byte[8 + psd + len];
            BitConverter.GetBytes(50).CopyTo(q, 0);      // StorageDeviceProtocolSpecificProperty
            BitConverter.GetBytes(3).CopyTo(q, 8);       // ProtocolTypeNvme
            BitConverter.GetBytes(2).CopyTo(q, 12);      // NVMeDataTypeLogPage
            BitConverter.GetBytes(2).CopyTo(q, 16);      // SMART / health information log
            BitConverter.GetBytes(psd).CopyTo(q, 24);
            BitConverter.GetBytes(len).CopyTo(q, 28);
            var o = new byte[q.Length];
            if (!h.IsInvalid && Native.DeviceIoControl(h, Native.IOCTL_STORAGE_QUERY_PROPERTY, q, q.Length, o, o.Length, out int got, IntPtr.Zero) && got >= 8 + psd + 160)
            {
                int b = 8 + psd;
                int tempK = BitConverter.ToUInt16(o, b + 1);
                return new SsdHealth(idx, model, letters, o[b + 5], o[b + 3],
                    BitConverter.ToUInt64(o, b + 48) * 512000.0 / 1e12, BitConverter.ToUInt64(o, b + 32) * 512000.0 / 1e12,
                    BitConverter.ToUInt64(o, b + 128), o[b] == 0, tempK > 200 ? tempK - 273.15 : null);
            }
            // Not NVMe or blocked: fall back to the temperature property only.
            var tq = new byte[12]; BitConverter.GetBytes(52).CopyTo(tq, 0);
            var to = new byte[256];
            double? t = null;
            if (!h.IsInvalid && Native.DeviceIoControl(h, Native.IOCTL_STORAGE_QUERY_PROPERTY, tq, 12, to, to.Length, out _, IntPtr.Zero) && BitConverter.ToUInt16(to, 12) > 0)
            { short v = BitConverter.ToInt16(to, 26); if (v is > 0 and < 150) t = v; }
            return new SsdHealth(idx, model, letters, null, null, null, null, null, null, t);
        }
        catch { return new SsdHealth(idx, model, letters, null, null, null, null, null, null, null); }
    }

    // ------------------------------------------------------------ network
    List<(NetworkInterface ni, string ip, bool wifi)> _nics = new();
    readonly Dictionary<string, (long rx, long tx)> _netPrev = new();
    long _netStamp; bool _netDirty = true; DateTime _lastNics = DateTime.MinValue;
    ulong _totDown, _totUp;
    string? _ssid; DateTime _lastSsid = DateTime.MinValue; volatile bool _ssidBusy;

    void SampleNetwork(Snapshot s)
    {
        if (_netDirty || (DateTime.UtcNow - _lastNics).TotalSeconds > 30)
        {
            _netDirty = false; _lastNics = DateTime.UtcNow;
            Regex? hide = null;
            try { hide = new Regex(_settings().HideAdaptersRegex, RegexOptions.IgnoreCase); } catch { }
            var list = new List<(NetworkInterface, string, bool)>();
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                if (hide != null && (hide.IsMatch(ni.Name) || hide.IsMatch(ni.Description))) continue;
                var props = ni.GetIPProperties();
                if (!props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(System.Net.IPAddress.Any))) continue;
                string ip = props.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString() ?? "";
                list.Add((ni, ip, ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211));
            }
            // prefer physical links: Wi-Fi / Ethernet first
            _nics = list.OrderBy(x => x.Item1.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet ? 0 : 1).ToList();
        }

        long now = Stopwatch.GetTimestamp();
        double dt = _netStamp == 0 ? 0 : (now - _netStamp) / (double)Stopwatch.Frequency;
        _netStamp = now;
        double down = 0, up = 0;
        foreach (var (ni, _, _) in _nics)
        {
            IPInterfaceStatistics st;
            try { st = ni.GetIPStatistics(); } catch { _netDirty = true; continue; }
            if (_netPrev.TryGetValue(ni.Id, out var p) && dt > 0)
            {
                long dr = Math.Max(0, st.BytesReceived - p.rx), ds = Math.Max(0, st.BytesSent - p.tx);
                down += dr / dt; up += ds / dt;
                _totDown += (ulong)dr; _totUp += (ulong)ds;
            }
            _netPrev[ni.Id] = (st.BytesReceived, st.BytesSent);
        }
        s.NetDown = down; s.NetUp = up; s.NetTotalDown = _totDown; s.NetTotalUp = _totUp;
        if (_nics.Count > 0)
        {
            var (ni, ip, wifi) = _nics[0];
            s.NetName = wifi ? "Wi-Fi" : ni.Name;
            s.NetAddress = ip;
            if (wifi)
            {
                s.NetSsid = _ssid ?? "";
                if (!_ssidBusy && (DateTime.UtcNow - _lastSsid).TotalSeconds > 30) RefreshSsid();
            }
        }
    }

    void RefreshSsid()
    {
        _ssidBusy = true; _lastSsid = DateTime.UtcNow;
        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                var psi = new ProcessStartInfo("netsh", "wlan show interfaces") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
                using var pr = Process.Start(psi)!;
                string o = pr.StandardOutput.ReadToEnd(); pr.WaitForExit(3000);
                var m = Regex.Match(o, @"^\s*SSID\s*:\s*(.+)$", RegexOptions.Multiline);
                _ssid = m.Success ? m.Groups[1].Value.Trim() : null;
            }
            catch { }
            finally { _ssidBusy = false; }
        });
    }

    // ------------------------------------------------------------ battery (live state + health from the battery driver)
    (uint design, uint full, uint cycles)? _batteryInfo; DateTime _lastBatteryInfo = DateTime.MinValue;

    Battery? SampleBattery()
    {
        if (Native.CallNtPowerInformation(5, IntPtr.Zero, 0, out var b, (uint)Marshal.SizeOf<Native.SYSTEM_BATTERY_STATE>()) != 0) return null;
        if (!b.BatteryPresent || b.MaxCapacity == 0) return null;
        if ((DateTime.UtcNow - _lastBatteryInfo).TotalMinutes > 5) { _lastBatteryInfo = DateTime.UtcNow; _batteryInfo = BatteryInfo(); }
        int pct = (int)Math.Round(Math.Min(100, 100.0 * b.RemainingCapacity / b.MaxCapacity));
        int? mins = null;
        if (b.Discharging && b.Rate < 0) mins = (int)(60.0 * b.RemainingCapacity / -b.Rate);
        else if (b.Charging && b.Rate > 0) mins = (int)(60.0 * (b.MaxCapacity - b.RemainingCapacity) / b.Rate);
        double? health = _batteryInfo is { design: > 0 } bi ? Math.Min(100, 100.0 * bi.full / bi.design) : null;
        int? cycles = _batteryInfo is { cycles: > 0 } bc ? (int)bc.cycles : null;
        return new Battery(pct, b.Charging, b.AcOnLine, mins is > 0 and < 48 * 60 ? mins : null, health, cycles, b.Rate / 1000.0);
    }

    static (uint, uint, uint)? BatteryInfo()
    {
        try
        {
            var g = new Guid("72631e54-78a4-11d0-bcf7-00aa00b7b32a");
            IntPtr set = Native.SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x12);
            var did = new Native.SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<Native.SP_DEVICE_INTERFACE_DATA>() };
            string path;
            try
            {
                if (!Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, 0, ref did)) return null;
                Native.SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out int req, IntPtr.Zero);
                IntPtr buf = Marshal.AllocHGlobal(req);
                Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                Native.SetupDiGetDeviceInterfaceDetail(set, ref did, buf, req, out _, IntPtr.Zero);
                path = Marshal.PtrToStringUni(buf + 4)!;
                Marshal.FreeHGlobal(buf);
            }
            finally { Native.SetupDiDestroyDeviceInfoList(set); }

            using var h = Native.CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
            if (h.IsInvalid) return null;
            var o = new byte[4];
            if (!Native.DeviceIoControl(h, Native.IOCTL_BATTERY_QUERY_TAG, BitConverter.GetBytes(0), 4, o, 4, out _, IntPtr.Zero)) return null;
            var q = new byte[12]; Array.Copy(o, q, 4); // Tag, Level = BatteryInformation (0), AtRate 0
            var bi = new byte[64];
            if (!Native.DeviceIoControl(h, Native.IOCTL_BATTERY_QUERY_INFORMATION, q, 12, bi, bi.Length, out int got, IntPtr.Zero) || got < 36) return null;
            return (BitConverter.ToUInt32(bi, 12), BitConverter.ToUInt32(bi, 16), BitConverter.ToUInt32(bi, 32));
        }
        catch { return null; }
    }

    public void Dispose() { if (_procBuf != IntPtr.Zero) { Marshal.FreeHGlobal(_procBuf); _procBuf = IntPtr.Zero; } }
}
