// The widget's layout (SwiftUI). Follows the system light/dark appearance automatically.
import SwiftUI

final class AppModel: ObservableObject {
    @Published var thresholds = Thresholds.load()
    @Published var showCores = false
    @Published var showTopApps = false
    @Published var showTopCpu = false
    @Published var showBatDetail = false
    @Published var showDiskDetail = false
    @Published var showWifiDetail = false
    @Published var blink = false
    @Published var twoColumns = false        // vertical layout: wrap into a second column when one would be taller than the screen
    @Published var horizontal = UserDefaults.standard.bool(forKey: "horizontalLayout") {   // cards side by side
        didSet { UserDefaults.standard.set(horizontal, forKey: "horizontalLayout") }
    }
    /// chart lines the user switched off by clicking the legend (saved): cpu, load, bat, disk, read, write
    @Published var hiddenLines: Set<String> = Set(UserDefaults.standard.stringArray(forKey: "hiddenChartLines") ?? []) {
        didSet { UserDefaults.standard.set(Array(hiddenLines).sorted(), forKey: "hiddenChartLines") }
    }
    /// cards switched off from the right-click menu (saved): cpu, bat, disk, chart, mem
    @Published var hiddenCards: Set<String> = Set(UserDefaults.standard.stringArray(forKey: "hiddenCards") ?? []) {
        didSet { UserDefaults.standard.set(Array(hiddenCards).sorted(), forKey: "hiddenCards") }
    }
    func toggleCard(_ key: String) { if hiddenCards.contains(key) { hiddenCards.remove(key) } else { hiddenCards.insert(key) } }

    // size, changed with the corner grip (saved); wide enough and the cards unfold, narrower and they fold again
    static let minCardWidth: CGFloat = 240, maxCardWidth: CGFloat = 560, minPlotHeight: CGFloat = 100, maxPlotHeight: CGFloat = 420
    static let unfoldWidth: CGFloat = 320
    /// size presets (right-click > Size)
    static let presets: [(name: String, width: CGFloat, plot: CGFloat)] = [("Compact", 240, 100), ("Standard", 290, 150), ("Expanded", 400, 220)]
    var setWeather: (Bool) -> Void = { _ in }
    @Published var cardWidth: CGFloat = AppModel.clamp(UserDefaults.standard.double(forKey: "cardWidth"), minCardWidth, maxCardWidth)
    @Published var plotHeight: CGFloat = AppModel.clamp(UserDefaults.standard.double(forKey: "plotHeight"), minPlotHeight, maxPlotHeight)
    private var unfolded: Bool?
    static func clamp(_ v: Double, _ lo: CGFloat, _ hi: CGFloat) -> CGFloat { max(lo, min(hi, CGFloat(v))) }

    func resize(width: CGFloat, plot: CGFloat) {
        cardWidth = max(AppModel.minCardWidth, min(AppModel.maxCardWidth, width))
        plotHeight = max(AppModel.minPlotHeight, min(AppModel.maxPlotHeight, plot))
        applyUnfold()
    }
    func saveSize() {
        UserDefaults.standard.set(Double(cardWidth), forKey: "cardWidth")
        UserDefaults.standard.set(Double(plotHeight), forKey: "plotHeight")
    }
    func applyUnfold() {
        let wide = cardWidth >= AppModel.unfoldWidth
        if unfolded != wide && (unfolded != nil || wide) {
            showCores = wide; showBatDetail = wide; showDiskDetail = wide; showWifiDetail = wide; showTopApps = wide
        }
        unfolded = wide
    }

    func toggleLine(_ key: String) { if hiddenLines.contains(key) { hiddenLines.remove(key) } else { hiddenLines.insert(key) } }
    @Published var maxWidth: CGFloat = 10_000   // widest the content may be (screen width minus margins), set by AppDelegate
    var maxHeight: CGFloat = 10_000          // tallest the content may be (screen height minus margins), set by AppDelegate
    var openThresholds: () -> Void = {}
    var showBatteryInfo: () -> Void = {}
    var toggleOnTop: () -> Void = {}
    var isOnTop: () -> Bool = { true }
    var quit: () -> Void = {}
    var hide: () -> Void = {}
    var openLogs: () -> Void = {}
    var onSize: (CGSize) -> Void = { _ in }
    var onLayoutChange: () -> Void = {}
    private var blinkTimer: Timer?

    init() {
        blinkTimer = Timer.scheduledTimer(withTimeInterval: 0.5, repeats: true) { [weak self] _ in self?.blink.toggle() }
    }

    /// one column -> two when the single column is too tall; back to one when both columns would fit (with a margin,
    /// so it doesn't flip back and forth)
    func evaluate(singleHeight: CGFloat) {
        if !twoColumns && singleHeight > maxHeight { twoColumns = true }
    }
    func evaluate(columnA: CGFloat, columnB: CGFloat) {
        if twoColumns && columnA + columnB + 5 <= maxHeight - 40 { twoColumns = false }
    }
    func setLayout(horizontal h: Bool) {
        guard h != horizontal else { return }
        horizontal = h
        onLayoutChange()
    }
}

