// Reads every sensor once per second on a background queue. Every 5 seconds the medians of that step
// become both the shown readings and the newest plot point (60 points = 5 minutes).
import Foundation

final class Sampler: ObservableObject {
    static let stepSec = 5.0
    static let plotPoints = 60

    @Published private(set) var snapshot = Snapshot()

    private let queue = DispatchQueue(label: "sampler", qos: .utility)
    private var timer: DispatchSourceTimer?
    private let demo: Bool

    private var hid: HIDThermal?
    private var smc: SMC?
    private var cpuSource = "detecting..."

    private var bucket: [Double] = []
    private var coreBuckets: [String: [Double]] = [:]
    private var coreOrder: [String] = []
    private var batBucket: [Double] = []
    private var diskBucket: [Double] = []
    private var diskBuckets: [String: [Double]] = [:]
    private var diskOrder: [String] = []
    private var lastDisk: Double?
    private var lastDiskSensors: [CoreTemp] = []
    private var demoDisk = 44.0
    private let diskIO = DiskIO()
    private let wifiReader = WifiReader()
    private var demoNet = 5.0
    private var readBucket: [Double] = [], writeBucket: [Double] = []
    private var lastRead: Double?, lastWrite: Double?
    private var demoIo = 20.0
    /// 24-hour raw CSV log, written once a second on the sampler's queue (set by the app)
    var log: CsvLog?
    private var history: [HistPoint] = []
    private var bucketStart = Date()
    private var lastMed: Double?, lastBat: Double?
    private var lastCores: [CoreTemp] = []
    private var topApps: [AppMem] = []
    private var topCpu: [AppCpu] = []
    private let procs = ProcessMonitor()
    private var load: Double?
    private var loadBucket: [Double] = []
    private var thermWindow: [Bool] = []     // last 30 s: serious/critical thermal pressure?
    private var stepThermal = false
    private var tick = 0
    private var demoCpu = 55.0, demoBat = 31.0

    init(demo: Bool) { self.demo = demo }

    func start() {
        queue.async { [weak self] in self?.openSensors() }
        let t = DispatchSource.makeTimerSource(queue: queue)
        t.schedule(deadline: .now() + 0.2, repeating: 1.0)
        t.setEventHandler { [weak self] in self?.sample() }
        t.resume()
        timer = t
    }

    private func openSensors() {
        if demo { cpuSource = "demo"; return }
        #if arch(arm64)
        hid = HIDThermal()
        if let h = hid, !h.cpuSensors().isEmpty { cpuSource = "Apple Silicon thermal sensors"; return }
        #endif
        smc = SMC()
        if let s = smc, !s.cpuSensors().isEmpty { cpuSource = "SMC (Intel)"; return }
        cpuSource = "no CPU temperature sensor found"
    }

    private static func median(_ v: [Double]) -> Double {
        let s = v.sorted(); let n = s.count
        return n % 2 == 1 ? s[n / 2] : (s[n / 2 - 1] + s[n / 2]) / 2
    }

