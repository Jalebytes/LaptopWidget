// 5-minute plot: CPU temperature as a heat-coloured line with shading, battery temperature as a blue line,
// CPU load as a violet line on a second (right) axis.
// Hovering shows the nearest 5 s point with its time and values.
import SwiftUI

struct PlotView: View {
    let snapshot: Snapshot
    let thresholds: Thresholds
    var hidden: Set<String> = []          // lines switched off in the legend
    @State private var hover: CGPoint?
    @Environment(\.colorScheme) private var scheme

    private let L: CGFloat = 26, R: CGFloat = 28, T: CGFloat = 6, B: CGFloat = 14   // right margin holds the CPU load axis

    var body: some View {
        GeometryReader { geo in
            let layout = Layout(size: geo.size, snapshot: snapshot, L: L, R: R, T: T, B: B, hidden: hidden)
            ZStack(alignment: .topLeading) {
                Canvas { ctx, size in draw(ctx, layout) }
                if let h = hover, let best = layout.nearest(toX: h.x) {
                    hoverOverlay(best, layout: layout, width: geo.size.width)
                }
            }
            .contentShape(Rectangle())
            .onContinuousHover { phase in
                switch phase {
                case .active(let p): hover = p
                case .ended: hover = nil
                }
            }
        }
    }

    // MARK: geometry shared by the drawing and the hover overlay
    struct Layout {
        let size: CGSize, L: CGFloat, R: CGFloat, T: CGFloat, B: CGFloat
        let lo: Double, hi: Double, span: Double = Sampler.stepSec * Double(Sampler.plotPoints)
        let now: Date
        let points: [HistPoint]
        let cpuLive: Double?, batLive: Double?, loadLive: Double?, diskLive: Double?, readLive: Double?, writeLive: Double?
        let show: (cpu: Bool, load: Bool, bat: Bool, disk: Bool, read: Bool, write: Bool)
        let ioMax: Double              // disk speed scale (MB/s), rounded up to a tidy number
        let showIo: Bool, anyTemp: Bool

        init(size: CGSize, snapshot s: Snapshot, L: CGFloat, R: CGFloat, T: CGFloat, B: CGFloat, hidden: Set<String>) {
            self.size = size; self.L = L; self.R = R; self.T = T; self.B = B
            now = Date()
            let span = Sampler.stepSec * Double(Sampler.plotPoints)
            points = s.history.filter { Date().timeIntervalSince($0.t) <= span }
            let sh = (cpu: !hidden.contains("cpu"), load: !hidden.contains("load"), bat: !hidden.contains("bat"),
                      disk: !hidden.contains("disk"), read: !hidden.contains("read"), write: !hidden.contains("write"))
            show = sh
            cpuLive = sh.cpu ? s.cpuTemp : nil; batLive = sh.bat ? s.batTemp : nil; loadLive = sh.load ? s.cpuLoad : nil
            diskLive = sh.disk ? s.diskTemp : nil; readLive = sh.read ? s.diskReadAvg : nil; writeLive = sh.write ? s.diskWriteAvg : nil
            var io = (sh.read ? points.compactMap { $0.diskRead } : []) + (sh.write ? points.compactMap { $0.diskWrite } : [])
            if io.isEmpty { io = [readLive, writeLive].compactMap { $0 } }
            showIo = !io.isEmpty
            let peak = io.max() ?? 0
            ioMax = [5.0, 10, 20, 50, 100, 200, 500, 1000, 2000, 5000, 10000].first { peak <= $0 } ?? 10000
            var vals = (sh.cpu ? points.compactMap { $0.cpu } : []) + (sh.bat ? points.compactMap { $0.bat } : []) + (sh.disk ? points.compactMap { $0.disk } : [])
            if vals.isEmpty { vals = [cpuLive, batLive, diskLive].compactMap { $0 } }
            anyTemp = !vals.isEmpty
            let mn = vals.min() ?? 40, mx = vals.max() ?? 60
            var lo = (floor((mn - 3) / 5)) * 5, hi = (ceil((mx + 3) / 5)) * 5
            if hi - lo < 20 { let mid = (hi + lo) / 2; lo = floor((mid - 10) / 5) * 5; hi = lo + 20 }
            self.lo = lo; self.hi = hi
        }
        var pw: CGFloat { size.width - L - R }
        var ph: CGFloat { size.height - T - B }
        func x(_ t: Date) -> CGFloat { L + pw * CGFloat(1 - now.timeIntervalSince(t) / span) }
        func y(_ c: Double) -> CGFloat { T + ph * CGFloat(1 - (c - lo) / (hi - lo)) }
        /// second y axis: CPU load 0-100 %
        func yLoad(_ pct: Double) -> CGFloat { T + ph * CGFloat(1 - max(0, min(100, pct)) / 100) }
        /// disk speed, MB/s (right axis when load is hidden)
        func yIo(_ v: Double) -> CGFloat { T + ph * CGFloat(1 - max(0, min(ioMax, v)) / ioMax) }
        func nearest(toX px: CGFloat) -> HistPoint? { points.min { abs(x($0.t) - px) < abs(x($1.t) - px) } }
    }

