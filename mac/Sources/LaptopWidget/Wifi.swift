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
