// Packages/CollimationKit/Tests/CollimationKitTests/FinishingWorkTests.swift
//
// Purpose:
//   Tests of what the app finishes before it quits.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import Testing

/// Quitting must not cut off work such as stopping the mount.
@MainActor
@Suite struct FinishingWorkTests {
    /// With nothing to do, the app may quit at once.
    @Test func nothingToFinish() async {
        let work = FinishingWork()
        #expect(work.isFinished)
        await work.finish(within: .seconds(60))
        #expect(work.isFinished)
    }

    /// Work that was already under way, because the window closed first, is waited for.
    @Test func waitsForRunningWork() async {
        let work = FinishingWork()
        var done = false
        work.run {
            for _ in 0..<10 { await Task.yield() }
            done = true
        }
        #expect(!work.isFinished)
        await work.finish(within: .seconds(60))
        #expect(done)
        #expect(work.isFinished)
    }

    /// Quitting without closing the window ends the session, and waits for the work that this starts.
    @Test func endsWhatIsStillOpen() async {
        let work = FinishingWork()
        let session = Session()
        var ended = 0
        var stopped = false
        work.whenQuitting(session) {
            ended += 1
            work.run {
                await Task.yield()
                stopped = true
            }
        }
        #expect(!work.isFinished)
        await work.finish(within: .seconds(60))
        #expect(ended == 1)
        #expect(stopped)
        #expect(work.isFinished)
    }

    /// A session that has ended by itself is not ended again.
    @Test func leavesAnEndedSessionAlone() async {
        let work = FinishingWork()
        let session = Session()
        var ended = 0
        work.whenQuitting(session) { ended += 1 }
        work.whenQuitting(session, do: nil)
        #expect(work.isFinished)
        await work.finish(within: .seconds(60))
        #expect(ended == 0)
    }

    /// A mount that never answers doesn't keep the app from quitting.
    @Test func givesUpOnWorkThatHangs() async {
        let work = FinishingWork()
        let (stream, continuation) = AsyncStream.makeStream(of: Void.self)
        work.run { for await _ in stream {} }
        await work.finish(within: .zero)
        #expect(!work.isFinished)
        continuation.finish()
    }

    /// Something that registers for quitting.
    private final class Session {}
}