    // MARK: drawing
    private func draw(_ ctx: GraphicsContext, _ g: Layout) {
        let fg = Color.primary
        let step: Double = g.hi - g.lo <= 30 ? 10 : (g.hi - g.lo <= 60 ? 20 : 25)
        var v = ceil(g.lo / step) * step
        if !g.anyTemp && g.showIo {   // no temperature shown: grid on the disk-speed scale, no degree labels
            for x in [0, g.ioMax / 2, g.ioMax] {
                var p = Path(); p.move(to: CGPoint(x: g.L, y: g.yIo(x))); p.addLine(to: CGPoint(x: g.size.width - g.R, y: g.yIo(x)))
                ctx.stroke(p, with: .color(fg.opacity(0.15)), lineWidth: 1)
            }
            v = g.hi + 1
        }
        while v <= g.hi {
            var p = Path(); p.move(to: CGPoint(x: g.L, y: g.y(v))); p.addLine(to: CGPoint(x: g.size.width - g.R, y: g.y(v)))
            ctx.stroke(p, with: .color(fg.opacity(0.15)), lineWidth: 1)
            ctx.draw(Text("\(Int(v))\u{00B0}").font(.system(size: 9)).foregroundColor(fg.opacity(0.55)), at: CGPoint(x: 0, y: g.y(v)), anchor: .leading)
            v += step
        }
        for (lim, col) in [(thresholds.cpuElevated, Heat.amber.color), (thresholds.cpuCritical, Heat.red.color)] where g.show.cpu && lim > g.lo && lim < g.hi {
            var p = Path(); p.move(to: CGPoint(x: g.L, y: g.y(lim))); p.addLine(to: CGPoint(x: g.size.width - g.R, y: g.y(lim)))
            ctx.stroke(p, with: .color(col.opacity(0.7)), style: StrokeStyle(lineWidth: 1, dash: [3, 3]))
        }
        let ly = g.T + g.ph + 7
        ctx.draw(Text("-5m").font(.system(size: 9)).foregroundColor(fg.opacity(0.55)), at: CGPoint(x: g.L - 2, y: ly), anchor: .leading)
        ctx.draw(Text("-2.5m").font(.system(size: 9)).foregroundColor(fg.opacity(0.55)), at: CGPoint(x: g.L + g.pw / 2, y: ly), anchor: .center)
        ctx.draw(Text("now").font(.system(size: 9)).foregroundColor(fg.opacity(0.55)), at: CGPoint(x: g.size.width - g.R, y: ly), anchor: .trailing)
        // right axis: CPU load 0 / 50 / 100 %, in the load line's colour
        if g.show.load || !g.showIo {
            for pct in [0.0, 50.0, 100.0] {
                ctx.draw(Text("\(Int(pct))%").font(.system(size: 9)).foregroundColor(Heat.loadViolet.opacity(g.show.load ? 0.85 : 0.3)),
                         at: CGPoint(x: g.size.width - g.R + 3, y: g.yLoad(pct)), anchor: .leading)
            }
        } else {
            for x in [0, g.ioMax / 2, g.ioMax] {
                ctx.draw(Text(mbs(x)).font(.system(size: 9)).foregroundColor(Heat.ioTeal), at: CGPoint(x: g.size.width - g.R + 3, y: g.yIo(x)), anchor: .leading)
            }
        }
        if g.showIo && g.show.load {   // both on the right: say what the disk speed scale is
            ctx.draw(Text("disk \(mbs(g.ioMax)) MB/s at top").font(.system(size: 8.5)).foregroundColor(Heat.ioTeal), at: CGPoint(x: g.L + 3, y: g.T + 4), anchor: .leading)
        }
        // disk read (solid) and write (dashed): drawn first, underneath everything
        for (vals, live, dashed) in [(g.show.read ? g.points.map { $0.diskRead } : [], g.readLive, false),
                                     (g.show.write ? g.points.map { $0.diskWrite } : [], g.writeLive, true)] {
            var pts: [CGPoint] = []
            for (i, v) in vals.enumerated() { if let v = v { pts.append(CGPoint(x: g.x(g.points[i].t), y: g.yIo(v))) } }
            if pts.isEmpty, let l = live { pts = [CGPoint(x: g.size.width - g.R, y: g.yIo(l))] }
            if pts.count >= 2 {
                ctx.stroke(spline(pts, top: g.T, bottom: g.T + g.ph), with: .color(Heat.ioTeal.opacity(0.9)),
                           style: StrokeStyle(lineWidth: 1.4, lineJoin: .round, dash: dashed ? [3, 2] : []))
            }
            if hover == nil, let p = pts.last { dot(ctx, p, Heat.ioTeal) }
        }
        // CPU load line: drawn first so the temperature lines stay on top
        var load = !g.show.load ? [] : g.points.compactMap { p in p.load.map { CGPoint(x: g.x(p.t), y: g.yLoad($0)) } }
        if load.isEmpty, let l = g.loadLive { load = [CGPoint(x: g.size.width - g.R, y: g.yLoad(l))] }
        if load.count >= 2 {
            ctx.stroke(spline(load, top: g.T, bottom: g.T + g.ph), with: .color(Heat.loadViolet.opacity(0.9)), style: StrokeStyle(lineWidth: 1.5, lineJoin: .round))
        }
        if hover == nil, let p = load.last { dot(ctx, p, Heat.loadViolet) }

        // heat gradient mapped to height: colour at each y = heat colour of that temperature
        func heatShading(_ alphaTop: Double, _ alphaBottom: Double) -> GraphicsContext.Shading {
            let stops = (0...6).map { k -> Gradient.Stop in
                let f = Double(k) / 6
                let c = Heat.color(g.hi - f * (g.hi - g.lo), thresholds.cpuElevated, thresholds.cpuCritical)
                return Gradient.Stop(color: c.opacity(alphaTop + (alphaBottom - alphaTop) * f), location: f)
            }
            return .linearGradient(Gradient(stops: stops), startPoint: CGPoint(x: 0, y: g.y(g.hi)), endPoint: CGPoint(x: 0, y: g.y(g.lo)))
        }

        var cpu = !g.show.cpu ? [] : g.points.compactMap { p in p.cpu.map { CGPoint(x: g.x(p.t), y: g.y($0)) } }
        if cpu.isEmpty, let c = g.cpuLive { cpu = [CGPoint(x: g.size.width - g.R, y: g.y(c))] }
        var bat = !g.show.bat ? [] : g.points.compactMap { p in p.bat.map { CGPoint(x: g.x(p.t), y: g.y($0)) } }
        if bat.isEmpty, let b = g.batLive { bat = [CGPoint(x: g.size.width - g.R, y: g.y(b))] }

        if cpu.count >= 2 {
            let line = spline(cpu, top: g.T, bottom: g.T + g.ph)
            var area = line
            area.addLine(to: CGPoint(x: cpu.last!.x, y: g.T + g.ph)); area.addLine(to: CGPoint(x: cpu.first!.x, y: g.T + g.ph)); area.closeSubpath()
            ctx.fill(area, with: heatShading(0.38, 0.03))
            ctx.stroke(line, with: heatShading(1, 1), style: StrokeStyle(lineWidth: 2, lineJoin: .round))
        }
        if bat.count >= 2 {
            ctx.stroke(spline(bat, top: g.T, bottom: g.T + g.ph), with: .color(Heat.batteryBlue), style: StrokeStyle(lineWidth: 1.8, lineJoin: .round))
        }
        var disk = !g.show.disk ? [] : g.points.compactMap { p in p.disk.map { CGPoint(x: g.x(p.t), y: g.y($0)) } }
        if disk.isEmpty, let d = g.diskLive { disk = [CGPoint(x: g.size.width - g.R, y: g.y(d))] }
        if disk.count >= 2 {
            ctx.stroke(spline(disk, top: g.T, bottom: g.T + g.ph), with: .color(Heat.diskPink), style: StrokeStyle(lineWidth: 1.6, lineJoin: .round))
        }
        if hover == nil {
            if let p = cpu.last, let c = g.show.cpu ? (g.points.last?.cpu ?? g.cpuLive) : nil { dot(ctx, p, Heat.color(c, thresholds.cpuElevated, thresholds.cpuCritical)) }
            if let p = bat.last { dot(ctx, p, Heat.batteryBlue) }
            if let p = disk.last { dot(ctx, p, Heat.diskPink) }
        }
    }

