// windows/CollimationBuddy.Core.Tests/MountCoordinatorAuxTests.cs
// Purpose:
//   Integration tests for MountCoordinator driving a real AuxMount over TCP against the FakeSkyPortal: connect
//   with tracking off, the jog dead-man stop, a dropped link that reconnects and stops the motors, Stop,
//   disconnect, the heartbeat noticing a silent module, and OnChange always raised on the coordinator's
//   scheduler. These use the real clock with explicit, generous timeouts (the fake-server exception to the
//   virtual-time rule).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Diagnostics;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for <see cref="MountCoordinator"/> with an <see cref="AuxMount"/> talking to a <see cref="FakeSkyPortal"/>.</summary>
public class MountCoordinatorAuxTests
{
    /// <summary>The description both motors of the fake give: firmware 7.11.5000.</summary>
    private const string Description = "AZM 7.11.5000, ALT 7.11.5000";

    /// <summary>A coordinator with no star, ready for an AUX mount, and a record of the scheduler it raised OnChange on.</summary>
    private sealed class Watched
    {
        /// <summary>Guards <see cref="kinds"/>.</summary>
        private readonly object gate = new();

        /// <summary>Every connection kind OnChange showed, in order.</summary>
        private readonly List<MountConnectionKind> kinds = new();

        /// <summary>OnChange calls raised off the coordinator's scheduler.</summary>
        private int offScheduler;

        /// <summary>Creates the coordinator and watches its OnChange.</summary>
        /// <param name="heartbeat">Seconds between heartbeats, or null for none.</param>
        public Watched(double? heartbeat)
        {
            Coordinator = new MountCoordinator(null, () => Task.FromResult<StarFix?>(null), () => (1, CameraLens.Wide));
            Coordinator.Tuning = Coordinator.Tuning with { Heartbeat = heartbeat, ReconnectDelays = new[] { 0.05 }, ReconnectFor = 10 };
            MountCoordinator c = Coordinator;
            c.OnChange += () =>
            {
                if (TaskScheduler.Current != c.Scheduler) Interlocked.Increment(ref offScheduler);
                lock (gate) kinds.Add(c.State.Connection.Kind);
            };
        }

        /// <summary>The coordinator, on its default private scheduler and the system clock.</summary>
        public MountCoordinator Coordinator { get; }

        /// <summary>OnChange calls raised off the coordinator's scheduler; should stay 0.</summary>
        public int OffScheduler => Volatile.Read(ref offScheduler);

        /// <summary>Whether OnChange ever showed a connection kind.</summary>
        /// <param name="kind">The kind.</param>
        /// <returns>True once seen.</returns>
        public bool Saw(MountConnectionKind kind)
        {
            lock (gate) return kinds.Contains(kind);
        }
    }

    /// <summary>Whether a packet is a move of the azimuth motor at a non-zero rate.</summary>
    /// <param name="p">The packet.</param>
    /// <returns>True for MOVE_POS or MOVE_NEG to AZM with a rate above 0.</returns>
    private static bool IsAzimuthMove(AuxPacket p) =>
        p.Destination == (byte)AuxDevice.AzimuthMotor
        && (p.Command == (byte)AuxCommand.MovePositive || p.Command == (byte)AuxCommand.MoveNegative)
        && p.Data.Length > 0 && p.Data[0] != 0;

    /// <summary>Whether a packet is a move of either motor at a non-zero rate.</summary>
    /// <param name="p">The packet.</param>
    /// <returns>True for MOVE_POS or MOVE_NEG to AZM or ALT with a rate above 0.</returns>
    private static bool IsMove(AuxPacket p) =>
        (p.Destination == (byte)AuxDevice.AzimuthMotor || p.Destination == (byte)AuxDevice.AltitudeMotor)
        && (p.Command == (byte)AuxCommand.MovePositive || p.Command == (byte)AuxCommand.MoveNegative)
        && p.Data.Length > 0 && p.Data[0] != 0;

    /// <summary>The index of the first packet at or after <paramref name="from"/> that matches, or -1.</summary>
    /// <param name="packets">The packets.</param>
    /// <param name="from">The first index to look at; 0 or more.</param>
    /// <param name="match">The test.</param>
    /// <returns>The index, or -1 when none matches.</returns>
    private static int IndexFrom(IReadOnlyList<AuxPacket> packets, int from, Func<AuxPacket, bool> match)
    {
        for (int i = from; i < packets.Count; i++)
        {
            if (match(packets[i])) return i;
        }
        return -1;
    }

    /// <summary>
    /// The coordinator drives a real AuxMount end to end: connect (both motors asked, tracking off), a jog and its
    /// dead-man stop, a drop during a jog that reconnects and stops everything with no move after it, Stop,
    /// and disconnect; OnChange is always raised on the coordinator's scheduler.
    /// </summary>
    [Fact]
    public async Task CoordinatorDrivesARealAuxMount()
    {
        await using var fake = new FakeSkyPortal();
        var mount = new AuxMount("127.0.0.1", fake.Port, requestTimeout: 2);
        var watched = new Watched(heartbeat: null);
        MountCoordinator c = watched.Coordinator;

        // (1) Connect with tracking off.
        await c.ConnectAsync(mount, simulated: false, stopTracking: true);
        Assert.Equal(MountConnection.Connected(Description), c.State.Connection);
        IReadOnlyList<string> sent = fake.Summaries;
        Assert.Equal(1, sent.Count(s => s == "APP→AZM GET_VER"));
        Assert.Equal(1, sent.Count(s => s == "APP→ALT GET_VER"));
        Assert.Equal(1, sent.Count(s => s == "APP→AZM SET_POS_GUIDERATE [00 00 00]"));
        Assert.Equal(1, sent.Count(s => s == "APP→ALT SET_POS_GUIDERATE [00 00 00]"));
        await MountCoordinatorTests.WaitFor("the TCP connected log line", () => c.Log.Any(e => e.Text == "TCP connected"));

        // (2) A jog moves azimuth; with no repeat the dead-man watchdog stops it well under 3 s.
        int mark = fake.Packets.Count;
        await c.Jog(JogDirection.Right);
        await MountCoordinatorTests.WaitFor("the jog move", () => IndexFrom(fake.Packets, mark, IsAzimuthMove) >= 0);
        var watch = Stopwatch.StartNew();
        int move = IndexFrom(fake.Packets, mark, IsAzimuthMove);
        await MountCoordinatorTests.WaitFor("the dead-man stop", () => IndexFrom(fake.Packets, move + 1, p => p.Summary == "APP→AZM MOVE_POS [00]") >= 0);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"The dead-man stop took {watch.Elapsed}");

