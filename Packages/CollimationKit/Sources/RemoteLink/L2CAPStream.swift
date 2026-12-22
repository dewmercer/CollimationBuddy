// Packages/CollimationKit/Sources/RemoteLink/L2CAPStream.swift
//
// Purpose:
//   Sends and receives over a Bluetooth L2CAP channel, whose streams need a thread with a run loop.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// A thread whose only job is running a run loop for Foundation streams (Bluetooth L2CAP
/// channels hand us `InputStream`/`OutputStream`, which need one; dispatch queues have none).
final class StreamThread: Thread, @unchecked Sendable {
    /// The one thread that runs all the channels.
    static let shared: StreamThread = {
        let t = StreamThread()
        t.name = "RemoteLink.streams"
        t.qualityOfService = .userInitiated
        t.start()
        t.ready.wait()
        return t
    }()

    private let ready = DispatchSemaphore(value: 0)
    private(set) var runLoop: RunLoop!

    /// The thread's work: runs its run loop for as long as the app runs.
    override func main() {
        runLoop = RunLoop.current
        runLoop.add(NSMachPort(), forMode: .default) // keeps the loop alive with no streams
        ready.signal()
        while true {
            autoreleasepool { _ = runLoop.run(mode: .default, before: .distantFuture) }
        }
    }

    /// Runs `block` on this thread's run loop.
    /// - Parameter block: The work.
    func perform(_ block: @escaping @Sendable () -> Void) {
        CFRunLoopPerformBlock(runLoop.getCFRunLoop(), CFRunLoopMode.defaultMode.rawValue, block)
        CFRunLoopWakeUp(runLoop.getCFRunLoop())
    }
}

/// A byte pipe over a pair of streams (an L2CAP channel's). Stream work happens on
/// `StreamThread`; `onBytes`, `onClosed` and send completions run on `queue`.
final class L2CAPStream: NSObject, StreamDelegate, @unchecked Sendable {
    /// Received bytes, in order.
    var onBytes: ((Data) -> Void)?
    /// The other side closed, or the link failed (not called after `close()`).
    var onClosed: ((String?) -> Void)?

    private let input: InputStream
    private let output: OutputStream
    /// Keeps the owner of the streams (the `CBL2CAPChannel`) alive while we use them.
    private let owner: AnyObject?
    private let queue: DispatchQueue
    private let thread = StreamThread.shared

    // StreamThread only
    private var outbox = Data()
    private var outboxStart = 0
    private var written = 0    // bytes written since start
    private var enqueued = 0   // bytes queued since start
    private var completions: [(end: Int, done: @Sendable () -> Void)] = []
    private var isOpen = true
    private var readBuffer = [UInt8](repeating: 0, count: 16 * 1024)

    /// Opens a channel's streams.
    /// - Parameters:
    ///   - input: The stream to read.
    ///   - output: The stream to write.
    ///   - owner: Kept alive with the streams, because they stop working when the channel goes away.
    ///   - queue: The queue the callbacks run on.
    init(input: InputStream, output: OutputStream, owner: AnyObject?, queue: DispatchQueue) {
        self.input = input
        self.output = output
        self.owner = owner
        self.queue = queue
        super.init()
        thread.perform { [self] in
            for s in [self.input, self.output] as [Stream] {
                s.delegate = self
                s.schedule(in: thread.runLoop, forMode: .default)
                s.open()
            }
        }
    }

    /// Sends bytes; does nothing once closed.
    /// - Parameters:
    ///   - data: The bytes.
    ///   - completion: Called once all of them are written to the channel.
    func send(_ data: Data, completion: (@Sendable () -> Void)?) {
        thread.perform { [self] in
            guard isOpen else { return }
            outbox.append(data)
            enqueued += data.count
            if let completion { completions.append((enqueued, completion)) }
            pump()
        }
    }

    /// Closes the streams. `delay` lets bytes already written reach the other side first.
    /// - Parameter delay: Seconds to wait. Valid range: 0 or more.
    func close(after delay: TimeInterval = 0) {
        let work: @Sendable () -> Void = { [self] in thread.perform { self.teardown() } }
        if delay > 0 {
            DispatchQueue.global().asyncAfter(deadline: .now() + delay, execute: work)
        } else {
            work()
        }
    }

