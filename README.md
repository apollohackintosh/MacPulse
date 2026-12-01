# MacPulse

A live system dashboard that sits on your Mac's desktop like a widget and starts automatically at login.

<p align="center">
  <img src="docs/screenshot.png" width="638" alt="MacPulse dashboard showing CPU, GPU, memory and disk gauges, temperatures and fans, storage with SSD health, network and battery">
</p>

**Shows (refreshed every second):**
- **CPU** – total and per-core load (P + E cores), history graph, load average
- **GPU** – load, memory in use, history graph
- **Memory** – used, wired, compressed, swap, memory pressure
- **Temperatures** – CPU (average and max), GPU, SSD, battery, hottest sensor, fan speeds
- **Storage** – every mounted drive (free / total), live read and write speed
- **SSD health** – wear left, TB written / read, power-on hours (needs `brew install smartmontools`)
- **Network** – live download / upload, active connection and IP address, data used since start
- **Battery** – charge, health, cycle count, time remaining

A small readout of CPU load and temperature also appears in the menu bar.

## Install

```bash
git clone https://github.com/apollohackintosh/MacPulse.git
cd MacPulse
./install.sh
```

This builds the app with Xcode's Swift compiler (it needs Xcode or the command line tools; the script calls them through `xcrun`, so another Swift toolchain on your PATH won't get in the way), copies it to `~/Applications/MacPulse.app`, and adds a login item so it opens every time you start the Mac. The build output is saved to `build.log`.

macOS may show a "Background item added" notice. That's the start-at-login entry.

## Use

- **Move it:** drag the dashboard anywhere. It remembers where you put it.
- **Menu bar gauge icon:** show or hide the dashboard, keep it above other windows (it sits on the desktop behind your windows by default), blend it with the desktop (a see-through tinted look with no frosted panel), move it back to the top right, open Activity Monitor, or quit.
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
