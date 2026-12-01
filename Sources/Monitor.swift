// MacPulse – collects live system statistics once a second.

import Combine
import Darwin
import Foundation
import IOKit
import SystemConfiguration

// MARK: - Model

struct NamedTemp {
    let name: String
    let value: Double
}

struct Volume: Identifiable {
    let id: String
    let name: String
    let total: Int64
    let free: Int64
    let isRoot: Bool
    let isInternal: Bool

    var used: Int64 { max(total - free, 0) }
    var usedFraction: Double { total > 0 ? Double(used) / Double(total) : 0 }
}

struct SSDHealth {
    var model: String?
    var percentUsed: Int?
    var availableSpare: Int?
    var temperature: Int?
    var powerOnHours: Int?
    var tbWritten: Double?
    var tbRead: Double?
    var passed: Bool?
    var note: String?
}

struct Fan {
    let rpm: Double
    let minimum: Double
    let maximum: Double
}

struct Battery {
    var percent: Int
    var isCharging: Bool
    var isPluggedIn: Bool
    var cycleCount: Int?
    var health: Double?
    var minutesRemaining: Int?
}

struct Snapshot {
    // System
    var chip = "Mac"
    var model = ""
    var osVersion = ""
    var uptime: TimeInterval = 0
    var load: [Double] = [0, 0, 0]

    // CPU
    var cpuTotal = 0.0
    var cpuCores: [Double] = []
    var performanceCores = 0
    var efficiencyCores = 0

    // Memory
    var memTotal: UInt64 = 0
    var memUsed: UInt64 = 0
    var memWired: UInt64 = 0
    var memCompressed: UInt64 = 0
    var swapUsed: UInt64 = 0
    var swapTotal: UInt64 = 0
    var memPressure = 1   // 1 normal, 2 warning, 4 critical

    // GPU
    var gpuName = "GPU"
    var gpuCores = 0
    var gpuUtil = 0.0
    var gpuMemory: UInt64 = 0

    // Temperatures and fans
    var cpuTemp: Double?
    var cpuTempMax: Double?
    var gpuTemp: Double?
    var ssdTemp: Double?
    var batteryTemp: Double?
    var hottest: NamedTemp?
    var sensorCount = 0
    var fans: [Fan] = []

    // Storage
    var volumes: [Volume] = []
    var diskRead = 0.0
    var diskWrite = 0.0
    var ssd = SSDHealth(note: "Checking SSD health…")

    // Network
    var netInterface = "—"
    var netInterfaceName = "Network"
    var netAddress = "—"
    var netDown = 0.0
    var netUp = 0.0
    var netTotalDown: UInt64 = 0
    var netTotalUp: UInt64 = 0

    // Battery
    var battery: Battery?

    // History for sparklines (oldest first)
    var cpuHistory: [Double] = []
    var gpuHistory: [Double] = []
    var memHistory: [Double] = []
    var downHistory: [Double] = []
    var upHistory: [Double] = []
    var readHistory: [Double] = []
    var writeHistory: [Double] = []

    var memFraction: Double { memTotal > 0 ? Double(memUsed) / Double(memTotal) : 0 }
    var rootVolume: Volume? { volumes.first(where: { $0.isRoot }) ?? volumes.first }
}

// MARK: - Monitor (main thread, observed by SwiftUI)

final class Monitor: ObservableObject {
    @Published private(set) var snapshot = Snapshot()

    private let queue = DispatchQueue(label: "com.aimindslab.macpulse.sampler", qos: .utility)
    private let sampler: Sampler
    private var timer: Timer?

    init(interval: TimeInterval = 1.0) {
        sampler = Sampler(queue: queue)
        queue.async { [sampler] in sampler.prepare() }
        tick()
        let t = Timer(timeInterval: interval, repeats: true) { [weak self] _ in self?.tick() }
        RunLoop.main.add(t, forMode: .common)
        timer = t
    }

    private func tick() {
        queue.async { [weak self] in
            guard let self else { return }
            let snap = self.sampler.sample()
            DispatchQueue.main.async { self.snapshot = snap }
        }
    }
}

// MARK: - Sampler (runs on its own serial queue)

