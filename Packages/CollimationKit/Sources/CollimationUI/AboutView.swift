// Packages/CollimationKit/Sources/CollimationUI/AboutView.swift
//
// Purpose:
//   The About box, the button that opens it, and the Mac's About window.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import SwiftUI

/// What the app is for, links to its documents and source code, and credit for others' work.
struct AboutView: View {
    /// Whether the screen is red, unlike the browser that the links open.
    @Environment(\.isNightMode) private var night

    var body: some View {
        Form {
            Section {
                VStack(alignment: .leading, spacing: 8) {
                    Text("Collimation Buddy").font(.title2.bold()).accessibilityAddTraits(.isHeader)
                    Text(AboutContent.version).font(.subheadline).foregroundStyle(.secondaryText)
                    Text(AboutContent.purpose).fixedSize(horizontal: false, vertical: true)
                }
                .padding(.vertical, 4)
            }

            Section {
                ForEach(AboutContent.links) { link in
                    Link(destination: link.url) { Label(link.title, systemImage: link.systemImage).linkColor() }
                }
            } footer: {
                VStack(alignment: .leading, spacing: 6) {
                    Text(AboutContent.openSource)
                    Text(AboutContent.copyright)
                    if night { Text("Links open in the web browser, which is not red.") }
                }
                .foregroundStyle(.secondaryText)
            }

            Section {
                ForEach(AboutContent.software) { AboutCreditRow(credit: $0) }
            } header: {
                Text("Open Source and Other Software")
            } footer: {
                Text(AboutContent.softwareNote).foregroundStyle(.secondaryText)
            }

            Section("Star Data") {
                ForEach(AboutContent.data) { AboutCreditRow(credit: $0) }
            }
        }
        .formStyle(.grouped)
        .navigationTitle("About")
    }
}

/// One credit, with links to its website and license.
private struct AboutCreditRow: View {
    /// What is credited.
    let credit: AboutCredit

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(credit.name).font(.headline)
            Text(credit.use).font(.subheadline)
            Text(credit.notice).font(.caption).foregroundStyle(.secondaryText)
            Link(destination: credit.website) { Text("Website").linkColor() }
                .accessibilityLabel("\(credit.name) website")
            if let license = credit.license, let url = credit.licenseURL {
                Link(destination: url) { Text(license).linkColor() }
                    .accessibilityLabel("\(credit.name) license: \(license)")
            }
        }
        .fixedSize(horizontal: false, vertical: true)
        .font(.subheadline)
        // Without this, a tap anywhere in the row of a list opens all its links.
        .buttonStyle(.borderless)
        .padding(.vertical, 2)
    }
}

/// Colors a link's label like the other controls. The Mac shows links in blue or gray whatever the tint
/// is, and the red of night mode turns blue almost black.
private struct LinkColor: ViewModifier {
    /// Whether the screen is red.
    @Environment(\.isNightMode) private var night

    /// Adds the color.
    /// - Parameter content: The link's label.
    /// - Returns: The view.
    func body(content: Content) -> some View {
        content.foregroundStyle(night ? AnyShapeStyle(.white) : AnyShapeStyle(.tint))
    }
}

extension View {
    /// Colors a link's label so that it is readable in both modes.
    /// - Returns: The view.
    fileprivate func linkColor() -> some View {
        modifier(LinkColor())
    }
}

/// Opens the About box in a sheet, in the colors of the screen it is on.
public struct AboutButton: View {
    /// Whether the screen the button is on is red.
    @Environment(\.isNightMode) private var night
    /// Whether the About box is open.
    @State private var isOpen = false

    /// Creates the button.
    public init() {}

    public var body: some View {
        Button { isOpen = true } label: { Label("About Collimation Buddy", systemImage: "info.circle") }
            .sheet(isPresented: $isOpen) {
                NavigationStack {
                    AboutView()
                        #if os(iOS)
                        .navigationBarTitleDisplayMode(.inline)
                        #endif
                        .toolbar {
                            ToolbarItem(placement: .confirmationAction) { Button("Done") { isOpen = false } }
                        }
                }
                .observingTheme(night ? .night : .day)
                .presentationBackground(.black)
                .macSheetSize(minWidth: 460, minHeight: 560)
            }
    }
}

/// The mode of the last session shown on this device, which may have been a remote's. The Mac's About
/// window uses it, as it belongs to no session.
enum ShownObservingMode {
    /// Where the mode is saved.
    static let key = "shownObservingMode"
}

#if os(macOS)
/// The About window that the Mac app's menu opens in place of the system's.
public struct AboutWindow: Scene {
    /// What to pass to `openWindow` to open it.
    public static let id = "about"
    /// The mode whose colors it is shown in.
    @AppStorage(ShownObservingMode.key) private var mode: ObservingMode = .day

    /// Creates the window's scene.
    public init() {}

    public var body: some Scene {
        Window("About Collimation Buddy", id: Self.id) {
            AboutView()
                .scrollContentBackground(.hidden)
                .background(.black)
                .observingTheme(mode)
                .frame(minWidth: 460, minHeight: 400)
        }
        .defaultSize(width: 500, height: 680)
        // Only the app menu opens it: not the Window menu, and not the app when it starts.
        .commandsRemoved()
        .defaultLaunchBehavior(.suppressed)
        .restorationBehavior(.disabled)
    }
}

extension View {
    /// Closes the About window when this view's window closes, so that it can't keep the app open by itself.
    /// - Returns: The view.
    public func closesAboutWindow() -> some View {
        modifier(ClosesAboutWindow())
    }
}

/// Closes the About window when the view disappears.
private struct ClosesAboutWindow: ViewModifier {
    /// Closes a window.
    @Environment(\.dismissWindow) private var dismissWindow

    /// Adds the behavior.
    /// - Parameter content: The main window's content.
    /// - Returns: The view.
    func body(content: Content) -> some View {
        content.onDisappear { dismissWindow(id: AboutWindow.id) }
    }
}

/// The app menu's About item.
public struct AboutCommands: Commands {
    /// Opens the window.
    @Environment(\.openWindow) private var openWindow

    /// Creates the menu item.
    public init() {}

    public var body: some Commands {
        CommandGroup(replacing: .appInfo) {
            Button("About Collimation Buddy") { openWindow(id: AboutWindow.id) }
        }
    }
}
#endif

#Preview("About") {
    NavigationStack { AboutView() }.observingTheme(.day)
}
