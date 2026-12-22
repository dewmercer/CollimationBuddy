// windows/CollimationBuddy.ViewModels/WifiConnector.cs
// Purpose:
//   Opens the mount's TCP connection through the Wi-Fi adapter, whatever other networks the PC is on.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace CollimationBuddy.ViewModels;

/// <summary>
/// SkyPortal is a Wi-Fi access point without internet, so Windows may prefer another network for its address. Binding
/// the socket to the Wi-Fi adapter's own address keeps the connection on Wi-Fi (the counterpart of Swift's
/// <c>requireWiFi</c>). Not yet proven with a real SkyPortal.
/// </summary>
/// <param name="addresses">The Wi-Fi adapters' IPv4 addresses and prefix lengths; null asks Windows on each connect.</param>
public sealed class WifiConnector(Func<IReadOnlyList<(IPAddress Address, int PrefixLength)>>? addresses = null)
{
    /// <summary>What the user is told when no Wi-Fi adapter has an address.</summary>
    private const string NoWifi = "Wi-Fi is off or not connected. Join the SkyPortal WiFi, then connect again.";

    /// <summary>With several adapters, how long each may take, so that a dead one leaves time for the next.</summary>
    private static readonly TimeSpan PerAdapter = TimeSpan.FromSeconds(2.5);

    /// <summary>Lists the adapters.</summary>
    private readonly Func<IReadOnlyList<(IPAddress Address, int PrefixLength)>> addresses = addresses ?? WifiAddresses;

    /// <summary>Connects; made to be given to <c>AuxMount</c>, which also limits the time.</summary>
    /// <param name="host">The mount's IPv4 address or name.</param>
    /// <param name="port">Its TCP port.</param>
    /// <param name="cancellationToken">Ends the attempt and closes the socket.</param>
    /// <returns>The connection; disposing it closes the socket.</returns>
    /// <exception cref="IOException">When there is no Wi-Fi.</exception>
    /// <exception cref="SocketException">When no adapter reaches the mount.</exception>
    /// <exception cref="OperationCanceledException">When cancelled.</exception>
    public async Task<Stream> ConnectAsync(string host, int port, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(host);
        IReadOnlyList<(IPAddress Address, int PrefixLength)> adapters = addresses();
        if (adapters.Count == 0) throw new IOException(NoWifi);
        IPAddress target = IPAddress.TryParse(host, out IPAddress? parsed)
            ? parsed
            : (await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, cancellationToken).ConfigureAwait(false))[0];
        // The adapter on the mount's own network first.
        IPAddress[] order = adapters.OrderByDescending(a => SameNetwork(a.Address, target, a.PrefixLength)).Select(a => a.Address).ToArray();
        for (int i = 0; ; i++)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            bool last = i == order.Length - 1;
            if (!last) limit.CancelAfter(PerAdapter);
            try { return await ConnectFromAsync(order[i], target, port, limit.Token).ConfigureAwait(false); }
            catch (Exception e) when (e is (SocketException or OperationCanceledException) && !last && !cancellationToken.IsCancellationRequested)
            {
                // This adapter does not reach the mount; try the next.
            }
        }
    }

    /// <summary>The IPv4 addresses of the Wi-Fi adapters that are connected.</summary>
    /// <returns>Each address with its network's prefix length; empty when Wi-Fi is off or the adapters cannot be listed.</returns>
    internal static IReadOnlyList<(IPAddress Address, int PrefixLength)> WifiAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 && n.OperationalStatus == OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => (a.Address, a.PrefixLength))
                .ToArray();
        }
        catch (NetworkInformationException) { return Array.Empty<(IPAddress, int)>(); }
    }

    /// <summary>Connects from one address.</summary>
    /// <param name="from">The adapter's address.</param>
    /// <param name="target">The mount's address.</param>
    /// <param name="port">Its port.</param>
    /// <param name="token">Ends the attempt.</param>
    /// <returns>The connection.</returns>
    private static async Task<Stream> ConnectFromAsync(IPAddress from, IPAddress target, int port, CancellationToken token)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        bool connected = false;
        try
        {
            socket.Bind(new IPEndPoint(from, 0));
            await socket.ConnectAsync(new IPEndPoint(target, port), token).ConfigureAwait(false);
            var stream = new NetworkStream(socket, ownsSocket: true);
            connected = true;
            return stream;
        }
        finally
        {
            if (!connected) socket.Dispose();
        }
    }

    /// <summary>Whether two IPv4 addresses are on one network.</summary>
    /// <param name="a">One address.</param>
    /// <param name="b">The other.</param>
    /// <param name="prefix">The network's prefix length, 0 to 32.</param>
    /// <returns>True when their first <paramref name="prefix"/> bits agree.</returns>
    private static bool SameNetwork(IPAddress a, IPAddress b, int prefix)
    {
        byte[] x = a.GetAddressBytes(), y = b.GetAddressBytes();
        if (x.Length != y.Length) return false;
        for (int bit = 0; bit < prefix && bit < 8 * x.Length; bit++)
        {
            int mask = 0x80 >> (bit % 8);
            if ((x[bit / 8] & mask) != (y[bit / 8] & mask)) return false;
        }
        return true;
    }
}
