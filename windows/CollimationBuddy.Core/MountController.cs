// windows/CollimationBuddy.Core/MountController.cs
// Purpose:
//   The telescope-mount contract: MountException (Swift MountError), IMountController (Swift
//   MountController protocol) and MountEventStream, the bounded drop-oldest event buffer that stands in
//   for Swift's AsyncStream with a bufferingNewest policy.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace CollimationBuddy.Core;

/// <summary>The kinds of mount error (the cases of Swift's <c>MountError</c>).</summary>
public enum MountErrorKind
{
    /// <summary>There is no connection to the mount.</summary>
    NotConnected,

    /// <summary>Connecting to SkyPortal failed.</summary>
    ConnectionFailed,

    /// <summary>The mount did not answer a request.</summary>
    Timeout,
}

/// <summary>
/// An error from a mount (port of Swift <c>MountError</c>). Equality follows Swift's synthesised
/// <c>Equatable</c>: two errors are equal when their kind and detail are equal.
/// </summary>
public sealed class MountException : Exception, IEquatable<MountException>
{
    /// <summary>Creates an error; use the static factories.</summary>
    /// <param name="kind">The kind of error.</param>
    /// <param name="detail">The associated text (null for <see cref="MountErrorKind.NotConnected"/>).</param>
    private MountException(MountErrorKind kind, string? detail) : base(MessageFor(kind, detail))
    {
        Kind = kind;
        Detail = detail;
    }

    /// <summary>The kind of error.</summary>
    public MountErrorKind Kind { get; }

    /// <summary>Why the connection failed, or what did not answer; null for NotConnected.</summary>
    public string? Detail { get; }

    /// <summary>Swift's <c>.notConnected</c>.</summary>
    /// <returns>An error whose message is "The mount is not connected.".</returns>
    public static MountException NotConnected() => new(MountErrorKind.NotConnected, null);

    /// <summary>Swift's <c>.connectionFailed(why)</c>.</summary>
    /// <param name="why">The reason, shown in the message.</param>
    /// <returns>An error whose message is "Could not connect to SkyPortal: why".</returns>
    public static MountException ConnectionFailed(string why) => new(MountErrorKind.ConnectionFailed, why);

    /// <summary>Swift's <c>.timeout(what)</c>.</summary>
    /// <param name="what">What did not answer, shown in the message.</param>
    /// <returns>An error whose message is "The mount did not answer (what).".</returns>
    public static MountException Timeout(string what) => new(MountErrorKind.Timeout, what);

    /// <summary>Value equality on kind and detail (Swift's <c>Equatable</c>).</summary>
    /// <param name="other">The other error.</param>
    /// <returns>True when both have the same kind and detail.</returns>
    public bool Equals(MountException? other) =>
        other is not null && Kind == other.Kind && string.Equals(Detail, other.Detail, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as MountException);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Kind, Detail);

    /// <summary>Swift's <c>errorDescription</c>.</summary>
    /// <param name="kind">The kind.</param>
    /// <param name="detail">The detail text.</param>
    /// <returns>The message text.</returns>
    private static string MessageFor(MountErrorKind kind, string? detail) => kind switch
    {
        MountErrorKind.NotConnected => "The mount is not connected.",
        MountErrorKind.ConnectionFailed => $"Could not connect to SkyPortal: {detail}",
        _ => $"The mount did not answer ({detail}).",
    };
}

/// <summary>A telescope mount the app can drive (port of Swift <c>MountController</c>).</summary>
public interface IMountController
{
    /// <summary>
    /// Diagnostic log of everything sent and received. Single consumer: each item goes to one reader. While a
    /// <see cref="MountCoordinator"/> owns the controller it is that reader; read <see cref="MountCoordinator.Log"/> instead.
    /// </summary>
    IAsyncEnumerable<MountLogEntry> Log { get; }

    /// <summary>
    /// Yields a reason when an established connection drops by itself (not after <see cref="DisconnectAsync"/>).
    /// Single consumer: each item goes to one reader. While a
    /// <see cref="MountCoordinator"/> owns the controller it is that reader; read <see cref="MountCoordinator.Log"/> instead.
    /// </summary>
    IAsyncEnumerable<string> ConnectionLost { get; }

    /// <summary>Connects and checks both motors answer.</summary>
    /// <param name="cancellationToken">Cancels the connect.</param>
    /// <returns>A short description (e.g. firmware).</returns>
    /// <exception cref="MountException">When the connection fails or a motor does not answer.</exception>
    /// <exception cref="OperationCanceledException">When cancelled.</exception>
    Task<string> ConnectAsync(CancellationToken cancellationToken);

    /// <summary>Disconnects. Never throws.</summary>
    /// <returns>A task that completes when disconnected.</returns>
    Task DisconnectAsync();

