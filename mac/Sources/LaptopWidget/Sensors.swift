// Sensor access on macOS. Everything here is read-only and needs no admin rights.
//  - Battery: IOKit "AppleSmartBattery" (temperature, voltage, current, charge, cycle count)
//  - CPU, Apple Silicon: thermal sensors through the IOKit HID event system (undocumented Apple API, loaded with dlsym)
//  - CPU, Intel: System Management Controller keys (TC0P / TC0D / TC1C...)
//  - Memory, top apps, storage: Mach / libproc / Foundation
import Foundation
import IOKit
import Darwin

// MARK: - Battery

struct BatteryReading {
    var temperature: Double?   // C
    var voltage: Double        // V
    var amps: Double           // A, + charging / - discharging
    var charging: Bool
    var onAC: Bool
    var fullyCharged: Bool
    var percent: Double?
    var cycleCount: Int?
    var designCapacity: Int?   // mAh, the manufacturer's rating
    var maxCapacity: Int?      // mAh, what the battery can hold now
}

enum BatterySensor {
    static func read() -> BatteryReading? {
        let service = IOServiceGetMatchingService(kIOMainPortDefault, IOServiceMatching("AppleSmartBattery"))
        guard service != 0 else { return nil }
        defer { IOObjectRelease(service) }
        var props: Unmanaged<CFMutableDictionary>?
        guard IORegistryEntryCreateCFProperties(service, &props, kCFAllocatorDefault, 0) == KERN_SUCCESS,
              let dict = props?.takeRetainedValue() as? [String: Any] else { return nil }

        func num(_ k: String) -> NSNumber? { dict[k] as? NSNumber }
        let voltage = (num("Voltage")?.doubleValue ?? 0) / 1000.0                       // mV -> V
        // Amperage is signed mA; some versions store it as an unsigned 64-bit value
        let ampsRaw = num("InstantAmperage")?.int64Value ?? num("Amperage")?.int64Value ?? 0
        var temp: Double? = nil
        if let t = num("Temperature")?.doubleValue, t > 0 {
            let c = t / 100.0                                                              // centi-degrees C
            if c > 0 && c < 80 { temp = c }
        }
        var percent: Double? = nil
        if let cur = num("CurrentCapacity")?.doubleValue, let max = num("MaxCapacity")?.doubleValue, max > 0 {
            percent = min(100, 100 * cur / max)   // Apple Silicon: already %, Intel: mAh / mAh
        }
        // current maximum: Apple Silicon reports it as AppleRawMaxCapacity (MaxCapacity is then a %), Intel as MaxCapacity in mAh
        let rawMax = num("AppleRawMaxCapacity")?.intValue ?? num("MaxCapacity").flatMap { $0.intValue > 100 ? $0.intValue : nil }
        let design = num("DesignCapacity")?.intValue
        return BatteryReading(
            temperature: temp, voltage: voltage, amps: Double(Int32(truncatingIfNeeded: ampsRaw)) / 1000.0,
            charging: (dict["IsCharging"] as? Bool) ?? false,
            onAC: (dict["ExternalConnected"] as? Bool) ?? false,
            fullyCharged: (dict["FullyCharged"] as? Bool) ?? false,
            percent: percent, cycleCount: num("CycleCount")?.intValue,
            designCapacity: (design ?? 0) > 0 ? design : nil, maxCapacity: (rawMax ?? 0) > 0 ? rawMax : nil)
    }
}

// MARK: - CPU temperature: Apple Silicon (IOHID thermal sensors)

final class HIDThermal {
    private typealias FCreate = @convention(c) (CFAllocator?) -> OpaquePointer?
    private typealias FSetMatching = @convention(c) (OpaquePointer, CFDictionary) -> Int32
    private typealias FCopyServices = @convention(c) (OpaquePointer) -> Unmanaged<CFArray>?
    private typealias FCopyProperty = @convention(c) (OpaquePointer, CFString) -> Unmanaged<CFTypeRef>?
    private typealias FCopyEvent = @convention(c) (OpaquePointer, Int64, Int32, Int64) -> OpaquePointer?
    private typealias FGetFloat = @convention(c) (OpaquePointer, Int32) -> Double

    private var copyServices: FCopyServices?
    private var copyProperty: FCopyProperty?
    private var copyEvent: FCopyEvent?
    private var getFloat: FGetFloat?
    private var client: OpaquePointer?

