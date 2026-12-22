// Packages/CollimationKit/Sources/CollimationUI/HistoryView.swift
//
// Purpose:
//   Shows a telescope's past collimation sessions with their pictures.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Charts
import CollimationCore
import SwiftUI
#if canImport(UIKit)
import UIKit
#else
import AppKit
#endif

/// A telescope's collimation sessions: how far off it was on arrival, over time.
struct HistoryView: View {
    let surface: any ControlSurface
    let profileID: UUID
    let profileName: String
    @State private var entries: [SessionLogEntry] = []
    @State private var loaded = false
    /// The last request got no answer (remote on a slow link); rows already shown stay.
    @State private var unavailable = false

    private var coarse: [SessionLogEntry] { entries.filter { $0.before.mode == .coarse } }

    var body: some View {
        List {
            if unavailable, !loaded {
                Text("Couldn't load the history from the scope camera. Check the connection and try again.")
                    .foregroundStyle(.secondaryText)
            }
            if loaded, entries.isEmpty {
                Text("No sessions yet. Each time you collimate this telescope, the app records how far off it was when you started.")
                    .foregroundStyle(.secondaryText)
            }
            if coarse.count >= 2 {
                Section {
                    Chart(coarse) { e in
                        LineMark(x: .value("Date", e.started), y: .value("Error", e.before.error * 100))
                            .foregroundStyle(Color.primary) // default blue turns black under the night filter
                        PointMark(x: .value("Date", e.started), y: .value("Error", e.before.error * 100))
                            .foregroundStyle(Color.primary)
                    }
                    .chartYAxisLabel("%")
                    .frame(height: 160)
                } header: {
                    Text("Error on Arrival (Coarse)")
                }
            }
            if !entries.isEmpty {
                Section {
                    ForEach(entries) { entry in
                        NavigationLink {
                            HistoryEntryView(surface: surface, entry: entry)
                        } label: {
                            HistoryRow(entry: entry)
                        }
                    }
                    .onDelete { offsets in
                        for i in offsets { surface.deleteHistoryEntry(entries[i].id) }
                        entries.remove(atOffsets: offsets)
                    }
                } header: {
                    Text(profileName)
                }
            }
        }
        .navigationTitle("History")
        .task(id: surface.historyRevision) {
            if let loaded = await surface.history(for: profileID) {
                entries = loaded
                self.loaded = true
                unavailable = false
            } else {
                unavailable = true
            }
        }
    }
}

struct HistoryRow: View {
    let entry: SessionLogEntry

    var body: some View {
        VStack(alignment: .leading, spacing: 2) {
            HStack {
                Text(entry.started, format: .dateTime.day().month(.abbreviated).year())
                Spacer()
                Text(status).foregroundStyle(.secondaryText)
            }
            Text(readings).monospacedDigit()
            if let seeing = entry.before.seeing {
                Text("Seeing \(seeing.title.lowercased())").font(.caption).foregroundStyle(.secondaryText)
            }
        }
    }

    private var readings: String {
        var s = "\(entry.before.mode.title) \(percent(entry.before.error))"
        if let after = entry.after { s += " \u{2192} \(percent(after.error))" }
        return s
    }

    private var status: String {
        guard let done = entry.collimatedAt else { return "not collimated" }
        return "\u{2713} \(max(1, Int((done.timeIntervalSince(entry.started) / 60).rounded()))) min"
    }
}

/// An error as a percentage.
/// - Parameter error: The error, where 1 is 100%.
/// - Returns: The text.
func percent(_ error: Double) -> String { String(format: "%.1f%%", error * 100) }

extension AnalysisMode {
    var title: String { self == .coarse ? "Coarse" : "Fine" }
}

/// One session: the star before and after, with its readings.
struct HistoryEntryView: View {
    let surface: any ControlSurface
    let entry: SessionLogEntry
    @State private var before: Image?
    @State private var after: Image?

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 16) {
                Text(entry.started, format: .dateTime.day().month().year().hour().minute())
                    .font(.headline)
                HStack(alignment: .top, spacing: 12) {
                    picture("Before", before, entry.before)
                    if let reading = entry.after { picture("After", after, reading) }
                }
                if entry.after == nil {
                    Text("Not collimated in this session.").foregroundStyle(.secondaryText)
                }
            }
            .padding()
        }
        .navigationTitle("Session")
        .task {
            if entry.hasBeforePicture { before = Self.image(await surface.historyPicture(entry.id, after: false)) }
            if entry.hasAfterPicture { after = Self.image(await surface.historyPicture(entry.id, after: true)) }
        }
    }

    /// A picture with its title and reading.
    /// - Parameters:
    ///   - title: The title.
    ///   - image: The picture, or nil when there is none.
    ///   - reading: The reading taken with it.
    /// - Returns: The view.
    private func picture(_ title: String, _ image: Image?, _ reading: LoggedReading) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(title).font(.subheadline.bold())
            Group {
                if let image {
                    image.resizable().interpolation(.medium).scaledToFit()
                } else {
                    Rectangle().fill(.gray.opacity(0.2)).aspectRatio(4.0 / 3.0, contentMode: .fit)
                }
            }
            .frame(maxWidth: .infinity)
            Text("\(reading.mode.title) \(percent(reading.error))").monospacedDigit()
            if let seeing = reading.seeing {
                Text("Seeing \(seeing.title.lowercased())").font(.caption).foregroundStyle(.secondaryText)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    /// Reads a picture for display.
    /// - Parameter data: The JPEG data, or nil.
    /// - Returns: The picture, or nil when there is none that can be read.
    private static func image(_ data: Data?) -> Image? {
        guard let data else { return nil }
        #if canImport(UIKit)
        return UIImage(data: data).map(Image.init(uiImage:))
        #else
        return NSImage(data: data).map(Image.init(nsImage:))
        #endif
    }
}