private struct SizeKey: PreferenceKey {
    static var defaultValue: CGSize = .zero
    static func reduce(value: inout CGSize, nextValue: () -> CGSize) { let n = nextValue(); if n != .zero { value = n } }
}
private struct ColAKey: PreferenceKey {
    static var defaultValue: CGFloat = 0
    static func reduce(value: inout CGFloat, nextValue: () -> CGFloat) { value = max(value, nextValue()) }
}
private struct ColBKey: PreferenceKey {
    static var defaultValue: CGFloat = 0
    static func reduce(value: inout CGFloat, nextValue: () -> CGFloat) { value = max(value, nextValue()) }
}

struct WidgetView: View {
    @ObservedObject var sampler: Sampler
    @ObservedObject var model: AppModel
    @ObservedObject var weather: WeatherService
    @Environment(\.colorScheme) private var scheme
    @State private var colA: CGFloat = 0
    @State private var colB: CGFloat = 0

    private var dark: Bool { scheme == .dark }
    private var th: Thresholds { model.thresholds }
    private var columnWidth: CGFloat { model.cardWidth }
    private func on(_ card: String) -> Bool { !model.hiddenCards.contains(card) }
    private func hasDisk(_ s: Snapshot) -> Bool { s.diskTemp != nil || s.diskReadMBs != nil }
    static let cardNames: [(String, String)] = [("cpu", "CPU"), ("bat", "Battery"), ("disk", "Disk"), ("wifi", "Wi-Fi"), ("chart", "Chart"), ("mem", "Memory and storage")]

    /// the cards in display order (those switched on that have something to show)
    private func cards(_ s: Snapshot) -> [AnyView] {
        var v: [AnyView] = []
        if on("cpu") { v.append(AnyView(cpuRow(s))) }
        if on("bat") && s.hasBattery { v.append(AnyView(batteryCard(s))) }
        if on("disk") && hasDisk(s) { v.append(AnyView(diskCard(s))) }
        if on("wifi") && s.wifi.hasAdapter { v.append(AnyView(wifiCard(s))) }
        if on("chart") { v.append(AnyView(plotCard(s))) }
        if on("mem") { v.append(AnyView(memoryCard(s))) }
        return v
    }

    var body: some View {
        let s = sampler.snapshot
        VStack(alignment: .leading, spacing: 6) {
          header
          Group {
            if model.horizontal {
                // side by side; as many per row as fit on the screen, the rest wrap into the next row
                let all = cards(s)
                let perRow = max(1, Int((model.maxWidth + 8) / (columnWidth + 8)))
                VStack(alignment: .leading, spacing: 5) {
                    ForEach(Array(stride(from: 0, to: all.count, by: perRow)), id: \.self) { start in
                        HStack(alignment: .top, spacing: 8) {
                            ForEach(start..<min(start + perRow, all.count), id: \.self) { i in
                                all[i].frame(width: columnWidth, alignment: .topLeading)
                            }
                        }
                    }
                }
            } else if model.twoColumns {
                HStack(alignment: .top, spacing: 8) {
                    VStack(alignment: .leading, spacing: 5) {
                        if on("cpu") { cpuRow(s) }
                        if on("bat") && s.hasBattery { batteryCard(s) }
                        if on("disk") && hasDisk(s) { diskCard(s) }
                        if on("wifi") && s.wifi.hasAdapter { wifiCard(s) }
                    }
                    .frame(width: columnWidth, alignment: .topLeading)
                    .background(GeometryReader { g in Color.clear.preference(key: ColAKey.self, value: g.size.height) })
                    VStack(alignment: .leading, spacing: 5) {
                        if on("chart") { plotCard(s) }
                        if on("mem") { memoryCard(s) }
                    }
                    .frame(width: columnWidth, alignment: .topLeading)
                    .background(GeometryReader { g in Color.clear.preference(key: ColBKey.self, value: g.size.height) })
                }
                .onPreferenceChange(ColAKey.self) { colA = $0; model.evaluate(columnA: colA, columnB: colB) }
                .onPreferenceChange(ColBKey.self) { colB = $0; model.evaluate(columnA: colA, columnB: colB) }
            } else {
                VStack(alignment: .leading, spacing: 5) {
                    ForEach(Array(cards(s).enumerated()), id: \.offset) { _, c in c }
                }
                .frame(width: columnWidth, alignment: .topLeading)
            }
          }
        }
        .padding(.horizontal, 10).padding(.top, 7).padding(.bottom, 10)
        .fixedSize()
        .background(GeometryReader { g in Color.clear.preference(key: SizeKey.self, value: g.size) })
        .onPreferenceChange(SizeKey.self) { size in
            if !model.twoColumns && !model.horizontal { model.evaluate(singleHeight: size.height - 17 - 26) }   // minus padding and header strip
            model.onSize(size)
        }
        .contextMenu {
            Button("Thresholds (temperature, CPU load, disk)\u{2026}") { model.openThresholds() }
            Button("Open Logs Folder (24-hour CSV)") { model.openLogs() }
            Button("Battery sensor info") { model.showBatteryInfo() }
            Divider()
            Menu("Cards") {
                ForEach(WidgetView.cardNames, id: \.0) { key, name in
                    Button((on(key) ? "\u{2713} " : "") + name) { model.toggleCard(key) }
                }
            }
            Menu("Size") {
                ForEach(Array(AppModel.presets.enumerated()), id: \.offset) { _, p in
                    Button("\(p.name)  (\(Int(p.width)) pt cards, \(Int(p.plot)) pt chart)") { model.resize(width: p.width, plot: p.plot); model.saveSize() }
                }
            }
            Button((weather.enabled ? "\u{2713} " : "") + "Outdoor weather (uses the internet)") { model.setWeather(!weather.enabled) }
            Divider()
            Button((model.horizontal ? "" : "\u{2713} ") + "Vertical layout") { model.setLayout(horizontal: false) }
            Button((model.horizontal ? "\u{2713} " : "") + "Horizontal layout") { model.setLayout(horizontal: true) }
            Divider()
            Button(model.isOnTop() ? "\u{2713} Always on top" : "Always on top") { model.toggleOnTop() }
            Button("Hide (keeps running in the menu bar)") { model.hide() }
            Button("Quit Laptop Widget") { model.quit() }
        }
    }