    private static let typeTemperature: Int64 = 15                 // kIOHIDEventTypeTemperature
    private static let fieldTemperature: Int32 = Int32(15 << 16)   // IOHIDEventFieldBase(kIOHIDEventTypeTemperature)

    init?() {
        guard let h = dlopen("/System/Library/Frameworks/IOKit.framework/IOKit", RTLD_NOW) else { return nil }
        func sym<T>(_ name: String, _ type: T.Type) -> T? {
            guard let p = dlsym(h, name) else { return nil }
            return unsafeBitCast(p, to: type)
        }
        guard let create = sym("IOHIDEventSystemClientCreate", FCreate.self),
              let setMatching = sym("IOHIDEventSystemClientSetMatching", FSetMatching.self) else { return nil }
        copyServices = sym("IOHIDEventSystemClientCopyServices", FCopyServices.self)
        copyProperty = sym("IOHIDServiceClientCopyProperty", FCopyProperty.self)
        copyEvent = sym("IOHIDServiceClientCopyEvent", FCopyEvent.self)
        getFloat = sym("IOHIDEventGetFloatValue", FGetFloat.self)
        guard copyServices != nil, copyProperty != nil, copyEvent != nil, getFloat != nil,
              let c = create(kCFAllocatorDefault) else { return nil }
        // thermal sensors: PrimaryUsagePage 0xff00 (Apple vendor), PrimaryUsage 5 (temperature)
        let matching = ["PrimaryUsagePage": 0xff00, "PrimaryUsage": 5] as CFDictionary
        _ = setMatching(c, matching)
        client = c
    }

    /// all temperature sensors as (name, C)
    func readAll() -> [(String, Double)] {
        guard let c = client, let services = copyServices?(c)?.takeRetainedValue() else { return [] }
        var out: [(String, Double)] = []
        for i in 0..<CFArrayGetCount(services) {
            guard let raw = CFArrayGetValueAtIndex(services, i) else { continue }
            let svc = OpaquePointer(raw)
            guard let nameRef = copyProperty?(svc, "Product" as CFString)?.takeRetainedValue(),
                  let name = nameRef as? String else { continue }
            guard let ev = copyEvent?(svc, HIDThermal.typeTemperature, 0, 0) else { continue }
            let v = getFloat?(ev, HIDThermal.fieldTemperature) ?? 0
            Unmanaged<AnyObject>.fromOpaque(UnsafeRawPointer(ev)).release()
            if v > 0 && v < 130 { out.append((name, v)) }
        }
        return out
    }

    /// SSD sensors: Apple Silicon names its flash controller sensors "NAND CH0 temp" etc.
    static func diskSensors(_ all: [(String, Double)]) -> [(String, Double)] {
        all.filter { $0.0.uppercased().contains("NAND") }.sorted { $0.0.localizedStandardCompare($1.0) == .orderedAscending }
    }

    /// CPU sensors only: die sensors ("PMU tdie1"...), or the CPU cluster sensors on chips that name them that way
    func cpuSensors() -> [(String, Double)] { HIDThermal.cpuSensors(readAll()) }

    static func cpuSensors(_ all: [(String, Double)]) -> [(String, Double)] {
        let die = all.filter { $0.0.contains("tdie") }
        if !die.isEmpty { return die.sorted { $0.0.localizedStandardCompare($1.0) == .orderedAscending } }
        let clusters = all.filter { $0.0.hasPrefix("pACC") || $0.0.hasPrefix("eACC") || $0.0.hasPrefix("PMU TP") }
        return clusters.sorted { $0.0.localizedStandardCompare($1.0) == .orderedAscending }
    }
}

// MARK: - CPU temperature: Intel Macs (SMC)

final class SMC {
    private var conn: io_connect_t = 0

    init?() {
        let service = IOServiceGetMatchingService(kIOMainPortDefault, IOServiceMatching("AppleSMC"))
        guard service != 0 else { return nil }
        defer { IOObjectRelease(service) }
        guard IOServiceOpen(service, mach_task_self_, 0, &conn) == KERN_SUCCESS else { return nil }
    }
    deinit { if conn != 0 { IOServiceClose(conn) } }

