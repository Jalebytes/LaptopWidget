// Raw CSV log, one row per second.
//   ~/Library/Application Support/LaptopWidget/logs/last-24h.csv   the most recent 24 hours of recorded data (time the
//       Mac was asleep or off doesn't count, so a long sleep can't leave it empty). Rebuilt when the app starts, when
//       the Mac goes to sleep, when the logs folder is opened, and when the app quits; not on a timer, so the log
//       itself adds only ~16 MB of disk writes a day.
//   .../logs/parts/*.csv   where rows are written as they come in, one file per hour of recording; only the parts
//       needed for the last 24 recorded hours are kept.
// A Mac app can't write inside its own (signed) bundle in /Applications, so the log lives in the user's
// Application Support folder; "Open Logs Folder" in the menu-bar menu shows it.
import Foundation

final class CsvLog {
    static let folder: URL = {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
            ?? URL(fileURLWithPath: NSHomeDirectory()).appendingPathComponent("Library/Application Support")
        return base.appendingPathComponent("LaptopWidget/logs", isDirectory: true)
    }()
    static let maxSensors = 16
    static let keepRows = 24 * 3600
    static let rowsPerPart = 3600

    let folderURL: URL
    var partsURL: URL { folderURL.appendingPathComponent("parts", isDirectory: true) }
    var last24hURL: URL { folderURL.appendingPathComponent("last-24h.csv") }

    private struct Part { let url: URL; var rows: Int }
    private var parts: [Part] = []            // oldest first; the last one is being written
    private var handle: FileHandle?
    private var pending = ""
    private var lastFlush = Date()
    private let lock = NSRecursiveLock()      // rows come from the sampler's queue; refreshes / weather from the main thread
    private var outdoor: (temp: Double, humidity: Double)?
    private let stamp: DateFormatter = {
        let f = DateFormatter(); f.locale = Locale(identifier: "en_US_POSIX"); f.dateFormat = "yyyy-MM-dd HH:mm:ss"; return f
    }()
    private let partName: DateFormatter = {
        let f = DateFormatter(); f.locale = Locale(identifier: "en_US_POSIX"); f.dateFormat = "yyyyMMdd-HHmmss"; return f
    }()

    static let header: String = {
        var cols = ["timestamp", "cpu_temp_c"]
        cols += (1...maxSensors).map { "cpu_sensor\($0)_c" }
        cols += ["cpu_load_pct", "thermal_state", "throttled_thermal", "low_power_mode",
                 "battery_temp_c", "battery_pct", "power_state", "battery_v", "battery_a", "battery_w",
                 "disk_temp_c", "ram_used_gb", "ram_total_gb", "storage_used_gb", "storage_total_gb",
                 "top_cpu_app", "top_cpu_pct", "outdoor_temp_c", "outdoor_humidity_pct",
                 "disk_read_mbs", "disk_write_mbs",
                 "wifi_link_mbps", "wifi_link_rx_mbps", "wifi_link_tx_mbps", "wifi_signal_pct", "wifi_down_mbps", "wifi_up_mbps"]
        // (added later, at the end: older rows just leave them empty; never the Wi-Fi name)
        return cols.joined(separator: ",")
    }()

    init?(folder: URL = CsvLog.folder) {
        folderURL = folder
        let fm = FileManager.default
        do { try fm.createDirectory(at: folder, withIntermediateDirectories: true) } catch { return nil }
        let firstRun = !fm.fileExists(atPath: partsURL.path)
        do { try fm.createDirectory(at: partsURL, withIntermediateDirectories: true) } catch { return nil }
        if firstRun { migrateOldFiles() }
        let files = ((try? fm.contentsOfDirectory(at: partsURL, includingPropertiesForKeys: nil)) ?? [])
            .filter { $0.pathExtension == "csv" }.sorted { $0.lastPathComponent < $1.lastPathComponent }
        for f in files {
            let n = CsvLog.countRows(f)
            if n <= 0 { try? fm.removeItem(at: f); continue }
            parts.append(Part(url: f, rows: n))
        }
        prune()
        rebuild()
    }

