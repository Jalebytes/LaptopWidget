// Wi-Fi connection: network name, link speed, signal, and live download / upload speed. Read-only and local:
// nothing is sent or downloaded to measure it.
//   - name, transmit rate, signal (RSSI), channel, generation: CoreWLAN. macOS only reveals the network name to apps
//     that have Location permission (macOS 14+); without it the name is left out.
//   - live download / upload: the Wi-Fi interface's byte counters (getifaddrs), every second.
import Foundation
import CoreWLAN

struct WifiInfo {
    var hasAdapter = false, connected = false
    var name: String?            // nil when macOS withholds it (no Location permission)
    var linkMbps: Double?        // transmit rate: the most the connection allows right now
    var signal: Int?             // 0-100 %, from RSSI
    var rssi: Int?
    var generation: String?
    var channel: Int?
    var interfaceName: String?
    var downMbps: Double?, upMbps: Double?
    var band: String?            // "2.4 GHz" / "5 GHz" / "6 GHz"
    var widthMHz: Int?
    var security: String?
    var noise: Int?              // dBm
    var router: RouterInfo?      // from the router's beacon (scan results macOS already has)
}

/// What a router says about itself in its beacons (nothing is sent to read this).
struct RouterInfo {
    var maker: String?, model: String?, generation: String?
    var streams: Int?, maxWidthMHz: Int?, widthMHz: Int?

    /// parses the beacon's information elements; never invents a model the router didn't broadcast
    static func parse(_ ie: [UInt8]) -> RouterInfo {
        var r = RouterInfo()
        var ht = false, vht = false, he = false, eht = false
        var wps: [UInt8] = []
        var i = 0
        while i + 2 <= ie.count {
            let id = Int(ie[i]), len = Int(ie[i + 1]), d = i + 2
            if d + len > ie.count { break }
            if id == 45 && len >= 7 {
                ht = true
                r.maxWidthMHz = max(r.maxWidthMHz ?? 0, (ie[d] & 0x02) != 0 ? 40 : 20)
                let s = (0..<4).filter { ie[d + 3 + $0] != 0 }.count
                if s > 0 { r.streams = max(r.streams ?? 0, s) }
            } else if id == 61 && len >= 2 {
                r.widthMHz = (ie[d + 1] & 0x04) != 0 ? max(r.widthMHz ?? 20, 40) : (r.widthMHz ?? 20)
            } else if id == 191 && len >= 12 {
                vht = true
                r.maxWidthMHz = max(r.maxWidthMHz ?? 0, ((ie[d] >> 2) & 0x03) == 0 ? 80 : 160)
                let map = Int(ie[d + 4]) | (Int(ie[d + 5]) << 8)
                let s = (0..<8).filter { ((map >> (2 * $0)) & 3) != 3 }.count
                if s > 0 { r.streams = max(r.streams ?? 0, s) }
            } else if id == 192 && len >= 3 {
                let w = ie[d]
                if w == 1 { r.widthMHz = max(r.widthMHz ?? 0, ie[d + 2] != 0 ? 160 : 80) } else if w >= 2 { r.widthMHz = max(r.widthMHz ?? 0, 160) }
            } else if id == 255 && len >= 1 {
                if ie[d] == 35 { he = true }
                if ie[d] == 108 { eht = true }
            } else if id == 221 && len >= 4 && ie[d] == 0x00 && ie[d + 1] == 0x50 && ie[d + 2] == 0xF2 && ie[d + 3] == 0x04 {
                wps += ie[(d + 4)..<(d + len)]
            }
            i = d + len
        }
        r.generation = eht ? "Wi-Fi 7" : he ? "Wi-Fi 6" : vht ? "Wi-Fi 5" : ht ? "Wi-Fi 4" : nil
        var manufacturer: String?, modelName: String?, modelNumber: String?, deviceName: String?
        var k = 0
        while k + 4 <= wps.count {
            let type = (Int(wps[k]) << 8) | Int(wps[k + 1]), len = (Int(wps[k + 2]) << 8) | Int(wps[k + 3])
            if k + 4 + len > wps.count { break }
            let v = printable(Array(wps[(k + 4)..<(k + 4 + len)]))
            switch type { case 0x1021: manufacturer = v; case 0x1023: modelName = v; case 0x1024: modelNumber = v; case 0x1011: deviceName = v; default: break }
            k += 4 + len
        }
        r.maker = manufacturer
        var model = modelName
        if let m = model, let n = modelNumber, m.range(of: n, options: .caseInsensitive) == nil { model = m + " " + n }
        r.model = model ?? deviceName
        return r
    }

    /// only readable text (it is shown on screen); at most 40 characters
    static func printable(_ b: [UInt8]) -> String? {
        let s = String(String(b.filter { $0 >= 32 && $0 < 127 }.map { Character(UnicodeScalar($0)) }).prefix(40)).trimmingCharacters(in: .whitespaces)
        return s.isEmpty || s == "0" || s.uppercased() == "N/A" ? nil : s
    }
}