    /// header: one slim line - local time and date | outdoor temperature and humidity (place and details in the tooltip)
    private var header: some View {
        let now = Date()
        let w = weather.info
        return HStack(alignment: .firstTextBaseline, spacing: 6) {
            Text(now.formatted(date: .omitted, time: .shortened)).font(.system(size: 15, weight: .semibold))
            Text(now.formatted(.dateTime.weekday(.abbreviated).day().month(.abbreviated))).font(.system(size: 10)).opacity(0.65)
            Spacer()
            if weather.enabled {
            HStack(alignment: .firstTextBaseline, spacing: 4) {
                if let w = w, w.updated != .distantPast {
                    Image(systemName: w.symbol).font(.system(size: 11))
                    Text(String(format: "%.0f \u{00B0}C", w.tempC)).font(.system(size: 13, weight: .semibold))
                    Text("\u{1F4A7}\(Int(w.humidity.rounded()))%").font(.system(size: 10)).opacity(0.65)
                } else {
                    Text(w?.error != nil ? "weather unavailable" : "weather\u{2026}").font(.system(size: 10)).opacity(0.65)
                }
            }
            .help(weatherTooltip(w))
            }
        }
        .padding(.horizontal, 2)
    }
    private func weatherTooltip(_ w: WeatherInfo?) -> String {
        guard let w = w, w.updated != .distantPast else { return w?.error ?? "Getting your location and the weather\u{2026}" }
        let f = DateFormatter(); f.dateFormat = "HH:mm"
        return String(format: "%@, %.1f \u{00B0}C (feels like %.1f \u{00B0}C), humidity %.0f%%", w.description, w.tempC, w.feelsLikeC, w.humidity) +
            (w.place.map { "\n\($0)" + ((w.region ?? "").isEmpty ? "" : ", \(w.region!)") } ?? "") +
            "\nLocation: \(w.locationSource)\nWeather: Open-Meteo, nearest grid point \u{00B7} updated \(f.string(from: w.updated)) (every 15 min)" +
            (w.error.map { "\nLast refresh failed: \($0)" } ?? "")
    }

    private func plotCard(_ s: Snapshot) -> some View {
        card {
            VStack(alignment: .leading, spacing: 4) {
                HStack(spacing: 6) {
                    Text("5 MIN").font(.system(size: 10, weight: .semibold)).opacity(0.75).help("Last 5 minutes, one point every 5 seconds")
                    Spacer()
                    Text("click a line to hide or show it").font(.system(size: 9)).opacity(0.45)
                }
                // one entry per line; click to hide / show it (remembered). Swatches use exactly the line colours.
                LegendFlow(spacing: 9) {
                    legendItem("cpu", AnyShapeStyle(Heat.cpuGradient), "CPU")
                    legendItem("load", AnyShapeStyle(Heat.loadViolet), "load")
                    if s.batTemp != nil { legendItem("bat", AnyShapeStyle(Heat.batteryBlue), "bat") }
                    if s.diskTemp != nil { legendItem("disk", AnyShapeStyle(Heat.diskPink), "disk") }
                    if s.diskReadMBs != nil {
                        legendItem("read", AnyShapeStyle(Heat.ioTeal), "read")
                        legendItem("write", AnyShapeStyle(Heat.ioTeal), "write", dashed: true)
                    }
                }
                PlotView(snapshot: s, thresholds: th, hidden: model.hiddenLines).frame(height: model.plotHeight)
                if s.cpuTemp == nil {
                    Text("CPU temperature: \(s.cpuSource)").font(.system(size: 9)).opacity(0.65)
                }
            }
        }
    }