    /// earlier versions kept current.csv + last-24h.csv: both become parts, so no recorded data is lost
    private func migrateOldFiles() {
        let fm = FileManager.default
        for name in ["last-24h.csv", "current.csv"] {
            let u = folderURL.appendingPathComponent(name)
            guard fm.fileExists(atPath: u.path) else { continue }
            if let first = firstTimestamp(u), CsvLog.countRows(u) > 0 { try? fm.moveItem(at: u, to: uniquePartURL(first)) }
            else { try? fm.removeItem(at: u) }
        }
    }

    private func uniquePartURL(_ start: Date) -> URL {
        let base = partName.string(from: start)
        var u = partsURL.appendingPathComponent(base + ".csv")
        var i = 2
        while FileManager.default.fileExists(atPath: u.path) { u = partsURL.appendingPathComponent("\(base)-\(i).csv"); i += 1 }
        return u
    }

    private func firstTimestamp(_ u: URL) -> Date? {
        guard let text = try? String(contentsOf: u, encoding: .utf8) else { return nil }
        let lines = text.split(separator: "\n", maxSplits: 2, omittingEmptySubsequences: true)
        return lines.count > 1 ? stamp.date(from: String(lines[1].prefix(19))) : nil
    }

    /// how many empty columns a file with this header needs to match today's columns (-1: not compatible)
    private static func padFor(_ h: String?) -> Int {
        guard let h = h else { return -1 }
        if h == header { return 0 }
        return header.hasPrefix(h + ",") ? header.split(separator: ",").count - h.split(separator: ",").count : -1
    }

    private static func countRows(_ u: URL) -> Int {
        guard let text = try? String(contentsOf: u, encoding: .utf8) else { return -1 }
        let lines = text.split(separator: "\n", omittingEmptySubsequences: true)
        guard padFor(lines.first.map(String.init)) >= 0 else { return -1 }
        return lines.count - 1
    }

    /// keep only the newest parts that together hold the last 24 recorded hours
    private func prune() {
        var sum = 0, keepFrom = 0
        for i in stride(from: parts.count - 1, through: 0, by: -1) {
            sum += parts[i].rows
            if sum >= CsvLog.keepRows { keepFrom = i; break }
        }
        for p in parts.prefix(keepFrom) { try? FileManager.default.removeItem(at: p.url) }
        parts.removeFirst(keepFrom)
    }

    /// last-24h.csv = the newest 24 hours of rows from the parts (written to a temp file, then swapped in)
    private func rebuild() {
        flush()
        var rows: [String] = []
        for p in parts {
            guard let t = try? String(contentsOf: p.url, encoding: .utf8) else { continue }
            let lines = t.split(separator: "\n", omittingEmptySubsequences: true)
            let pad = CsvLog.padFor(lines.first.map(String.init))
            guard pad >= 0 else { continue }
            let padding = String(repeating: ",", count: pad)
            rows += lines.dropFirst().map { pad > 0 ? String($0) + padding : String($0) }
        }
        let keep = rows.suffix(CsvLog.keepRows)
        var out = CsvLog.header + "\n"
        out.reserveCapacity(keep.count * 160)
        for r in keep { out += r; out += "\n" }
        let tmp = folderURL.appendingPathComponent("last-24h.csv.tmp")
        do {
            try out.write(to: tmp, atomically: false, encoding: .utf8)
            _ = try FileManager.default.replaceItemAt(last24hURL, withItemAt: tmp)
        } catch {
            try? FileManager.default.removeItem(at: last24hURL)
            try? FileManager.default.moveItem(at: tmp, to: last24hURL)
        }
    }

    /// bring last-24h.csv up to date now (sleep, opening the folder, quitting)
    func refresh() { lock.lock(); defer { lock.unlock() }; rebuild() }

    private func startPart(_ now: Date) {
        flush()
        try? handle?.close(); handle = nil
        let u = uniquePartURL(now)
        FileManager.default.createFile(atPath: u.path, contents: (CsvLog.header + "\n").data(using: .utf8))
        handle = try? FileHandle(forWritingTo: u)
        _ = try? handle?.seekToEnd()
        parts.append(Part(url: u, rows: 0))
    }

    /// outdoor weather for the next rows (called from the main thread when the weather refreshes)
    func setOutdoor(_ temp: Double?, _ humidity: Double?) {
        lock.lock(); defer { lock.unlock() }
        if let t = temp, let h = humidity { outdoor = (t, h) } else { outdoor = nil }
    }

