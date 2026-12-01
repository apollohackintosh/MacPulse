# WinPulse (MacPulse for Windows)

The Windows version of MacPulse: a live system dashboard that sits on the desktop behind your windows and starts at sign-in. Same layout as the Mac app: header, CPU / GPU / Memory / Disk rings, and cards with bars and history graphs.

<p align="center">
  <img src="../docs/screenshot-windows.png" width="560" alt="WinPulse on a Dell XPS 15 9520 in the Dark Panel look">
</p>

**Shows:**
- **CPU** – total and per-thread load (P-cores blue, E-cores teal), history graph, clock speed, processes and threads, run queue
- **GPU** – every adapter (iGPU, dGPU, and an eGPU as soon as it's plugged in) with load, busiest engine and memory, history graph
- **Memory** – used, cached, compressed, committed, pressure
- **Temperatures** – NVMe drives (CPU and GPU sensors need a kernel driver on most laptops, so they're not shown)
- **Storage** – each physical drive's volumes (free / total), live read and write speed, SSD health from the NVMe health log: wear left, TB written / read, power-on hours, spare blocks, temperature
- **Network** – live download / upload, Wi-Fi network and IP address, data used since start
- **Battery** – charge, time to full or empty, charge / discharge watts, health (full-charge vs design capacity), cycle count where the battery reports one

Everything is read without admin rights. GPU stats come from Windows' own counters, so a sleeping NVIDIA GPU is never woken to be measured (NVML / nvidia-smi would wake it and drain the battery).

## Install

Download [WinPulse.msi](https://github.com/apollohackintosh/MacPulse/releases/latest/download/WinPulse.msi) and double-click it. It installs for your account (no admin prompt) to `%LOCALAPPDATA%\Programs\WinPulse`, adds a Start menu entry, starts with Windows and opens straight away. The .NET runtime is built in, so nothing else is needed. Uninstall it from Settings > Apps.

The MSI isn't code-signed yet, so the first time SmartScreen may say "Windows protected your PC": click **More info** > **Run anyway**.

To build the installer yourself (needs the .NET 8 SDK): `pwsh packaging/windows/build-msi.ps1 -Version 1.0.0` writes `dist/WinPulse.msi`.

## Use

Right-click the tray icon (a small ring showing CPU %):

- **Show Dashboard**, **Keep Above Other Windows**
- **Look** – Clear (text and graphs only, fully see-through), Blend with Desktop (MacPulse's smoky tint) or Dark Panel
- **Size** – 80 % to 130 %
- **Unlock to Move** – drag the dashboard anywhere; it remembers the spot. Lock it again so clicks pass through to the desktop.
- **Move to Top Right**, **Open Task Manager**, **Start with Windows**, **Edit Settings…**, **Quit**

Settings live in `%APPDATA%\WinPulse\settings.json` and apply as soon as the file is saved. It refreshes every 1.5 s on mains power and every 3 s on battery, and pauses while the PC is locked.

`WinPulse.exe --snapshot out.png [Clear|Blend|Panel] [--redact]` renders one frame to a PNG (plus timings in `out.txt`) and exits, which is handy for checking layout changes. It runs alongside a normal copy, and `--redact` swaps the Wi-Fi name and IP address for placeholders so the image is safe to share.

## Development

No dependencies beyond .NET 8 (WinForms for the tray, GDI+ for drawing). Everything is in `WinPulse/`:

- `App.cs` – entry point, the layered desktop window and the tray menu
- `Monitor.cs` – samples every stat on a background thread
- `Dashboard.cs` – draws the dashboard
- `Native.cs` – Win32 interop (layered windows, battery and NVMe IOCTLs, DXGI)
- `Settings.cs` – settings file