    private func legendItem(_ key: String, _ style: AnyShapeStyle, _ text: String, dashed: Bool = false) -> some View {
        let on = !model.hiddenLines.contains(key)
        return HStack(spacing: 4) {
            if dashed {
                HStack(spacing: 1.5) { ForEach(0..<3, id: \.self) { _ in Rectangle().fill(style).frame(width: 3, height: 2.5) } }.frame(width: 12)
            } else {
                RoundedRectangle(cornerRadius: 1).fill(style).frame(width: 12, height: 3)
            }
            Text(text).font(.system(size: 10)).strikethrough(!on).opacity(0.8)
        }
        .opacity(on ? 1 : 0.4)
        .contentShape(Rectangle())
        .onTapGesture { model.toggleLine(key) }
        .help((on ? "Hide " : "Show ") + "this line on the chart")
    }

    private func legendSwatch(_ style: AnyShapeStyle, _ text: String) -> some View {
        HStack(spacing: 4) {
            RoundedRectangle(cornerRadius: 1).fill(style).frame(width: 12, height: 3)
            Text(text).font(.system(size: 10)).opacity(0.75)
        }
    }

    // MARK: rows

    private func cpuRow(_ s: Snapshot) -> some View {
        card {
            VStack(alignment: .leading, spacing: 7) {
                HStack(spacing: 6) {
                    Circle().fill(s.cpuTemp.map { Heat.color($0, th.cpuElevated, th.cpuCritical) } ?? .gray).frame(width: 8, height: 8)
                    Text("CPU").font(.system(size: 10, weight: .semibold)).opacity(0.75)
                    Text(model.showCores ? "\u{25BE}" : "\u{25B8}").font(.system(size: 10)).opacity(0.55)
                    Spacer()
                    if let c = s.cpuTemp {
                        Text(String(format: "%.1f \u{00B0}C", c)).font(.system(size: 17, weight: .semibold))
                            .foregroundColor(Heat.text(c, th.cpuElevated, th.cpuCritical, dark: dark))
                        pill(Level.of(c, th.cpuElevated, th.cpuCritical), Heat.color(c, th.cpuElevated, th.cpuCritical))
                    } else {
                        Text("--.- \u{00B0}C").font(.system(size: 17, weight: .semibold))
                        pill(nil, .gray)
                    }
                }
                // collapsed: load and throttling (macOS thermal pressure); a warning when an app keeps the CPU busy
                HStack(spacing: 4) {
                    Text("Load").font(.system(size: 11)).opacity(0.7)
                    Text(s.cpuLoad.map { String(format: "%.0f%%", $0) } ?? "--").font(.system(size: 13, weight: .semibold))
                        .foregroundColor(s.cpuLoad.map { loadColor($0) } ?? .primary)
                    Spacer()
                    throttleLabel(s)
                }
                .padding(.leading, 14)
                if let f = s.flaggedApps.first {
                    Text("\u{26A0} \(f.name) high CPU \(minutes(f.highForSec)) \u{00B7} \(Int(f.avgPercent.rounded()))%" +
                         (s.flaggedApps.count > 1 ? "  +\(s.flaggedApps.count - 1) more" : ""))
                        .font(.system(size: 10, weight: .semibold)).foregroundColor(Heat.amber.color).lineLimit(1).padding(.leading, 14)
                        .help(s.flaggedApps.map { "\($0.name): high for \(minutes($0.highForSec)), 2-min average \(Int($0.avgPercent.rounded()))% of the CPU" }.joined(separator: "\n"))
                }
                if model.showCores {
                    if !s.cores.isEmpty {
                        LazyVGrid(columns: Array(repeating: GridItem(.flexible(), alignment: .leading), count: min(4, s.cores.count)), alignment: .leading, spacing: 4) {
                            ForEach(s.cores) { core in
                                VStack(alignment: .leading, spacing: 0) {
                                    Text(shortName(core.name)).font(.system(size: 9)).opacity(0.6).lineLimit(1)
                                    Text(String(format: "%.0f\u{00B0}", core.value)).font(.system(size: 13, weight: .semibold))
                                        .foregroundColor(Heat.text(core.value, th.cpuElevated, th.cpuCritical, dark: dark))
                                }
                            }
                        }
                        Text("median of \(s.cores.count) sensors \u{00B7} 5 s steps \u{00B7} \(s.cpuSource)").font(.system(size: 9)).opacity(0.55).lineLimit(1)
                    }
                    Text("Thermal pressure: \(s.thermalState)" + (s.thermalPct > 0 ? String(format: " (throttled %.0f%% of the last 30 s)", s.thermalPct) : "") +
                         (s.lowPowerMode ? "\nLow Power Mode is on: macOS limits CPU speed" : ""))
                        .font(.system(size: 9)).opacity(0.7).fixedSize(horizontal: false, vertical: true)
                    Text("TOP CPU USERS").font(.system(size: 9, weight: .semibold)).opacity(0.7).padding(.top, 4)
                    let rows = Array((s.topCpu + s.flaggedApps.filter { f in !s.topCpu.contains { $0.name == f.name } }).prefix(5))
                    ForEach(Array(rows.enumerated()), id: \.offset) { i, a in
                        HStack {
                            Text((a.flagged ? "\u{26A0} " : "\(i + 1). ") + a.name + (a.count > 1 ? "  (x\(a.count))" : ""))
                                .font(.system(size: 10.5)).lineLimit(1)
                                .foregroundColor(a.flagged ? Heat.amber.color : .primary)
                            Spacer()
                            Text(String(format: a.percent < 10 ? "%.1f%%" : "%.0f%%", a.percent)).font(.system(size: 10.5)).opacity(0.85)
                        }
                        .help(a.flagged ? "High CPU for \(minutes(a.highForSec)), 2-min average \(Int(a.avgPercent.rounded()))%" : "")
                    }
                    Text("Counts your own apps; macOS keeps system processes private.").font(.system(size: 8.5)).opacity(0.5)
                }
            }
        }
        .contentShape(Rectangle())
        .onTapGesture { model.showCores.toggle() }
        .help("Click to show / hide sensors and top CPU users")
    }

