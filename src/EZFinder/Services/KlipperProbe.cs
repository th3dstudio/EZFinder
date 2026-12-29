using System.Net.Http;
using System.Text.Json;
using EZFinder.Models;

namespace EZFinder.Services;

public sealed class KlipperProbe : IDeviceProbe
{
    private readonly HttpClient _http;

    public string Name => "Klipper (Mainsail / Fluidd / Moonraker)";

    public KlipperProbe(HttpClient httpClient)
    {
        _http = httpClient;
    }

    public async Task<DiscoveredDevice?> ProbeAsync(string ipAddress, ScanOptions options, CancellationToken ct)
    {
        // Moonraker default port 7125
        if (await ProbeNetworkHelper.IsTcpPortOpenAsync(ipAddress, 7125, options.TcpTimeoutMs, ct).ConfigureAwait(false))
        {
            var moonrakerDev = await ProbeMoonrakerAsync(ipAddress, options.HttpTimeoutMs, ct).ConfigureAwait(false);
            if (moonrakerDev != null) return moonrakerDev;
        }

        // Also detect Mainsail/Fluidd served directly on port 80 when Moonraker is proxied or firewalled
        if (await ProbeNetworkHelper.IsTcpPortOpenAsync(ipAddress, 80, options.TcpTimeoutMs, ct).ConfigureAwait(false))
        {
            var ui = await DetectWebUiAsync(ipAddress, options.HttpTimeoutMs, ct).ConfigureAwait(false);
            if (ui != null)
            {
                return new DiscoveredDevice
                {
                    IpAddress = ipAddress,
                    WebPort = 80,
                    WebUrl = $"http://{ipAddress}/",
                    Category = DeviceCategory.Klipper,
                    DetectedModel = $"Klipper ({ui})",
                    DisplayName = $"{ui} Host",
                    Hostname = ipAddress,
                    ChipFamily = "Linux / Host",
                    FirmwareVersion = "Web UI Detected",
                    SignalOrState = "Port 80 Online",
                    StatusText = "Discovered"
                };
            }
        }

        return null;
    }

    private async Task<DiscoveredDevice?> ProbeMoonrakerAsync(string ip, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);

            var serverResp = await _http.GetAsync($"http://{ip}:7125/server/info", cts.Token).ConfigureAwait(false);
            if (!serverResp.IsSuccessStatusCode) return null;

            var serverJson = await serverResp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(serverJson);
            if (!doc.RootElement.TryGetProperty("result", out var result)) return null;

            string klippyState = result.TryGetProperty("klippy_state", out var ks) ? ks.GetString() ?? "unknown" : "unknown";
            string moonrakerVer = result.TryGetProperty("moonraker_version", out var mv) ? mv.GetString() ?? string.Empty : string.Empty;

            string hostname = ip;
            string klipperVer = moonrakerVer;
            try
            {
                var pResp = await _http.GetAsync($"http://{ip}:7125/printer/info", cts.Token).ConfigureAwait(false);
                if (pResp.IsSuccessStatusCode)
                {
                    var pJson = await pResp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                    using var pDoc = JsonDocument.Parse(pJson);
                    if (pDoc.RootElement.TryGetProperty("result", out var pr))
                    {
                        hostname = pr.TryGetProperty("hostname", out var hn) ? hn.GetString() ?? ip : ip;
                        var sv = pr.TryGetProperty("software_version", out var svEl) ? svEl.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(sv)) klipperVer = sv;
                    }
                }
            }
            catch
            {
                // Optional enrichment
            }

            string ui = await DetectWebUiAsync(ip, Math.Min(timeoutMs, 1000), ct).ConfigureAwait(false) ?? "Moonraker";
            string webUrl = ui == "Moonraker" ? $"http://{ip}:7125/" : $"http://{ip}/";

            return new DiscoveredDevice
            {
                IpAddress = ip,
                WebPort = ui == "Moonraker" ? 7125 : 80,
                WebUrl = webUrl,
                Category = DeviceCategory.Klipper,
                DetectedModel = $"Klipper ({ui})",
                DisplayName = hostname,
                Hostname = hostname,
                ChipFamily = "Linux / Host",
                FirmwareVersion = string.IsNullOrWhiteSpace(klipperVer) ? "Unknown" : klipperVer,
                SignalOrState = $"Klippy: {klippyState}",
                StatusText = "Discovered"
            };
        }
        catch
        {
            return null;
        }
    }

    private async Task<string?> DetectWebUiAsync(string ip, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            using var resp = await _http.GetAsync($"http://{ip}/", cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var html = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            if (html.Contains("mainsail", StringComparison.OrdinalIgnoreCase)) return "Mainsail";
            if (html.Contains("fluidd", StringComparison.OrdinalIgnoreCase)) return "Fluidd";
        }
        catch
        {
            // Ignore
        }
        return null;
    }
}
