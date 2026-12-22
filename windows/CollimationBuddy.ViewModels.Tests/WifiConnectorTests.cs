// windows/CollimationBuddy.ViewModels.Tests/WifiConnectorTests.cs
// Purpose:
//   Tests of the Wi-Fi bound connection, using loopback addresses as adapters.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Net;
using System.Net.Sockets;
using CollimationBuddy.Core;
using CollimationBuddy.ViewModels;

namespace CollimationBuddy.ViewModels.Tests;

/// <summary>Tests of <see cref="WifiConnector"/>.</summary>
public class WifiConnectorTests
{
    /// <summary>Connects through the given adapters to a local server.</summary>
    /// <param name="adapters">Address and prefix length of each.</param>
    /// <returns>The address the server saw.</returns>
    private static async Task<string> SeenAddress(params (string Address, int Prefix)[] adapters)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var connector = new WifiConnector(() => adapters.Select(a => (IPAddress.Parse(a.Address), a.Prefix)).ToArray());
            Task<Socket> accepted = listener.AcceptSocketAsync();
            using Stream stream = await connector.ConnectAsync("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port, CancellationToken.None);
            using Socket server = await accepted.WaitAsync(TimeSpan.FromSeconds(10));
            await stream.WriteAsync(new byte[] { 7 });
            var one = new byte[1];
            Assert.Equal(1, await server.ReceiveAsync(one));
            Assert.Equal(7, one[0]);
            return ((IPEndPoint)server.RemoteEndPoint!).Address.ToString();
        }
        finally { listener.Stop(); }
    }

    /// <summary>The connection leaves from the adapter's own address.</summary>
    [Fact]
    public async Task BindsToTheAdapter() => Assert.Equal("127.0.0.5", await SeenAddress(("127.0.0.5", 8)));

    /// <summary>The adapter on the mount's network goes first.</summary>
    [Fact]
    public async Task PrefersTheAdapterOnTheMountsNetwork() =>
        Assert.Equal("127.0.0.6", await SeenAddress(("127.0.0.5", 32), ("127.0.0.6", 8)));

    /// <summary>An adapter that cannot be used is passed over.</summary>
    [Fact]
    public async Task TriesTheOtherAdapters() =>
        Assert.Equal("127.0.0.6", await SeenAddress(("192.0.2.1", 24), ("127.0.0.6", 32)));

    /// <summary>Without Wi-Fi the message says what to do, also through the mount.</summary>
    [Fact]
    public async Task NoWifiIsExplained()
    {
        var connector = new WifiConnector(() => Array.Empty<(IPAddress, int)>());
        // What the user is told.
        const string text = "Wi-Fi is off or not connected. Join the SkyPortal WiFi, then connect again.";
        Assert.Equal(text, (await Assert.ThrowsAsync<IOException>(() => connector.ConnectAsync("1.2.3.4", 2000, CancellationToken.None))).Message);
        var mount = new AuxMount(connector: connector.ConnectAsync);
        MountException e = await Assert.ThrowsAsync<MountException>(() => mount.ConnectAsync(CancellationToken.None));
        Assert.Contains(text, e.Message);
    }

    /// <summary>A cancelled connect ends as cancelled, without trying more adapters.</summary>
    [Fact]
    public async Task CancellingEndsTheConnect()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var connector = new WifiConnector(() => new[] { (IPAddress.Parse("127.0.0.5"), 8), (IPAddress.Parse("127.0.0.6"), 8) });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connector.ConnectAsync("127.0.0.1", 9, cancelled.Token));
    }

    /// <summary>Asking this PC for its adapters works, whatever it has.</summary>
    [Fact]
    public void ListsThisPcsAdapters() =>
        Assert.All(WifiConnector.WifiAddresses(), a => Assert.Equal(AddressFamily.InterNetwork, a.Address.AddressFamily));
}