    @ViewBuilder
    private func throttleLabel(_ s: Snapshot) -> some View {
        if s.thermalPct > 0 {
            Text(String(format: "\u{26A0} Thermal throttling %.0f%%", s.thermalPct)).font(.system(size: 10, weight: .semibold)).foregroundColor(Heat.red.color)
        } else if s.lowPowerMode {
            Text("\u{26A0} Low Power Mode").font(.system(size: 10, weight: .semibold)).foregroundColor(Heat.amber.color)
        } else if s.thermalState == "fair" {
            Text("Thermal pressure: fair").font(.system(size: 10, weight: .semibold)).foregroundColor(Heat.amber.color)
        } else {
            Text("\u{2713} Not throttling").font(.system(size: 10, weight: .semibold)).foregroundColor(Heat.green.color)
        }
    }

    private func minutes(_ sec: Double) -> String { sec >= 60 ? "\(Int(sec / 60)) min" : "\(Int(sec)) s" }

    /// battery: temperature, charge % and state; click for volts / amps / watts and max charge vs. design capacity
    private func batteryCard(_ s: Snapshot) -> some View {
        let (state, stateColor, amps): (String, Color, Double) = {
            if s.charging { return ("\u{25B2} Charging", dark ? Color(red: 0.42, green: 0.80, blue: 0.37) : Color(red: 0.06, green: 0.48, blue: 0.06), abs(s.amps)) }
            if s.onAC { return (s.fullyCharged ? "\u{26A1} Plugged in \u{00B7} full" : "\u{26A1} Plugged in \u{00B7} not charging",
                                dark ? Color(red: 0.38, green: 0.80, blue: 1) : Color(red: 0, green: 0.37, blue: 0.72), 0) }
            return ("\u{25BC} Discharging", dark ? Color(red: 0.99, green: 0.88, blue: 0) : Color(red: 0.62, green: 0.36, blue: 0), abs(s.amps))
        }()
        let pct = s.percent ?? 0
        let levelColor = pct <= 15 ? Heat.red.color : (pct <= 30 ? Heat.amber.color : Heat.green.color)
        return card {
            VStack(alignment: .leading, spacing: 3) {
                HStack(spacing: 6) {
                    Circle().fill(Heat.batteryBlue).frame(width: 8, height: 8)
                    Text("BATTERY").font(.system(size: 10, weight: .semibold)).opacity(0.75)
                    Text(model.showBatDetail ? "\u{25BE}" : "\u{25B8}").font(.system(size: 10)).opacity(0.55)
                    Spacer()
                    if let bt = s.batTemp {
                        Text(String(format: "%.1f \u{00B0}C", bt)).font(.system(size: 17, weight: .semibold))
                            .foregroundColor(Heat.text(bt, th.batElevated, th.batCritical, dark: dark))
                        pill(Level.of(bt, th.batElevated, th.batCritical), Heat.color(bt, th.batElevated, th.batCritical))
                    }
                }
                HStack(spacing: 7) {
                    Text(s.percent.map { String(format: "%.0f%%", $0) } ?? "--%").font(.system(size: 13, weight: .semibold))
                    ZStack(alignment: .leading) {
                        Capsule().fill(Color.primary.opacity(dark ? 0.15 : 0.12))
                        Capsule().fill(levelColor).frame(width: 42 * CGFloat(pct / 100))
                    }
                    .frame(width: 42, height: 6)
                    Spacer()
                    Text(state).font(.system(size: 10, weight: .semibold)).foregroundColor(stateColor)
                }
                .padding(.leading, 14)

                if model.showBatDetail {
                    HStack {
                        stat(String(format: "%.2f", s.voltage), "volts")
                        stat(String(format: "%.2f", amps), "amps")
                        stat(String(format: "%.1f", amps * s.voltage), "watts")
                    }
                    .padding(.top, 5)
                    if let h = s.healthPct, let d = s.designCapacity, let m = s.maxCapacity {
                        let hc = h >= 80 ? Heat.green.color : (h >= 60 ? Heat.amber.color : Heat.red.color)
                        HStack {
                            Text("Max charge vs. design").font(.system(size: 10.5, weight: .semibold))
                            Spacer()
                            Text(String(format: "%.1f%%", h)).font(.system(size: 10.5, weight: .semibold)).foregroundColor(hc)
                        }
                        .padding(.top, 4)
                        GeometryReader { g in
                            ZStack(alignment: .leading) {
                                Capsule().fill(Color.primary.opacity(dark ? 0.15 : 0.12))
                                Capsule().fill(hc).frame(width: g.size.width * CGFloat(min(1, h / 100)))
                            }
                        }
                        .frame(height: 6)
                        Text("holds \(m) mAh of its \(d) mAh design" + (h > 100 ? " (above rating: normal for a healthy battery)" : "") +
                             (s.cycleCount.map { "  \u{00B7}  \($0) cycles" } ?? ""))
                            .font(.system(size: 9)).opacity(0.55).fixedSize(horizontal: false, vertical: true)
                    } else {
                        Text("This battery does not report its design capacity.").font(.system(size: 9)).opacity(0.55)
                    }
                }
            }
        }
        .contentShape(Rectangle())
        .onTapGesture { model.showBatDetail.toggle() }
        .help("Click to show / hide details. Temperature source: \(s.batSource)")
    }

