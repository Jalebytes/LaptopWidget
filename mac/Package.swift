// swift-tools-version:5.9
// Laptop Widget for macOS: battery + CPU temperatures, power, memory. Built by GitHub Actions (see .github/workflows/mac.yml).
import PackageDescription

let package = Package(
    name: "LaptopWidget",
    platforms: [.macOS(.v13)],
    targets: [
        .executableTarget(
            name: "LaptopWidget",
            path: "Sources/LaptopWidget",
            linkerSettings: [.linkedFramework("IOKit"), .linkedFramework("AppKit"), .linkedFramework("SwiftUI"), .linkedFramework("CoreLocation"), .linkedFramework("ServiceManagement"), .linkedFramework("CoreWLAN")]
        )
    ]
)
