import AppKit
import SidecarCore

/// The same Pulse artwork used by the application, Finder and the Windows tray.
@MainActor
enum MenuBarIcon {
    private struct SchemeAssets {
        let darkArtwork: NSImage
        let lightArtwork: NSImage
        let darkFrames: [NSImage]
        let lightFrames: [NSImage]
        let darkHeaderFrames: [NSImage]
        let lightHeaderFrames: [NSImage]
    }

    static let artwork = loadArtwork(named: "BrandMark")
    static let lightArtwork = loadArtwork(named: "BrandMarkLight")
    static let motionArtwork = loadArtwork(named: "BrandMotion")
    static let lightMotionArtwork = loadArtwork(named: "BrandMotionLight")
    static let darkFrames = frames(from: motionArtwork, size: 18)
    private static let lightFrames = frames(from: lightMotionArtwork, size: 18)
    private static let darkHeaderFrames = frames(from: motionArtwork, size: 48)
    private static let lightHeaderFrames = frames(from: lightMotionArtwork, size: 48)
    private static var schemeCache: [SidecarColourScheme: SchemeAssets] = [:]
    static let frameCount = 88

    private static func suffix(for scheme: SidecarColourScheme) -> String {
        switch scheme {
        case .pulse: ""
        case .green: "Green"
        case .blue: "Blue"
        }
    }

    private static func assets(for scheme: SidecarColourScheme) -> SchemeAssets {
        if let cached = schemeCache[scheme] { return cached }
        let created: SchemeAssets
        if scheme == .pulse {
            created = SchemeAssets(darkArtwork: artwork, lightArtwork: lightArtwork,
                                   darkFrames: darkFrames, lightFrames: lightFrames,
                                   darkHeaderFrames: darkHeaderFrames, lightHeaderFrames: lightHeaderFrames)
        } else {
            let prefix = suffix(for: scheme)
            let darkMark = loadArtwork(named: "BrandMark\(prefix)")
            let lightMark = loadArtwork(named: "BrandMark\(prefix)Light")
            let darkMotion = loadArtwork(named: "BrandMotion\(prefix)")
            let lightMotion = loadArtwork(named: "BrandMotion\(prefix)Light")
            created = SchemeAssets(darkArtwork: darkMark, lightArtwork: lightMark,
                                   darkFrames: frames(from: darkMotion, size: 18),
                                   lightFrames: frames(from: lightMotion, size: 18),
                                   darkHeaderFrames: frames(from: darkMotion, size: 48),
                                   lightHeaderFrames: frames(from: lightMotion, size: 48))
        }
        schemeCache[scheme] = created
        return created
    }

    static func artwork(dark: Bool, scheme: SidecarColourScheme) -> NSImage {
        let loaded = assets(for: scheme)
        return dark ? loaded.darkArtwork : loaded.lightArtwork
    }

    static func headerArtwork(for status: SidecarStatus, spin: Double, dark: Bool,
                              scheme: SidecarColourScheme, reduceMotion: Bool) -> NSImage {
        let loaded = assets(for: scheme)
        if let frame = frameIndex(for: status, spin: spin, reduceMotion: reduceMotion) {
            return (dark ? loaded.darkHeaderFrames : loaded.lightHeaderFrames)[frame]
        }
        return dark ? loaded.darkArtwork : loaded.lightArtwork
    }

    /// Rounded dark application tile matching AppIcon.icns for live Dock/app-switcher updates.
    static func appIcon(for scheme: SidecarColourScheme) -> NSImage {
        let size: CGFloat = 512
        let mark = artwork(dark: true, scheme: scheme)
        return NSImage(size: NSSize(width: size, height: size), flipped: false) { rect in
            NSColor(css: "#19191e").setFill()
            NSBezierPath(roundedRect: rect, xRadius: size * 0.225, yRadius: size * 0.225).fill()
            let inset = size * 0.06
            mark.draw(in: rect.insetBy(dx: inset, dy: inset))
            return true
        }
    }

    private static func loadArtwork(named name: String) -> NSImage {
        let url = resourceURL(named: name, applicationURL: Bundle.main.bundleURL,
                              resourceDirectory: Bundle.main.resourceURL) {
            Bundle.module.url(forResource: name, withExtension: "png")
        }
        guard let url, let image = NSImage(contentsOf: url) else {
            preconditionFailure("Missing packaged Pulse artwork: \(name)")
        }
        return image
    }

