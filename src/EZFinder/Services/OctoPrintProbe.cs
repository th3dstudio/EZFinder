using System.Net.Http;
using System.Text.Json;
using EZFinder.Models;

namespace EZFinder.Services;

public sealed class OctoPrintProbe : IDeviceProbe
{
    private readonly HttpClient _http;

    public string Name => "OctoPrint / EZPi";

    public OctoPrintProbe(HttpClient httpClient)
    {
        _http = httpClient;
    }

    public async Task<DiscoveredDevice?> ProbeAsync(string ipAddress, ScanOptions options, CancellationToken ct)
    {
        // Try port 80 first (HAProxy / EZPi default), then direct port 5000
        foreach (int port in new[] { 80, 5000 })
        {
            if (!await ProbeNetworkHelper.IsTcpPortOpenAsync(ipAddress, port, options.TcpTimeoutMs, ct).ConfigureAwait(false))
                continue;

            var dev = await TryProbePortAsync(ipAddress, port, options.HttpTimeoutMs, ct).ConfigureAwait(false);
            if (dev != null) return dev;
        }
        return null;
    }

    private async Task<DiscoveredDevice?> TryProbePortAsync(string ip, int port, int timeoutMs, CancellationToken ct)
    {
        string baseUrl = port == 80 ? $"http://{ip}/" : $"http://{ip}:{port}/";

        // 1. Check /api/version (OctoPrint returns {"api":"0.1","server":"1.x.x","text":"OctoPrint 1.x.x"})
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            using var resp = await _http.GetAsync($"{baseUrl}api/version", cts.Token).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                var json = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                if (json.Contains("OctoPrint", StringComparison.OrdinalIgnoreCase))
                {
                    using var doc = JsonDocument.Parse(json);
                    var server = doc.RootElement.TryGetProperty("server", out var s) ? s.GetString() : null;
                    var text = doc.RootElement.TryGetProperty("text", out var t) ? t.GetString() : "OctoPrint";
                    return new DiscoveredDevice
                    {
                        IpAddress = ip,
                        WebPort = port,
                        WebUrl = baseUrl,
                        Category = DeviceCategory.OctoPrint,
                        DetectedModel = "OctoPrint / EZPi",
                        DisplayName = text ?? "OctoPrint",
                        Hostname = ip,
                        ChipFamily = "Linux / Pi",
                        FirmwareVersion = string.IsNullOrWhiteSpace(server) ? "Unknown" : server,
                        SignalOrState = $"Port {port} Online",
                        StatusText = "Discovered"
                    };
                }
            }
        }
        catch
        {
            // Fall through to HTML check
        }

        // 2. Fallback: HTML check on root for EZPi / OctoPrint markers (in case API requires auth)
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            using var resp = await _http.GetAsync(baseUrl, cts.Token).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                var html = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                bool isEzPi = html.Contains("EZPi", StringComparison.OrdinalIgnoreCase);
                bool isOcto = html.Contains("OctoPrint", StringComparison.OrdinalIgnoreCase);
                if (isEzPi || isOcto)
                {
                    return new DiscoveredDevice
                    {
                        IpAddress = ip,
                        WebPort = port,
                        WebUrl = baseUrl,
                        Category = DeviceCategory.OctoPrint,
                        DetectedModel = isEzPi ? "TH3D EZPi (OctoPrint)" : "OctoPrint",
                        DisplayName = isEzPi ? "EZPi OctoPrint" : "OctoPrint Server",
                        Hostname = ip,
                        ChipFamily = "Linux / Pi",
                        FirmwareVersion = "Web UI Detected",
                        SignalOrState = $"Port {port} Online",
                        StatusText = "Discovered"
                    };
                }
            }
        }
        catch
        {
            // Ignore
        }

        return null;
    }
}
