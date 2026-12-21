import AppKit
import Foundation
import SidecarCore
import SwiftUI
import Testing
@testable import OptimisarrSidecar

@MainActor
struct PulseAppearanceTests {
    @Test func spectrumMatchesTheStylesheetInBothSchemes() throws {
        let root = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
            .appendingPathComponent("../../../..").standardizedFileURL
        let css = try String(contentsOf: root.appendingPathComponent("web/src/app.css"), encoding: .utf8)
        let declared = css.split(separator: "\n").filter { $0.contains("--pulse-spectrum:") }.map(String.init)
        try #require(declared.count == 6)
        for (line, stops) in zip(declared.prefix(2), [PulseSpectrum.light, PulseSpectrum.dark]) {
            let last = stops.count - 1
            let written = stops.enumerated().map { index, stop in
                index == 0 || index == last ? stop.css : "\(stop.css) \(Int((stop.location * 100).rounded()))%"
            }.joined(separator: ", ")
            #expect(line.contains("linear-gradient(90deg, \(written));"))
            #expect(stops.first?.location == 0 && stops.last?.location == 1)
        }
    }

    @Test func connectedIsVioletAndEveryOtherStateIsHollow() {
        let connected: [SidecarStatus] = [.connected(workerId: 1, lastCheckIn: .now),
                                          .working(jobId: 1, progress: .measuring)]
        for status in connected {
            #expect(status.isConnected)
            #expect(status.tone == .live)
        }
        let others: [(SidecarStatus, Tone)] = [
            (.unpaired, .info), (.pairing, .info), (.unreachable(reason: "x"), .warn),
            (.disabledOnServer(reason: "x"), .warn), (.revoked, .bad), (.pairingFailed(reason: "x"), .bad)]
        for (status, tone) in others {
            #expect(!status.isConnected)
            #expect(status.tone == tone)
        }
    }

    @Test func anythingHoldingNewWorkBackIsGold() {
        let status = SidecarStatus.connected(workerId: 1, lastCheckIn: .now)
        #expect(SidecarMenu.chipTone(.posed(status: status)) == .live)
        #expect(SidecarMenu.chipTone(.posed(status: status, freeScratchBytes: 0)) == .warn)
        #expect(SidecarMenu.chipTone(.posed(status: status, workReadinessNotice: "Held")) == .warn)
        var shutdown = ShutdownCountdown()
        shutdown.arm()
        #expect(SidecarMenu.chipTone(.posed(status: status, shutdown: shutdown)) == .warn)
        let paused = SidecarSession.posed(status: status)
        paused.setPaused(true)
        #expect(SidecarMenu.chipTone(paused) == .warn)
        #expect(SidecarMenu.chipTone(.posed(status: .revoked)) == .bad)
    }

    @Test func eachStageTakesItsDashboardColour() {
        #expect(ProgressPaint(.encoding(encodedSeconds: 1)) == .spectrum)
        #expect(ProgressPaint(.measuring) == .verification)
        #expect(ProgressPaint(.stageOnly(.measuring)) == .verification)
        #expect(ProgressPaint(.fetchingSource(received: 1, total: 2)) == .violet)
        #expect(ProgressPaint(.delivering(sent: 1, total: 2)) == .violet)
    }

    @Test func reducedMotionHoldsTheSweepStillAndClearOfTheLeadingEdge() {
        let dates = (0..<20).map { Date(timeIntervalSinceReferenceDate: Double($0) * 0.13) }
        let still = Set(dates.map { PulseProgressBar.sweepStart(at: $0, still: true) })
        #expect(still.count == 1)
        #expect(still.allSatisfy { $0 > 0 && $0 + PulseProgressBar.sweepLength < 1 })
        let moving = dates.map { PulseProgressBar.sweepStart(at: $0, still: false) }
        #expect(Set(moving).count > 1)
        #expect(moving.allSatisfy { $0 >= -PulseProgressBar.sweepLength && $0 <= 1 })
    }

