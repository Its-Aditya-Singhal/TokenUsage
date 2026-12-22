// swift-tools-version:5.10
import PackageDescription

let package = Package(
    name: "TokenUsage",
    platforms: [.macOS(.v14)],
    targets: [
        .executableTarget(name: "TokenUsage", path: "Sources/TokenUsage"),
        .testTarget(name: "TokenUsageTests", dependencies: ["TokenUsage"], path: "Tests/TokenUsageTests"),
    ]
)