    /// SSD temperature (hottest flash sensor); click for each sensor
    private static let wifiColor = Color(red: 0x9F / 255.0, green: 0xA8 / 255.0, blue: 1.0)

    /// Wi-Fi: name and live download / upload; click for the connection and router details
    private func wifiCard(_ s: Snapshot) -> some View {
        let w = s.wifi
        let mbps: (Double) -> String = { v in v <= 0 ? "0" : String(format: v < 10 ? "%.1f" : "%.0f", v) }
        return card {
            VStack(alignment: .leading, spacing: 3) {
                HStack(spacing: 6) {
                    Circle().fill(WidgetView.wifiColor).frame(width: 8, height: 8)
                    Text("WI-FI").font(.system(size: 10, weight: .semibold)).opacity(0.75)
                    Text(model.showWifiDetail ? "\u{25BE}" : "\u{25B8}").font(.system(size: 10)).opacity(0.55)
                    Spacer()
                    if w.connected {
                        Text("\u{2193} " + (w.downMbps.map(mbps) ?? "--") + "   \u{2191} " + (w.upMbps.map(mbps) ?? "--"))
                            .font(.system(size: 15, weight: .semibold)).foregroundColor(WidgetView.wifiColor)
                            .help("Download and upload: what this Mac is using right now over Wi-Fi (not a speed test)")
                        Text("Mbps").font(.system(size: 10)).opacity(0.6)
                    } else {
                        Text("off").font(.system(size: 17, weight: .semibold))
                    }
                }
                HStack {
                    Text(w.connected ? (w.name ?? "Wi-Fi network") : "not connected").font(.system(size: 12, weight: .semibold)).lineLimit(1)
                        .help(w.name == nil && w.connected ? "macOS shows the network name only to apps with Location permission" : "Wi-Fi network name")
                    Spacer()
                    if let q = w.signal {
                        let bars = q >= 80 ? 4 : q >= 55 ? 3 : q >= 30 ? 2 : q > 0 ? 1 : 0
                        Text(String(repeating: "\u{25AE}", count: bars) + String(repeating: "\u{25AF}", count: 4 - bars))
                            .font(.system(size: 11)).opacity(0.85).help("Signal \(q)%")
                    }
                }
                .padding(.leading, 14)
                if model.showWifiDetail && w.connected {
                    HStack {
                        stat(w.linkMbps.map(mbps) ?? "--", "link speed, Mbps").foregroundColor(WidgetView.wifiColor)
                        stat(w.noise.flatMap { n in w.rssi.map { "\($0 - n) dB" } } ?? "--", "signal-to-noise")
                    }
                    .padding(.leading, 14).padding(.top, 2)
                    let conn = [w.signal.map { "signal \($0)%" + (w.rssi.map { " (\($0) dBm)" } ?? "") }, w.band, w.channel.map { "channel \($0)" },
                                w.widthMHz.map { "\($0) MHz wide" }].compactMap { $0 }
                    let link = [w.generation.map { "connected with \($0)" }, w.security].compactMap { $0 }
                    let r = w.router
                    let who: String? = {
                        guard let r = r else { return nil }
                        if let mk = r.maker, let md = r.model, md.range(of: mk, options: .caseInsensitive) == nil { return mk + " " + md }
                        return r.model ?? r.maker
                    }()
                    let caps = [r?.generation, r?.streams.map { "\($0) antenna stream" + ($0 == 1 ? "" : "s") }, r?.maxWidthMHz.map { "up to \($0) MHz" }].compactMap { $0 }
                    Text(([
                        "link speed = the most this connection allows right now (not your internet speed)",
                        conn.isEmpty ? nil : conn.joined(separator: " \u{00B7} "),
                        link.isEmpty ? nil : link.joined(separator: " \u{00B7} "),
                        who.map { "router: \($0)" },
                        caps.isEmpty ? nil : ((who != nil ? "it supports " : "router supports ") + caps.joined(separator: " \u{00B7} ")),
                        r != nil && who == nil ? "router model: not broadcast by this router" : nil,
                        w.name == nil ? "macOS shows the network name and router details only to apps with Location permission (turn on Outdoor weather, or allow Location in System Settings > Privacy & Security)" : nil,
                        w.interfaceName.map { "interface \($0)" }
                    ] as [String?]).compactMap { $0 }.joined(separator: "\n"))
                        .font(.system(size: 9)).opacity(0.6).fixedSize(horizontal: false, vertical: true).padding(.leading, 14)
                }
            }
        }
        .contentShape(Rectangle())
        .onTapGesture { model.showWifiDetail.toggle() }
        .help("Click to show / hide connection and router details")
    }