    func write(_ s: Snapshot, at now: Date) {
        lock.lock(); defer { lock.unlock() }
        // a new part every hour of recording; then drop parts older than 24 recorded hours
        if handle == nil || (parts.last?.rows ?? 0) >= CsvLog.rowsPerPart {
            let rolled = handle != nil
            startPart(now)
            if rolled { prune() }
        }

        func n(_ v: Double?, _ digits: Int = 1) -> String { v.map { String(format: "%.\(digits)f", $0) } ?? "" }
        func q(_ text: String?) -> String {
            guard let t = text, !t.isEmpty else { return "" }
            return t.contains(",") || t.contains("\"") ? "\"" + t.replacingOccurrences(of: "\"", with: "\"\"") + "\"" : t
        }
        let sensors = s.rawCores.prefix(CsvLog.maxSensors).map { $0.1 }
        let power = !s.hasBattery ? "" : (s.charging ? "charging" : (s.onAC ? (s.fullyCharged ? "full" : "plugged_in") : "discharging"))
        let w = outdoor
        var row: [String] = [stamp.string(from: now), n(s.rawCpu)]
        row += (0..<CsvLog.maxSensors).map { i in i < sensors.count ? n(sensors[i]) : "" }
        row += [n(s.cpuLoad), s.thermalState, (s.thermalState == "serious" || s.thermalState == "critical") ? "1" : "0", s.lowPowerMode ? "1" : "0",
                n(s.rawBat), n(s.percent), power,
                s.hasBattery ? n(s.voltage, 3) : "", s.hasBattery ? n(s.amps, 3) : "", s.hasBattery ? n(s.amps * s.voltage, 2) : "",
                n(s.rawDisk), n(s.ramUsedGB, 2), n(s.ramTotalGB, 2), n(s.diskUsedGB, 1), n(s.diskTotalGB, 1),
                q(s.topCpu.first?.name), n(s.topCpu.first?.percent), n(w?.temp), n(w?.humidity, 0),
                n(s.diskReadMBs, 2), n(s.diskWriteMBs, 2)]
        let wf = s.wifi.connected ? s.wifi : nil
        // macOS reports one link rate (transmit); the receive column stays empty
        row += [n(wf?.linkMbps, 0), "", n(wf?.linkMbps, 0), wf?.signal.map { String($0) } ?? "", n(wf?.downMbps, 2), n(wf?.upMbps, 2)]
        pending += row.joined(separator: ",") + "\n"
        if !parts.isEmpty { parts[parts.count - 1].rows += 1 }
        if now.timeIntervalSince(lastFlush) >= 10 { flush(); lastFlush = now }   // write to disk every 10 s
    }

    func flush() {
        lock.lock(); defer { lock.unlock() }
        guard !pending.isEmpty, let data = pending.data(using: .utf8), let h = handle else { return }
        do { try h.write(contentsOf: data); pending = "" } catch { }
    }

    /// self-test (used by --selftest on the build machine): 25 recorded hours with a 26-hour sleep in between
    static func selfTest() -> String {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("lw-rolling-test")
        try? FileManager.default.removeItem(at: dir)
        guard let log = CsvLog(folder: dir) else { return "rolling log: could not create" }
        var t = Date(timeIntervalSince1970: 1_800_000_000)
        var s = Snapshot(); s.rawCores = [("a", 50), ("b", 52)]; s.rawCpu = 51
        for _ in 0..<(10 * 3600) { log.write(s, at: t); t += 1 }
        t += 26 * 3600
        for _ in 0..<(15 * 3600) { log.write(s, at: t); t += 1 }
        log.refresh()
        let text = (try? String(contentsOf: log.last24hURL, encoding: .utf8)) ?? ""
        let lines = text.split(separator: "\n")
        let partsLeft = ((try? FileManager.default.contentsOfDirectory(atPath: log.partsURL.path)) ?? []).count
        let ok = lines.count - 1 == keepRows && lines.last.map { String($0.prefix(19)) } == log.stamp.string(from: t - 1)
        return "rolling log: \(lines.count - 1) rows in last-24h.csv (expect \(keepRows)), \(partsLeft) part files, " +
            "first \(lines.count > 1 ? String(lines[1].prefix(19)) : "-"), last \(lines.last.map { String($0.prefix(19)) } ?? "-") -> \(ok ? "PASS" : "FAIL")"
    }
}
