import AppKit
import SwiftUI

/// A grouped block of content inside the panel: the system's quiet fill, no outline.
///
/// Not glass. The popover itself is glass on macOS 26, and the controls are; content sitting on
/// glass stays a plain grouped surface, as Apple's own menus and Control Centre modules do.
private struct MonitorCard: ViewModifier {
    let backdrop: Data?
    @Environment(\.colorScheme) private var colorScheme
    @Environment(\.accessibilityReduceTransparency) private var reduceTransparency

    func body(content: Content) -> some View {
        let shape = RoundedRectangle(cornerRadius: 14, style: .continuous)
        let image = reduceTransparency ? nil : backdrop.flatMap(NSImage.init(data:))
        content.padding(14)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background {
                ZStack {
                    shape.fill(.fill.quaternary)
                    if let image {
                        GeometryReader { proxy in
                            Image(nsImage: image)
                                .resizable()
                                .scaledToFill()
                                .frame(width: proxy.size.width, height: proxy.size.height)
                                .clipped()
                                .blur(radius: 18)
                                .scaleEffect(1.18)
                                .opacity(colorScheme == .dark ? 0.30 : 0.20)
                        }
                        .accessibilityHidden(true)
                        LinearGradient(
                            colors: [
                                Color(nsColor: .windowBackgroundColor).opacity(colorScheme == .dark ? 0.72 : 0.84),
                                Color(nsColor: .windowBackgroundColor).opacity(colorScheme == .dark ? 0.44 : 0.60),
                            ],
                            startPoint: .leading,
                            endPoint: .trailing
                        )
                    }
                }
                .clipShape(shape)
            }
            .overlay {
                if image != nil {
                    shape.strokeBorder(Instrument.ink.opacity(colorScheme == .dark ? 0.08 : 0.06), lineWidth: 1)
                }
            }
    }
}

extension View {
    func monitorCard(backdrop: Data? = nil) -> some View { modifier(MonitorCard(backdrop: backdrop)) }

    /// The system button for an action in the panel: glass on macOS 26, bordered before it.
    /// `prominent` is the one button that does the thing.
    func panelButton(prominent: Bool = false) -> some View { modifier(PanelButton(prominent: prominent)) }
}

private struct PanelButton: ViewModifier {
    let prominent: Bool
    @Environment(\.snapshotRendering) private var snapshot

    func body(content: Content) -> some View {
        // Glass needs the macOS 26 SDK (Swift 6.2 / Xcode 26) to build, as well as macOS 26 to run.
        #if compiler(>=6.2)
        if #available(macOS 26, *), !snapshot {
            if prominent { content.buttonStyle(.glassProminent).controlSize(.large) }
            else { content.buttonStyle(.glass).controlSize(.large) }
        } else {
            bordered(content)
        }
        #else
        bordered(content)
        #endif
    }

    @ViewBuilder private func bordered(_ content: Content) -> some View {
        if prominent { content.buttonStyle(.borderedProminent).controlSize(.large) }
        else { content.buttonStyle(.bordered).controlSize(.large) }
    }
}

extension EnvironmentValues {
    /// Set by `--render-menu`, which pictures the panel offscreen where glass cannot be drawn.
    @Entry var snapshotRendering = false
}