    private func diskCard(_ s: Snapshot) -> some View {
        card {
            VStack(alignment: .leading, spacing: 3) {
                HStack(spacing: 6) {
                    Circle().fill(Heat.diskPink).frame(width: 8, height: 8)
                    Text("DISK").font(.system(size: 10, weight: .semibold)).opacity(0.75)
                    Text(model.showDiskDetail ? "\u{25BE}" : "\u{25B8}").font(.system(size: 10)).opacity(0.55)
                    Spacer()
                    if let d = s.diskTemp {
                        Text(String(format: "%.0f \u{00B0}C", d)).font(.system(size: 17, weight: .semibold))
                            .foregroundColor(Heat.text(d, th.diskElevated, th.diskCritical, dark: dark))
                        pill(Level.of(d, th.diskElevated, th.diskCritical), Heat.color(d, th.diskElevated, th.diskCritical))
                    }
                }
                if model.showDiskDetail, let r = s.diskReadMBs, let w = s.diskWriteMBs {
                    HStack {
                        stat(mbs(r), "read MB/s").foregroundColor(Heat.ioTeal)
                        stat(mbs(w), "write MB/s").foregroundColor(Heat.ioTeal)
                    }
                    .padding(.leading, 14).padding(.top, 2)
                    Text("speeds this second; the chart shows 5-second averages").font(.system(size: 9)).opacity(0.55).padding(.leading, 14)
                }
                if model.showDiskDetail {
                    if s.diskSensors.count > 1 {
                        LazyVGrid(columns: Array(repeating: GridItem(.flexible(), alignment: .leading), count: min(4, s.diskSensors.count)), alignment: .leading, spacing: 4) {
                            ForEach(s.diskSensors) { d in
                                VStack(alignment: .leading, spacing: 0) {
                                    Text(d.name.replacingOccurrences(of: " temp", with: "")).font(.system(size: 9)).opacity(0.6).lineLimit(1)
                                    Text(String(format: "%.0f\u{00B0}", d.value)).font(.system(size: 13, weight: .semibold))
                                        .foregroundColor(Heat.text(d.value, th.diskElevated, th.diskCritical, dark: dark))
                                }
                            }
                        }
                        .padding(.leading, 14)
                    }
                    Text("\(s.diskSource) \u{00B7} 5 s steps. SSDs slow themselves down when they get too hot (usually 70-80 \u{00B0}C).")
                        .font(.system(size: 9)).opacity(0.55).fixedSize(horizontal: false, vertical: true).padding(.leading, 14)
                }
            }
        }
        .contentShape(Rectangle())
        .onTapGesture { model.showDiskDetail.toggle() }
        .help("Click to show / hide details. Source: \(s.diskSource)")
    }

    private func mbs(_ v: Double) -> String { v == 0 ? "0" : String(format: v < 10 ? "%.1f" : "%.0f", v) }

    /// CPU load colour from the user's load thresholds (green -> amber at ELEVATED -> red at CRITICAL)
    private func loadColor(_ pct: Double) -> Color { Heat.color(pct, th.loadElevated, th.loadCritical) }


    private func memoryCard(_ s: Snapshot) -> some View {
        card {
            VStack(alignment: .leading, spacing: 4) {
                Text("\u{25A0} MEMORY").font(.system(size: 10, weight: .semibold)).opacity(0.75)
                bar("RAM", used: s.ramUsedGB, total: s.ramTotalGB)
                Text((model.showTopApps ? "\u{25BE}" : "\u{25B8}") + " TOP MEMORY USERS").font(.system(size: 9)).opacity(0.7)
                    .contentShape(Rectangle()).onTapGesture { model.showTopApps.toggle() }
                    .help("Click to show / hide. Counts your own apps; macOS keeps system processes private.")
                if model.showTopApps {
                    ForEach(Array(s.topApps.enumerated()), id: \.offset) { i, a in
                        HStack {
                            Text("\(i + 1). \(a.name)" + (a.count > 1 ? "  (x\(a.count))" : "")).font(.system(size: 10.5)).lineLimit(1)
                            Spacer()
                            Text(a.bytes >= 1_073_741_824 ? String(format: "%.2f GB", Double(a.bytes) / 1_073_741_824)
                                                          : String(format: "%.0f MB", Double(a.bytes) / 1_048_576)).font(.system(size: 10.5)).opacity(0.85)
                        }
                    }
                }
                bar("Storage", used: s.diskUsedGB, total: s.diskTotalGB).padding(.top, 2)
            }
        }
    }