        // (3) Jog again, then the module drops the link on the next request (the probe): the coordinator
        // reconnects, stops both motors, turns tracking off again and sends no move.
        mark = fake.Packets.Count;
        await c.Jog(JogDirection.Right);
        await MountCoordinatorTests.WaitFor("the second jog move", () => IndexFrom(fake.Packets, mark, IsAzimuthMove) >= 0);
        int secondMove = IndexFrom(fake.Packets, mark, IsAzimuthMove);
        fake.CloseOnNextRequest = true;
        await c.ProbeAsync();
        await MountCoordinatorTests.WaitFor("Reconnecting", () => watched.Saw(MountConnectionKind.Reconnecting));
        await MountCoordinatorTests.WaitFor(
            "the reconnect",
            () => c.State.Connection.Kind == MountConnectionKind.Connected && c.State.Message == "Reconnected to the mount.");
        Assert.Equal(MountConnection.Connected(Description), c.State.Connection);
        Assert.Equal(2, fake.Connections);
        IReadOnlyList<AuxPacket> packets = fake.Packets;
        int reconnect = IndexFrom(packets, secondMove + 1, p => p.Summary == "APP→AZM GET_VER");
        Assert.True(reconnect > secondMove, "the second connection asks the motors again");
        List<string> after = packets.Skip(reconnect).Select(p => p.Summary).ToList();
        Assert.Equal("APP→ALT GET_VER", after[1]);
        int azmStop = after.IndexOf("APP→AZM MOVE_POS [00]");
        int altStop = after.IndexOf("APP→ALT MOVE_POS [00]");
        int azmTracking = after.IndexOf("APP→AZM SET_POS_GUIDERATE [00 00 00]");
        int altTracking = after.IndexOf("APP→ALT SET_POS_GUIDERATE [00 00 00]");
        Assert.True(azmStop > 1 && altStop > 1, string.Join(" | ", after));
        Assert.True(azmTracking > Math.Max(azmStop, altStop) && altTracking > azmTracking, string.Join(" | ", after));
        Assert.Equal(-1, IndexFrom(packets, secondMove + 1, IsMove));

        // (4) Stop sends a stop to each motor.
        int stopsBefore = fake.Summaries.Count(s => s.EndsWith("MOVE_POS [00]", StringComparison.Ordinal));
        await c.Stop();
        await MountCoordinatorTests.WaitFor(
            "the stops",
            () => fake.Summaries.Count(s => s.EndsWith("MOVE_POS [00]", StringComparison.Ordinal)) >= stopsBefore + 2);

        // (5) Disconnect closes the link, ends the reader and then nothing more is sent.
        int closedBefore = fake.Closed;
        await c.DisconnectAsync();
        await fake.WaitForClosedAsync(closedBefore + 1);
        Assert.NotNull(mount.ReaderTask);
        await mount.ReaderTask!.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(MountConnection.Disconnected, c.State.Connection);
        int quiet = fake.Packets.Count;
        await Task.Delay(500);
        Assert.Equal(quiet, fake.Packets.Count);
        Assert.Equal(-1, IndexFrom(fake.Packets, secondMove + 1, IsMove));

        // (6) Every OnChange came on the coordinator's scheduler.
        Assert.Equal(0, watched.OffScheduler);
    }

    /// <summary>
    /// The heartbeat notices a module that stops answering and shows Reconnecting("SkyPortal stopped answering.");
    /// once the module answers again the coordinator reconnects.
    /// </summary>
    [Fact]
    public async Task HeartbeatNoticesASilentModuleAndReconnects()
    {
        await using var fake = new FakeSkyPortal();
        var mount = new AuxMount("127.0.0.1", fake.Port, requestTimeout: 0.5);
        var watched = new Watched(heartbeat: 0.3);
        MountCoordinator c = watched.Coordinator;
        await c.ConnectAsync(mount, simulated: false, stopTracking: false);
        Assert.Equal(MountConnection.Connected(Description), c.State.Connection);

        fake.Silent = true;
        await MountCoordinatorTests.WaitFor("the heartbeat to notice", () => c.State.Connection.Kind == MountConnectionKind.Reconnecting);
        Assert.Equal(MountConnection.Reconnecting("SkyPortal stopped answering."), c.State.Connection);

        fake.Silent = false;
        await MountCoordinatorTests.WaitFor(
            "the reconnect",
            () => c.State.Connection.Kind == MountConnectionKind.Connected && c.State.Message == "Reconnected to the mount.");
        Assert.Equal(MountConnection.Connected(Description), c.State.Connection);
        await c.DisconnectAsync();
        Assert.Equal(MountConnection.Disconnected, c.State.Connection);
        Assert.Equal(0, watched.OffScheduler);
    }
}