final class WifiReader {
    private var prev: (rx: UInt64, tx: UInt64, at: Date, ifname: String)?

    /// RSSI (dBm) -> 0-100 %: -100 dBm or weaker = 0, -50 dBm or stronger = 100
    static func quality(rssi: Int) -> Int { max(0, min(100, 2 * (rssi + 100))) }

    static func generation(_ mode: CWPHYMode) -> String? {
        switch mode.rawValue {
        case 4: return "Wi-Fi 4"   // 802.11n
        case 5: return "Wi-Fi 5"   // 802.11ac
        case 6: return "Wi-Fi 6"   // 802.11ax
        case 7: return "Wi-Fi 7"   // 802.11be
        default: return nil
        }
    }

    /// bytes moved in an interval -> megabits per second; counters on macOS are 32-bit and wrap around at 4 GB
    static func mbps(now: UInt64, before: UInt64, seconds: Double) -> Double? {
        guard seconds > 0 else { return nil }
        let delta = now >= before ? now - before : now + (1 << 32) - before
        return Double(delta) * 8 / seconds / 1e6
    }

    private static func counters(_ ifname: String) -> (UInt64, UInt64)? {
        var list: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&list) == 0, let first = list else { return nil }
        defer { freeifaddrs(list) }
        var p: UnsafeMutablePointer<ifaddrs>? = first
        while let a = p {
            if let addr = a.pointee.ifa_addr, addr.pointee.sa_family == UInt8(AF_LINK),
               String(cString: a.pointee.ifa_name) == ifname, let data = a.pointee.ifa_data {
                let d = data.assumingMemoryBound(to: if_data.self).pointee
                return (UInt64(d.ifi_ibytes), UInt64(d.ifi_obytes))
            }
            p = a.pointee.ifa_next
        }
        return nil
    }

    static func securityName(_ s: CWSecurity) -> String? {
        switch s.rawValue {
        case 0: return "Open (no password)"; case 1: return "WEP (outdated)"; case 2, 3: return "WPA-Personal (outdated)"
        case 4: return "WPA2-Personal"; case 5: return "WPA/WPA2-Personal"; case 6: return "Dynamic WEP (outdated)"
        case 7, 8: return "WPA-Enterprise"; case 9: return "WPA2-Enterprise"; case 10: return "WPA/WPA2-Enterprise"
        case 11: return "WPA3-Personal"; case 12: return "WPA3-Enterprise"; case 13: return "WPA2/WPA3-Personal"
        case 14: return "Enhanced Open"; case 15: return "Enhanced Open (transition)"
        default: return nil
        }
    }

    func read() -> WifiInfo {
        var w = WifiInfo()
        guard let iface = CWWiFiClient.shared().interface(), let ifname = iface.interfaceName else { return w }
        w.hasAdapter = true
        w.interfaceName = ifname
        w.connected = iface.powerOn() && iface.wlanChannel() != nil
        guard w.connected else { prev = nil; return w }
        w.name = iface.ssid()
        let rate = iface.transmitRate()
        if rate > 0 { w.linkMbps = rate }
        let rssi = iface.rssiValue()
        if rssi < 0 { w.rssi = rssi; w.signal = WifiReader.quality(rssi: rssi) }
        w.channel = iface.wlanChannel().map { $0.channelNumber }
        w.generation = WifiReader.generation(iface.activePHYMode())
        if let ch = iface.wlanChannel() {
            switch ch.channelBand.rawValue { case 1: w.band = "2.4 GHz"; case 2: w.band = "5 GHz"; case 3: w.band = "6 GHz"; default: break }
            switch ch.channelWidth.rawValue { case 1: w.widthMHz = 20; case 2: w.widthMHz = 40; case 3: w.widthMHz = 80; case 4: w.widthMHz = 160; default: break }
        }
        w.security = WifiReader.securityName(iface.security())
        let noise = iface.noiseMeasurement()
        if noise < 0 { w.noise = noise }
        // the connected router's beacon, from the scan results macOS already keeps (matched by radio address or name)
        if let nets = iface.cachedScanResults() {
            let bssid = iface.bssid(), ssid = iface.ssid()
            let mine = nets.first { n in (bssid != nil && n.bssid == bssid) || (bssid == nil && ssid != nil && n.ssid == ssid && n.wlanChannel?.channelNumber == w.channel) }
            if let data = mine?.informationElementData { w.router = RouterInfo.parse([UInt8](data)) }
        }
        let now = Date()
        if let c = WifiReader.counters(ifname) {
            if let p = prev, p.ifname == ifname {
                let secs = now.timeIntervalSince(p.at)
                w.downMbps = WifiReader.mbps(now: c.0, before: p.rx, seconds: secs)
                w.upMbps = WifiReader.mbps(now: c.1, before: p.tx, seconds: secs)
            }
            prev = (c.0, c.1, now, ifname)
        }
        return w
    }
}
