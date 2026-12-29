using System.Net.Sockets;
using EZFinder.Models;

namespace EZFinder.Services;

public interface IDeviceProbe
{
    string Name { get; }
    Task<DiscoveredDevice?> ProbeAsync(string ipAddress, ScanOptions options, CancellationToken ct);
}

public static class ProbeNetworkHelper
{
    public static async Task<bool> IsTcpPortOpenAsync(string ip, int port, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var client = new TcpClient();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(timeoutMs);
            await client.ConnectAsync(ip, port, linked.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }
}
