// App entry: a floating, borderless panel on the macOS translucent material (follows light/dark mode),
// plus a menu-bar icon. No Dock icon.
// Command line:
//   --demo       simulated temperatures
//   --selftest   no window: sample for 8 seconds, print what was read, exit (used by the GitHub build)
import AppKit
import SwiftUI
import Combine
import ServiceManagement

@main
enum Main {
    static var delegate: AppDelegate?

    static func main() {
        let args = CommandLine.arguments
        if args.contains("--selftest") { SelfTest.run(); return }
        let app = NSApplication.shared
        let d = AppDelegate(demo: args.contains("--demo"))
        delegate = d
        app.delegate = d
        app.setActivationPolicy(.accessory)
        app.run()
    }
}

/// Lets the panel be dragged from anywhere on its background.
final class DraggableHostingView<V: View>: NSHostingView<V> {
    override var mouseDownCanMoveWindow: Bool { true }
}

/// the resize grip: a small AppKit view in one corner (dragging it must not move the window)
final class GripView: NSView {
    var onStart: () -> Void = {}
    var onDrag: (CGFloat, CGFloat) -> Void = { _, _ in }   // dx, dy in screen points since the drag started
    var onEnd: () -> Void = {}
    var flipX = false, flipY = false                          // which corner it's drawn for
    private var start: NSPoint?
    override var mouseDownCanMoveWindow: Bool { false }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
    override func resetCursorRects() { addCursorRect(bounds, cursor: .crosshair) }
    override func mouseDown(with event: NSEvent) { start = NSEvent.mouseLocation; onStart() }
    override func mouseDragged(with event: NSEvent) {
        // measured from where the drag started (screen coordinates), so the grip stays under the pointer even after
        // the size hits its minimum or maximum, and the window moving underneath doesn't feed back into the drag
        let p = NSEvent.mouseLocation
        if let s0 = start { onDrag(p.x - s0.x, p.y - s0.y) }
    }
    override func mouseUp(with event: NSEvent) { start = nil; onEnd() }
    override func draw(_ dirtyRect: NSRect) {
        NSColor.labelColor.withAlphaComponent(0.45).setStroke()
        let b = bounds, path = NSBezierPath()
        path.lineWidth = 1.3; path.lineCapStyle = .round
        // diagonal lines in the bottom-right corner (mirrored for the other corners)
        for k in [9.0, 4.5] as [CGFloat] {
            let a = NSPoint(x: b.maxX - 2, y: b.minY + 2 + k), c = NSPoint(x: b.maxX - 2 - k, y: b.minY + 2)
            path.move(to: a); path.line(to: c)
        }
        var t = AffineTransform()
        if flipX { t.translate(x: b.width, y: 0); t.scale(x: -1, y: 1) }
        if flipY { t.translate(x: 0, y: b.height); t.scale(x: 1, y: -1) }
        path.transform(using: t)
        path.stroke()
    }
}

final class WidgetPanel: NSPanel {
    override var canBecomeKey: Bool { true }
}

final class AppDelegate: NSObject, NSApplicationDelegate, NSWindowDelegate {
    let sampler: Sampler
    let model = AppModel()
    let weather = WeatherService()
    var panel: WidgetPanel!
    var statusItem: NSStatusItem!
    var thresholdsWindow: NSWindow?
    var onTopItem: NSMenuItem!
    var loginItem: NSMenuItem!
    var hiddenItem: NSMenuItem!
    var weatherItem: NSMenuItem!
    let demo: Bool
    var log: CsvLog?
    private var weatherSub: AnyCancellable?
    private var alertSub: AnyCancellable?
    let alerts = CriticalAlerts()
    let popup = AlertPopupController()
    private var pinnedByAlert = false, onTopBeforePin = true

    init(demo: Bool) { self.demo = demo; sampler = Sampler(demo: demo) }