    private func mbs(_ v: Double) -> String { v == 0 ? "0" : String(format: v < 10 ? "%.1f" : "%.0f", v) }

    private func dot(_ ctx: GraphicsContext, _ p: CGPoint, _ c: Color) {
        let r = CGRect(x: p.x - 3.5, y: p.y - 3.5, width: 7, height: 7)
        ctx.fill(Path(ellipseIn: r), with: .color(c))
        ctx.stroke(Path(ellipseIn: r), with: .color(.primary), lineWidth: 1.2)
    }

    /// Catmull-Rom spline through the points as cubic Beziers (control points clamped to the plot)
    private func spline(_ P: [CGPoint], top: CGFloat, bottom: CGFloat) -> Path {
        var path = Path()
        path.move(to: P[0])
        for i in 0..<(P.count - 1) {
            let p0 = P[max(i - 1, 0)], p1 = P[i], p2 = P[i + 1], p3 = P[min(i + 2, P.count - 1)]
            let c1 = CGPoint(x: p1.x + (p2.x - p0.x) / 6, y: max(top, min(bottom, p1.y + (p2.y - p0.y) / 6)))
            let c2 = CGPoint(x: p2.x - (p3.x - p1.x) / 6, y: max(top, min(bottom, p2.y - (p3.y - p1.y) / 6)))
            path.addCurve(to: p2, control1: c1, control2: c2)
        }
        return path
    }

