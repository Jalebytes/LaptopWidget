// Data shared by the sampler and the views, plus thresholds and colours.
import Foundation
import SwiftUI

struct HistPoint {
    let t: Date
    let cpu: Double?
    let bat: Double?
    var disk: Double? = nil         // median SSD temperature in the step
    var diskRead: Double? = nil     // disk read speed, MB/s (average over the step)
    var diskWrite: Double? = nil    // disk write speed, MB/s (average over the step)
    var throttle: String? = nil    // "thermal" if macOS reported serious/critical thermal pressure during the step
    var load: Double? = nil         // median total CPU load (%) in the step
    var topApp: String? = nil       // the app using the most CPU at the end of the step
    var topAppPct: Double = 0
}

struct AppCpu: Identifiable {
    var id: String { name }
    let name: String
    let count: Int
    let percent: Double             // share of the whole CPU (all cores)
    var avgPercent: Double = 0      // average over the last 2 minutes
    var highForSec: Double = 0      // how long it has stayed high
    var flagged = false             // consistently high CPU
}

struct CoreTemp: Identifiable {
    let id: Int
    let name: String
    let value: Double
}

struct AppMem: Identifiable {
    var id: String { name }
    let name: String
    let count: Int
    let bytes: UInt64
}

/// One reading of everything the widget shows.
struct Snapshot {
    var cpuTemp: Double?            // median of all CPU sensors in the latest 5 s step
    var cores: [CoreTemp] = []
    var cpuSource = "detecting..."
    var batTemp: Double?            // median battery temperature in the latest 5 s step
    var batSource = "detecting..."
    var diskTemp: Double?           // median SSD temperature in the latest 5 s step
    var diskSensors: [CoreTemp] = []
    var diskSource = "detecting..."
    var diskReadMBs: Double?        // disk read / write speed this second, MB/s
    var diskWriteMBs: Double?
    var diskReadAvg: Double?        // averages over the latest 5 s step
    var diskWriteAvg: Double?
    var wifi = WifiInfo()           // Wi-Fi name, link speed, live download / upload
    var history: [HistPoint] = []

    // this second's raw readings (for the CSV log)
    var rawCores: [(String, Double)] = []
    var rawCpu: Double?
    var rawBat: Double?
    var rawDisk: Double?

    var hasBattery = false
    var voltage = 0.0               // V
    var amps = 0.0                  // A, positive = charging, negative = discharging
    var charging = false
    var onAC = false
    var fullyCharged = false
    var percent: Double?
    var cycleCount: Int?
    var designCapacity: Int?        // mAh (manufacturer's rating)
    var maxCapacity: Int?           // mAh (what it can hold now)
    var healthPct: Double? {
        guard let d = designCapacity, let m = maxCapacity, d > 0 else { return nil }
        return 100 * Double(m) / Double(d)
    }

    var cpuLoad: Double?            // total CPU load %, all processes
    var topCpu: [AppCpu] = []
    var flaggedApps: [AppCpu] = []  // apps with consistently high CPU
    var thermalState = "nominal"    // macOS thermal pressure: nominal / fair / serious / critical
    var thermalPct = 0.0            // % of the last 30 s at serious or critical pressure
    var lowPowerMode = false

    var ramTotalGB = 0.0
    var ramUsedGB = 0.0
    var topApps: [AppMem] = []
    var diskTotalGB = 0.0
    var diskUsedGB = 0.0
    var updated = Date()
}

/// Temperature thresholds, saved in UserDefaults.
struct Thresholds: Codable, Equatable {
    var cpuElevated = 70.0
    var cpuCritical = 85.0
    var batElevated = 40.0      // lithium-ion is happiest below ~35-40 C
    var batCritical = 45.0
    var loadElevated = 70.0     // CPU load %
    var loadCritical = 90.0
    var diskElevated = 55.0     // SSDs start slowing themselves down around 70-80 C
    var diskCritical = 70.0

    static let key = "thresholds"

    static func load() -> Thresholds {
        if let data = UserDefaults.standard.data(forKey: key),
           let t = try? JSONDecoder().decode(Thresholds.self, from: data), t.isValid { return t }
        return Thresholds()
    }

