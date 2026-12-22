// Packages/CollimationKit/Sources/CollimationReplay/main.swift
//
// Purpose:
//   Re-analyzes a recording made with "Record Frames" in Collimation Buddy and reports the
//   measurement spread and what each collimation tolerance would have decided. Usage: swift run
//   collimation-replay <recording folder> [--frames]
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import Foundation

/// The arguments after the program's name.
let args = CommandLine.arguments.dropFirst()
// The recording's folder: the first argument that isn't an option.
guard let path = args.first(where: { !$0.hasPrefix("--") }) else {
    print("Usage: collimation-replay <recording folder> [--frames]")
    exit(2)
}
do {
    let (info, frames) = try FrameRecording.load(URL(fileURLWithPath: path))
    if let info {
        print("Recorded \(info.started.formatted()) on \(info.device), app \(info.appVersion), "
            + "\(info.observingMode.title)\(info.usesSimulatedStar ? ", simulated star" : "")")
    }
    guard !frames.isEmpty else {
        print("No frames.")
        exit(1)
    }
    print(RecordingReport.make(frames).text(perFrame: args.contains("--frames")))
} catch {
    print("Could not read \(path): \(error.localizedDescription)")
    exit(1)
}
