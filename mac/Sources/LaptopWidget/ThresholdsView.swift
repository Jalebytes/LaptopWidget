// Window for the thresholds (right-click the widget or use the menu-bar icon -> "Thresholds...").
import SwiftUI

struct ThresholdsView: View {
    @ObservedObject var model: AppModel
    var close: () -> Void
    @State private var cpuE = ""
    @State private var cpuC = ""
    @State private var batE = ""
    @State private var batC = ""
    @State private var loadE = ""
    @State private var loadC = ""
    @State private var diskE = ""
    @State private var diskC = ""
    @State private var error: String?

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text("Thresholds").font(.system(size: 15, weight: .semibold))
            Text("Temperatures in \u{00B0}C, CPU load in %. Below ELEVATED shows NORMAL (green); ELEVATED is amber; CRITICAL is red and blinks.")
                .font(.system(size: 11)).foregroundColor(.secondary).fixedSize(horizontal: false, vertical: true)
            Grid(alignment: .leading, horizontalSpacing: 8, verticalSpacing: 6) {
                GridRow {
                    Text("")
                    Text("ELEVATED").font(.system(size: 10, weight: .semibold)).foregroundColor(Heat.amber.color)
                    Text("CRITICAL").font(.system(size: 10, weight: .semibold)).foregroundColor(Heat.red.color)
                }
                GridRow {
                    Text("CPU (median of sensors)")
                    TextField("", text: $cpuE).frame(width: 64)
                    TextField("", text: $cpuC).frame(width: 64)
                }
                GridRow {
                    Text("Battery")
                    TextField("", text: $batE).frame(width: 64)
                    TextField("", text: $batC).frame(width: 64)
                }
                GridRow {
                    Text("CPU load (%)")
                    TextField("", text: $loadE).frame(width: 64)
                    TextField("", text: $loadC).frame(width: 64)
                }
                GridRow {
                    Text("Disk (SSD)")
                    TextField("", text: $diskE).frame(width: 64)
                    TextField("", text: $diskC).frame(width: 64)
                }
            }
            if let e = error { Text(e).font(.system(size: 11)).foregroundColor(Heat.red.color).fixedSize(horizontal: false, vertical: true) }
            HStack {
                Button("Reset to defaults") { fill(Thresholds()) }
                Spacer()
                Button("Cancel") { close() }.keyboardShortcut(.cancelAction)
                Button("Save") { save() }.keyboardShortcut(.defaultAction)
            }
        }
        .padding(18)
        .frame(width: 380)
        .onAppear { fill(model.thresholds) }
    }

    private func fill(_ t: Thresholds) {
        cpuE = fmt(t.cpuElevated); cpuC = fmt(t.cpuCritical); batE = fmt(t.batElevated); batC = fmt(t.batCritical)
        loadE = fmt(t.loadElevated); loadC = fmt(t.loadCritical)
        diskE = fmt(t.diskElevated); diskC = fmt(t.diskCritical)
        error = nil
    }
    private func fmt(_ v: Double) -> String { v == v.rounded() ? String(Int(v)) : String(v) }
    private func num(_ s: String) -> Double? { Double(s.trimmingCharacters(in: .whitespaces).replacingOccurrences(of: ",", with: ".")) }

    private func save() {
        guard let a = num(cpuE), let b = num(cpuC), let c = num(batE), let d = num(batC), let e = num(loadE), let f = num(loadC),
              let g = num(diskE), let h = num(diskC) else {
            error = "Please enter numbers only."; return
        }
        let t = Thresholds(cpuElevated: a, cpuCritical: b, batElevated: c, batCritical: d, loadElevated: e, loadCritical: f,
                           diskElevated: g, diskCritical: h)
        if a >= b || c >= d || e >= f || g >= h { error = "ELEVATED must be lower than CRITICAL."; return }
        if !t.isValid { error = "CPU thresholds must be between 20 and 110 \u{00B0}C, battery 10-80 \u{00B0}C, CPU load 5-100 %, disk 20-100 \u{00B0}C."; return }
        model.thresholds = t
        t.save()
        close()
    }
}