    /// A packaged app must use its own assets. SwiftPM's generated accessor can otherwise fall
    /// back to an absolute build-tree path and hide a broken release on the machine that built it.
    static func resourceURL(named name: String, applicationURL: URL, resourceDirectory: URL?,
                            developmentResource: () -> URL?) -> URL? {
        guard applicationURL.pathExtension == "app" else { return developmentResource() }
        guard let resourceDirectory else { return nil }
        let package = resourceDirectory.appendingPathComponent("OptimisarrSidecar_OptimisarrSidecar.bundle")
        // SwiftPM lays out plain resource directories; Xcode uses Contents/Resources bundles.
        for folder in [package.appendingPathComponent("Contents/Resources"), package] {
            let candidate = folder.appendingPathComponent(name + ".png")
            let resolved = candidate.resolvingSymlinksInPath().path
            guard resolved.hasPrefix(applicationURL.resolvingSymlinksInPath().path + "/") else { continue }
            if FileManager.default.fileExists(atPath: candidate.path) { return candidate }
        }
        return nil
    }

    static func image(for status: SidecarStatus, spin: Double = 0, scheme: SidecarColourScheme = .pulse,
                      reduceMotion: Bool? = nil) -> NSImage {
        let dark = NSApp.effectiveAppearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua
        let loaded = assets(for: scheme)
        if let frame = frameIndex(for: status, spin: spin,
                                  reduceMotion: reduceMotion ?? NSWorkspace.shared.accessibilityDisplayShouldReduceMotion) {
            return (dark ? loaded.darkFrames : loaded.lightFrames)[frame]
        }
        let image = NSImage(size: NSSize(width: 18, height: 18))
        image.lockFocus()
        let mark = dark ? loaded.darkArtwork : loaded.lightArtwork
        mark.draw(in: NSRect(x: 0, y: 0, width: 18, height: 18))
        if !status.isConnected {
            NSApp.effectiveAppearance.performAsCurrentDrawingAppearance {
                drawBadge(NSColor(status.tone.ink(for: scheme)), hollow: status.tone != .bad)
            }
        }
        image.unlockFocus()
        image.isTemplate = false
        return image
    }

    /// Hollow while the Mac is only out of touch, solid when somebody has to act.
    private static func drawBadge(_ colour: NSColor, hollow: Bool) {
        NSColor.windowBackgroundColor.setFill()
        NSBezierPath(ovalIn: NSRect(x: 11, y: 0, width: 7, height: 7)).fill()
        colour.set()
        if hollow {
            let ring = NSBezierPath(ovalIn: NSRect(x: 12.75, y: 1.75, width: 3.5, height: 3.5))
            ring.lineWidth = 1.5
            ring.stroke()
        } else {
            NSBezierPath(ovalIn: NSRect(x: 12, y: 1, width: 5, height: 5)).fill()
        }
    }

    static func frameIndex(for status: SidecarStatus, spin: Double, reduceMotion: Bool) -> Int? {
        guard !reduceMotion, case .working = status else { return nil }
        let phase = spin.truncatingRemainder(dividingBy: 1)
        return min(frameCount - 1, Int(max(0, phase) * Double(frameCount) + 1e-6))
    }

    private static func frames(from sheet: NSImage, size: CGFloat) -> [NSImage] {
        (0..<frameCount).map { frame in
            NSImage(size: NSSize(width: size, height: size), flipped: false) { rect in
                let source = NSRect(x: CGFloat(frame % 11 * 48), y: CGFloat((7 - frame / 11) * 48),
                                    width: 48, height: 48)
                sheet.draw(in: rect, from: source, operation: .copy, fraction: 1)
                return true
            }
        }
    }

    static func blend(from: NSImage, to: NSImage, progress: CGFloat) -> NSImage {
        NSImage(size: NSSize(width: 18, height: 18), flipped: false) { rect in
            from.draw(in: rect, from: .zero, operation: .sourceOver, fraction: 1 - progress)
            to.draw(in: rect, from: .zero, operation: .sourceOver, fraction: progress)
            return true
        }
    }
}
