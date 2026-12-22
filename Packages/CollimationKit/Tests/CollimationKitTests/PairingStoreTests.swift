// Packages/CollimationKit/Tests/CollimationKitTests/PairingStoreTests.swift
//
// Purpose:
//   Where pairing tokens are kept: in the vault (the Keychain in the app), moved there from
//   UserDefaults, and only in UserDefaults when the vault cannot be written.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation
import Synchronization
import Testing
@testable import RemoteLink

struct PairingStoreTests {
    /// A vault in memory, which can be made to refuse writes.
    final class FakeVault: Sendable {
        let state = Mutex<(tokens: [String: Data]?, refuses: Bool)>((nil, false))
        var tokens: [String: Data]? { state.withLock { $0.tokens } }
        var vault: TokenVault {
            TokenVault(load: { self.state.withLock { $0.tokens } }, save: { new in
                self.state.withLock { s in
                    if s.refuses { return false }
                    s.tokens = new
                    return true
                }
            })
        }
    }

    /// The UserDefaults key earlier versions kept the tokens under, for the key "test".
    static let oldKey = "test.tokens"

    /// Settings of their own for a test.
    /// - Returns: Empty settings.
    static func defaults() -> UserDefaults { UserDefaults(suiteName: "test-\(UUID())")! }

    /// Tokens are kept in the vault, not in the settings.
    @Test func tokensGoToTheVaultOnly() {
        let d = Self.defaults(), v = FakeVault()
        let store = PairingStore(key: "test", defaults: d, vault: v.vault)
        store.setToken(Data([1]), for: "ipad")
        #expect(v.tokens == ["ipad": Data([1])])
        #expect(d.object(forKey: Self.oldKey) == nil)
        let again = PairingStore(key: "test", defaults: d, vault: v.vault)
        #expect(again.token(for: "ipad") == Data([1]))
        #expect(again.localID == store.localID)
        again.removeAll()
        #expect(v.tokens?.isEmpty == true)
    }

    /// Tokens that an earlier version kept in the settings move to the vault.
    @Test func tokensOfEarlierVersionsAreMovedToTheVault() {
        let d = Self.defaults(), v = FakeVault()
        d.set("me", forKey: "test.localID")
        d.set(["mac": Data([2])], forKey: Self.oldKey)
        let store = PairingStore(key: "test", defaults: d, vault: v.vault)
        #expect(store.token(for: "mac") == Data([2]))
        #expect(v.tokens == ["mac": Data([2])])
        #expect(d.object(forKey: Self.oldKey) == nil)
    }

    /// Without this, "Forget Paired Devices" could come undone at the next start.
    @Test func aVaultThatRefusesLosesAndRevivesNothing() {
        let d = Self.defaults(), v = FakeVault()
        PairingStore(key: "test", defaults: d, vault: v.vault).setToken(Data([1]), for: "ipad")
        v.state.withLock { $0.refuses = true }
        let store = PairingStore(key: "test", defaults: d, vault: v.vault)
        store.setToken(Data([3]), for: "mac")
        #expect(PairingStore(key: "test", defaults: d, vault: v.vault).pairedCount == 2)
        store.removeAll()
        #expect(PairingStore(key: "test", defaults: d, vault: v.vault).pairedCount == 0)
    }

    /// The Keychain survives deleting the app; its pairings must not.
    @Test func aNewInstallStartsUnpaired() {
        let v = FakeVault()
        v.state.withLock { $0.tokens = ["ipad": Data([1])] }
        let store = PairingStore(key: "test", defaults: Self.defaults(), vault: v.vault)
        #expect(store.pairedCount == 0)
        #expect(v.tokens?.isEmpty == true)
    }
}