    /// start hidden: only the menu-bar icon shows at launch (click it -> Show / Hide Widget)
    var startHidden: Bool {
        get { UserDefaults.standard.bool(forKey: "startHidden") }
        set { UserDefaults.standard.set(newValue, forKey: "startHidden") }
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        // 24-hour CSV log (not in demo mode); outdoor weather goes into it as it refreshes
        if !demo, let l = CsvLog() {
            log = l
            sampler.log = l
            weatherSub = weather.$info.sink { w in
                l.setOutdoor(w.flatMap { $0.updated == .distantPast ? nil : $0.tempC }, w.flatMap { $0.updated == .distantPast ? nil : $0.humidity })
            }
        }
        sampler.start()

        // the widget panel
        panel = WidgetPanel(contentRect: NSRect(x: 0, y: 0, width: 270, height: 500),
                            styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        panel.isFloatingPanel = true
        panel.level = .floating
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        panel.isMovableByWindowBackground = true
        panel.backgroundColor = .clear
        panel.isOpaque = false
        panel.hasShadow = true
        panel.acceptsMouseMovedEvents = true

        let blur = NSVisualEffectView()
        blur.material = .popover            // the system's matte translucent material; adapts to light/dark
        blur.blendingMode = .behindWindow
        blur.state = .active
        blur.wantsLayer = true
        blur.layer?.cornerRadius = 12
        blur.layer?.masksToBounds = true
        panel.contentView = blur

        let host = DraggableHostingView(rootView: WidgetView(sampler: sampler, model: model, weather: weather))
        // after sleep the Mac may be somewhere else: refresh location and weather on wake
        NSWorkspace.shared.notificationCenter.addObserver(forName: NSWorkspace.didWakeNotification, object: nil, queue: .main) { [weak self] _ in
            self?.weather.refreshNow()
        }
        // going to sleep: save the log file as it is now
        NSWorkspace.shared.notificationCenter.addObserver(forName: NSWorkspace.willSleepNotification, object: nil, queue: .main) { [weak self] _ in
            self?.log?.refresh()
        }
        host.translatesAutoresizingMaskIntoConstraints = false
        blur.addSubview(host)
        // resize grip in the corner away from the side the widget is snapped to
        grip.frame = NSRect(x: 0, y: 0, width: 16, height: 16)
        grip.toolTip = "Drag to resize: wider cards, taller chart. Wide enough and the cards unfold."
        grip.onStart = { [weak self] in self?.gripStarted() }
        grip.onDrag = { [weak self] dx, dy in self?.gripDragged(dx, dy) }
        grip.onEnd = { [weak self] in self?.model.saveSize(); self?.snapAfterLayoutChange() }
        blur.addSubview(grip)
        model.applyUnfold()
        NSLayoutConstraint.activate([
            host.leadingAnchor.constraint(equalTo: blur.leadingAnchor), host.trailingAnchor.constraint(equalTo: blur.trailingAnchor),
            host.topAnchor.constraint(equalTo: blur.topAnchor), host.bottomAnchor.constraint(equalTo: blur.bottomAnchor)])

        model.onSize = { [weak self] size in self?.resize(to: size) }
        // after switching vertical <-> horizontal: re-snap to the nearest edges once the new shape is laid out
        model.onLayoutChange = { [weak self] in
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.15) { self?.snapAfterLayoutChange() }
        }
        panel.delegate = self
        updateMaxHeight()
        NotificationCenter.default.addObserver(forName: NSApplication.didChangeScreenParametersNotification, object: nil, queue: .main) { [weak self] _ in
            self?.updateMaxHeight(); self?.clampToScreen()
        }
        model.openThresholds = { [weak self] in self?.showThresholds() }
        model.showBatteryInfo = { [weak self] in self?.showBatteryInfo() }
        model.toggleOnTop = { [weak self] in self?.toggleOnTop() }
        model.isOnTop = { [weak self] in self?.panel.level == .floating }
        model.quit = { NSApp.terminate(nil) }
        model.hide = { [weak self] in self?.hideWidget() }

        // critical readings -> pop-up in the bottom-left corner
        popup.onClick = { [weak self] in self?.openFromAlert() }
        alertSub = sampler.$snapshot.receive(on: DispatchQueue.main).sink { [weak self] s in
            guard let self = self else { return }
            let r = self.alerts.check(s, self.model.thresholds, weather: self.weather.info)
            if r.fire && !r.items.isEmpty { self.popup.show(r.items) }
        }
        model.openLogs = { [weak self] in self?.openLogs() }
        model.setWeather = { [weak self] on in self?.setWeather(on) }

        // start in the top-right corner, under the menu bar
        if let screen = NSScreen.main {
            let v = screen.visibleFrame
            panel.setFrameTopLeftPoint(NSPoint(x: v.maxX - 260 - gap, y: v.maxY - gap))
        }
        if !startHidden { panel.orderFrontRegardless() }

        // menu-bar icon
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        statusItem.button?.image = NSImage(systemSymbolName: "thermometer.medium", accessibilityDescription: "Laptop Widget")
        let menu = NSMenu()
        // the version, for bug reports
        let ver = menu.addItem(withTitle: "Laptop Widget \(AppInfo.version)", action: nil, keyEquivalent: "")
        ver.isEnabled = false
        menu.addItem(.separator())
        menu.addItem(withTitle: "Show / Hide Widget", action: #selector(toggleWidget), keyEquivalent: "").target = self
        menu.addItem(withTitle: "Thresholds\u{2026}", action: #selector(menuThresholds), keyEquivalent: "").target = self
        menu.addItem(withTitle: "Vertical Layout", action: #selector(menuVertical), keyEquivalent: "").target = self
        menu.addItem(withTitle: "Horizontal Layout", action: #selector(menuHorizontal), keyEquivalent: "").target = self
        menu.addItem(withTitle: "Battery Sensor Info", action: #selector(menuBatteryInfo), keyEquivalent: "").target = self
        menu.addItem(.separator())
        onTopItem = menu.addItem(withTitle: "Always on Top", action: #selector(menuOnTop), keyEquivalent: "")
        onTopItem.target = self
        onTopItem.state = .on
        loginItem = menu.addItem(withTitle: "Open at Login", action: #selector(menuLogin), keyEquivalent: "")
        loginItem.target = self
        hiddenItem = menu.addItem(withTitle: "Start in Background (menu bar only)", action: #selector(menuStartHidden), keyEquivalent: "")
        hiddenItem.target = self
        weatherItem = menu.addItem(withTitle: "Outdoor Weather (uses the internet)", action: #selector(menuWeather), keyEquivalent: "")
        weatherItem.target = self
        menu.addItem(withTitle: "Open Logs Folder (24-hour CSV)", action: #selector(menuLogs), keyEquivalent: "").target = self
        menu.addItem(.separator())
        menu.addItem(withTitle: "Quit Laptop Widget", action: #selector(menuQuit), keyEquivalent: "q").target = self
        statusItem.menu = menu
        refreshMenuStates()

        // first launch: ask the start-up questions once, up front
        if !UserDefaults.standard.bool(forKey: "setupDone") {
            DispatchQueue.main.asyncAfter(deadline: .now() + 1.0) { [weak self] in self?.firstRunSetup() }
        }
    }

    func applicationWillTerminate(_ notification: Notification) { log?.refresh() }

    // MARK: start-up options

    private var loginEnabled: Bool { SMAppService.mainApp.status == .enabled }

    func refreshMenuStates() {
        loginItem.state = loginEnabled ? .on : (SMAppService.mainApp.status == .requiresApproval ? .mixed : .off)
        hiddenItem.state = startHidden ? .on : .off
        weatherItem?.state = weather.enabled ? .on : .off
    }

    /// register / unregister as a login item (macOS 13+; shows in System Settings > General > Login Items)
    func setLogin(_ on: Bool) {
        do {
            if on { try SMAppService.mainApp.register() } else { try SMAppService.mainApp.unregister() }
        } catch {
            let a = NSAlert()
            a.messageText = on ? "Couldn't add Laptop Widget to Login Items" : "Couldn't remove Laptop Widget from Login Items"
            a.informativeText = error.localizedDescription +
                "\n\nTip: move \"Laptop Widget\" into the Applications folder first, then try again. You can also add or remove it in System Settings > General > Login Items."
            NSApp.activate(ignoringOtherApps: true)
            a.runModal()
        }
        if on && SMAppService.mainApp.status == .requiresApproval {
            let a = NSAlert()
            a.messageText = "Allow Laptop Widget to open at login"
            a.informativeText = "macOS needs you to switch it on in System Settings > General > Login Items."
            a.addButton(withTitle: "Open Login Items"); a.addButton(withTitle: "Later")
            NSApp.activate(ignoringOtherApps: true)
            if a.runModal() == .alertFirstButtonReturn { SMAppService.openSystemSettingsLoginItems() }
        }
        refreshMenuStates()
    }

    /// one dialog on first launch: open at login? start in the background? (location permission is asked by macOS itself)
    func firstRunSetup() {
        let a = NSAlert()
        a.messageText = "Welcome to Laptop Widget"
        a.informativeText = "It lives in the menu bar (the thermometer icon): click it to show or hide the widget, change thresholds or quit.\n\n" +
            "It keeps a log of the last 24 hours (one row per second) in the logs folder: menu bar icon > Open Logs Folder.\n\n" +
            "Outdoor weather is the only feature that uses the internet: it looks up your location (macOS asks for permission; otherwise approximately from your IP address via ipwho.is) and the weather for it (Open-Meteo). You can switch it off any time from the menu bar icon."
        let login = NSButton(checkboxWithTitle: "Open Laptop Widget when I log in", target: nil, action: nil)
        login.state = .on
        let hidden = NSButton(checkboxWithTitle: "Start in the background (menu bar icon only)", target: nil, action: nil)
        hidden.state = .off
        let wx = NSButton(checkboxWithTitle: "Show the local outdoor weather (uses the internet)", target: nil, action: nil)
        wx.state = .on
        let stack = NSStackView(views: [login, hidden, wx])
        stack.orientation = .vertical; stack.alignment = .leading; stack.spacing = 6
        stack.frame = NSRect(x: 0, y: 0, width: 340, height: 68)
        a.accessoryView = stack
        a.addButton(withTitle: "OK")
        NSApp.activate(ignoringOtherApps: true)
        a.runModal()
        UserDefaults.standard.set(true, forKey: "setupDone")
        startHidden = hidden.state == .on
        setWeather(wx.state == .on)
        if (login.state == .on) != loginEnabled { setLogin(login.state == .on) }
        refreshMenuStates()
    }

    func openLogs() {
        try? FileManager.default.createDirectory(at: CsvLog.folder, withIntermediateDirectories: true)
        log?.refresh()   // last-24h.csv up to the last second
        NSWorkspace.shared.open(CsvLog.folder)
    }

    @objc func menuLogin() { setLogin(!loginEnabled) }
    @objc func menuStartHidden() { startHidden.toggle(); refreshMenuStates() }
    @objc func menuLogs() { openLogs() }
    @objc func menuWeather() { setWeather(!weather.enabled) }

    /// weather on / off (off = no location or weather requests, no network connections at all); saved
    func setWeather(_ on: Bool) {
        UserDefaults.standard.set(on, forKey: "weatherEnabled")
        weather.enabled = on
        refreshMenuStates()
    }

    // MARK: screen fitting: stay on screen, snap to edges, grow away from the side it's anchored to
    private let gap: CGFloat = 8           // distance kept from the screen edges
    private let snapDistance: CGFloat = 24 // within this many points of an edge, snap to it
    private var anchorRight = true, anchorTop = true
    let grip = GripView()

    /// grip in the corner opposite the anchored sides (snapped top-right -> bottom-left grip)
    func placeGrip() {
        guard let b = panel?.contentView?.bounds else { return }
        let left = anchorRight, bottom = anchorTop   // AppKit's y grows upward
        grip.frame = NSRect(x: left ? 1 : b.width - 17, y: bottom ? 1 : b.height - 17, width: 16, height: 16)
        grip.autoresizingMask = [left ? .maxXMargin : .minXMargin, bottom ? .maxYMargin : .minYMargin]
        grip.flipX = left; grip.flipY = !bottom
        grip.needsDisplay = true
    }

    private var dragStartSize = (width: CGFloat(240), plot: CGFloat(100), per: CGFloat(1))

    func gripStarted() {
        let per: CGFloat = model.horizontal ? CGFloat(max(1, Int((panel.frame.width - 20 + 8) / (model.cardWidth + 8)))) : (model.twoColumns ? 2 : 1)
        dragStartSize = (model.cardWidth, model.plotHeight, per)
    }

    /// dragging the grip: sideways = wider cards (shared between columns), up / down = taller chart
    func gripDragged(_ dx: CGFloat, _ dy: CGFloat) {
        let out = anchorRight ? -dx : dx         // moving away from the anchored side grows it
        let down = anchorTop ? -dy : dy          // anchored at the top: dragging down (dy < 0 on screen) grows it
        let w = (dragStartSize.width + out / dragStartSize.per).rounded(), h = (dragStartSize.plot + down).rounded()
        if w == model.cardWidth && h == model.plotHeight { return }
        model.resize(width: w, plot: h)
    }
    private var adjusting = false
    private var snapWork: DispatchWorkItem?

    private var visibleFrame: NSRect { (panel.screen ?? NSScreen.main)?.visibleFrame ?? NSRect(x: 0, y: 0, width: 1440, height: 900) }

    /// the cards wrap into a second column when one column would be taller than the screen
    func updateMaxHeight() {
        model.maxHeight = visibleFrame.height - 2 * gap - 17 - 26   // minus padding and the header strip
        let w = visibleFrame.width - 2 * gap - 20   // horizontal layout: as many cards per row as fit
        if abs(model.maxWidth - w) > 0.5 { model.maxWidth = w }
    }

    /// new content size: keep the anchored corner where it is, then make sure it's on screen
    func resize(to size: CGSize) {
        guard size.width > 0, size.height > 0, let p = panel else { return }
        var f = p.frame
        let w = ceil(size.width), h = ceil(size.height)
        if f.width == w && f.height == h { return }
        f.origin.x = anchorRight ? f.maxX - w : f.minX
        f.origin.y = anchorTop ? f.maxY - h : f.minY
        f.size = NSSize(width: w, height: h)
        adjusting = true
        p.setFrame(clamped(f), display: true)
        adjusting = false
        placeGrip()
    }

    private func clamped(_ f: NSRect) -> NSRect {
        let v = visibleFrame
        var r = f
        r.origin.x = max(v.minX + gap, min(r.origin.x, v.maxX - r.width - gap))
        r.origin.y = max(v.minY + gap, min(r.origin.y, v.maxY - r.height - gap))
        return r
    }

    func clampToScreen() {
        guard let p = panel else { return }
        adjusting = true
        p.setFrame(clamped(p.frame), display: true)
        adjusting = false
    }

    /// after the user drags the widget (debounced): snap to close edges, stay on screen, update the anchors
    func windowDidMove(_ notification: Notification) {
        guard !adjusting else { return }
        snapWork?.cancel()
        let work = DispatchWorkItem { [weak self] in self?.snapToEdges() }
        snapWork = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.3, execute: work)
    }

    func snapAfterLayoutChange() { snapToEdges() }

    private func snapToEdges() {
        guard let p = panel, NSEvent.pressedMouseButtons == 0 else {   // still dragging: try again shortly
            windowDidMove(Notification(name: NSWindow.didMoveNotification)); return
        }
        updateMaxHeight()
        let v = visibleFrame
        var f = p.frame
        if f.minX - v.minX < snapDistance + gap { f.origin.x = v.minX + gap }
        else if v.maxX - f.maxX < snapDistance + gap { f.origin.x = v.maxX - f.width - gap }
        if v.maxY - f.maxY < snapDistance + gap { f.origin.y = v.maxY - f.height - gap }
        else if f.minY - v.minY < snapDistance + gap { f.origin.y = v.minY + gap }
        f = clamped(f)
        adjusting = true
        p.setFrame(f, display: true)
        adjusting = false
        anchorRight = f.midX > v.midX
        anchorTop = f.midY > v.midY
        placeGrip()
    }

    @objc func toggleWidget() { panel.isVisible ? hideWidget() : panel.orderFrontRegardless() }

    /// hiding ends an alert's "always on top" pin: back to the user's own setting
    func hideWidget() {
        if pinnedByAlert {
            pinnedByAlert = false
            panel.level = onTopBeforePin ? .floating : .normal
            onTopItem.state = onTopBeforePin ? .on : .off
        }
        panel.orderOut(nil)
    }

    /// clicking the alert: show the widget and keep it on top until the user turns that off or hides the widget
    func openFromAlert() {
        if !pinnedByAlert { onTopBeforePin = panel.level == .floating; pinnedByAlert = true }
        panel.level = .floating
        onTopItem.state = .on
        panel.orderFrontRegardless()
        clampToScreen()
    }
    @objc func menuThresholds() { showThresholds() }
    @objc func menuVertical() { model.setLayout(horizontal: false) }
    @objc func menuHorizontal() { model.setLayout(horizontal: true) }
    @objc func menuBatteryInfo() { showBatteryInfo() }
    @objc func menuOnTop() { toggleOnTop() }
    @objc func menuQuit() { NSApp.terminate(nil) }

    func toggleOnTop() {
        pinnedByAlert = false   // the user's own choice ends an alert's pin
        panel.level = panel.level == .floating ? .normal : .floating
        onTopItem.state = panel.level == .floating ? .on : .off
    }

    func showThresholds() {
        if let w = thresholdsWindow { w.makeKeyAndOrderFront(nil); NSApp.activate(ignoringOtherApps: true); return }
        let w = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 380, height: 220), styleMask: [.titled, .closable], backing: .buffered, defer: false)
        w.title = "Laptop Widget \u{2013} thresholds"
        w.isReleasedWhenClosed = false
        w.level = .floating
        w.contentView = NSHostingView(rootView: ThresholdsView(model: model, close: { [weak self] in
            self?.thresholdsWindow?.close(); self?.thresholdsWindow = nil }))
        w.center()
        thresholdsWindow = w
        w.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    func showBatteryInfo() {
        let s = sampler.snapshot
        let a = NSAlert()
        a.messageText = "Sensor sources"
        a.informativeText = "Battery temperature: \(s.batSource)\nCPU temperature: \(s.cpuSource)" +
            (s.cycleCount.map { "\nBattery cycle count: \($0)" } ?? "")
        a.addButton(withTitle: "OK")
        NSApp.activate(ignoringOtherApps: true)
        a.runModal()
    }
}

/// Headless check used by the GitHub build: read every sensor for 8 seconds and print the result.
enum SelfTest {
    static func run() {
        let s = Sampler(demo: false)
        let logDir = FileManager.default.temporaryDirectory.appendingPathComponent("lw-selftest-logs")
        try? FileManager.default.removeItem(at: logDir)
        let log = CsvLog(folder: logDir)
        s.log = log
        s.start()
        let weather = WeatherService()
        weather.enabled = true   // the build machine has no saved choice
        let end = Date().addingTimeInterval(8)
        while Date() < end || (weather.info == nil && Date() < end.addingTimeInterval(20)) { RunLoop.main.run(until: Date().addingTimeInterval(0.2)) }
        if let w = weather.info, w.updated != .distantPast {
            print(String(format: "weather: %.1f C, humidity %.0f%%, %@ (%@) via %@", w.tempC, w.humidity, w.description, w.place ?? "?", w.locationSource))
        } else { print("weather: \(weather.info?.error ?? "no answer")") }
        let x = s.snapshot
        print("cpu: \(x.cpuTemp.map { String(format: "%.1f C", $0) } ?? "none") from \(x.cpuSource); sensors: \(x.cores.map { "\($0.name)=\(Int($0.value))" }.joined(separator: ", "))")
        print("battery temp: \(x.batTemp.map { String(format: "%.1f C", $0) } ?? "none") (\(x.batSource)); hasBattery=\(x.hasBattery) V=\(x.voltage) A=\(x.amps) %=\(x.percent ?? -1) design=\(x.designCapacity ?? -1) max=\(x.maxCapacity ?? -1) health=\(x.healthPct.map { String(format: "%.1f", $0) } ?? "-")")
        print(String(format: "ram: %.1f / %.1f GB; disk: %.0f / %.0f GB", x.ramUsedGB, x.ramTotalGB, x.diskUsedGB, x.diskTotalGB))
        print("top apps: \(x.topApps.map { "\($0.name) \($0.bytes / 1_048_576) MB" }.joined(separator: ", "))")
        print("cpu load: \(x.cpuLoad.map { String(format: "%.0f%%", $0) } ?? "none"); top cpu: \(x.topCpu.map { String(format: "%@ %.1f%%", $0.name, $0.percent) }.joined(separator: ", "))")
        print("thermal pressure: \(x.thermalState) (\(Int(x.thermalPct))% of last 30 s); low power mode: \(x.lowPowerMode); flagged: \(x.flaggedApps.map { "\($0.name) \(Int($0.highForSec))s avg \(Int($0.avgPercent))%" }.joined(separator: ", "))")
        if let h = x.history.last { print("last point: load=\(h.load.map { String(format: "%.0f", $0) } ?? "-")% top=\(h.topApp ?? "-") \(String(format: "%.1f", h.topAppPct))%") }
        print("disk temp: \(x.diskTemp.map { String(format: "%.1f C", $0) } ?? "none") (\(x.diskSource)); sensors: \(x.diskSensors.map { "\($0.name)=\(Int($0.value))" }.joined(separator: ", "))")
        print("disk speed: read \(x.diskReadMBs.map { String(format: "%.2f", $0) } ?? "none") MB/s, write \(x.diskWriteMBs.map { String(format: "%.2f", $0) } ?? "none") MB/s; last point read \(x.history.last?.diskRead.map { String(format: "%.2f", $0) } ?? "-")")
        print("wifi: adapter=\(x.wifi.hasAdapter) connected=\(x.wifi.connected) name=\(x.wifi.name == nil ? "hidden or none" : "present") link=\(x.wifi.linkMbps.map { String(format: "%.0f", $0) } ?? "-") Mbps signal=\(x.wifi.signal.map(String.init) ?? "-")% down=\(x.wifi.downMbps.map { String(format: "%.2f", $0) } ?? "-") up=\(x.wifi.upMbps.map { String(format: "%.2f", $0) } ?? "-") Mbps")
        print("history points: \(x.history.count)")

        // unit checks (no hardware needed); any failure makes the build fail
        var failures = 0
        func check(_ ok: Bool, _ what: String) { print((ok ? "PASS  " : "FAIL  ") + what); if !ok { failures += 1 } }
        check(AppModel.clamp(0, AppModel.minCardWidth, AppModel.maxCardWidth) == AppModel.minCardWidth, "no saved width: minimum size")
        check(AppModel.clamp(99999, AppModel.minCardWidth, AppModel.maxCardWidth) == AppModel.maxCardWidth, "too-large saved width: clamped to the maximum")
        check(AppModel.clamp(300, AppModel.minCardWidth, AppModel.maxCardWidth) == 300, "valid saved width kept")
        check(AppModel.presets.allSatisfy { $0.width >= AppModel.minCardWidth && $0.width <= AppModel.maxCardWidth && $0.plot >= AppModel.minPlotHeight && $0.plot <= AppModel.maxPlotHeight },
              "Compact / Standard / Expanded presets within the limits")
        check(AppModel.presets.map { $0.width >= AppModel.unfoldWidth } == [false, false, true], "only Expanded unfolds the cards")
        var ts = Thresholds(); ts.cpuCritical = 85
        let ca2 = CriticalAlerts()
        func snap(_ c: Double) -> Snapshot { var s = Snapshot(); s.cpuTemp = c; s.cpuLoad = 10; s.history = [HistPoint(t: Date(), cpu: c, bat: nil, load: 10)]; return s }
        check(!ca2.check(snap(70), ts, weather: nil).fire, "below critical: no alert")
        check(ca2.check(snap(90), ts, weather: nil).fire, "crossing critical: alert")
        check(!ca2.check(snap(91), ts, weather: nil).fire, "still critical: no repeat")
        check(WifiReader.mbps(now: 1_125_000, before: 1_000_000, seconds: 1) == 1, "125,000 bytes in 1 s = 1 Mbps")
        check(WifiReader.mbps(now: 100, before: (1 << 32) - 125_000 + 100, seconds: 1) == 1, "32-bit byte counter wrap-around handled")
        var ie: [UInt8] = [45, 26, 0x02, 0, 0, 0xFF, 0xFF] + [UInt8](repeating: 0, count: 21)       // HT: 40 MHz, 2 streams
        ie += [191, 12, 0, 0, 0, 0, 0xFA, 0xFF, 0, 0, 0, 0, 0, 0]                                     // VHT: 80 MHz, 2 streams
        ie += [255, 4, 35, 0, 0, 0]                                                                    // HE: Wi-Fi 6
        let wps: [UInt8] = [0x00, 0x50, 0xF2, 0x04, 0x10, 0x21, 0, 7] + Array("TP-Link".utf8) + [0x10, 0x23, 0, 6] + Array("Archer".utf8)
        ie += [221, UInt8(wps.count)] + wps
        let ri = RouterInfo.parse(ie)
        check(ri.generation == "Wi-Fi 6" && ri.streams == 2 && ri.maxWidthMHz == 80, "router beacon: Wi-Fi 6, 2 streams, up to 80 MHz")
        check(ri.maker == "TP-Link" && ri.model == "Archer", "router maker and model from WPS data")
        check(RouterInfo.parse([45, 3, 0]).model == nil && RouterInfo.parse([221, 200, 0]).generation == nil, "truncated beacon: no crash, nothing invented")
        check(WifiReader.quality(rssi: -50) == 100 && WifiReader.quality(rssi: -75) == 50 && WifiReader.quality(rssi: -110) == 0, "signal % from RSSI")
        let w0 = WeatherService(); w0.enabled = false
        check(w0.info == nil, "weather switched off: nothing fetched or shown")
        if failures > 0 { print("\(failures) unit checks FAILED"); exit(1) }
        // critical alerts: normal limits, then very low limits (every temperature critical)
        let normal = CriticalAlerts().check(x, Thresholds(), weather: weather.info)
        var low = Thresholds(); low.cpuElevated = 25; low.cpuCritical = 30; low.batElevated = 20; low.batCritical = 25; low.diskElevated = 25; low.diskCritical = 30
        let ca = CriticalAlerts()
        let first = ca.check(x, low, weather: weather.info), again = ca.check(x, low, weather: weather.info)
        print("alerts (normal limits): \(normal.items.count) fire=\(normal.fire)")
        print("alerts (low limits): fire=\(first.fire), second check fire=\(again.fire)")
        for it in first.items { print("  \(it.name) \(it.value) (\(it.limit)): \(it.causes.joined(separator: " | "))") }
        log?.refresh()
        print(CsvLog.selfTest())
        if let text = try? String(contentsOf: logDir.appendingPathComponent("last-24h.csv"), encoding: .utf8) {
            let lines = text.split(separator: "\n")
            print("csv log: \(lines.count - 1) rows, \(lines.first?.split(separator: ",").count ?? 0) columns")
            if let last = lines.last { print("csv last row: \(last)") }
        } else { print("csv log: not written") }
    }
}
