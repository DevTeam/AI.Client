namespace AI.Browser;

using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

// Each worker owns a loopback SOCKS5 listener. Resolve once, check that exact IP,
// and connect by IP. TLS remains end-to-end between WebView2 and the origin.
internal sealed class BrowserNetwork : IDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly HashSet<int> blocked;
    private readonly int developmentPort;
    private readonly bool publicWeb;
    private readonly int localPort;
    private int connections;

    public BrowserNetwork(int developmentPort, int[] hostPorts, bool publicWeb)
    {
        blocked = [.. hostPorts];
        this.developmentPort = developmentPort;
        this.publicWeb = publicWeb && hostPorts.Length > 0 && !blocked.Contains(0);
        listener.ExclusiveAddressUse = true;
        listener.Start(32);
        localPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        blocked.Add(localPort);
        _ = AcceptAsync(stop.Token);
    }

    public string ProxyAddress => $"socks5://127.0.0.1:{localPort}";

    public bool Enabled => developmentPort > 0 || publicWeb;

    public string Arguments => "--disable-quic --force-webrtc-ip-handling-policy=disable_non_proxied_udp " +
        $"--proxy-server=socks5://127.0.0.1:{localPort} --proxy-bypass-list=<-loopback> " +
        "--disable-background-networking --disable-extensions --disable-sync --disable-component-update";

    public bool Allows(Uri? uri) =>
        uri is { Scheme: "http" or "https", UserInfo.Length: 0 } &&
        AllowsEndpoint(uri.IdnHost, uri.Port);

    private bool AllowsEndpoint(string host, int port)
    {
        if (blocked.Contains(port) || port is < 1 or > 65535) return false;
        if (IsLocal(host)) return port == developmentPort && port >= 1024;
        return publicWeb && port is 80 or 443 &&
            (IPAddress.TryParse(host, out var ip) ? IsPublic(ip) :
                Uri.CheckHostName(host) == UriHostNameType.Dns && host.Contains('.', StringComparison.Ordinal));
    }

    private static bool IsLocal(string host) => host == "127.0.0.1" || host.Equals("localhost", StringComparison.OrdinalIgnoreCase);

    private static bool IsPublic(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = address.GetAddressBytes();
        if (b[0] is 0 or 10 or 127 or >= 224 ||
            b[0] == 100 && b[1] is >= 64 and <= 127 ||
            b[0] == 169 && b[1] == 254 ||
            b[0] == 172 && b[1] is >= 16 and <= 31 ||
            b[0] == 192 && b[1] is 0 or 88 or 168 ||
            b[0] == 198 && b[1] is 18 or 19 or 51 ||
            b[0] == 203 && b[1] == 0 && b[2] == 113) return false;
        return !NetworkInterface.GetAllNetworkInterfaces()
            .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses)
            .Any(item => item.Address.Equals(address));
    }

    private async Task AcceptAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                if (Interlocked.Increment(ref connections) > 64)
                {
                    Interlocked.Decrement(ref connections);
                    client.Dispose();
                    continue;
                }
                _ = HandleAsync(client, token);
            }
        }
        catch (Exception e) when (token.IsCancellationRequested && e is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var ct = timeout.Token;
        try
        {
            var stream = client.GetStream();
            var buffer = new byte[256];
            await stream.ReadExactlyAsync(buffer.AsMemory(0, 2), ct);
            if (buffer[0] != 5 || buffer[1] == 0) return;
            var count = buffer[1];
            await stream.ReadExactlyAsync(buffer.AsMemory(0, count), ct);
            if (!buffer.AsSpan(0, count).Contains((byte)0)) return;
            await stream.WriteAsync(new byte[] { 5, 0 }, ct);
            await stream.ReadExactlyAsync(buffer.AsMemory(0, 4), ct);
            if (buffer[0] != 5 || buffer[1] != 1 || buffer[2] != 0) return;
            string host;
            switch (buffer[3])
            {
                case 1:
                    await stream.ReadExactlyAsync(buffer.AsMemory(0, 4), ct);
                    host = new IPAddress(buffer.AsSpan(0, 4)).ToString();
                    break;
                case 3:
                    await stream.ReadExactlyAsync(buffer.AsMemory(0, 1), ct);
                    var length = buffer[0];
                    await stream.ReadExactlyAsync(buffer.AsMemory(0, length), ct);
                    host = Encoding.ASCII.GetString(buffer, 0, length);
                    break;
                default: return;
            }
            await stream.ReadExactlyAsync(buffer.AsMemory(0, 2), ct);
            var port = BinaryPrimitives.ReadUInt16BigEndian(buffer);
            if (!AllowsEndpoint(host, port)) return;
            var address = IsLocal(host) ? IPAddress.Loopback :
                (await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, ct)).FirstOrDefault(IsPublic);
            if (address == null) return;
            using var upstream = new TcpClient(AddressFamily.InterNetwork);
            await upstream.ConnectAsync(address, port, ct);
            await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 0, 0, 0, 0, 0, 0 }, ct);
            timeout.CancelAfter(Timeout.InfiniteTimeSpan);
            var remote = upstream.GetStream();
            var send = stream.CopyToAsync(remote, ct);
            var receive = remote.CopyToAsync(stream, ct);
            await Task.WhenAny(send, receive);
            await timeout.CancelAsync();
            await Task.WhenAll(send, receive);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or SocketException or
            ObjectDisposedException or ArgumentException or NetworkInformationException) { }
        finally
        {
            client.Dispose();
            Interlocked.Decrement(ref connections);
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        listener.Stop();
        stop.Dispose();
    }
}