    // SMCKeyData_t is 80 bytes: key@0, vers@4, pLimitData@12, keyInfo{dataSize@28, dataType@32, attr@36},
    // result@40, status@41, data8@42, data32@44, bytes[32]@48
    private func call(_ input: [UInt8]) -> [UInt8]? {
        var inBuf = input
        var outBuf = [UInt8](repeating: 0, count: 80)
        var outSize = 80
        let kr = inBuf.withUnsafeMutableBytes { inPtr in
            outBuf.withUnsafeMutableBytes { outPtr in
                IOConnectCallStructMethod(conn, 2, inPtr.baseAddress, 80, outPtr.baseAddress, &outSize)
            }
        }
        return kr == KERN_SUCCESS && outBuf[40] == 0 ? outBuf : nil
    }

    private static func fourCC(_ s: String) -> UInt32 {
        s.utf8.reduce(0) { ($0 << 8) | UInt32($1) }
    }

    /// read a temperature key ("sp78" = signed 8.8 fixed point, or "flt " = float)
    func temperature(_ key: String) -> Double? {
        var req = [UInt8](repeating: 0, count: 80)
        withUnsafeBytes(of: SMC.fourCC(key)) { for i in 0..<4 { req[i] = $0[i] } }   // native (little-endian) UInt32
        req[42] = 9                                                                    // kSMCGetKeyInfo
        guard let info = call(req) else { return nil }
        let size = UInt32(info[28]) | UInt32(info[29]) << 8 | UInt32(info[30]) << 16 | UInt32(info[31]) << 24
        let type = UInt32(info[32]) | UInt32(info[33]) << 8 | UInt32(info[34]) << 16 | UInt32(info[35]) << 24
        guard size > 0 && size <= 32 else { return nil }
        for i in 28..<36 { req[i] = info[i] }
        req[42] = 5                                                                    // kSMCReadKey
        guard let data = call(req) else { return nil }
        let bytes = Array(data[48..<(48 + Int(size))])
        var v: Double
        if type == SMC.fourCC("sp78"), bytes.count >= 2 {
            v = Double(Int16(bitPattern: UInt16(bytes[0]) << 8 | UInt16(bytes[1]))) / 256.0
        } else if type == SMC.fourCC("flt "), bytes.count >= 4 {
            v = Double(Float(bitPattern: UInt32(bytes[0]) | UInt32(bytes[1]) << 8 | UInt32(bytes[2]) << 16 | UInt32(bytes[3]) << 24))
        } else { return nil }
        return v > 0 && v < 130 ? v : nil
    }

    /// per-core keys TC1C..TC16C if present, otherwise die / proximity keys
    func cpuSensors() -> [(String, Double)] {
        var cores: [(String, Double)] = []
        for i in 1...16 { if let t = temperature("TC\(i)C") { cores.append(("Core \(i)", t)) } }
        if !cores.isEmpty { return cores }
        for k in ["TC0D", "TC0E", "TC0F", "TC0P"] { if let t = temperature(k) { return [("CPU (\(k))", t)] } }
        return []
    }

    /// SSD sensor keys used by Intel Macs (TH0a / TH0b on recent ones, TH0P / TH0x on older ones)
    private var diskKeys: [String]?
    func diskSensors() -> [(String, Double)] {
        if diskKeys == nil { diskKeys = ["TH0a", "TH0b", "TH0A", "TH0B", "TH0P", "TH0x", "TH1a"].filter { temperature($0) != nil } }
        return diskKeys!.compactMap { k in temperature(k).map { ("SSD (\(k))", $0) } }
    }
}

// MARK: - Disk read / write speed (IOKit block storage statistics; no admin needed)

final class DiskIO {
    private var prev: (read: UInt64, write: UInt64, at: Date)?

    /// total bytes read / written so far by all block storage drivers (the internal SSD and any attached disks)
    private static func totals() -> (UInt64, UInt64)? {
        var iter: io_iterator_t = 0
        guard IOServiceGetMatchingServices(kIOMainPortDefault, IOServiceMatching("IOBlockStorageDriver"), &iter) == KERN_SUCCESS else { return nil }
        defer { IOObjectRelease(iter) }
        var r: UInt64 = 0, w: UInt64 = 0, found = false
        while case let svc = IOIteratorNext(iter), svc != 0 {
            defer { IOObjectRelease(svc) }
            guard let stats = IORegistryEntryCreateCFProperty(svc, "Statistics" as CFString, kCFAllocatorDefault, 0)?.takeRetainedValue() as? [String: Any] else { continue }
            r &+= (stats["Bytes (Read)"] as? NSNumber)?.uint64Value ?? 0
            w &+= (stats["Bytes (Write)"] as? NSNumber)?.uint64Value ?? 0
            found = true
        }
        return found ? (r, w) : nil
    }

