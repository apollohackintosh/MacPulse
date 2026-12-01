// MacPulse – the dashboard shown on the desktop.

import AppKit
import SwiftUI

// MARK: - Formatting

enum Fmt {
    /// Shows "0 KB" rather than "Zero KB", and never drops to plain bytes.
    private static func formatter(_ style: ByteCountFormatter.CountStyle) -> ByteCountFormatter {
        let f = ByteCountFormatter()
        f.countStyle = style
        f.allowsNonnumericFormatting = false
        f.allowedUnits = [.useKB, .useMB, .useGB, .useTB, .usePB]
        return f
    }
    private static let fileFormatter = formatter(.file)
    private static let memoryFormatter = formatter(.memory)

    static func bytes(_ value: UInt64, memory: Bool = false) -> String {
        (memory ? memoryFormatter : fileFormatter).string(fromByteCount: Int64(clamping: value))
    }

    static func bytes(_ value: Int64) -> String {
        fileFormatter.string(fromByteCount: value)
    }

    static func rate(_ value: Double) -> String {
        bytes(UInt64(max(value, 0))) + "/s"
    }

    static func temp(_ value: Double?) -> String {
        guard let value else { return "—" }
        return "\(Int(value.rounded()))°"
    }

    static func percent(_ value: Double) -> String {
        "\(Int(value.rounded()))%"
    }

    static func uptime(_ seconds: TimeInterval) -> String {
        let minutes = Int(seconds) / 60
        let days = minutes / 1440
        let hours = (minutes % 1440) / 60
        let mins = minutes % 60
        if days > 0 { return "\(days)d \(hours)h" }
        if hours > 0 { return "\(hours)h \(mins)m" }
        return "\(mins)m"
    }

    static func rpm(_ value: Double) -> String {
        let formatter = NumberFormatter()
        formatter.numberStyle = .decimal
        formatter.maximumFractionDigits = 0
        return (formatter.string(from: NSNumber(value: value)) ?? "\(Int(value))") + " rpm"
    }
}

func tempColor(_ value: Double?) -> Color {
    guard let value else { return .secondary }
    if value < 60 { return .green }
    if value < 80 { return .orange }
    return .red
}

func loadColor(_ percent: Double) -> Color {
    if percent < 60 { return .accentColor }
    if percent < 85 { return .orange }
    return .red
}

// MARK: - Root view

/// UserDefaults key for the see-through "blend with desktop" look.
let blendKey = "blendWithDesktop"

struct DashboardView: View {
    @ObservedObject var monitor: Monitor
    @AppStorage(blendKey) private var blend = false

    var body: some View {
        let s = monitor.snapshot
        VStack(alignment: .leading, spacing: 10) {
            HeaderView(s: s)
            GaugesRow(s: s)
            HStack(alignment: .top, spacing: 10) {
                VStack(spacing: 10) {
                    TemperatureCard(s: s)
                    CPUCard(s: s)
                    MemoryCard(s: s)
                }
                .frame(width: 300)
                VStack(spacing: 10) {
                    GPUCard(s: s)
                    StorageCard(s: s)
                    NetworkCard(s: s)
                    if let battery = s.battery {
                        BatteryCard(battery: battery, temperature: s.batteryTemp)
                    }
                }
                .frame(width: 300)
            }
        }
        // In blend mode a soft shadow keeps the text readable on light wallpapers.
        .shadow(color: .black.opacity(blend ? 0.7 : 0), radius: blend ? 2 : 0, x: 0, y: blend ? 1 : 0)
        .padding(14)
        .background(
            ZStack {
                VisualEffectBackground().opacity(blend ? 0 : 1)
                // Blend mode: a smoky tint, no blur, so the wallpaper still shows through.
                Color.black.opacity(blend ? 0.32 : 0)
            }
            .clipShape(RoundedRectangle(cornerRadius: 20, style: .continuous))
        )
        .overlay(
            RoundedRectangle(cornerRadius: 20, style: .continuous)
                .strokeBorder(Color.white.opacity(blend ? 0 : 0.10), lineWidth: 1)
        )
        .environment(\.colorScheme, .dark)
        .fixedSize()
    }
}