    // MARK: pieces

    private func card<C: View>(@ViewBuilder _ content: () -> C) -> some View {
        content()
            .padding(.horizontal, 9).padding(.vertical, 5)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(RoundedRectangle(cornerRadius: 8).fill(dark ? Color.white.opacity(0.05) : Color.white.opacity(0.7)))
            .overlay(RoundedRectangle(cornerRadius: 8).stroke(Color.primary.opacity(0.07), lineWidth: 1))
    }

    private func pill(_ level: Level?, _ color: Color) -> some View {
        Text(level?.rawValue ?? "NO DATA").font(.system(size: 9.5, weight: .bold)).foregroundColor(Color(white: 0.06))
            .padding(.horizontal, 7).padding(.vertical, 1)
            .background(Capsule().fill(color))
            .opacity(level == .critical ? (model.blink ? 1 : 0.45) : (level == nil ? 0.6 : 1))
    }

    private func legend(color: Color, text: String) -> some View {
        HStack(spacing: 4) {
            RoundedRectangle(cornerRadius: 1).fill(color).frame(width: 10, height: 2.5)
            Text(text).font(.system(size: 10)).opacity(0.75)
        }
    }

    private func stat(_ value: String, _ unit: String) -> some View {
        VStack(alignment: .leading, spacing: 0) {
            Text(value).font(.system(size: 16, weight: .semibold))
            Text(unit).font(.system(size: 9)).opacity(0.6)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private func bar(_ label: String, used: Double, total: Double) -> some View {
        let frac = total > 0 ? max(0, min(1, used / total)) : 0
        let col: Color = frac < 0.6 ? Heat.green.color
            : (frac < 0.8 ? Heat.green.mix(Heat.amber, (frac - 0.6) / 0.2).color : Heat.amber.mix(Heat.red, (frac - 0.8) / 0.15).color)
        return VStack(spacing: 2) {
            HStack {
                Text(label).font(.system(size: 11, weight: .semibold))
                Spacer()
                Text(String(format: "%.1f / %.0f GB  (%.0f%%)", used, total, frac * 100)).font(.system(size: 11))
            }
            GeometryReader { g in
                ZStack(alignment: .leading) {
                    Capsule().fill(Color.primary.opacity(dark ? 0.15 : 0.12))
                    Capsule().fill(col).frame(width: g.size.width * frac)
                }
            }
            .frame(height: 6)
        }
    }

    private func shortName(_ n: String) -> String {
        n.replacingOccurrences(of: "PMU ", with: "").replacingOccurrences(of: " MTR Temp Sensor", with: "")
    }

    private func footer(_ s: Snapshot) -> String {
        let state = s.charging ? "charging" : (s.onAC ? (s.fullyCharged ? "on AC, full" : "on AC, not charging") : (s.hasBattery ? "on battery" : "no battery"))
        let cycles = s.cycleCount.map { "  |  \($0) cycles" } ?? ""
        let f = DateFormatter(); f.dateFormat = "HH:mm:ss"
        return state + cycles + "  |  updated " + f.string(from: s.updated)
    }
}

/// lays its children out left to right, wrapping onto the next line when the row is full (the chart legend)
struct LegendFlow: Layout {
    var spacing: CGFloat = 8
    var lineSpacing: CGFloat = 2

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        let maxW = proposal.width ?? .infinity
        var x: CGFloat = 0, y: CGFloat = 0, lineH: CGFloat = 0, widest: CGFloat = 0
        for v in subviews {
            let sz = v.sizeThatFits(.unspecified)
            if x > 0 && x + sz.width > maxW { y += lineH + lineSpacing; x = 0; lineH = 0 }
            x += sz.width + spacing; lineH = max(lineH, sz.height); widest = max(widest, x - spacing)
        }
        return CGSize(width: proposal.width ?? widest, height: y + lineH)
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        var x = bounds.minX, y = bounds.minY, lineH: CGFloat = 0
        for v in subviews {
            let sz = v.sizeThatFits(.unspecified)
            if x > bounds.minX && x + sz.width > bounds.maxX { y += lineH + lineSpacing; x = bounds.minX; lineH = 0 }
            v.place(at: CGPoint(x: x, y: y), proposal: ProposedViewSize(sz))
            x += sz.width + spacing; lineH = max(lineH, sz.height)
        }
    }
}
