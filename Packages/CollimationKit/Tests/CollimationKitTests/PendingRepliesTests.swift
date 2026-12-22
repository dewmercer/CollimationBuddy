// Packages/CollimationKit/Tests/CollimationKitTests/PendingRepliesTests.swift
//
// Purpose:
//   Tests for waiting for an answer from the scope camera.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation
import Testing
@testable import RemoteLink

@MainActor
struct PendingRepliesTests {
    /// An answer reaches the one who waits for it.
    @Test func resolvesTheMatchingWait() async {
        let replies = PendingReplies<String, Int>()
        let waiting = Task { await replies.wait(for: "a", timeout: .seconds(5), default: 0) }
        await Task.yield()
        replies.resolve("a", with: 7)
        #expect(await waiting.value == 7)
    }

    /// An answer to another question is ignored.
    @Test func ignoresRepliesForOtherRequests() async {
        let replies = PendingReplies<String, Int>()
        let waiting = Task { await replies.wait(for: "a", timeout: .seconds(5), default: 0) }
        await Task.yield()
        replies.resolve("b", with: 7)
        replies.resolve("a", with: 8)
        #expect(await waiting.value == 8)
    }

    /// The time limit of an answered question doesn't end a later one.
    @Test func anAnsweredRequestsTimeoutLeavesALaterRequestWaiting() async throws {
        let replies = PendingReplies<String, Int>()
        // The first request is answered at once, but its 100 ms timer is still running.
        let first = Task { await replies.wait(for: "a", timeout: .milliseconds(100), default: -1) }
        await Task.yield()
        replies.resolve("a", with: 1)
        #expect(await first.value == 1)
        // A second request for the same item outlives the first one's timer.
        let second = Task { await replies.wait(for: "a", timeout: .seconds(5), default: -1) }
        try await Task.sleep(for: .milliseconds(300))
        replies.resolve("a", with: 2)
        #expect(await second.value == 2)
    }

    /// Without an answer, the default comes back in time.
    @Test func timesOutToDefault() async {
        let replies = PendingReplies<String, Int>()
        #expect(await replies.wait(for: "a", timeout: .milliseconds(50), default: -1) == -1)
    }
}
