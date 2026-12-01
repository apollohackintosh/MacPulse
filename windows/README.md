# WinPulse (MacPulse for Windows)

The Windows version of MacPulse: a live system dashboard that sits on the desktop behind your windows and starts at sign-in. Same layout as the Mac app: header, CPU / GPU / Memory / Disk rings, and cards with bars and history graphs.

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

Needs the .NET 8 SDK.

```powershell
cd windows\WinPulse
dotnet publish -c Release -o "$env:LOCALAPPDATA\Programs\WinPulse" -p:PublishSingleFile=true --self-contained false -r win-x64
& "$env:LOCALAPPDATA\Programs\WinPulse\WinPulse.exe"
```

Then tick **Start with Windows** in its tray menu.

## Use

Right-click the tray icon (a small ring showing CPU %):

- **Show Dashboard**, **Keep Above Other Windows**
- **Look** – Clear (text and graphs only, fully see-through), Blend with Desktop (MacPulse's smoky tint) or Dark Panel
- **Size** – 80 % to 130 %
- **Unlock to Move** – drag the dashboard anywhere; it remembers the spot. Lock it again so clicks pass through to the desktop.
- **Move to Top Right**, **Open Task Manager**, **Start with Windows**, **Edit Settings…**, **Quit**

Settings live in `%APPDATA%\WinPulse\settings.json` and apply as soon as the file is saved. It refreshes every 1.5 s on mains power and every 3 s on battery, and pauses while the PC is locked.

`WinPulse.exe --snapshot out.png [Clear|Blend|Panel]` renders one frame to a PNG (plus timings in `out.txt`) and exits, which is handy for checking layout changes.

## Development

No dependencies beyond .NET 8 (WinForms for the tray, GDI+ for drawing). Everything is in `WinPulse/`:

- `App.cs` – entry point, the layered desktop window and the tray menu
- `Monitor.cs` – samples every stat on a background thread
- `Dashboard.cs` – draws the dashboard
- `Native.cs` – Win32 interop (layered windows, battery and NVMe IOCTLs, DXGI)
- `Settings.cs` – settings file