final class Sampler {
    private let queue: DispatchQueue
    private let host = mach_host_self()
    private let historyLength = 90

    private var snap = Snapshot()
    private var tickCount = 0
    private var lastTime: TimeInterval = 0

    private var previousCPU: [[UInt32]] = []
    private var previousNet: [String: (rx: UInt32, tx: UInt32)] = [:]
    private var previousDisk: (read: UInt64, write: UInt64)?

    private var gpuService: io_service_t = 0
    private var smcReady = false
    private var hidBuffer = [PulseSensor](repeating: PulseSensor(), count: 160)
    private var smcBuffer = [PulseSensor](repeating: PulseSensor(), count: 1024)
    private var fanBuffer = [PulseFan](repeating: PulseFan(), count: 8)

    private var lastSmartRun = Date.distantPast
    private var smartRunning = false
    private let dynamicStore = SCDynamicStoreCreate(nil, "MacPulse" as CFString, nil, nil)

    init(queue: DispatchQueue) {
        self.queue = queue
    }

    // One-off information that doesn't change while running.
    func prepare() {
        snap.chip = sysctlString("machdep.cpu.brand_string") ?? "Mac"
        snap.model = sysctlString("hw.model") ?? ""
        let v = ProcessInfo.processInfo.operatingSystemVersion
        snap.osVersion = "macOS \(v.majorVersion).\(v.minorVersion)" + (v.patchVersion > 0 ? ".\(v.patchVersion)" : "")
        snap.performanceCores = sysctlInt("hw.perflevel0.logicalcpu") ?? 0
        snap.efficiencyCores = sysctlInt("hw.perflevel1.logicalcpu") ?? 0
        snap.memTotal = ProcessInfo.processInfo.physicalMemory

        // The GPU's IORegistry entry: keep it for per-second statistics.
        var iterator: io_iterator_t = 0
        if IOServiceGetMatchingServices(kIOMainPortDefault, IOServiceMatching("IOAccelerator"), &iterator) == KERN_SUCCESS {
            var service = IOIteratorNext(iterator)
            while service != 0 {
                if let model = registryProperty(service, "model") as? String {
                    snap.gpuName = model
                }
                if let cores = registryProperty(service, "gpu-core-count") as? NSNumber {
                    snap.gpuCores = cores.intValue
                }
                if gpuService == 0, registryProperty(service, "PerformanceStatistics") != nil {
                    gpuService = service
                } else {
                    IOObjectRelease(service)
                }
                service = IOIteratorNext(iterator)
            }
            IOObjectRelease(iterator)
        }
        if snap.gpuName == "GPU" { snap.gpuName = snap.chip + " GPU" }

        smcReady = pulse_smc_init() >= 0
        refreshVolumes()
        refreshBattery()
        refreshPrimaryInterface()
    }

    func sample() -> Snapshot {
        let now = ProcessInfo.processInfo.systemUptime
        let dt = lastTime > 0 ? max(now - lastTime, 0.001) : 1
        lastTime = now
        tickCount += 1

        snap.uptime = now
        var load = [Double](repeating: 0, count: 3)
        if getloadavg(&load, 3) == 3 { snap.load = load }

        sampleCPU()
        sampleMemory()
        sampleGPU()
        sampleTemperatures()
        sampleNetwork(interval: dt)
        sampleDisk(interval: dt)

        if tickCount % 5 == 0 { refreshPrimaryInterface() }
        if tickCount % 15 == 0 { refreshVolumes(); refreshBattery() }
        runSmartIfDue()

        append(&snap.cpuHistory, snap.cpuTotal)
        append(&snap.gpuHistory, snap.gpuUtil)
        append(&snap.memHistory, snap.memFraction * 100)
        append(&snap.downHistory, snap.netDown)
        append(&snap.upHistory, snap.netUp)
        append(&snap.readHistory, snap.diskRead)
        append(&snap.writeHistory, snap.diskWrite)
        return snap
    }

    private func append(_ history: inout [Double], _ value: Double) {
        history.append(value)
        if history.count > historyLength { history.removeFirst(history.count - historyLength) }
    }

    // MARK: CPU

