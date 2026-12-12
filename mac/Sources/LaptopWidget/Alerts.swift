// Critical alerts: when a reading enters its CRITICAL range, a small pop-up appears in the bottom-left corner of the
// screen, above other apps, saying which reading is critical and what is most likely causing it. It stays for at
// least 15 seconds (longer while the mouse is over it). Clicking it opens the widget and keeps it on top.
import AppKit
import SwiftUI

struct AlertItem: Identifiable {
    let id: String          // cpu / bat / disk / load
    let name: String
    let value: String
    let limit: String
    var causes: [String] = []
}

/// Fires once when a reading enters CRITICAL, then not again until it drops back below the limit (with a margin),
/// and never more than once per 3 minutes for the same reading.
final class CriticalAlerts {
    private var armed: [String: Bool] = [:]
    private var last: [String: Date] = [:]
    private let cooldown: TimeInterval = 180

    func check(_ s: Snapshot, _ th: Thresholds, weather: WeatherInfo?) -> (items: [AlertItem], fire: Bool) {
        guard !s.history.isEmpty else { return ([], false) }   // wait for the first 5 s step
        var items: [AlertItem] = []
        var fire = false
        let load = s.history.last?.load ?? s.cpuLoad
        let now = Date()
        func eval(_ key: String, _ v: Double?, _ critical: Double, _ margin: Double, _ make: (Double) -> AlertItem) {
            guard let v = v else { return }
            if v >= critical {
                items.append(make(v))
                let cooled = last[key].map { now.timeIntervalSince($0) >= cooldown } ?? true
                if armed[key] ?? true, cooled { fire = true; last[key] = now }
                armed[key] = false
            } else if v < critical - margin { armed[key] = true }
        }
        eval("cpu", s.cpuTemp, th.cpuCritical, 2) { cpuItem(s, th, weather, $0) }
        eval("bat", s.batTemp, th.batCritical, 1) { batItem(s, th, weather, $0) }
        eval("disk", s.diskTemp, th.diskCritical, 2) { diskItem(s, th, weather, $0) }
        eval("load", load, th.loadCritical, 5) { v in
            var a = AlertItem(id: "load", name: "CPU load", value: String(format: "%.0f%%", v), limit: String(format: "critical from %.0f%%", th.loadCritical))
            a.causes = busyApps(s, 3)
            if a.causes.isEmpty { a.causes = ["Many processes together, none above 5% on its own"] }
            return a
        }
        return (items, fire)
    }

    private func f0(_ v: Double) -> String { String(format: "%.0f", v) }

    private func busyApps(_ s: Snapshot, _ max: Int) -> [String] {
        var apps = Array(s.topCpu.filter { $0.percent >= 5 }.prefix(max))
        for fl in s.flaggedApps where apps.count < max + 1 && !apps.contains(where: { $0.name == fl.name }) { apps.append(fl) }
        return apps.map { a in
            "\(a.name)\(a.count > 1 ? " (x\(a.count))" : "") is using " + String(format: a.percent < 10 ? "%.1f" : "%.0f", a.percent) + "% of the CPU" +
                (a.flagged ? ", high for \(a.highForSec >= 60 ? "\(Int(a.highForSec / 60)) min" : "\(Int(a.highForSec)) s")" : "")
        }
    }

    private func weatherCause(_ w: WeatherInfo?) -> [String] {
        guard let w = w, w.updated != .distantPast, w.tempC >= 32 else { return [] }
        return ["It is \(f0(w.tempC)) \u{00B0}C outside, so the air around the Mac is warm"]
    }

