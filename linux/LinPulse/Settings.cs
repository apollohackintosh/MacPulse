// LinPulse – settings (~/.config/linpulse/settings.json) and start-at-login handling.
using System;
using System.IO;
using System.Text.Json;

namespace LinPulse;

public sealed class Settings
{
    /// Clear = text and graphs only, Blend = MacPulse's smoky tint, Panel = solid dark panel.
    public string Style { get; set; } = "Clear";
    public bool AlwaysOnTop { get; set; } = false;
    public bool Hidden { get; set; } = false;
    public int? X { get; set; }
    public int? Y { get; set; }
    public double Scale { get; set; } = 0.9;
    public int IntervalMs { get; set; } = 1500;
    public int BatteryIntervalMs { get; set; } = 3000;
}

public static class SettingsStore
{
    static readonly string ConfigHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x
        ? x : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
    public static readonly string Dir = Path.Combine(ConfigHome, "linpulse");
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

    // The packages install /etc/xdg/autostart/linpulse.desktop for everyone; a user turns it off with an
    // override in ~/.config/autostart that sets Hidden=true (the freedesktop.org autostart spec).
    const string SystemEntry = "/etc/xdg/autostart/linpulse.desktop";
    static string UserEntry => Path.Combine(ConfigHome, "autostart", "linpulse.desktop");

    public static bool IsAutostart()
    {
        if (System.IO.File.Exists(UserEntry)) return !System.IO.File.ReadAllText(UserEntry).Contains("Hidden=true");
        return System.IO.File.Exists(SystemEntry);
    }

    public static void SetAutostart(bool on)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(UserEntry)!);
            if (on && System.IO.File.Exists(SystemEntry)) { System.IO.File.Delete(UserEntry); return; }
            string exe = Environment.ProcessPath ?? "linpulse";
            System.IO.File.WriteAllText(UserEntry,
                "[Desktop Entry]\nType=Application\nName=LinPulse\nComment=Live system dashboard on your desktop\n" +
                $"Exec={exe}\nIcon=linpulse\nX-GNOME-Autostart-enabled={(on ? "true" : "false")}\n{(on ? "" : "Hidden=true\n")}");
        }
        catch { }
    }
}