    private func sampleCPU() {
        var cpuCount: natural_t = 0
        var infoPointer: processor_info_array_t?
        var infoCount: mach_msg_type_number_t = 0
        guard host_processor_info(host, PROCESSOR_CPU_LOAD_INFO, &cpuCount, &infoPointer, &infoCount) == KERN_SUCCESS,
              let info = infoPointer else { return }
        defer {
            vm_deallocate(mach_task_self_, vm_address_t(bitPattern: info),
                          vm_size_t(Int(infoCount) * MemoryLayout<integer_t>.stride))
        }

        var current: [[UInt32]] = []
        var cores: [Double] = []
        var busyTotal: UInt64 = 0
        var allTotal: UInt64 = 0

        for i in 0..<Int(cpuCount) {
            let base = Int(CPU_STATE_MAX) * i
            let user = UInt32(bitPattern: info[base + Int(CPU_STATE_USER)])
            let system = UInt32(bitPattern: info[base + Int(CPU_STATE_SYSTEM)])
            let idle = UInt32(bitPattern: info[base + Int(CPU_STATE_IDLE)])
            let nice = UInt32(bitPattern: info[base + Int(CPU_STATE_NICE)])
            current.append([user, system, idle, nice])

            if i < previousCPU.count {
                let p = previousCPU[i]
                let busy = UInt64(user &- p[0]) + UInt64(system &- p[1]) + UInt64(nice &- p[3])
                let all = busy + UInt64(idle &- p[2])
                cores.append(all > 0 ? Double(busy) / Double(all) * 100 : 0)
                busyTotal += busy
                allTotal += all
            }
        }
        previousCPU = current
        if !cores.isEmpty {
            snap.cpuCores = cores
            snap.cpuTotal = allTotal > 0 ? Double(busyTotal) / Double(allTotal) * 100 : 0
        }
    }

    // MARK: Memory

    private func sampleMemory() {
        var stats = vm_statistics64()
        var count = mach_msg_type_number_t(MemoryLayout<vm_statistics64_data_t>.size / MemoryLayout<integer_t>.size)
        let capacity = Int(count)
        let result = withUnsafeMutablePointer(to: &stats) { pointer in
            pointer.withMemoryRebound(to: integer_t.self, capacity: capacity) {
                host_statistics64(host, HOST_VM_INFO64, $0, &count)
            }
        }
        if result == KERN_SUCCESS {
            var pageSize: vm_size_t = 0
            host_page_size(host, &pageSize)
            let page = UInt64(pageSize)
            let app = UInt64(stats.internal_page_count) &- UInt64(stats.purgeable_count)
            let wired = UInt64(stats.wire_count)
            let compressed = UInt64(stats.compressor_page_count)
            snap.memUsed = (app + wired + compressed) * page
            snap.memWired = wired * page
            snap.memCompressed = compressed * page
        }

        var swap = xsw_usage()
        var size = MemoryLayout<xsw_usage>.size
        if sysctlbyname("vm.swapusage", &swap, &size, nil, 0) == 0 {
            snap.swapUsed = swap.xsu_used
            snap.swapTotal = swap.xsu_total
        }
        snap.memPressure = sysctlInt("kern.memorystatus_vm_pressure_level") ?? 1
    }

    // MARK: GPU

    private func sampleGPU() {
        guard gpuService != 0,
              let stats = registryProperty(gpuService, "PerformanceStatistics") as? [String: Any] else { return }
        if let util = stats["Device Utilization %"] as? NSNumber {
            snap.gpuUtil = util.doubleValue
        }
        if let mem = stats["In use system memory"] as? NSNumber {
            snap.gpuMemory = mem.uint64Value
        }
    }

    // MARK: Temperatures and fans