    /// Reads what has arrived, writes what is waiting, or handles the end of a stream.
    /// - Parameters:
    ///   - stream: The stream that reports.
    ///   - event: What happened.
    func stream(_ stream: Stream, handle event: Stream.Event) {
        guard isOpen else { return }
        switch event {
        case .hasBytesAvailable:
            var data = Data()
            while input.hasBytesAvailable {
                let n = input.read(&readBuffer, maxLength: readBuffer.count)
                if n <= 0 { break }
                data.append(readBuffer, count: n)
            }
            if !data.isEmpty {
                let bytes = data
                queue.async { [self] in onBytes?(bytes) }
            }
        case .hasSpaceAvailable:
            pump()
        case .endEncountered:
            fail(nil)
        case .errorOccurred:
            fail(stream.streamError?.localizedDescription ?? "The Bluetooth channel failed.")
        default:
            break
        }
    }

    /// Writes waiting bytes for as long as the channel takes them.
    private func pump() {
        while outboxStart < outbox.count, output.hasSpaceAvailable {
            let n = outbox.withUnsafeBytes { buf in
                output.write(buf.baseAddress!.advanced(by: outboxStart).assumingMemoryBound(to: UInt8.self),
                             maxLength: outbox.count - outboxStart)
            }
            if n <= 0 { break }
            outboxStart += n
            written += n
        }
        if outboxStart == outbox.count {
            outbox.removeAll(keepingCapacity: true)
            outboxStart = 0
        } else if outboxStart > 256 * 1024 {
            outbox.removeSubrange(0..<outboxStart)
            outboxStart = 0
        }
        var done: [@Sendable () -> Void] = []
        while let first = completions.first, first.end <= written {
            done.append(first.done)
            completions.removeFirst()
        }
        if !done.isEmpty {
            let callbacks = done
            queue.async { callbacks.forEach { $0() } }
        }
    }

    /// Closes the streams and reports why.
    /// - Parameter reason: Why it ended, or nil when there is nothing to tell.
    private func fail(_ reason: String?) {
        guard isOpen else { return }
        teardown()
        queue.async { [self] in onClosed?(reason) }
    }

    /// Closes the streams, once.
    private func teardown() {
        guard isOpen else { return }
        isOpen = false
        for s in [input, output] as [Stream] {
            s.delegate = nil
            s.close()
            s.remove(from: thread.runLoop, forMode: .default)
        }
        outbox.removeAll()
        completions.removeAll()
    }
}

/// One side of an L2CAP channel as a message transport (used by the scope camera; the remote
/// wraps an `L2CAPStream` inside `BLEClientLink`).
final class L2CAPLink: WireTransport, @unchecked Sendable {
    let isLowBandwidth = true
    let linkKind = LinkKind.l2cap
    var onReady: (() -> Void)?
    var onMessage: ((WireMessage) -> Void)?
    var onClose: ((String?) -> Void)?

    private let stream: L2CAPStream
    private let queue: DispatchQueue
    private var reader = WireReader()
    private var closed = false

    /// A link that sends messages over a channel.
    /// - Parameters:
    ///   - stream: The channel.
    ///   - queue: The queue the callbacks run on.
    init(stream: L2CAPStream, queue: DispatchQueue) {
        self.stream = stream
        self.queue = queue
        stream.onBytes = { [weak self] bytes in self?.receive(bytes) }
        stream.onClosed = { [weak self] reason in self?.finish(reason) }
    }

    /// Reports that the link is ready.
    func start() {
        queue.async { [self] in onReady?() }
    }

    /// Sends a message; does nothing once closed.
    /// - Parameters:
    ///   - data: The encoded message.
    ///   - completion: Called once it is written to the channel.
    func send(_ data: Data, completion: (@Sendable () -> Void)?) {
        guard !closed else { return }
        stream.send(data, completion: completion)
    }

    /// Ends the link, giving the last message time to arrive.
    /// - Parameter reason: Why it ended, or nil when there is nothing to tell.
    func close(_ reason: String?) {
        guard !closed else { return }
        stream.close(after: 0.5) // let a last message (e.g. "wrong PIN") arrive
        finish(reason)
    }

    /// Handles bytes from the other side. A message that can't be read ends the link.
    /// - Parameter bytes: The next bytes of the stream.
    private func receive(_ bytes: Data) {
        guard !closed else { return }
        do {
            for m in try reader.append(bytes) {
                onMessage?(m)
                if closed { return }
            }
        } catch {
            close("Received malformed data")
        }
    }

    /// Reports that the link has ended, once, and drops the callbacks.
    /// - Parameter reason: Why it ended, or nil when there is nothing to tell.
    private func finish(_ reason: String?) {
        guard !closed else { return }
        closed = true
        let cb = onClose
        onReady = nil
        onMessage = nil
        onClose = nil
        cb?(reason)
    }
}
