# MacPulse

A live system dashboard that sits on your desktop like a widget and starts automatically at login. On the Mac it's MacPulse; the same dashboard is available for Windows (WinPulse) and Linux (LinPulse). See [Downloads](#downloads).

<table>
  <tr>
    <th>macOS – MacPulse</th>
    <th>Windows – WinPulse</th>
    <th>Linux – LinPulse</th>
  </tr>
  <tr>
    <td><img src="docs/screenshot.png" width="270" alt="MacPulse on an Apple M5 Max: CPU, GPU, memory and disk gauges, temperatures and fans, storage with SSD health, network and battery"></td>
    <td><img src="docs/screenshot-windows.png" width="270" alt="WinPulse on a Dell XPS 15 9520: CPU, GPU, memory and disk gauges, NVMe temperatures, per-core CPU, GPU per adapter, storage with SSD health for two drives, network and battery"></td>
    <td><img src="docs/screenshot-linux.png" width="270" alt="LinPulse with sample data: CPU, GPU, memory and disk gauges, CPU/GPU/SSD/battery temperatures and fan, load average, an iGPU and a sleeping eGPU, storage, network and battery"></td>
  </tr>
  <tr>
    <td align="center"><sub>Apple M5 Max, frosted panel</sub></td>
    <td align="center"><sub>Dell XPS 15 9520, Dark Panel look</sub></td>
    <td align="center"><sub>Sample data, Dark Panel look</sub></td>
  </tr>
</table>

All three have see-through looks too (Clear shows only the text and graphs).

**Shows (refreshed every second):**
- **CPU** – total and per-core load (P + E cores), history graph, load average
- **GPU** – load, memory in use, history graph
- **Memory** – used, wired, compressed, swap, memory pressure
- **Temperatures** – CPU (average and max), GPU, SSD, battery, hottest sensor, fan speeds
- **Storage** – every mounted drive (free / total), live read and write speed
- **SSD health** – wear left, TB written / read, power-on hours (built into the DMG; from source it needs `brew install smartmontools`)
- **Network** – live download / upload, active connection and IP address, data used since start
- **Battery** – charge, health, cycle count, time remaining

A small readout of CPU load and temperature also appears in the menu bar.

## Downloads

MacPulse also comes in Windows (**WinPulse**) and Linux (**LinPulse**) versions with the same dashboard. Every installer includes everything the app needs, and each version starts by itself when you log in.

| Platform | Download | How to install |
|---|---|---|
| **macOS** 14+ (Apple Silicon) | [MacPulse.dmg](https://github.com/apollohackintosh/MacPulse/releases/latest/download/MacPulse.dmg) | Open it, drag MacPulse onto Applications, open it from Applications |
| **Windows** 10 / 11 (64-bit) | [WinPulse.msi](https://github.com/apollohackintosh/MacPulse/releases/latest/download/WinPulse.msi) | Double-click. Installs for your account (no admin) and starts straight away |
| **Linux**: Ubuntu, Debian, Mint, Pop!_OS | [linpulse_amd64.deb](https://github.com/apollohackintosh/MacPulse/releases/latest/download/linpulse_amd64.deb) | Double-click and choose Install in your software centre |
| **Linux**: Fedora, openSUSE, RHEL | [linpulse.x86_64.rpm](https://github.com/apollohackintosh/MacPulse/releases/latest/download/linpulse.x86_64.rpm) | Double-click and choose Install in your software centre |

All versions are on the [Releases page](https://github.com/apollohackintosh/MacPulse/releases).

**First open:** these builds aren't code-signed yet. On macOS, if it says it can't check MacPulse, go to System Settings > Privacy & Security and click **Open Anyway** (once). On Windows, if SmartScreen appears, click **More info** > **Run anyway** (once).

What's different on [Windows](windows/README.md) and [Linux](linux/README.md) is described in their own readmes.

## Install from source (macOS)

```bash
git clone https://github.com/apollohackintosh/MacPulse.git
cd MacPulse
./install.sh
```

This builds the app with Xcode's Swift compiler (it needs Xcode or the command line tools; the script calls them through `xcrun`, so another Swift toolchain on your PATH won't get in the way), copies it to `~/Applications/MacPulse.app` and opens it. The build output is saved to `build.log`.

The first time it runs from an Applications folder, MacPulse adds itself as a login item so it opens every time you start the Mac (turn this off with **Open at Login** in its menu). macOS may show a "Background item added" notice. That's the start-at-login entry.

## Use

- **Move it:** drag the dashboard anywhere. It remembers where you put it.
- **Menu bar gauge icon:** show or hide the dashboard, keep it above other windows (it sits on the desktop behind your windows by default), blend it with the desktop (a see-through tinted look with no frosted panel), move it back to the top right, open Activity Monitor, turn Open at Login on or off, or quit.
- Quitting from the menu keeps it closed until you next log in.

## Remove

```bash
./uninstall.sh
```

## Notes

- Built for Apple Silicon Macs on macOS 14 or later.
- Temperatures come from the Mac's own sensors (no admin password needed). Sensor names differ between M-series chips, so a reading shows "—" if a sensor isn't present.
- Why it's a desktop app and not a Notification Centre widget: Apple's widgets refresh every few minutes at most and can't read hardware sensors, so they can't show live stats.

## Development

There's no Xcode project and no dependencies. Everything is in `Sources/`:

- `App.swift` – app entry point, the draggable desktop panel and the menu bar item
- `Monitor.swift` – samples every stat once a second on a background queue
- `Sensors.c` / `Sensors.h` – temperature and fan readings from the IOHID sensor hub and the SMC
- `Dashboard.swift` – the SwiftUI dashboard

Run `./install.sh` after a change to rebuild and restart it. Build output goes to `build.log`. SMC sensor key names vary between chips; CPU temperatures use the `Tp*`/`Te*` keys and GPU uses `Tg*`.

Issues and pull requests are welcome.

## Licence

MIT – see [LICENSE](LICENSE).

© 2026 AI Minds Lab
