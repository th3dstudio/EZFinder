using System.Net.Http;
using EZFinder.Models;

namespace EZFinder.Services;

public sealed class SubnetScannerService
{
    private readonly IReadOnlyList<IDeviceProbe> _probes;

    public SubnetScannerService()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            MaxConnectionsPerServer = 8,
            AllowAutoRedirect = true,
            AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
        };
        var httpClient = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(5)
        };
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("TH3D-EZFinder/1.0");

        _probes =
        [
            new TasmotaEzHomeProbe(httpClient),
            new OctoPrintProbe(httpClient),
            new KlipperProbe(httpClient)
        ];
    }

    public SubnetScannerService(IReadOnlyList<IDeviceProbe> probes)
    {
        _probes = probes;
    }

    public async Task ScanAsync(
        IReadOnlyList<string> hosts,
        ScanOptions options,
        Action<DiscoveredDevice> onDeviceFound,
        Action<int, int> onProgress,
        CancellationToken ct)
    {
        int total = hosts.Count;
        int completed = 0;
        using var gate = new SemaphoreSlim(Math.Clamp(options.MaxConcurrency, 4, 128));

        var tasks = hosts.Select(async ip =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ct.ThrowIfCancellationRequested();
                bool port80 = await ProbeNetworkHelper.IsTcpPortOpenAsync(ip, 80, options.TcpTimeoutMs, ct).ConfigureAwait(false);
                bool port5000 = !port80 && await ProbeNetworkHelper.IsTcpPortOpenAsync(ip, 5000, options.TcpTimeoutMs, ct).ConfigureAwait(false);
                bool port7125 = await ProbeNetworkHelper.IsTcpPortOpenAsync(ip, 7125, options.TcpTimeoutMs, ct).ConfigureAwait(false);

                if (port80 || port5000 || port7125)
                {
                    foreach (var probe in _probes)
                    {
                        if (ct.IsCancellationRequested) break;
                        var found = await probe.ProbeAsync(ip, options, ct).ConfigureAwait(false);
                        if (found != null)
                        {
                            onDeviceFound(found);
                            break; // One primary classification per host IP
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Cancelled cleanly
            }
            catch
            {
                // Skip unreachable host errors
            }
            finally
            {
                int done = Interlocked.Increment(ref completed);
                onProgress(done, total);
                gate.Release();
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);
    }
}
