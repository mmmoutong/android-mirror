// swift-tools-version:6.0
import PackageDescription

let package = Package(
    name: "AndroidMirror",
    platforms: [.macOS(.v14)],
    targets: [
        .executableTarget(
            name: "AndroidMirror",
            path: "Sources/AndroidMirror",
            linkerSettings: [
                .linkedFramework("AppKit"),
                .linkedFramework("AVFoundation"),
                .linkedFramework("CoreMedia"),
                .linkedFramework("VideoToolbox"),
                .linkedFramework("UserNotifications"),
            ]
        ),
    ],
    swiftLanguageModes: [.v5]
)