    /// <summary>Starts moving an axis at a hand-control rate until <see cref="StopAsync"/>.</summary>
    /// <param name="axis">The axis.</param>
    /// <param name="direction">The direction.</param>
    /// <param name="rate">The hand-control rate, 1 to 9.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task that completes when the mount accepted the command.</returns>
    /// <exception cref="MountException">When not connected or the mount does not answer.</exception>
    /// <exception cref="OperationCanceledException">When cancelled.</exception>
    Task MoveAsync(MountAxis axis, MoveDirection direction, int rate, CancellationToken cancellationToken);

    /// <summary>Stops an axis.</summary>
    /// <param name="axis">The axis.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task that completes when the mount accepted the command.</returns>
    /// <exception cref="MountException">When not connected or the mount does not answer.</exception>
    /// <exception cref="OperationCanceledException">When cancelled.</exception>
    Task StopAsync(MountAxis axis, CancellationToken cancellationToken);

    /// <summary>Best-effort stop of both axes. Never throws.</summary>
    /// <returns>True when the mount accepted both stops; false when one was not confirmed, so that motor may still run.</returns>
    Task<bool> StopAllAsync();

    /// <summary>Sets both axes' tracking (guide) rates to zero, for a fixed artificial star.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task that completes when done.</returns>
    /// <exception cref="MountException">When not connected or the mount does not answer.</exception>
    /// <exception cref="OperationCanceledException">When cancelled.</exception>
    Task StopTrackingAsync(CancellationToken cancellationToken);

    /// <summary>Axis positions as fractions of a turn (diagnostics).</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>Each axis's position as a fraction of a turn.</returns>
    /// <exception cref="MountException">When not connected or the mount does not answer.</exception>
    /// <exception cref="OperationCanceledException">When cancelled.</exception>
    Task<IReadOnlyDictionary<MountAxis, double>> PositionsAsync(CancellationToken cancellationToken);

    /// <summary>Starts turning an axis at full speed to a position; completes at once, without waiting for the slew.</summary>
    /// <param name="axis">The axis.</param>
    /// <param name="position">The target, a fraction of a turn.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task that completes when the mount accepted the command.</returns>
    /// <exception cref="MountException">When not connected or the mount does not answer.</exception>
    /// <exception cref="OperationCanceledException">When cancelled.</exception>
    Task GotoAsync(MountAxis axis, double position, CancellationToken cancellationToken);

    /// <summary>Asks whether an axis has finished its goto.</summary>
    /// <param name="axis">The axis.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>True once the axis has finished its goto (or is not slewing).</returns>
    /// <exception cref="MountException">When not connected or the mount does not answer.</exception>
    /// <exception cref="OperationCanceledException">When cancelled.</exception>
    Task<bool> IsSlewDoneAsync(MountAxis axis, CancellationToken cancellationToken);

    /// <summary>A cheap request that checks the mount still answers (not logged).</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task that completes when the mount answered.</returns>
    /// <exception cref="MountException">When not connected or the mount does not answer.</exception>
    /// <exception cref="OperationCanceledException">When cancelled.</exception>
    Task PingAsync(CancellationToken cancellationToken);
}

/// <summary>
/// A bounded, drop-oldest, thread-safe event buffer (Swift <c>AsyncStream</c> with
/// <c>.bufferingNewest(capacity)</c>). Items published before anyone reads are buffered (the newest
/// <c>capacity</c> kept); readers get them in order; <see cref="Publish"/> never blocks or throws. Meant for one
/// reader at a time: readers in turn each get what the previous one left, and concurrent readers split the items
/// between them (none sees them all), so do not read concurrently when every item matters.
/// </summary>
/// <typeparam name="T">The event type.</typeparam>
public sealed class MountEventStream<T> : IAsyncEnumerable<T>
{
    /// <summary>The buffer; drop-oldest keeps the newest items.</summary>
    private readonly Channel<T> channel;

    /// <summary>Creates a stream.</summary>
    /// <param name="capacity">How many unread items to keep; at least 1.</param>
    /// <exception cref="ArgumentOutOfRangeException">When <paramref name="capacity"/> is less than 1.</exception>
    public MountEventStream(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        channel = Channel.CreateBounded<T>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = false,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });
    }

    /// <summary>Adds an item, dropping the oldest unread one when full. Ignored after <see cref="Complete"/>.</summary>
    /// <param name="item">The item.</param>
    public void Publish(T item) => channel.Writer.TryWrite(item);

    /// <summary>Ends the stream: readers finish after draining what is buffered. Safe to call repeatedly.</summary>
    public void Complete() => channel.Writer.TryComplete();

    /// <summary>Reads items until the stream completes (and is drained) or the token is cancelled.</summary>
    /// <param name="cancellationToken">Cancellation ends the enumeration cleanly (no exception) and loses no items.</param>
    /// <returns>The items, oldest first.</returns>
    public async IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default)
    {
        ChannelReader<T> reader = channel.Reader;
        while (true)
        {
            bool more;
            try
            {
                more = await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                yield break;
            }
            if (!more) yield break;
            // Cancelled readers must not take an item they will not deliver.
            if (cancellationToken.IsCancellationRequested) yield break;
            if (reader.TryRead(out T? item)) yield return item;
        }
    }
}