    private func sample() {
        let now = Date()
        var s = Snapshot()

        // --- CPU load (every second) and per-app memory / CPU (every 2 s) ---
        if let l = procs.cpuLoad() { load = l; loadBucket.append(l) }
        if tick % 2 == 0 { let r = procs.sample(); topApps = r.mem; topCpu = r.cpu }
        tick += 1

        // --- throttling: macOS's own thermal pressure (it slows the CPU at "serious" / "critical") ---
        let ts = ProcessInfo.processInfo.thermalState
        let hot = ts == .serious || ts == .critical
        thermWindow.append(hot); if thermWindow.count > 30 { thermWindow.removeFirst(thermWindow.count - 30) }
        if hot { stepThermal = true }
        s.thermalState = ts == .nominal ? "nominal" : (ts == .fair ? "fair" : (ts == .serious ? "serious" : "critical"))
        s.thermalPct = 100 * Double(thermWindow.filter { $0 }.count) / Double(max(1, thermWindow.count))
        s.lowPowerMode = ProcessInfo.processInfo.isLowPowerModeEnabled

        // --- CPU sensors ---
        var sensors: [(String, Double)] = []
        var disks: [(String, Double)] = []
        if demo {
            demoCpu = max(40, min(95, demoCpu + (Double.random(in: 0...1) - 0.48) * 4))
            sensors = (1...4).map { ("Core \($0)", demoCpu + (Double.random(in: 0...1) - 0.5) * 6) }
            demoDisk = max(35, min(75, demoDisk + (Double.random(in: 0...1) - 0.48) * 1))
            disks = [("NAND CH0 temp", demoDisk)]
        } else if let h = hid {
            let all = h.readAll()                       // one pass over the sensors for both CPU and SSD
            sensors = HIDThermal.cpuSensors(all)
            disks = HIDThermal.diskSensors(all)
        } else if let m = smc {
            sensors = m.cpuSensors()
            disks = m.diskSensors()
        }
        for (name, v) in sensors {
            bucket.append(v)
            if coreBuckets[name] == nil { coreOrder.append(name); coreBuckets[name] = [] }
            coreBuckets[name]?.append(v)
        }
        // SSD: the hottest NAND sensor each second (that's the one that makes the drive slow down)
        let diskNow = disks.map { $0.1 }.max()
        if let d = diskNow { diskBucket.append(d) }
        for (name, v) in disks {
            if diskBuckets[name] == nil { diskOrder.append(name); diskBuckets[name] = [] }
            diskBuckets[name]?.append(v)
        }
        // disk read / write speed this second
        var io: (read: Double, write: Double)?
        if demo {
            demoIo = max(0, min(400, demoIo + (Double.random(in: 0...1) - 0.5) * 40))
            io = (demoIo * Double.random(in: 0.5...1.5), demoIo * 0.4 * Double.random(in: 0...1))
        } else { io = diskIO.sample() }
        if let io = io { readBucket.append(io.read); writeBucket.append(io.write) }
        s.diskReadMBs = io?.read; s.diskWriteMBs = io?.write
        // Wi-Fi
        if demo {
            demoNet = max(0, min(80, demoNet + (Double.random(in: 0...1) - 0.5) * 8))
            s.wifi = WifiInfo(hasAdapter: true, connected: true, name: "Demo network", linkMbps: 866, signal: 72, rssi: -64,
                              generation: "Wi-Fi 5", channel: 36, interfaceName: "en0",
                              downMbps: demoNet * Double.random(in: 0.5...1.5), upMbps: demoNet * 0.15 * Double.random(in: 0...1),
                              band: "5 GHz", widthMHz: 80, security: "WPA2-Personal", noise: -92,
                              router: RouterInfo(maker: "Demo Networks", model: "Router AX1800", generation: "Wi-Fi 6", streams: 2, maxWidthMHz: 80, widthMHz: 80))
        } else { s.wifi = wifiReader.read() }
        s.rawCores = sensors
        s.rawCpu = sensors.isEmpty ? nil : Sampler.median(sensors.map { $0.1 })
        s.rawDisk = diskNow

        // --- battery ---
        let battery: BatteryReading?
        if demo {
            demoBat = max(25, min(48, demoBat + (Double.random(in: 0...1) - 0.45) * 0.3))
            battery = BatteryReading(temperature: demoBat, voltage: 12.6, amps: 1.2, charging: true, onAC: true,
                                     fullyCharged: false, percent: 64, cycleCount: 212, designCapacity: 4382, maxCapacity: 3950)
        } else {
            battery = BatterySensor.read()
        }
        if let t = battery?.temperature { batBucket.append(t) }
        s.rawBat = battery?.temperature

        // --- every 5 s: close the step ---
        if now.timeIntervalSince(bucketStart) >= Sampler.stepSec {
            let stepEnd = bucketStart.addingTimeInterval(Sampler.stepSec)   // fixed 5 s clock, no drift
            if !diskBucket.isEmpty {
                lastDisk = Sampler.median(diskBucket)
                lastDiskSensors = diskOrder.enumerated().compactMap { (i, name) in
                    guard let v = diskBuckets[name], !v.isEmpty else { return nil }
                    return CoreTemp(id: i, name: name, value: Sampler.median(v))
                }
            }
            if !bucket.isEmpty || !batBucket.isEmpty || !diskBucket.isEmpty {
                if !bucket.isEmpty {
                    lastMed = Sampler.median(bucket)
                    lastCores = coreOrder.enumerated().compactMap { (i, name) in
                        guard let v = coreBuckets[name], !v.isEmpty else { return nil }
                        return CoreTemp(id: i, name: name, value: Sampler.median(v))
                    }
                }
                if !batBucket.isEmpty { lastBat = Sampler.median(batBucket) }
                history.append(HistPoint(t: stepEnd, cpu: bucket.isEmpty ? nil : lastMed, bat: batBucket.isEmpty ? nil : lastBat,
                                         disk: diskBucket.isEmpty ? nil : lastDisk,
                                         diskRead: readBucket.isEmpty ? nil : readBucket.reduce(0, +) / Double(readBucket.count),
                                         diskWrite: writeBucket.isEmpty ? nil : writeBucket.reduce(0, +) / Double(writeBucket.count),
                                         throttle: stepThermal ? "thermal" : nil,
                                         load: loadBucket.isEmpty ? nil : Sampler.median(loadBucket),
                                         topApp: topCpu.first?.name, topAppPct: topCpu.first?.percent ?? 0))
                if history.count > Sampler.plotPoints { history.removeFirst(history.count - Sampler.plotPoints) }
            }
            if !readBucket.isEmpty { lastRead = readBucket.reduce(0, +) / Double(readBucket.count); lastWrite = writeBucket.reduce(0, +) / Double(writeBucket.count) }
            bucket.removeAll(); batBucket.removeAll(); loadBucket.removeAll(); diskBucket.removeAll(); stepThermal = false
            readBucket.removeAll(); writeBucket.removeAll()
            for k in coreBuckets.keys { coreBuckets[k]?.removeAll() }
            for k in diskBuckets.keys { diskBuckets[k]?.removeAll() }
            bucketStart = now.timeIntervalSince(stepEnd) >= Sampler.stepSec ? now : stepEnd   // resync after sleep
        }
        // before the first step completes, show the running median so the widget isn't blank
        s.cpuTemp = lastMed ?? (bucket.isEmpty ? nil : Sampler.median(bucket))
        s.cores = lastCores.isEmpty
            ? coreOrder.enumerated().compactMap { (i, n) in coreBuckets[n].flatMap { $0.isEmpty ? nil : CoreTemp(id: i, name: n, value: Sampler.median($0)) } }
            : lastCores
        s.cpuSource = cpuSource
        s.batTemp = lastBat ?? (batBucket.isEmpty ? nil : Sampler.median(batBucket))
        s.diskTemp = lastDisk ?? (diskBucket.isEmpty ? nil : Sampler.median(diskBucket))
        s.diskSensors = lastDiskSensors
        s.diskReadAvg = lastRead ?? (readBucket.isEmpty ? nil : readBucket.reduce(0, +) / Double(readBucket.count))
        s.diskWriteAvg = lastWrite ?? (writeBucket.isEmpty ? nil : writeBucket.reduce(0, +) / Double(writeBucket.count))
        s.diskSource = demo ? "demo" : (disks.isEmpty ? "no SSD temperature sensor found"
                                         : (hid != nil ? "Apple Silicon NAND sensors (hottest of \(disks.count))" : "SMC (Intel)"))
        s.batSource = demo ? "demo" : (battery == nil ? "no battery" : (battery?.temperature == nil ? "battery reports no temperature" : "AppleSmartBattery (IOKit)"))
        s.history = history

        if let b = battery {
            s.hasBattery = true
            s.voltage = b.voltage; s.amps = b.amps; s.charging = b.charging; s.onAC = b.onAC
            s.fullyCharged = b.fullyCharged; s.percent = b.percent; s.cycleCount = b.cycleCount
            s.designCapacity = b.designCapacity; s.maxCapacity = b.maxCapacity
        }

        let mem = SystemStats.memory()
        s.ramTotalGB = mem.total; s.ramUsedGB = mem.used
        s.topApps = topApps
        s.topCpu = topCpu
        s.flaggedApps = procs.flagged
        s.cpuLoad = load
        let disk = SystemStats.disk()
        s.diskTotalGB = disk.total; s.diskUsedGB = disk.used
        s.updated = now
        log?.write(s, at: now)

        DispatchQueue.main.async { [weak self] in self?.snapshot = s }
    }
}