    init() {}
    init(cpuElevated: Double, cpuCritical: Double, batElevated: Double, batCritical: Double, loadElevated: Double, loadCritical: Double,
         diskElevated: Double, diskCritical: Double) {
        self.cpuElevated = cpuElevated; self.cpuCritical = cpuCritical; self.batElevated = batElevated
        self.batCritical = batCritical; self.loadElevated = loadElevated; self.loadCritical = loadCritical
        self.diskElevated = diskElevated; self.diskCritical = diskCritical
    }
    // older saved settings have no load / disk thresholds: keep their defaults
    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        cpuElevated = try c.decode(Double.self, forKey: .cpuElevated)
        cpuCritical = try c.decode(Double.self, forKey: .cpuCritical)
        batElevated = try c.decode(Double.self, forKey: .batElevated)
        batCritical = try c.decode(Double.self, forKey: .batCritical)
        loadElevated = try c.decodeIfPresent(Double.self, forKey: .loadElevated) ?? 70
        loadCritical = try c.decodeIfPresent(Double.self, forKey: .loadCritical) ?? 90
        diskElevated = try c.decodeIfPresent(Double.self, forKey: .diskElevated) ?? 55
        diskCritical = try c.decodeIfPresent(Double.self, forKey: .diskCritical) ?? 70
    }

    func save() {
        if let data = try? JSONEncoder().encode(self) { UserDefaults.standard.set(data, forKey: Thresholds.key) }
    }

    var isValid: Bool {
        cpuElevated >= 20 && cpuCritical <= 110 && cpuElevated < cpuCritical &&
        batElevated >= 10 && batCritical <= 80 && batElevated < batCritical &&
        loadElevated >= 5 && loadCritical <= 100 && loadElevated < loadCritical &&
        diskElevated >= 20 && diskCritical <= 100 && diskElevated < diskCritical
    }
}

enum Level: String {
    case normal = "NORMAL", elevated = "ELEVATED", critical = "CRITICAL"
    static func of(_ c: Double, _ elevated: Double, _ critical: Double) -> Level {
        c >= critical ? .critical : (c >= elevated ? .elevated : .normal)
    }
}

enum Heat {
    static let green = RGB(0x2E, 0xCC, 0x71)
    static let amber = RGB(0xF3, 0x9C, 0x12)
    static let red = RGB(0xE7, 0x4C, 0x3C)
    static let batteryBlue = Color(red: 0x60 / 255.0, green: 0xCD / 255.0, blue: 1.0)
    static let loadViolet = Color(red: 0xC7 / 255.0, green: 0x92 / 255.0, blue: 0xEA / 255.0)
    static let diskPink = Color(red: 0xFF / 255.0, green: 0x8F / 255.0, blue: 0xAB / 255.0)
    static let ioTeal = Color(red: 0x2D / 255.0, green: 0xC4 / 255.0, blue: 0xB2 / 255.0)   // disk read (solid) / write (dashed)
    /// the CPU line's colours, for its legend swatch
    static let cpuGradient = LinearGradient(colors: [green.color, amber.color, red.color], startPoint: .leading, endPoint: .trailing)

    struct RGB {
        let r, g, b: Double
        init(_ r: Int, _ g: Int, _ b: Int) { self.r = Double(r) / 255; self.g = Double(g) / 255; self.b = Double(b) / 255 }
        init(r: Double, g: Double, b: Double) { self.r = r; self.g = g; self.b = b }
        func mix(_ o: RGB, _ t: Double) -> RGB {
            let t = max(0, min(1, t))
            return RGB(r: r + (o.r - r) * t, g: g + (o.g - g) * t, b: b + (o.b - b) * t)
        }
        var color: Color { Color(red: r, green: g, blue: b) }
    }

    /// green below (elevated - 5), green -> amber up to halfway, amber -> red at (critical + 5)
    static func rgb(_ c: Double, _ elevated: Double, _ critical: Double) -> RGB {
        let mid = (elevated + critical) / 2
        if c <= elevated - 5 { return green }
        if c <= mid { return green.mix(amber, (c - (elevated - 5)) / (mid - (elevated - 5))) }
        return amber.mix(red, (c - mid) / ((critical + 5) - mid))
    }

    static func color(_ c: Double, _ elevated: Double, _ critical: Double) -> Color { rgb(c, elevated, critical).color }

    /// text colour: a little darker on the light appearance so it stays readable
    static func text(_ c: Double, _ elevated: Double, _ critical: Double, dark: Bool) -> Color {
        let x = rgb(c, elevated, critical)
        return dark ? x.color : x.mix(RGB(0, 0, 0), 0.28).color
    }
}
