// Re-analyzes a recording made with "Record Frames" in Collimation Buddy and reports the
// measurement spread and what each collimation tolerance would have decided.
//
// Usage: swift run collimation-replay <recording folder> [--frames]

import CollimationCore
import Foundation

let args = CommandLine.arguments.dropFirst()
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