    private func sampleTemperatures() {
        let hidCount = Int(pulse_hid_temps(&hidBuffer, Int32(hidBuffer.count)))
        let hid = (0..<hidCount).map { NamedTemp(name: sensorName(hidBuffer[$0]), value: hidBuffer[$0].value) }

        var smc: [NamedTemp] = []
        if smcReady {
            let n = Int(pulse_smc_read_temps(&smcBuffer, Int32(smcBuffer.count)))
            smc = (0..<n).map { NamedTemp(name: sensorName(smcBuffer[$0]), value: smcBuffer[$0].value) }
        }

        func average(_ values: [Double]) -> Double? {
            values.isEmpty ? nil : values.reduce(0, +) / Double(values.count)
        }

        // CPU: SMC P-core (Tp..) and E-core (Te..) keys, else the HID die sensors.
        let smcCPU = smc.filter { $0.name.hasPrefix("Tp") || $0.name.hasPrefix("Te") }.map { $0.value }
        let hidCPU = hid.filter { $0.name.lowercased().contains("tdie") }.map { $0.value }
        let cpu = smcCPU.isEmpty ? hidCPU : smcCPU
        snap.cpuTemp = average(cpu)
        snap.cpuTempMax = cpu.max()

        // GPU: SMC Tg.. keys, else HID sensors named GPU.
        let smcGPU = smc.filter { $0.name.hasPrefix("Tg") }.map { $0.value }
        let hidGPU = hid.filter { $0.name.lowercased().contains("gpu") }.map { $0.value }
        snap.gpuTemp = average(smcGPU.isEmpty ? hidGPU : smcGPU)

        // SSD: the NAND controller sensor, else the SMART temperature.
        if let nand = hid.first(where: { $0.name.uppercased().contains("NAND") }) {
            snap.ssdTemp = nand.value
        } else if let t = snap.ssd.temperature {
            snap.ssdTemp = Double(t)
        }

        // Battery
        if let gauge = hid.first(where: { $0.name.lowercased().contains("battery") }) {
            snap.batteryTemp = gauge.value
        } else if let tb = smc.first(where: { $0.name.hasPrefix("TB") }) {
            snap.batteryTemp = tb.value
        }

        let all = hid + smc
        snap.sensorCount = all.count
        snap.hottest = all.max(by: { $0.value < $1.value })

        if smcReady {
            let n = Int(pulse_smc_read_fans(&fanBuffer, Int32(fanBuffer.count)))
            snap.fans = (0..<n).map { Fan(rpm: fanBuffer[$0].actual, minimum: fanBuffer[$0].minimum, maximum: fanBuffer[$0].maximum) }
        }
    }

    private func sensorName(_ sensor: PulseSensor) -> String {
        withUnsafeBytes(of: sensor.name) { raw in
            String(decoding: raw.prefix(while: { $0 != 0 }), as: UTF8.self)
        }
    }

    // MARK: Network

    private func refreshPrimaryInterface() {
        guard let store = dynamicStore,
              let global = SCDynamicStoreCopyValue(store, "State:/Network/Global/IPv4" as CFString) as? [String: Any],
              let bsdName = global["PrimaryInterface"] as? String else {
            snap.netInterface = "—"
            snap.netInterfaceName = "Offline"
            snap.netAddress = "—"
            return
        }
        snap.netInterface = bsdName
        snap.netInterfaceName = bsdName
        if let interfaces = SCNetworkInterfaceCopyAll() as? [SCNetworkInterface] {
            for interface in interfaces {
                if let name = SCNetworkInterfaceGetBSDName(interface) as String?, name == bsdName,
                   let display = SCNetworkInterfaceGetLocalizedDisplayName(interface) as String? {
                    snap.netInterfaceName = display
                }
            }
        }
    }

    private func sampleNetwork(interval: Double) {
        var addresses: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&addresses) == 0, let first = addresses else { return }
        defer { freeifaddrs(addresses) }

        var down: UInt64 = 0
        var up: UInt64 = 0
        var address: String?
        var cursor: UnsafeMutablePointer<ifaddrs>? = first

        while let entry = cursor {
            cursor = entry.pointee.ifa_next
            guard let sockaddrPointer = entry.pointee.ifa_addr else { continue }
            let name = String(cString: entry.pointee.ifa_name)
            let family = sockaddrPointer.pointee.sa_family

            if family == UInt8(AF_LINK), name.hasPrefix("en"), let raw = entry.pointee.ifa_data {
                let data = raw.assumingMemoryBound(to: if_data.self).pointee
                let rx = data.ifi_ibytes
                let tx = data.ifi_obytes
                if let previous = previousNet[name] {
                    down += UInt64(rx &- previous.rx)
                    up += UInt64(tx &- previous.tx)
                }
                previousNet[name] = (rx, tx)
            }

            if family == UInt8(AF_INET), name == snap.netInterface {
                var hostBuffer = [CChar](repeating: 0, count: Int(NI_MAXHOST))
                if getnameinfo(sockaddrPointer, socklen_t(sockaddrPointer.pointee.sa_len),
                               &hostBuffer, socklen_t(hostBuffer.count), nil, 0, NI_NUMERICHOST) == 0 {
                    address = String(cString: hostBuffer)
                }
            }
        }

