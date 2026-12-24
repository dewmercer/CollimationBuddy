// Packages/CollimationKit/Sources/CollimationUI/SystemSleep.swift
//
// Purpose:
//   Lets a view finish something before the Mac goes to sleep, such as stopping the mount.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

#if os(macOS)
import IOKit
import IOKit.pwr_mgt
import SwiftUI

extension View {
    /// Holds up the Mac's sleep, also when the lid is closed, until some work is done. macOS waits for 30
    /// seconds at most.
    /// - Parameters:
    ///   - willSleep: The work. The Mac may sleep when it returns.
    ///   - didWake: Called when the Mac is awake again.
    /// - Returns: The view.
    public func onSystemSleep(_ willSleep: @escaping @MainActor () async -> Void,
                              didWake: @escaping @MainActor () -> Void) -> some View {
        modifier(SystemSleepModifier(willSleep: willSleep, didWake: didWake))
    }
}

/// Listens for the Mac's sleep while the view is shown.
private struct SystemSleepModifier: ViewModifier {
    /// The work before sleeping.
    let willSleep: @MainActor () async -> Void
    /// Called after waking.
    let didWake: @MainActor () -> Void
    /// Listens while the view is shown; nil otherwise.
    @State private var listener: SystemSleepListener?

    /// Starts and stops listening with the view.
    /// - Parameter content: The view.
    /// - Returns: The view with the behavior added.
    func body(content: Content) -> some View {
        content
            .onAppear {
                if listener == nil { listener = SystemSleepListener(willSleep: willSleep, didWake: didWake) }
            }
            .onDisappear {
                listener?.end()
                listener = nil
            }
    }
}

/// Hears from macOS before the Mac sleeps and after it wakes. It uses IOKit and not
/// `NSWorkspace.willSleepNotification`, which lets the Mac sleep as soon as the observer returns, so it
/// can't wait for the mount's answer.
@MainActor
private final class SystemSleepListener {
    /// The messages used, from `IOKit/IOMessage.h`; Swift doesn't import these macros.
    private enum Message {
        /// `kIOMessageCanSystemSleep`: the Mac has been idle and asks whether it may sleep.
        static let canSleep: UInt32 = 0xE000_0270
        /// `kIOMessageSystemWillSleep`: the Mac goes to sleep once every listener has answered.
        static let willSleep: UInt32 = 0xE000_0280
        /// `kIOMessageSystemHasPoweredOn`: the Mac is awake.
        static let didWake: UInt32 = 0xE000_0300
    }

    /// The work before sleeping.
    private let willSleep: @MainActor () async -> Void
    /// Called after waking.
    private let didWake: @MainActor () -> Void
    /// The connection to answer on; 0 when not listening.
    private var rootPort: io_connect_t = 0
    /// The registration; 0 when not listening.
    private var notifier: io_object_t = 0
    /// Delivers the messages; nil when not listening.
    private var port: IONotificationPortRef?

    /// Starts listening. Call `end()` when done: until then the object keeps itself alive.
    /// - Parameters:
    ///   - willSleep: The work before sleeping.
    ///   - didWake: Called after waking.
    init(willSleep: @escaping @MainActor () async -> Void, didWake: @escaping @MainActor () -> Void) {
        self.willSleep = willSleep
        self.didWake = didWake
        let me = Unmanaged.passRetained(self) // IOKit holds only a pointer; released in end()
        rootPort = IORegisterForSystemPower(me.toOpaque(), &port, systemPowerChanged, &notifier)
        guard rootPort != 0, let port else {
            me.release()
            return
        }
        IONotificationPortSetDispatchQueue(port, .main)
    }

    /// Stops listening. Calling it again does nothing.
    func end() {
        guard rootPort != 0 else { return }
        IODeregisterForSystemPower(&notifier)
        IOServiceClose(rootPort)
        rootPort = 0
        if let port { IONotificationPortDestroy(port) }
        port = nil
        Unmanaged.passUnretained(self).release()
    }

    /// Handles a message.
    /// - Parameters:
    ///   - message: What happens, one of `Message`; others are ignored.
    ///   - id: What to answer with.
    func handle(_ message: UInt32, id: Int) {
        switch message {
        case Message.canSleep:
            allow(id) // without an answer macOS waits 30 seconds
        case Message.willSleep:
            Task {
                await willSleep()
                allow(id)
            }
        case Message.didWake:
            didWake()
        default:
            break
        }
    }

    /// Lets the Mac go to sleep.
    /// - Parameter id: The message that is answered.
    private func allow(_ id: Int) {
        guard rootPort != 0 else { return }
        IOAllowPowerChange(rootPort, id)
    }
}

/// Called by IOKit on the main queue. It is not in the class because a C function can't belong to an actor.
/// - Parameters:
///   - context: The `SystemSleepListener`.
///   - service: Unused.
///   - message: What happens.
///   - argument: The number to answer with.
private func systemPowerChanged(context: UnsafeMutableRawPointer?, service: io_service_t, message: UInt32,
                                argument: UnsafeMutableRawPointer?) {
    guard let context else { return }
    let listener = Unmanaged<SystemSleepListener>.fromOpaque(context).takeUnretainedValue()
    let id = Int(bitPattern: argument)
    MainActor.assumeIsolated { listener.handle(message, id: id) }
}
#endif