    private func cpuItem(_ s: Snapshot, _ th: Thresholds, _ w: WeatherInfo?, _ v: Double) -> AlertItem {
        var a = AlertItem(id: "cpu", name: "CPU temperature", value: String(format: "%.1f \u{00B0}C", v), limit: "critical from \(f0(th.cpuCritical)) \u{00B0}C")
        a.causes = busyApps(s, 2)
        if a.causes.isEmpty, let l = s.cpuLoad {
            a.causes.append(l < 30 ? "CPU load is only \(f0(l))%, so it isn't an app: check the air vents aren't blocked and the Mac is on a hard surface"
                                   : "CPU load is \(f0(l))%, spread over many small processes")
        }
        if s.thermalPct > 0 { a.causes.append("macOS is slowing the CPU down to cool it (\(f0(s.thermalPct))% of the last 30 s)") }
        a.causes += weatherCause(w)
        return a
    }

    private func batItem(_ s: Snapshot, _ th: Thresholds, _ w: WeatherInfo?, _ v: Double) -> AlertItem {
        var a = AlertItem(id: "bat", name: "Battery temperature", value: String(format: "%.1f \u{00B0}C", v), limit: "critical from \(f0(th.batCritical)) \u{00B0}C")
        let watts = abs(s.amps * s.voltage)
        if s.charging && watts > 0 { a.causes.append(String(format: "Charging at %.1f W: charging warms the battery. Unplugging for a while lets it cool", watts)) }
        else if !s.onAC && watts >= 20 { a.causes.append(String(format: "Heavy use: %.1f W drawn from the battery", watts)) }
        if let c = s.cpuTemp, c >= th.cpuElevated { a.causes.append("Heat from the CPU nearby (\(f0(c)) \u{00B0}C)") }
        if (s.cpuLoad ?? 0) >= 40 { a.causes += busyApps(s, 1) }
        a.causes += weatherCause(w)
        if a.causes.isEmpty { a.causes = ["No heavy load right now: a soft surface (bed, lap) blocking the vents is the usual cause"] }
        return a
    }

    private func diskItem(_ s: Snapshot, _ th: Thresholds, _ w: WeatherInfo?, _ v: Double) -> AlertItem {
        var a = AlertItem(id: "disk", name: "Disk (SSD) temperature", value: String(format: "%.0f \u{00B0}C", v), limit: "critical from \(f0(th.diskCritical)) \u{00B0}C")
        if (s.cpuLoad ?? 0) >= 30 { a.causes += busyApps(s, 1) }
        if let c = s.cpuTemp, c >= th.cpuElevated { a.causes.append("Heat from the CPU nearby (\(f0(c)) \u{00B0}C)") }
        if a.causes.isEmpty { a.causes = ["Long or heavy disk activity (copying, installing, updates, Spotlight indexing, backups)"] }
        a.causes += weatherCause(w)
        return a
    }
}

/// the pop-up window: bottom-left, above other apps (also full-screen ones), never takes the keyboard focus
final class AlertPopupController: ObservableObject {
    static let minSeconds = 15
    @Published var items: [AlertItem] = []
    @Published var remaining = AlertPopupController.minSeconds
    @Published var hovering = false
    var onClick: () -> Void = {}
    private var panel: NSPanel?
    private var timer: Timer?

    var isOpen: Bool { panel?.isVisible ?? false }

    func show(_ newItems: [AlertItem]) {
        items = newItems
        remaining = AlertPopupController.minSeconds
        if panel == nil {
            let p = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 340, height: 200),
                            styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
            p.level = .statusBar
            p.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary]
            p.backgroundColor = .clear; p.isOpaque = false; p.hasShadow = true
            p.hidesOnDeactivate = false
            let host = FirstClickHostingView(rootView: AlertView(c: self))
            p.contentView = host
            panel = p
        }
        layout()
        DispatchQueue.main.async { [weak self] in self?.layout() }   // again once SwiftUI has laid out the new items
        panel?.alphaValue = 0
        panel?.orderFrontRegardless()
        NSAnimationContext.runAnimationGroup { $0.duration = 0.22; panel?.animator().alphaValue = 1 }
        timer?.invalidate()
        timer = Timer.scheduledTimer(withTimeInterval: 1, repeats: true) { [weak self] _ in
            guard let self = self, !self.hovering else { return }   // stays while the mouse is over it
            self.remaining -= 1
            if self.remaining <= 0 { self.close() }
        }
    }

    /// size to the content and sit in the bottom-left corner of the main screen, above the Dock
    func layout() {
        guard let p = panel, let host = p.contentView else { return }
        let size = host.fittingSize
        let v = (NSScreen.main ?? NSScreen.screens.first)?.visibleFrame ?? NSRect(x: 0, y: 0, width: 1440, height: 900)
        p.setFrame(NSRect(x: v.minX + 8, y: v.minY + 8, width: 340, height: size.height), display: true)
    }

    func close() {
        timer?.invalidate(); timer = nil
        guard let p = panel else { return }
        NSAnimationContext.runAnimationGroup({ $0.duration = 0.25; p.animator().alphaValue = 0 }) { p.orderOut(nil) }
    }
}

