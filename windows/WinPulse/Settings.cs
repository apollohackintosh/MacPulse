// WinPulse – settings (%APPDATA%\WinPulse\settings.json), reloaded live when the file changes.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace WinPulse;

public sealed class Settings
{
    /// Clear = text and graphics only (fully see-through), Blend = MacPulse's smoky tint, Panel = solid dark panel.
    public string Style { get; set; } = "Clear";
    public bool AlwaysOnTop { get; set; } = false;      // false: sits on the desktop behind your windows
    public bool Hidden { get; set; } = false;
    public int? X { get; set; }                          // physical pixels; null = top right
    public int? Y { get; set; }
    public double Scale { get; set; } = 0.9;
    public double Opacity { get; set; } = 1.0;
    public int IntervalMs { get; set; } = 1500;          // on mains power
    public int BatteryIntervalMs { get; set; } = 3000;   // on battery
    public string HideAdaptersRegex { get; set; } = "VMware|vEthernet|Loopback|Bluetooth|isatap|Teredo|Npcap";
    public Dictionary<string, string> GpuKindOverrides { get; set; } = new();
}

public static class SettingsStore
{
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinPulse");
    public static readonly string File = Path.Combine(Dir, "settings.json");
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static Settings Load()
    {
        try { if (System.IO.File.Exists(File)) return JsonSerializer.Deserialize<Settings>(System.IO.File.ReadAllText(File), Opts) ?? new(); }
        catch { return new Settings(); }
        var s = new Settings(); Save(s); return s;
    }

    public static void Save(Settings s)
    {
        try { Directory.CreateDirectory(Dir); System.IO.File.WriteAllText(File, JsonSerializer.Serialize(s, Opts)); } catch { }
    }
}
