import Foundation
import Testing
@testable import RemoteLink

@MainActor
struct PendingRepliesTests {
    @Test func resolvesTheMatchingWait() async {
        let replies = PendingReplies<String, Int>()
        let waiting = Task { await replies.wait(for: "a", timeout: .seconds(5), default: 0) }
        await Task.yield()
        replies.resolve("a", with: 7)
        #expect(await waiting.value == 7)
    }

    @Test func ignoresRepliesForOtherRequests() async {
        let replies = PendingReplies<String, Int>()
        let waiting = Task { await replies.wait(for: "a", timeout: .seconds(5), default: 0) }
        await Task.yield()
        replies.resolve("b", with: 7)
        replies.resolve("a", with: 8)
        #expect(await waiting.value == 8)
    }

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

    @Test func timesOutToDefault() async {
        let replies = PendingReplies<String, Int>()
        #expect(await replies.wait(for: "a", timeout: .milliseconds(50), default: -1) == -1)
    }
}