struct VisualEffectBackground: NSViewRepresentable {
    func makeNSView(context: Context) -> NSVisualEffectView {
        let view = NSVisualEffectView()
        view.material = .hudWindow
        view.blendingMode = .behindWindow
        view.state = .active
        return view
    }

    func updateNSView(_ nsView: NSVisualEffectView, context: Context) {}
}

// MARK: - Building blocks

struct Card<Content: View>: View {
    let title: String
    let icon: String
    var trailing: String = ""
    let content: Content
    @AppStorage(blendKey) private var blend = false

    init(_ title: String, icon: String, trailing: String = "", @ViewBuilder content: () -> Content) {
        self.title = title
        self.icon = icon
        self.trailing = trailing
        self.content = content()
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 7) {
            HStack {
                Label(title, systemImage: icon)
                    .font(.system(size: 11, weight: .semibold))
                    .foregroundStyle(.secondary)
                Spacer(minLength: 4)
                if !trailing.isEmpty {
                    Text(trailing)
                        .font(.system(size: 10))
                        .foregroundStyle(.tertiary)
                        .lineLimit(1)
                }
            }
            content
        }
        .padding(10)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .fill(blend ? Color.black.opacity(0.22) : Color.white.opacity(0.05))
        )
    }
}

struct KV: View {
    let key: String
    let value: String
    var color: Color = .primary

    var body: some View {
        HStack {
            Text(key).foregroundStyle(.secondary)
            Spacer(minLength: 6)
            Text(value).foregroundStyle(color).monospacedDigit().lineLimit(1)
        }
        .font(.system(size: 11))
    }
}

struct Bar: View {
    let fraction: Double
    let tint: Color

    var body: some View {
        GeometryReader { geo in
            ZStack(alignment: .leading) {
                Capsule().fill(Color.white.opacity(0.08))
                Capsule().fill(tint)
                    .frame(width: geo.size.width * CGFloat(min(max(fraction, 0), 1)))
            }
        }
        .frame(height: 6)
    }
}

struct Sparkline: View {
    let values: [Double]
    var maxValue: Double? = nil
    let tint: Color

    var body: some View {
        GeometryReader { geo in
            let top = max(maxValue ?? (values.max() ?? 1), 0.000_1)
            let points = Sparkline.points(values, top: top, size: geo.size)
            ZStack {
                Path { path in
                    guard let first = points.first, let last = points.last else { return }
                    path.move(to: CGPoint(x: first.x, y: geo.size.height))
                    for p in points { path.addLine(to: p) }
                    path.addLine(to: CGPoint(x: last.x, y: geo.size.height))
                    path.closeSubpath()
                }
                .fill(tint.opacity(0.18))
                Path { path in
                    guard let first = points.first else { return }
                    path.move(to: first)
                    for p in points.dropFirst() { path.addLine(to: p) }
                }
                .stroke(tint, lineWidth: 1.4)
            }
        }
    }

    static func points(_ values: [Double], top: Double, size: CGSize) -> [CGPoint] {
        guard values.count > 1 else { return [] }
        let step = size.width / CGFloat(values.count - 1)
        return values.enumerated().map { index, value in
            let y = size.height * (1 - CGFloat(min(max(value / top, 0), 1)))
            return CGPoint(x: CGFloat(index) * step, y: y)
        }
    }
}

struct Ring: View {
    let title: String
    let percent: Double
    let detail: String
    let tint: Color

    var body: some View {
        VStack(spacing: 4) {
            ZStack {
                Circle().stroke(Color.white.opacity(0.08), lineWidth: 7)
                Circle()
                    .trim(from: 0, to: CGFloat(min(max(percent, 0), 100) / 100))
                    .stroke(tint, style: StrokeStyle(lineWidth: 7, lineCap: .round))
                    .rotationEffect(.degrees(-90))
                Text(Fmt.percent(percent))
                    .font(.system(size: 14, weight: .semibold, design: .rounded))
                    .monospacedDigit()
            }
            .frame(width: 64, height: 64)
            Text(title).font(.system(size: 11, weight: .semibold))
            Text(detail)
                .font(.system(size: 9))
                .foregroundStyle(.secondary)
                .lineLimit(1)
        }
        .frame(maxWidth: .infinity)
    }
}