struct AlertView: View {
    @ObservedObject var c: AlertPopupController
    @Environment(\.colorScheme) private var scheme

    var body: some View {
        let red = Heat.red.color
        let redText = scheme == .dark ? Color(red: 1, green: 0.42, blue: 0.36) : Color(red: 0.75, green: 0.17, blue: 0.11)
        HStack(spacing: 0) {
            Rectangle().fill(red).frame(width: 5)
            VStack(alignment: .leading, spacing: 4) {
                HStack {
                    Text("\u{26A0} CRITICAL").font(.system(size: 12, weight: .bold)).foregroundColor(red)
                    Text("Laptop Widget").font(.system(size: 12)).opacity(0.6)
                    Spacer()
                    Button(action: { c.close() }) { Text("\u{2715}").font(.system(size: 12)).opacity(0.6) }
                        .buttonStyle(.plain).help("Dismiss")
                }
                ForEach(Array(c.items.enumerated()), id: \.element.id) { i, it in
                    HStack(alignment: .bottom) {
                        VStack(alignment: .leading, spacing: 0) {
                            Text(it.name).font(.system(size: 13.5, weight: .semibold))
                            Text(it.limit).font(.system(size: 10.5)).opacity(0.6)
                        }
                        Spacer()
                        Text(it.value).font(.system(size: 18, weight: .semibold)).foregroundColor(redText)
                    }
                    .padding(.top, i == 0 ? 2 : 8)
                    if !it.causes.isEmpty {
                        Text("Likely cause").font(.system(size: 10, weight: .semibold)).opacity(0.7).padding(.top, 3)
                        ForEach(it.causes, id: \.self) { cause in
                            HStack(alignment: .firstTextBaseline, spacing: 5) {
                                Text("\u{2022}").foregroundColor(red)
                                Text(cause).font(.system(size: 11.5)).fixedSize(horizontal: false, vertical: true)
                            }
                        }
                    }
                }
                Text("Click to open the widget" + (c.hovering ? "" : "  \u{00B7}  closes in \(c.remaining) s"))
                    .font(.system(size: 10.5)).opacity(0.6).padding(.top, 5)
            }
            .padding(.horizontal, 12).padding(.vertical, 9)
        }
        .frame(width: 340, alignment: .leading)
        .background(VisualEffect())
        .clipShape(RoundedRectangle(cornerRadius: 10))
        .overlay(RoundedRectangle(cornerRadius: 10).stroke(red.opacity(0.75), lineWidth: 1))
        .contentShape(Rectangle())
        .onTapGesture { c.onClick(); c.close() }
        .onHover { h in c.hovering = h; if !h && c.remaining < 5 { c.remaining = 5 } }
    }
}

/// the pop-up never becomes the active window, so the first click must count (not just focus it)
final class FirstClickHostingView<V: View>: NSHostingView<V> {
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
}

/// the system's translucent material behind the pop-up (follows light / dark mode)
struct VisualEffect: NSViewRepresentable {
    func makeNSView(context: Context) -> NSVisualEffectView {
        let v = NSVisualEffectView()
        v.material = .hudWindow; v.blendingMode = .behindWindow; v.state = .active
        return v
    }
    func updateNSView(_ nsView: NSVisualEffectView, context: Context) {}
}
