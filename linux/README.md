# LinPulse (MacPulse for Linux)

The Linux version of MacPulse: the same dashboard (header, CPU / GPU / Memory / Disk rings, cards with bars and history graphs) as a see-through widget on your desktop that starts at login.

<p align="center">
  <img src="../docs/screenshot-linux.png" width="560" alt="LinPulse with sample data in the Dark Panel look">
  <br><sub>Sample data, Dark Panel look</sub>
</p>

## Install

Download the [.deb](https://github.com/apollohackintosh/MacPulse/releases/latest/download/linpulse_amd64.deb) (Ubuntu, Debian, Mint, Pop!_OS) or the [.rpm](https://github.com/apollohackintosh/MacPulse/releases/latest/download/linpulse.x86_64.rpm) (Fedora, openSUSE, RHEL), double-click it and choose Install. The package includes the .NET runtime, Skia and HarfBuzz, so nothing else is downloaded. It starts LinPulse for you straight away and every time you log in.

From a terminal: `sudo apt install ./linpulse_amd64.deb` or `sudo dnf install ./linpulse.x86_64.rpm`.

## Shows

- **CPU** – total and per-thread load (P-cores blue and E-cores teal on hybrid Intel CPUs), history graph, clock speed, load average
- **GPU** – every GPU: AMD load and VRAM, Intel load (from RC6 sleep residency), NVIDIA load, memory and temperature. A sleeping NVIDIA GPU is shown as "asleep" and isn't woken to be measured. An eGPU is labelled as one.
- **Memory** – used, cached, compressed (zswap), swap, memory pressure (from the kernel's pressure-stall information)
- **Temperatures** – CPU (package and hottest core), GPU, SSD, battery, hottest sensor, fan speeds, all from `hwmon` without root
- **Storage** – each mounted drive (free / total), live read and write speed, each drive's model and temperature
- **Network** – live download / upload, connection and IP address, Wi-Fi network name, data used since start
- **Battery** – charge, time to full or empty, charge / discharge watts, health, cycle count, temperature

SSD wear and TB written need root on Linux (the NVMe health log is an admin command), so they aren't shown.

## Use

Right-click (or click) the tray icon: show or hide the dashboard, keep it above other windows, choose the look (Clear, Blend with Desktop, Dark Panel), size, unlock to move it, move it back to the top right, open your system monitor, turn Start at Login on or off, or quit. Settings live in `~/.config/linpulse/settings.json`.

## Desktop notes

- LinPulse uses X11, so on Wayland it runs through XWayland. That works on GNOME, KDE Plasma, Xfce, Cinnamon and MATE. Placing a window below others is up to the window manager, and a few Wayland compositors ignore it. In that case use **Keep Above Other Windows** or a different corner.
- GNOME needs the AppIndicator extension for tray icons. Ubuntu ships it; on Fedora install "AppIndicator and KStatusNotifierItem Support".
- See-through looks need a compositing window manager (every modern desktop has one).

## Development

C# / .NET 8 with Avalonia for the window and tray and SkiaSharp for drawing. Everything is in `LinPulse/`:

- `App.cs` – the desktop window and the tray menu
- `Monitor.cs` – reads `/proc` and `/sys`
- `Dashboard.cs` – draws the dashboard
- `X11.cs` – below-other-windows, all-workspaces and click-through
- `Settings.cs` – settings and start at login
- `Program.cs` – entry point; `linpulse --snapshot out.png [Clear|Blend|Panel] [--demo]` renders one frame without a display

Packages are built by `packaging/linux/build-packages.sh` (see `.github/workflows/release.yml`).