struct TempTile: View {
    let label: String
    let value: Double?
    var subtitle: String? = nil

    var body: some View {
        VStack(spacing: 2) {
            Text(Fmt.temp(value))
                .font(.system(size: 17, weight: .semibold, design: .rounded))
                .foregroundStyle(tempColor(value))
                .monospacedDigit()
            Text(label)
                .font(.system(size: 9, weight: .medium))
                .foregroundStyle(.secondary)
            if let subtitle {
                Text(subtitle)
                    .font(.system(size: 8))
                    .foregroundStyle(.tertiary)
                    .lineLimit(1)
            }
        }
        .frame(maxWidth: .infinity)
    }
}

// MARK: - Sections

struct HeaderView: View {
    let s: Snapshot

    var body: some View {
        HStack(alignment: .firstTextBaseline) {
            VStack(alignment: .leading, spacing: 2) {
                Text(s.chip).font(.system(size: 15, weight: .bold))
                Text("\(s.model)  ·  \(s.osVersion)  ·  up \(Fmt.uptime(s.uptime))")
                    .font(.system(size: 10))
                    .foregroundStyle(.secondary)
            }
            Spacer()
            HStack(spacing: 4) {
                Circle().fill(Color.green).frame(width: 6, height: 6)
                Text("LIVE").font(.system(size: 9, weight: .bold)).foregroundStyle(.secondary)
            }
        }
        .padding(.horizontal, 2)
    }
}

struct GaugesRow: View {
    let s: Snapshot

    var body: some View {
        let disk = s.rootVolume
        HStack {
            Ring(title: "CPU", percent: s.cpuTotal,
                 detail: "\(s.cpuCores.count) cores · \(Fmt.temp(s.cpuTemp))",
                 tint: loadColor(s.cpuTotal))
            Ring(title: "GPU", percent: s.gpuUtil,
                 detail: (s.gpuCores > 0 ? "\(s.gpuCores) cores · " : "") + Fmt.temp(s.gpuTemp),
                 tint: loadColor(s.gpuUtil))
            Ring(title: "Memory", percent: s.memFraction * 100,
                 detail: "\(Fmt.bytes(s.memUsed, memory: true)) of \(Fmt.bytes(s.memTotal, memory: true))",
                 tint: s.memPressure >= 4 ? .red : (s.memPressure >= 2 ? .orange : .purple))
            Ring(title: "Disk", percent: (disk?.usedFraction ?? 0) * 100,
                 detail: disk.map { "\(Fmt.bytes($0.free)) free" } ?? "—",
                 tint: (disk?.usedFraction ?? 0) > 0.9 ? .red : .teal)
        }
        .padding(.vertical, 4)
    }
}

struct TemperatureCard: View {
    let s: Snapshot

    var body: some View {
        Card("Temperatures", icon: "thermometer.medium", trailing: "\(s.sensorCount) sensors") {
            HStack(spacing: 0) {
                TempTile(label: "CPU", value: s.cpuTemp,
                         subtitle: s.cpuTempMax.map { "max \(Fmt.temp($0))" })
                TempTile(label: "GPU", value: s.gpuTemp)
                TempTile(label: "SSD", value: s.ssdTemp)
                TempTile(label: "Battery", value: s.batteryTemp)
            }
            if s.fans.isEmpty {
                KV(key: "Fans", value: "None / passive")
            } else {
                ForEach(Array(s.fans.enumerated()), id: \.offset) { index, fan in
                    VStack(spacing: 3) {
                        KV(key: s.fans.count > 1 ? "Fan \(index + 1)" : "Fan",
                           value: fan.rpm < 1 ? "Off" : Fmt.rpm(fan.rpm))
                        if fan.maximum > 0 {
                            Bar(fraction: fan.rpm / fan.maximum, tint: .cyan)
                        }
                    }
                }
            }
            if let hottest = s.hottest {
                KV(key: "Hottest sensor", value: "\(hottest.name)  \(Fmt.temp(hottest.value))",
                   color: tempColor(hottest.value))
            }
        }
    }
}

