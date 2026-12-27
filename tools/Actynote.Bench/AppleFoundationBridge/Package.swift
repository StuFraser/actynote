// swift-tools-version: 6.2
import PackageDescription

let package = Package(
    name: "ActynoteAppleFoundationBridge",
    platforms: [.macOS(.v26)],
    products: [.executable(name: "ActynoteAppleFoundationBridge", targets: ["ActynoteAppleFoundationBridge"])],
    targets: [.executableTarget(name: "ActynoteAppleFoundationBridge")]
)