    /// MB/s since the previous call (nil on the first call)
    func sample() -> (read: Double, write: Double)? {
        guard let (r, w) = DiskIO.totals() else { return nil }
        let now = Date()
        defer { prev = (r, w, now) }
        guard let p = prev, r >= p.read, w >= p.write else { return nil }
        let dt = max(0.2, now.timeIntervalSince(p.at))
        return (Double(r - p.read) / 1_048_576 / dt, Double(w - p.write) / 1_048_576 / dt)
    }
}

// MARK: - Memory, top apps, storage

enum SystemStats {
    static func memory() -> (total: Double, used: Double) {
        let total = Double(ProcessInfo.processInfo.physicalMemory)
        var stats = vm_statistics64()
        var count = mach_msg_type_number_t(MemoryLayout<vm_statistics64_data_t>.size / MemoryLayout<integer_t>.size)
        let kr = withUnsafeMutablePointer(to: &stats) {
            $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) { host_statistics64(mach_host_self(), HOST_VM_INFO64, $0, &count) }
        }
        guard kr == KERN_SUCCESS else { return (total / 1_073_741_824, 0) }
        let page = Double(vm_kernel_page_size)
        // like Activity Monitor's "Memory Used": app memory + wired + compressed
        let app = Double(stats.internal_page_count) - Double(stats.purgeable_count)
        let used = (app + Double(stats.wire_count) + Double(stats.compressor_page_count)) * page
        return (total / 1_073_741_824, used / 1_073_741_824)
    }

    static func disk() -> (total: Double, used: Double) {
        let url = URL(fileURLWithPath: "/")
        guard let v = try? url.resourceValues(forKeys: [.volumeTotalCapacityKey, .volumeAvailableCapacityForImportantUsageKey]),
              let total = v.volumeTotalCapacity else { return (0, 0) }
        let free = Double(v.volumeAvailableCapacityForImportantUsage ?? 0)
        return (Double(total) / 1_073_741_824, (Double(total) - free) / 1_073_741_824)
    }
}

/// Per-app memory and CPU, plus total CPU load. Keeps the previous readings to turn CPU time into percentages.
/// macOS only lets a normal app read the user's own processes, so system processes are not in the per-app lists
/// (the total CPU load still includes everything).
final class ProcessMonitor {
    private var prevCpu: [pid_t: UInt64] = [:]   // nanoseconds of CPU time
    private var prevTime: Date?
    private var prevTicks: (user: UInt64, sys: UInt64, idle: UInt64, nice: UInt64)?
    private let ns: Double = {   // rusage CPU times are in mach absolute time units (not ns) on Apple Silicon
        var tb = mach_timebase_info_data_t()
        mach_timebase_info(&tb)
        return tb.denom == 0 ? 1 : Double(tb.numer) / Double(tb.denom)
    }()
    private let cores = Double(ProcessInfo.processInfo.activeProcessorCount)