struct CPUCard: View {
    let s: Snapshot

    var body: some View {
        let split = s.performanceCores > 0 ? "\(s.performanceCores)P + \(s.efficiencyCores)E" : "\(s.cpuCores.count) cores"
        Card("CPU", icon: "cpu", trailing: split) {
            HStack(alignment: .bottom, spacing: 2) {
                ForEach(Array(s.cpuCores.enumerated()), id: \.offset) { _, value in
                    VStack(spacing: 0) {
                        Spacer(minLength: 0)
                        RoundedRectangle(cornerRadius: 1.5)
                            .fill(loadColor(value))
                            .frame(height: max(2, 30 * CGFloat(value) / 100))
                    }
                    .frame(maxWidth: .infinity)
                }
            }
            .frame(height: 30)
            Sparkline(values: s.cpuHistory, maxValue: 100, tint: .accentColor)
                .frame(height: 28)
            KV(key: "Usage", value: Fmt.percent(s.cpuTotal), color: loadColor(s.cpuTotal))
            KV(key: "Load average",
               value: s.load.map { String(format: "%.2f", $0) }.joined(separator: "  "))
        }
    }
}

struct MemoryCard: View {
    let s: Snapshot

    private var pressure: (String, Color) {
        if s.memPressure >= 4 { return ("Critical", Color.red) }
        if s.memPressure >= 2 { return ("Warning", Color.orange) }
        return ("Normal", Color.green)
    }

    var body: some View {
        Card("Memory", icon: "memorychip", trailing: Fmt.bytes(s.memTotal, memory: true)) {
            Bar(fraction: s.memFraction, tint: pressure.1)
            Sparkline(values: s.memHistory, maxValue: 100, tint: .purple)
                .frame(height: 22)
            KV(key: "Used", value: Fmt.bytes(s.memUsed, memory: true))
            KV(key: "Wired", value: Fmt.bytes(s.memWired, memory: true))
            KV(key: "Compressed", value: Fmt.bytes(s.memCompressed, memory: true))
            KV(key: "Swap", value: "\(Fmt.bytes(s.swapUsed, memory: true)) of \(Fmt.bytes(s.swapTotal, memory: true))")
            KV(key: "Pressure", value: pressure.0, color: pressure.1)
        }
    }
}

struct GPUCard: View {
    let s: Snapshot

    var body: some View {
        Card("GPU", icon: "cube.transparent", trailing: s.gpuName) {
            Sparkline(values: s.gpuHistory, maxValue: 100, tint: .pink)
                .frame(height: 28)
            KV(key: "Usage", value: Fmt.percent(s.gpuUtil), color: loadColor(s.gpuUtil))
            KV(key: "Memory in use", value: Fmt.bytes(s.gpuMemory, memory: true))
            KV(key: "Temperature", value: Fmt.temp(s.gpuTemp), color: tempColor(s.gpuTemp))
        }
    }
}

struct StorageCard: View {
    let s: Snapshot

    var body: some View {
        Card("Storage", icon: "internaldrive", trailing: s.ssd.model ?? "") {
            ForEach(s.volumes.prefix(4)) { volume in
                VStack(alignment: .leading, spacing: 3) {
                    HStack {
                        Text(volume.name).font(.system(size: 11, weight: .medium)).lineLimit(1)
                        Spacer()
                        Text("\(Fmt.bytes(volume.free)) free of \(Fmt.bytes(volume.total))")
                            .font(.system(size: 10))
                            .foregroundStyle(.secondary)
                            .monospacedDigit()
                    }
                    Bar(fraction: volume.usedFraction, tint: volume.usedFraction > 0.9 ? .red : .teal)
                }
            }
            ZStack {
                Sparkline(values: s.readHistory,
                          maxValue: max(s.readHistory.max() ?? 0, s.writeHistory.max() ?? 0, 1),
                          tint: .teal)
                Sparkline(values: s.writeHistory,
                          maxValue: max(s.readHistory.max() ?? 0, s.writeHistory.max() ?? 0, 1),
                          tint: .orange)
            }
            .frame(height: 24)
            HStack {
                KV(key: "Read", value: Fmt.rate(s.diskRead), color: .teal)
                KV(key: "Write", value: Fmt.rate(s.diskWrite), color: .orange)
            }
            SSDHealthView(health: s.ssd, temperature: s.ssdTemp)
        }
    }
}

