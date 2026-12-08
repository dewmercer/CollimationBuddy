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

    @Test func timesOutToDefault() async {
        let replies = PendingReplies<String, Int>()
        #expect(await replies.wait(for: "a", timeout: .milliseconds(50), default: -1) == -1)
    }
}