    /// total CPU load % since the last call (from the system's CPU tick counters)
    func cpuLoad() -> Double? {
        var info = host_cpu_load_info()
        var count = mach_msg_type_number_t(MemoryLayout<host_cpu_load_info_data_t>.size / MemoryLayout<integer_t>.size)
        let kr = withUnsafeMutablePointer(to: &info) {
            $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) { host_statistics(mach_host_self(), HOST_CPU_LOAD_INFO, $0, &count) }
        }
        guard kr == KERN_SUCCESS else { return nil }
        let t = (user: UInt64(info.cpu_ticks.0), sys: UInt64(info.cpu_ticks.1), idle: UInt64(info.cpu_ticks.2), nice: UInt64(info.cpu_ticks.3))
        defer { prevTicks = t }
        guard let p = prevTicks else { return nil }
        let busy = Double((t.user &- p.user) &+ (t.sys &- p.sys) &+ (t.nice &- p.nice))
        let total = busy + Double(t.idle &- p.idle)
        return total > 0 ? max(0, min(100, 100 * busy / total)) : nil
    }

    /// one pass over the processes: top 3 by memory footprint and top 5 by CPU %, same-named processes added together
    func sample() -> (mem: [AppMem], cpu: [AppCpu]) {
        let n = proc_listallpids(nil, 0)
        guard n > 0 else { return ([], []) }
        var pids = [pid_t](repeating: 0, count: Int(n) + 32)
        let got = pids.withUnsafeMutableBytes { proc_listallpids($0.baseAddress, Int32($0.count)) }
        let now = Date()
        let elapsed = prevTime.map { now.timeIntervalSince($0) } ?? 0
        var mem: [String: (Int, UInt64)] = [:]
        var cpu: [String: (Int, Double)] = [:]
        var cpuNow: [pid_t: UInt64] = [:]
        for pid in pids.prefix(Int(max(0, got))) where pid > 0 {
            var info = rusage_info_v2()
            let r = withUnsafeMutablePointer(to: &info) { ptr in
                ptr.withMemoryRebound(to: rusage_info_t?.self, capacity: 1) { proc_pid_rusage(pid, RUSAGE_INFO_V2, $0) }
            }
            guard r == 0 else { continue }
            var nameBuf = [CChar](repeating: 0, count: 256)
            proc_name(pid, &nameBuf, UInt32(nameBuf.count))
            let name = String(cString: nameBuf)
            guard !name.isEmpty else { continue }
            let m = mem[name] ?? (0, 0)
            mem[name] = (m.0 + 1, m.1 + info.ri_phys_footprint)

            let t = UInt64(Double(info.ri_user_time &+ info.ri_system_time) * ns)
            cpuNow[pid] = t
            if elapsed > 0, let before = prevCpu[pid], t >= before {
                let pct = Double(t - before) / 1e9 / elapsed / cores * 100
                let c = cpu[name] ?? (0, 0)
                cpu[name] = (c.0 + 1, c.1 + pct)
            }
        }
        prevCpu = cpuNow; prevTime = now
        let topMem = mem.map { AppMem(name: $0.key, count: $0.value.0, bytes: $0.value.1) }
            .sorted { $0.bytes > $1.bytes }.prefix(3).map { $0 }
        guard elapsed > 0 else { return (topMem, []) }
        track(cpu.mapValues { $0.1 }, now: now)
        let topCpu = cpu.filter { $0.value.1 >= 0.1 }
            .map { withFlags(name: $0.key, count: $0.value.0, pct: min(100, $0.value.1), now: now) }
            .sorted { $0.percent > $1.percent }.prefix(5).map { $0 }
        flagged = tracks.filter { isFlagged($0.value, now: now) }
            .map { withFlags(name: $0.key, count: cpu[$0.key]?.0 ?? 1, pct: min(100, cpu[$0.key]?.1 ?? 0), now: now) }
            .sorted { $0.avgPercent > $1.avgPercent }
        return (topMem, topCpu)
    }

    // ---- "consistently high CPU": at least ~one full core for over a minute ----
    private final class Track { var window: [Double] = []; var highSince: Date? }
    private var tracks: [String: Track] = [:]
    private(set) var flagged: [AppCpu] = []
    private var highPct: Double { max(10, 100 / cores * 0.8) }

    private func track(_ cpu: [String: Double], now: Date) {
        for (name, p) in cpu {
            let t = tracks[name] ?? Track(); tracks[name] = t
            t.window.append(p); if t.window.count > 60 { t.window.removeFirst(t.window.count - 60) }   // 60 x 2 s = 2 min
            if p >= highPct { if t.highSince == nil { t.highSince = now } }
            else if p < highPct / 2 { t.highSince = nil }      // a short dip doesn't reset it, a real drop does
        }
        for gone in tracks.keys where cpu[gone] == nil { tracks[gone] = nil }   // app closed
    }

    private func isFlagged(_ t: Track, now: Date) -> Bool {
        guard let since = t.highSince, now.timeIntervalSince(since) >= 60 else { return false }
        let n = min(t.window.count, Int(ceil(now.timeIntervalSince(since) / 2)) + 1)
        let recent = t.window.suffix(n)
        return recent.reduce(0, +) / Double(max(1, recent.count)) >= highPct
    }

    private func withFlags(name: String, count: Int, pct: Double, now: Date) -> AppCpu {
        var a = AppCpu(name: name, count: count, percent: pct)
        if let t = tracks[name] {
            a.avgPercent = t.window.isEmpty ? pct : t.window.reduce(0, +) / Double(t.window.count)
            a.highForSec = t.highSince.map { now.timeIntervalSince($0) } ?? 0
            a.flagged = isFlagged(t, now: now)
        }
        return a
    }
}