    @Test func loadMeterStaysInsideItsTrack() {
        #expect(LoadMeter(resource: .cpu, load: nil) == nil)
        #expect(LoadMeter(resource: .gpu, load: 0) != nil)
        #expect(LoadMeter.fill(-0.2) == 0)
        #expect(LoadMeter.fill(0.31) == 0.31)
        #expect(LoadMeter.fill(1.7) == 1)
    }

    @Test func menuBarBadgeIsHollowWhenOutOfTouchAndSolidWhenSomebodyMustAct() throws {
        _ = NSApplication.shared
        let connected = try badgeCentre(.connected(workerId: 1, lastCheckIn: .now))
        let offline = try badgeCentre(.unreachable(reason: "x"))
        let revoked = try badgeCentre(.revoked)
        #expect(offline != connected)
        #expect(abs(offline.redComponent - offline.greenComponent) < 0.1, "The ring's middle is the plain knock-out")
        #expect(revoked.redComponent - revoked.greenComponent > 0.3, "A fault's badge is filled raspberry")
    }

    private func badgeCentre(_ status: SidecarStatus) throws -> NSColor {
        let image = MenuBarIcon.image(for: status, reduceMotion: true)
        let scale = 10
        let bitmap = try #require(NSBitmapImageRep(
            bitmapDataPlanes: nil, pixelsWide: 18 * scale, pixelsHigh: 18 * scale, bitsPerSample: 8,
            samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB,
            bytesPerRow: 0, bitsPerPixel: 0))
        NSGraphicsContext.saveGraphicsState()
        defer { NSGraphicsContext.restoreGraphicsState() }
        let context = try #require(NSGraphicsContext(bitmapImageRep: bitmap))
        context.imageInterpolation = .none
        NSGraphicsContext.current = context
        image.draw(in: NSRect(x: 0, y: 0, width: 18 * scale, height: 18 * scale))
        // The badge is centred on (14.5, 3.5) from the bottom left; a bitmap counts from the top.
        return try #require(bitmap.colorAt(x: 145, y: 180 - 35))
    }

    @Test func everyColourSchemeLoadsPackagedArtworkAndMenuBarIcons() {
        _ = NSApplication.shared
        let status = SidecarStatus.connected(workerId: 1, lastCheckIn: .now)
        let working = SidecarStatus.working(jobId: 1, progress: .encoding(encodedSeconds: 1))
        for scheme in SidecarColourScheme.allCases {
            #expect(MenuBarIcon.artwork(dark: true, scheme: scheme).size.width > 0)
            #expect(MenuBarIcon.artwork(dark: false, scheme: scheme).size.width > 0)
            #expect(MenuBarIcon.image(for: status, scheme: scheme).size == NSSize(width: 18, height: 18))
            #expect(MenuBarIcon.image(for: working, spin: 0.25, scheme: scheme, reduceMotion: false).size == NSSize(width: 18, height: 18))
            #expect(MenuBarIcon.headerArtwork(for: working, spin: 0.25, dark: true, scheme: scheme, reduceMotion: false).size == NSSize(width: 48, height: 48))
            #expect(MenuBarIcon.headerArtwork(for: working, spin: 0.25, dark: false, scheme: scheme, reduceMotion: false).size == NSSize(width: 48, height: 48))
            #expect(MenuBarIcon.headerArtwork(for: working, spin: 0.25, dark: true, scheme: scheme, reduceMotion: true) === MenuBarIcon.artwork(dark: true, scheme: scheme))
            #expect(MenuBarIcon.headerArtwork(for: status, spin: 0.25, dark: true, scheme: scheme, reduceMotion: false) === MenuBarIcon.artwork(dark: true, scheme: scheme))
            #expect(MenuBarIcon.appIcon(for: scheme).size == NSSize(width: 512, height: 512))
        }
    }
}
