// swift-tools-version:5.9
import PackageDescription

let package = Package(
    name: "DockPulse",
    platforms: [.macOS("14.2")],
    targets: [
        .executableTarget(
            name: "DockPulse",
            path: "Sources/DockPulse",
            linkerSettings: [
                .linkedFramework("ScreenCaptureKit"),
                .linkedFramework("Accelerate"),
                .linkedFramework("ServiceManagement"),
            ]
        )
    ]
)