        snap.netDown = Double(down) / interval
        snap.netUp = Double(up) / interval
        snap.netTotalDown &+= down
        snap.netTotalUp &+= up
        if let address { snap.netAddress = address }
    }

    // MARK: Disk

    private func sampleDisk(interval: Double) {
        var iterator: io_iterator_t = 0
        guard IOServiceGetMatchingServices(kIOMainPortDefault, IOServiceMatching("IOBlockStorageDriver"), &iterator) == KERN_SUCCESS else { return }
        var read: UInt64 = 0
        var write: UInt64 = 0
        var service = IOIteratorNext(iterator)
        while service != 0 {
            if let stats = registryProperty(service, "Statistics") as? [String: Any] {
                read &+= (stats["Bytes (Read)"] as? NSNumber)?.uint64Value ?? 0
                write &+= (stats["Bytes (Write)"] as? NSNumber)?.uint64Value ?? 0
            }
            IOObjectRelease(service)
            service = IOIteratorNext(iterator)
        }
        IOObjectRelease(iterator)

        if let previous = previousDisk {
            snap.diskRead = read >= previous.read ? Double(read - previous.read) / interval : 0
            snap.diskWrite = write >= previous.write ? Double(write - previous.write) / interval : 0
        }
        previousDisk = (read, write)
    }

    private func refreshVolumes() {
        let keys: [URLResourceKey] = [
            .volumeNameKey, .volumeTotalCapacityKey, .volumeAvailableCapacityKey,
            .volumeAvailableCapacityForImportantUsageKey, .volumeIsInternalKey, .volumeIsRootFileSystemKey,
        ]
        let urls = FileManager.default.mountedVolumeURLs(includingResourceValuesForKeys: keys, options: [.skipHiddenVolumes]) ?? []
        let volumes: [Volume] = urls.compactMap { url in
            if url.path.contains("CoreSimulator") || url.path.hasPrefix("/Library/Developer") { return nil }
            guard let values = try? url.resourceValues(forKeys: Set(keys)),
                  let total = values.volumeTotalCapacity, total > 0 else { return nil }
            let free = values.volumeAvailableCapacityForImportantUsage ?? Int64(values.volumeAvailableCapacity ?? 0)
            return Volume(id: url.path,
                          name: values.volumeName ?? url.lastPathComponent,
                          total: Int64(total),
                          free: free,
                          isRoot: values.volumeIsRootFileSystem ?? (url.path == "/"),
                          isInternal: values.volumeIsInternal ?? false)
        }
        snap.volumes = volumes.sorted { a, b in
            if a.isRoot != b.isRoot { return a.isRoot }
            return a.name.localizedCaseInsensitiveCompare(b.name) == .orderedAscending
        }
    }

    // MARK: SSD health (SMART, via smartmontools if installed)

    private func runSmartIfDue() {
        guard !smartRunning, Date().timeIntervalSince(lastSmartRun) > 600 else { return }
        lastSmartRun = Date()
        // The DMG build ships smartctl inside the app; a Homebrew copy is used for source builds.
        let bundled = Bundle.main.url(forAuxiliaryExecutable: "smartctl")?.path
        let candidates = [bundled, "/opt/homebrew/bin/smartctl", "/usr/local/bin/smartctl"].compactMap { $0 }
        guard let path = candidates.first(where: { FileManager.default.isExecutableFile(atPath: $0) }) else {
            snap.ssd = SSDHealth(note: "For SSD health, run: brew install smartmontools")
            return
        }
        smartRunning = true
        DispatchQueue.global(qos: .utility).async { [weak self] in
            let process = Process()
            process.executableURL = URL(fileURLWithPath: path)
            process.arguments = ["-a", "-j", "disk0"]
            let output = Pipe()
            process.standardOutput = output
            process.standardError = Pipe()
            var health = SSDHealth(note: "Couldn't read SSD health")
            do {
                try process.run()
                let data = output.fileHandleForReading.readDataToEndOfFile()
                process.waitUntilExit()
                health = Sampler.parseSmart(data)
            } catch {
                health.note = "Couldn't run smartctl"
            }
            guard let self else { return }
            self.queue.async {
                self.snap.ssd = health
                self.smartRunning = false
            }
        }
    }

    static func parseSmart(_ data: Data) -> SSDHealth {
        var health = SSDHealth()
        guard let json = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] else {
            health.note = "Couldn't read SSD health"
            return health
        }
        health.model = json["model_name"] as? String
        health.passed = (json["smart_status"] as? [String: Any])?["passed"] as? Bool
        if let log = json["nvme_smart_health_information_log"] as? [String: Any] {
            health.percentUsed = (log["percentage_used"] as? NSNumber)?.intValue
            health.availableSpare = (log["available_spare"] as? NSNumber)?.intValue
            health.temperature = (log["temperature"] as? NSNumber)?.intValue
            health.powerOnHours = (log["power_on_hours"] as? NSNumber)?.intValue
            if let written = (log["data_units_written"] as? NSNumber)?.doubleValue {
                health.tbWritten = written * 512_000 / 1e12
            }
            if let read = (log["data_units_read"] as? NSNumber)?.doubleValue {
                health.tbRead = read * 512_000 / 1e12
            }
        }
        if health.model == nil && health.percentUsed == nil {
            health.note = "SSD health isn't available for this drive"
        }
        return health
    }

    // MARK: Battery

    private func refreshBattery() {
        let service = IOServiceGetMatchingService(kIOMainPortDefault, IOServiceMatching("AppleSmartBattery"))
        guard service != 0 else { snap.battery = nil; return }
        defer { IOObjectRelease(service) }

        var properties: Unmanaged<CFMutableDictionary>?
        guard IORegistryEntryCreateCFProperties(service, &properties, kCFAllocatorDefault, 0) == KERN_SUCCESS,
              let dict = properties?.takeRetainedValue() as? [String: Any] else { return }

        func int(_ key: String) -> Int? { (dict[key] as? NSNumber)?.intValue }
        func bool(_ key: String) -> Bool { (dict[key] as? NSNumber)?.boolValue ?? false }

        guard let percent = int("CurrentCapacity") else { snap.battery = nil; return }
        var health: Double?
        if let maxCap = int("AppleRawMaxCapacity") ?? int("NominalChargeCapacity"),
           let design = int("DesignCapacity"), design > 0 {
            health = min(Double(maxCap) / Double(design) * 100, 100)
        }
        var remaining: Int?
        if let r = int("TimeRemaining"), r > 0, r < 65535 { remaining = r }
        snap.battery = Battery(percent: percent,
                               isCharging: bool("IsCharging"),
                               isPluggedIn: bool("ExternalConnected"),
                               cycleCount: int("CycleCount"),
                               health: health,
                               minutesRemaining: remaining)
        if snap.batteryTemp == nil, let t = int("Temperature") {
            snap.batteryTemp = Double(t) / 100
        }
    }
}

// MARK: - Helpers

func registryProperty(_ entry: io_registry_entry_t, _ key: String) -> Any? {
    guard let value = IORegistryEntryCreateCFProperty(entry, key as CFString, kCFAllocatorDefault, 0) else { return nil }
    return value.takeRetainedValue()
}

func sysctlString(_ name: String) -> String? {
    var size = 0
    guard sysctlbyname(name, nil, &size, nil, 0) == 0, size > 0 else { return nil }
    var buffer = [CChar](repeating: 0, count: size)
    guard sysctlbyname(name, &buffer, &size, nil, 0) == 0 else { return nil }
    return String(cString: buffer)
}

func sysctlInt(_ name: String) -> Int? {
    var value: Int64 = 0
    var size = MemoryLayout<Int64>.size
    guard sysctlbyname(name, &value, &size, nil, 0) == 0 else { return nil }
    if size == 4 { return Int(Int32(truncatingIfNeeded: value)) }
    return Int(value)
}
