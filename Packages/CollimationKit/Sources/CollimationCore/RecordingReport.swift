import Foundation

/// Re-runs the analysis over recorded frames and summarizes what it means for the thresholds.
public struct RecordingReport: Sendable {
    public struct Frame: Sendable {
        public var index: Int
        public var time: Double
        public var mode: AnalysisMode
        public var quality: AnalysisQuality
        /// Normalized error of this single frame (coarse: offset/R, fine: asymmetry), nil if unusable.
        public var error: Double?
        /// What the app measured at the time.
        public var recordedError: Double?
        /// Smoothed error after this frame, as the app would show it.
        public var smoothedError: Double?
    }

    public struct ModeSummary: Sendable {
        public var mode: AnalysisMode
        public var frames: Int
        public var usable: Int
        public var qualityCounts: [String: Int]
        /// Percentiles of the single-frame error.
        public var median: Double?
        public var p10: Double?
        public var p90: Double?
        /// Robust frame-to-frame spread (seeing): 1.4826·MAD.
        public var spread: Double?
        /// Fraction of usable frames under each tolerance's threshold.
        public var underThreshold: [CollimationTolerance: Double]
        /// Whether "Collimated" would have been reached (3 s hold), per tolerance.
        public var wouldDeclareCollimated: [CollimationTolerance: Bool]
        /// Largest single-frame difference between this analysis and the recorded one.
        public var maxChangeFromRecorded: Double?
    }

    public var frames: [Frame]
    public var summaries: [ModeSummary]

    public static func make(_ recorded: [(RecordedFrame, LumaImage)]) -> RecordingReport {
        var frames: [Frame] = []
        var estimators: [AnalysisMode: RollingEstimator] = [:]
        var detectors: [CollimationTolerance: [AnalysisMode: CollimationDetector]] = [:]
        var declared: [CollimationTolerance: [AnalysisMode: Bool]] = [:]

        for (record, image) in recorded {
            let mode = record.analysisMode
            let result = RingAnalyzer.analyze(image, mode: mode)
            var estimator = estimators[mode] ?? RollingEstimator()
            estimator.add(result)
            estimators[mode] = estimator
            let estimate = estimator.estimate
            for tolerance in CollimationTolerance.allCases {
                var d = detectors[tolerance]?[mode] ?? CollimationDetector()
                _ = d.update(estimate: estimate, threshold: CollimationThresholds.threshold(for: mode, tolerance: tolerance),
                             time: record.time)
                detectors[tolerance, default: [:]][mode] = d
                if d.isCollimated { declared[tolerance, default: [:]][mode] = true }
            }
            frames.append(Frame(
                index: record.index, time: record.time, mode: mode, quality: result.quality,
                error: Self.error(result), recordedError: Self.error(record.result), smoothedError: estimate?.error
            ))
        }

        let summaries = AnalysisMode.allCases.compactMap { mode -> ModeSummary? in
            let fs = frames.filter { $0.mode == mode }
            guard !fs.isEmpty else { return nil }
            let errors = fs.compactMap(\.error).sorted()
            var counts: [String: Int] = [:]
            for f in fs {
                for (flag, name) in Self.flagNames where f.quality.contains(flag) { counts[name, default: 0] += 1 }
            }
            let med = errors.isEmpty ? nil : CollimationCore.median(errors)
            var under: [CollimationTolerance: Double] = [:]
            for t in CollimationTolerance.allCases where !errors.isEmpty {
                let th = CollimationThresholds.threshold(for: mode, tolerance: t)
                under[t] = Double(errors.filter { $0 < th }.count) / Double(errors.count)
            }
            let changes = fs.compactMap { f -> Double? in
                guard let a = f.error, let b = f.recordedError else { return nil }
                return abs(a - b)
            }
            return ModeSummary(
                mode: mode, frames: fs.count, usable: errors.count, qualityCounts: counts,
                median: med, p10: Self.percentile(errors, 0.1), p90: Self.percentile(errors, 0.9),
                spread: errors.count > 2 ? 1.4826 * mad(errors, around: med ?? 0) : nil,
                underThreshold: under,
                wouldDeclareCollimated: Dictionary(uniqueKeysWithValues: CollimationTolerance.allCases.map {
                    ($0, declared[$0]?[mode] ?? false)
                }),
                maxChangeFromRecorded: changes.max()
            )
        }
        return RecordingReport(frames: frames, summaries: summaries)
    }

    static func error(_ r: AnalysisResult) -> Double? {
        guard r.isUsable else { return nil }
        return r.mode == .coarse ? r.coarse?.normalizedError : r.fine?.asymmetry
    }

    static func percentile(_ sorted: [Double], _ p: Double) -> Double? {
        guard !sorted.isEmpty else { return nil }
        return sorted[min(sorted.count - 1, Int((Double(sorted.count - 1) * p).rounded()))]
    }

    static let flagNames: [(AnalysisQuality, String)] = [
        (.noStar, "no star"), (.saturated, "saturated"), (.nearEdge, "near edge"),
        (.ratioImplausible, "implausible ring ratio"), (.poorFit, "poor fit"), (.noShadow, "no shadow"),
    ]

    /// A plain-text report for the terminal.
    public func text(perFrame: Bool) -> String {
        func pct(_ v: Double?) -> String { v.map { String(format: "%.2f%%", $0 * 100) } ?? "–" }
        var out: [String] = []
        if perFrame {
            out.append("frame   time  mode    error   smoothed  recorded  flags")
            for f in frames {
                let flags = Self.flagNames.filter { f.quality.contains($0.0) }.map(\.1).joined(separator: ", ")
                out.append(String(format: "%5d %6.1f  %-6@ %8@ %9@ %9@  %@", f.index, f.time, f.mode.rawValue as NSString,
                                  pct(f.error) as NSString, pct(f.smoothedError) as NSString,
                                  pct(f.recordedError) as NSString, flags as NSString))
            }
            out.append("")
        }
        for s in summaries {
            out.append("\(s.mode.rawValue.capitalized): \(s.frames) frames, \(s.usable) usable")
            if !s.qualityCounts.isEmpty {
                out.append("  flags: " + s.qualityCounts.sorted { $0.key < $1.key }.map { "\($0.key) \($0.value)" }.joined(separator: ", "))
            }
            out.append("  error: median \(pct(s.median)), 10–90% \(pct(s.p10))–\(pct(s.p90)), seeing spread \(pct(s.spread))")
            for t in CollimationTolerance.allCases {
                let th = CollimationThresholds.threshold(for: s.mode, tolerance: t)
                out.append("  \(t.title.padding(toLength: 8, withPad: " ", startingAt: 0)) threshold \(pct(th)): "
                    + "\(pct(s.underThreshold[t])) of frames under, "
                    + (s.wouldDeclareCollimated[t] == true ? "would show Collimated" : "would not show Collimated"))
            }
            if let c = s.maxChangeFromRecorded {
                out.append("  largest difference from the app's measurement at the time: \(pct(c))")
            }
        }
        return out.joined(separator: "\n")
    }
}