struct SSDHealthView: View {
    let health: SSDHealth
    let temperature: Double?

    var body: some View {
        VStack(spacing: 3) {
            if let used = health.percentUsed {
                KV(key: "SSD health",
                   value: "\(max(100 - used, 0))% left" + (health.passed == false ? " · FAILING" : ""),
                   color: health.passed == false ? .red : (used > 80 ? .orange : .green))
            }
            if let tb = health.tbWritten {
                KV(key: "Written / read",
                   value: String(format: "%.1f TB / %.1f TB", tb, health.tbRead ?? 0))
            }
            if let hours = health.powerOnHours {
                KV(key: "Power-on hours", value: "\(hours) h")
            }
            if let spare = health.availableSpare {
                KV(key: "Spare blocks", value: "\(spare)%")
            }
            KV(key: "SSD temperature", value: Fmt.temp(temperature), color: tempColor(temperature))
            if let note = health.note, health.percentUsed == nil {
                Text(note)
                    .font(.system(size: 9))
                    .foregroundStyle(.tertiary)
                    .frame(maxWidth: .infinity, alignment: .leading)
            }
        }
    }
}

struct NetworkCard: View {
    let s: Snapshot

    var body: some View {
        let top = max(s.downHistory.max() ?? 0, s.upHistory.max() ?? 0, 1024)
        Card("Network", icon: "network", trailing: "\(s.netInterfaceName) · \(s.netAddress)") {
            HStack {
                VStack(alignment: .leading, spacing: 1) {
                    Text("↓ " + Fmt.rate(s.netDown))
                        .font(.system(size: 14, weight: .semibold, design: .rounded))
                        .foregroundStyle(.cyan)
                        .monospacedDigit()
                    Text("Download").font(.system(size: 9)).foregroundStyle(.secondary)
                }
                Spacer()
                VStack(alignment: .trailing, spacing: 1) {
                    Text("↑ " + Fmt.rate(s.netUp))
                        .font(.system(size: 14, weight: .semibold, design: .rounded))
                        .foregroundStyle(.pink)
                        .monospacedDigit()
                    Text("Upload").font(.system(size: 9)).foregroundStyle(.secondary)
                }
            }
            ZStack {
                Sparkline(values: s.downHistory, maxValue: top, tint: .cyan)
                Sparkline(values: s.upHistory, maxValue: top, tint: .pink)
            }
            .frame(height: 28)
            KV(key: "Since start", value: "↓ \(Fmt.bytes(s.netTotalDown))   ↑ \(Fmt.bytes(s.netTotalUp))")
        }
    }
}

struct BatteryCard: View {
    let battery: Battery
    let temperature: Double?

    var body: some View {
        let status = battery.isCharging ? "Charging" : (battery.isPluggedIn ? "Plugged in" : "On battery")
        Card("Battery", icon: battery.isCharging ? "battery.100.bolt" : "battery.75", trailing: status) {
            Bar(fraction: Double(battery.percent) / 100,
                tint: battery.percent <= 20 ? .red : .green)
            KV(key: "Charge", value: "\(battery.percent)%")
            if let minutes = battery.minutesRemaining {
                KV(key: battery.isCharging ? "Until full" : "Remaining",
                   value: "\(minutes / 60)h \(minutes % 60)m")
            }
            if let health = battery.health {
                KV(key: "Health", value: Fmt.percent(health), color: health < 80 ? .orange : .green)
            }
            if let cycles = battery.cycleCount {
                KV(key: "Cycles", value: "\(cycles)")
            }
            KV(key: "Temperature", value: Fmt.temp(temperature), color: tempColor(temperature))
        }
    }
}
