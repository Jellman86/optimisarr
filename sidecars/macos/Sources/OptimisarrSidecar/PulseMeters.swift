import SidecarCore
import SwiftUI

/// The Pulse spectrum, stop for stop as `--pulse-spectrum` in `web/src/app.css`.
/// `PulseAppearanceTests` fails if the two drift apart.
enum PulseSpectrum {
    struct Stop: Equatable {
        let css: String
        let location: Double
    }

    static let light = [Stop(css: "#7135c9", location: 0), Stop(css: "#ad259d", location: 0.34),
                        Stop(css: "#cc275a", location: 0.64), Stop(css: "#c34b24", location: 0.84),
                        Stop(css: "#a66b00", location: 1)]
    static let dark = [Stop(css: "#a779ff", location: 0), Stop(css: "#e16cde", location: 0.34),
                       Stop(css: "#ff7192", location: 0.64), Stop(css: "#ff9162", location: 0.84),
                       Stop(css: "#ffcc57", location: 1)]

    private static let greenLight = [Stop(css: "#00668c", location: 0), Stop(css: "#007b79", location: 0.34),
                                     Stop(css: "#008261", location: 0.64), Stop(css: "#33812e", location: 0.84),
                                     Stop(css: "#568020", location: 1)]
    private static let greenDark = [Stop(css: "#38b9e2", location: 0), Stop(css: "#22d6c0", location: 0.34),
                                    Stop(css: "#40e797", location: 0.64), Stop(css: "#86ed63", location: 0.84),
                                    Stop(css: "#c8f463", location: 1)]

    private static let blueLight = [Stop(css: "#573ad3", location: 0), Stop(css: "#2454d5", location: 0.34),
                                    Stop(css: "#006cc6", location: 0.64), Stop(css: "#0076a1", location: 0.84),
                                    Stop(css: "#007e83", location: 1)]
    private static let blueDark = [Stop(css: "#a088ff", location: 0), Stop(css: "#6b98ff", location: 0.34),
                                   Stop(css: "#45baff", location: 0.64), Stop(css: "#36def8", location: 0.84),
                                   Stop(css: "#60f4e4", location: 1)]

    static func gradient(for scheme: ColorScheme, palette: SidecarColourScheme = .pulse) -> LinearGradient {
        let stops: [Stop] = switch (palette, scheme == .dark) {
        case (.pulse, false): light
        case (.pulse, true): dark
        case (.green, false): greenLight
        case (.green, true): greenDark
        case (.blue, false): blueLight
        case (.blue, true): blueDark
        }
        return LinearGradient(stops: stops.map {
            Gradient.Stop(color: Color(nsColor: NSColor(css: $0.css)), location: $0.location)
        }, startPoint: .leading, endPoint: .trailing)
    }
}

/// Which colour a stage's bar takes. The stage is always named in text beside it.
enum ProgressPaint: Equatable {
    /// Bytes moving, or a stage with no colour of its own.
    case violet
    /// Encoding: violet to gold.
    case spectrum
    /// Checking work that is already done.
    case verification

    init(_ progress: JobProgress) {
        switch progress {
        case .encoding, .stageOnly(.encoding): self = .spectrum
        case .measuring, .stageOnly(.measuring): self = .verification
        default: self = .violet
        }
    }
}