    // MARK: hover
    @ViewBuilder
    private func hoverOverlay(_ p: HistPoint, layout g: Layout, width: CGFloat) -> some View {
        let x = g.x(p.t)
        let dark = scheme == .dark
        let f: DateFormatter = { let f = DateFormatter(); f.dateFormat = "HH:mm:ss"; return f }()
        Path { path in path.move(to: CGPoint(x: x, y: g.T)); path.addLine(to: CGPoint(x: x, y: g.T + g.ph)) }
            .stroke(Color.primary.opacity(0.35), style: StrokeStyle(lineWidth: 1, dash: [3, 3]))
        if g.show.cpu, let c = p.cpu {
            Circle().fill(Heat.color(c, thresholds.cpuElevated, thresholds.cpuCritical)).overlay(Circle().stroke(Color.primary, lineWidth: 1.2))
                .frame(width: 7, height: 7).position(x: x, y: g.y(c))
        }
        if g.show.bat, let b = p.bat {
            Circle().fill(Heat.batteryBlue).overlay(Circle().stroke(Color.primary, lineWidth: 1.2)).frame(width: 7, height: 7).position(x: x, y: g.y(b))
        }
        if g.show.disk, let d = p.disk {
            Circle().fill(Heat.diskPink).overlay(Circle().stroke(Color.primary, lineWidth: 1.2)).frame(width: 7, height: 7).position(x: x, y: g.y(d))
        }
        if g.show.read, let r = p.diskRead {
            Circle().fill(Heat.ioTeal).overlay(Circle().stroke(Color.primary, lineWidth: 1.2)).frame(width: 7, height: 7).position(x: x, y: g.yIo(r))
        }
        if g.show.write, let w = p.diskWrite {
            Circle().fill(Heat.ioTeal).overlay(Circle().stroke(Color.primary, lineWidth: 1.2)).frame(width: 7, height: 7).position(x: x, y: g.yIo(w))
        }
        if g.show.load, let l = p.load {
            Circle().fill(Heat.loadViolet).overlay(Circle().stroke(Color.primary, lineWidth: 1.2)).frame(width: 7, height: 7).position(x: x, y: g.yLoad(l))
        }
        let box = VStack(alignment: .leading, spacing: 1) {
            Text(f.string(from: p.t)).font(.system(size: 9.5, weight: .semibold))
            if g.show.cpu, let c = p.cpu {
                Text(String(format: "CPU  %.1f \u{00B0}C", c)).font(.system(size: 10, weight: .semibold))
                    .foregroundColor(Heat.text(c, thresholds.cpuElevated, thresholds.cpuCritical, dark: dark))
            }
            if g.show.bat, let b = p.bat {
                Text(String(format: "Battery  %.1f \u{00B0}C", b)).font(.system(size: 10, weight: .semibold))
                    .foregroundColor(Heat.text(b, thresholds.batElevated, thresholds.batCritical, dark: dark))
            }
            if g.show.disk, let d = p.disk {
                Text(String(format: "Disk  %.0f \u{00B0}C", d)).font(.system(size: 10, weight: .semibold))
                    .foregroundColor(Heat.text(d, thresholds.diskElevated, thresholds.diskCritical, dark: dark))
            }
            // what was running: total CPU load and the busiest app at that moment
            if (g.show.read || g.show.write), let r = p.diskRead {
                Text((g.show.read ? "Read \(mbs(r))" : "") + (g.show.read && g.show.write ? "  " : "") +
                     (g.show.write ? "Write \(mbs(p.diskWrite ?? 0))" : "") + " MB/s")
                    .font(.system(size: 10, weight: .semibold)).foregroundColor(Heat.ioTeal)
            }
            if g.show.load, let l = p.load {
                Text(String(format: "Load  %.0f%%", l)).font(.system(size: 10, weight: .semibold)).foregroundColor(Heat.loadViolet)
            }
            if p.throttle != nil {
                Text("\u{26A0} Thermal throttling").font(.system(size: 9.5, weight: .semibold)).foregroundColor(Heat.red.color)
            }
            if let app = p.topApp {
                Text("Top: \(app)  " + String(format: p.topAppPct < 10 ? "%.1f%%" : "%.0f%%", p.topAppPct))
                    .font(.system(size: 9.5)).opacity(0.8).lineLimit(1).frame(maxWidth: 150, alignment: .leading)
            }
        }
        .padding(.horizontal, 6).padding(.vertical, 3)
        .background(RoundedRectangle(cornerRadius: 5).fill(dark ? Color(white: 0.17).opacity(0.95) : Color.white.opacity(0.95)))
        .overlay(RoundedRectangle(cornerRadius: 5).stroke(Color.primary.opacity(0.2), lineWidth: 1))
        .fixedSize()
        // to the right of the guide line, or to the left when there's no room
        box.alignmentGuide(.leading) { d in x + 8 + d.width <= width ? -(x + 8) : -(x - 8 - d.width) }
           .alignmentGuide(.top) { _ in -g.T }
    }
}