/// A job's progress: a fill when there is an honest fraction, a sweep when there is not.
struct PulseProgressBar: View {
    let paint: ProgressPaint
    let fraction: Double?
    @Environment(\.colorScheme) private var scheme
    @Environment(\.sidecarColourScheme) private var palette
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.accessibilityDifferentiateWithoutColor) private var differentiate
    @Environment(\.snapshotRendering) private var snapshot

    var body: some View {
        MeterTrack(height: differentiate ? 8 : 6) { width in
            if let fraction {
                // The colour covers the whole track and the fill only uncovers it, so a short
                // fill is violet rather than a squeezed spectrum.
                colour.frame(width: width)
                    .mask(alignment: .leading) { Capsule().frame(width: width * fraction) }
                    .animation(reduceMotion ? nil : .easeOut(duration: 0.3), value: fraction)
            } else {
                TimelineView(.animation(minimumInterval: 1 / 30, paused: reduceMotion || snapshot)) { context in
                    // A sweep measures nothing, so it carries the whole spectrum with it.
                    colour.frame(width: width * Self.sweepLength).clipShape(Capsule())
                        .offset(x: width * Self.sweepStart(at: context.date, still: reduceMotion || snapshot))
                }
            }
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("Progress")
        .accessibilityValue(fraction.map { "\(Int(($0 * 100).rounded())) percent" } ?? "in progress")
    }

    @ViewBuilder private var colour: some View {
        switch paint {
        case .violet: Rectangle().fill(Instrument.pulse(for: palette))
        case .spectrum:
            Rectangle().fill(PulseSpectrum.gradient(for: scheme, palette: palette))
                .overlay { if differentiate { Notches(spacing: 7, gap: 2) } }
        case .verification: Rectangle().fill(Instrument.pulse(for: palette))
        }
    }

    static let sweepLength = 0.4
    private static let sweepPeriod = 1.8

    /// Where the sweep begins, as a fraction of the track. Held still it sits in the middle,
    /// clear of the leading edge, so it cannot be read as a percentage.
    static func sweepStart(at date: Date, still: Bool) -> Double {
        guard !still else { return (1 - sweepLength) / 2 }
        let phase = date.timeIntervalSinceReferenceDate
            .truncatingRemainder(dividingBy: sweepPeriod) / sweepPeriod
        let eased = (1 - cos(phase * .pi)) / 2
        return -sweepLength + eased * (1 + sweepLength)
    }
}

/// A slim load bar. The resource and its percentage are always written beside it.
struct LoadMeter: View {
    enum Resource { case cpu, gpu }

    let resource: Resource
    let load: Double

    init?(resource: Resource, load: Double?) {
        guard let load else { return nil }
        self.resource = resource
        self.load = load
    }

    @Environment(\.accessibilityDifferentiateWithoutColor) private var differentiate
    @Environment(\.sidecarColourScheme) private var palette

    var body: some View {
        MeterTrack(height: 5) { width in
            Rectangle().fill(resource == .cpu ? Instrument.pulse(for: palette) : Instrument.orchid(for: palette))
                .overlay { if differentiate && resource == .gpu { Notches(spacing: 6, gap: 1) } }
                .frame(width: width)
                .mask(alignment: .leading) { Capsule().frame(width: width * Self.fill(load)) }
        }
        .accessibilityHidden(true)
    }

    static func fill(_ load: Double) -> Double { min(max(load, 0), 1) }
}

/// The recessed capsule both bars sit in, edged when the Mac asks for more contrast.
private struct MeterTrack<Content: View>: View {
    let height: Double
    @ViewBuilder let content: (Double) -> Content
    @Environment(\.colorSchemeContrast) private var contrast

    var body: some View {
        GeometryReader { area in
            ZStack(alignment: .leading) {
                Rectangle().fill(Instrument.well)
                content(area.size.width)
            }
            .clipShape(Capsule())
            .overlay { if contrast == .increased { Capsule().strokeBorder(Instrument.ink, lineWidth: 1) } }
        }
        .frame(height: height)
    }
}

/// Gaps cut across a bar, so it has a shape of its own as well as a colour.
private struct Notches: View {
    let spacing: Double
    let gap: Double

    var body: some View {
        Canvas { context, size in
            for x in stride(from: spacing - gap, to: size.width, by: spacing) {
                context.fill(Path(CGRect(x: x, y: 0, width: gap, height: size.height)),
                             with: .color(Color(nsColor: .windowBackgroundColor)))
            }
        }
    }
}

/// Whether the server is in touch: filled violet when it is, a hollow ring when it is not.
struct ConnectionDot: View {
    let connected: Bool
    @Environment(\.sidecarColourScheme) private var palette

    var body: some View {
        Group {
            if connected {
                Circle().fill(Instrument.pulse(for: palette))
                    .background(Circle().fill(Instrument.pulseSoft(for: palette)).padding(-3))
            } else {
                Circle().strokeBorder(Instrument.ink3, lineWidth: 1.5)
            }
        }
        .frame(width: 8, height: 8)
        .accessibilityLabel(connected ? "Connected" : "Not connected")
    }
}
