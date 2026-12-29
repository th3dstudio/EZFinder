using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using EZFinder.Models;

namespace EZFinder.Services;

public sealed class TasmotaEzHomeProbe : IDeviceProbe
{
    private static readonly Regex EzHomeFooterVersionRegex = new(
        @"EZHome\s+v?(\d+\.\d+(?:\.\d+)?(?:-[A-Za-z0-9.]+)?)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly HttpClient _http;

    public string Name => "TH3D EZHome / Tasmota";

    public TasmotaEzHomeProbe(HttpClient httpClient)
    {
        _http = httpClient;
    }

    public async Task<DiscoveredDevice?> ProbeAsync(string ipAddress, ScanOptions options, CancellationToken ct)
    {
        if (!await ProbeNetworkHelper.IsTcpPortOpenAsync(ipAddress, 80, options.TcpTimeoutMs, ct).ConfigureAwait(false))
            return null;

        var statusResp = await FetchTasmotaCommandAsync(ipAddress, "Status%200", options.WebPassword, options.HttpTimeoutMs, ct).ConfigureAwait(false);
        if (statusResp.StatusCode == HttpStatusCode.Unauthorized)
        {
            // Verify it looks like Tasmota before claiming it needs auth
            return new DiscoveredDevice
            {
                IpAddress = ipAddress,
                WebPort = 80,
                WebUrl = $"http://{ipAddress}/",
                Category = DeviceCategory.EzHome,
                DetectedModel = "Protected Tasmota / EZHome",
                DisplayName = ipAddress,
                Hostname = ipAddress,
                ChipFamily = "Unknown",
                FirmwareVersion = "Auth Required",
                NeedsAuth = true,
                StatusText = "Enter Web Password & rescan"
            };
        }

        if (string.IsNullOrWhiteSpace(statusResp.Body))
            return null;

        var moduleResp = await FetchTasmotaCommandAsync(ipAddress, "Module", options.WebPassword, options.HttpTimeoutMs, ct).ConfigureAwait(false);
        var device = ParseTasmotaPayloads(ipAddress, statusResp.Body, moduleResp.Body);
        if (device != null && device.Category == DeviceCategory.EzHome)
        {
            var rootHtml = await FetchRootHtmlAsync(ipAddress, options.WebPassword, Math.Min(options.HttpTimeoutMs, 1500), ct).ConfigureAwait(false);
            ApplyEzHomeFooterVersion(device, rootHtml);
        }
        return device;
    }

    public static string ExtractEzHomeVersionFromHtml(string? rootHtml)
    {
        if (string.IsNullOrWhiteSpace(rootHtml)) return string.Empty;
        var m = EzHomeFooterVersionRegex.Match(rootHtml);
        return m.Success ? m.Groups[1].Value : string.Empty;
    }

    public static void ApplyEzHomeFooterVersion(DiscoveredDevice device, string? rootHtml)
    {
        var ezVer = ExtractEzHomeVersionFromHtml(rootHtml);
        if (string.IsNullOrWhiteSpace(ezVer)) return;
        device.EzHomeVersion = ezVer;
        if (!device.FirmwareVersion.StartsWith("EZHome ", StringComparison.OrdinalIgnoreCase))
        {
            device.FirmwareVersion = $"EZHome {ezVer} ({device.FirmwareVersion})";
        }
    }

    public static DiscoveredDevice? ParseTasmotaPayloads(string ipAddress, string status0Json, string? moduleJson, string? rootHtml = null)
    {
        JsonDocument statusDoc;
        try
        {
            statusDoc = JsonDocument.Parse(status0Json);
        }
        catch
        {
            return null;
        }

        using (statusDoc)
        {
            var root = statusDoc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            // Require at least Status or StatusFWR to confirm this is Tasmota
            bool hasStatus = TryGetPropertyCI(root, "Status", out var statusEl);
            bool hasFwr = TryGetPropertyCI(root, "StatusFWR", out var fwrEl);
            if (!hasStatus && !hasFwr) return null;

            string friendlyName = ipAddress;
            string topic = string.Empty;
            int moduleId = -1;
            int? powerOnState = null;

            if (hasStatus && statusEl.ValueKind == JsonValueKind.Object)
            {
                if (TryGetPropertyCI(statusEl, "FriendlyName", out var fnEl))
                {
                    if (fnEl.ValueKind == JsonValueKind.Array && fnEl.GetArrayLength() > 0)
                        friendlyName = fnEl[0].GetString() ?? ipAddress;
                    else if (fnEl.ValueKind == JsonValueKind.String)
                        friendlyName = fnEl.GetString() ?? ipAddress;
                }

                if (TryGetPropertyCI(statusEl, "Topic", out var topicEl) && topicEl.ValueKind == JsonValueKind.String)
                    topic = topicEl.GetString() ?? string.Empty;

                if (TryGetPropertyCI(statusEl, "Module", out var modEl) && modEl.ValueKind == JsonValueKind.Number)
                    modEl.TryGetInt32(out moduleId);

                if (TryGetIntCI(statusEl, "PowerOnState", out var pos))
                    powerOnState = pos;
            }

            string version = string.Empty;
            string hardware = string.Empty;
            if (hasFwr && fwrEl.ValueKind == JsonValueKind.Object)
            {
                version = GetStringCI(fwrEl, "Version");
                hardware = GetStringCI(fwrEl, "Hardware");
            }

            string hostname = string.Empty;
            string mac = string.Empty;
            if (TryGetPropertyCI(root, "StatusNET", out var netEl) && netEl.ValueKind == JsonValueKind.Object)
            {
                hostname = GetStringCI(netEl, "Hostname");
                mac = GetStringCI(netEl, "Mac");
            }

            int? rssi = null;
            int? signal = null;
            if (TryGetPropertyCI(root, "StatusSTS", out var stsEl) && stsEl.ValueKind == JsonValueKind.Object &&
                TryGetPropertyCI(stsEl, "Wifi", out var wifiEl) && wifiEl.ValueKind == JsonValueKind.Object)
            {
                if (TryGetIntCI(wifiEl, "Signal", out var sig)) signal = sig;
                if (TryGetIntCI(wifiEl, "RSSI", out var rs)) rssi = rs;
            }

            int? freeSpaceKb = null;
            int? programSizeKb = null;
            if (TryGetPropertyCI(root, "StatusMEM", out var memEl) && memEl.ValueKind == JsonValueKind.Object)
            {
                if (TryGetIntCI(memEl, "Free", out var fr)) freeSpaceKb = fr;
                if (TryGetIntCI(memEl, "ProgramSize", out var ps)) programSizeKb = ps;
            }

            string moduleName = ParseModuleName(moduleJson);
            string chipFamily = NormalizeChipFamily(hardware, version);
            bool isMinimal = version.Contains("minimal", StringComparison.OrdinalIgnoreCase);

            var (category, detectedModel, autoTarget) = ClassifyEzHome(
                moduleName, moduleId, friendlyName, topic, hostname, chipFamily, version);

            string signalText = signal.HasValue
                ? $"{signal.Value} dBm ({rssi ?? 0}%)"
                : (rssi.HasValue ? $"{rssi.Value}%" : "Online");

            var device = new DiscoveredDevice
            {
                IpAddress = ipAddress,
                WebPort = 80,
                WebUrl = $"http://{ipAddress}/",
                Category = category,
                DetectedModel = detectedModel,
                DisplayName = string.IsNullOrWhiteSpace(friendlyName) ? (string.IsNullOrWhiteSpace(hostname) ? ipAddress : hostname) : friendlyName,
                Hostname = string.IsNullOrWhiteSpace(hostname) ? ipAddress : hostname,
                ChipFamily = chipFamily,
                MacAddress = mac,
                ModuleName = string.IsNullOrWhiteSpace(moduleName) ? (moduleId >= 0 ? $"Module {moduleId}" : string.Empty) : moduleName,
                FirmwareVersion = string.IsNullOrWhiteSpace(version) ? "Unknown" : version,
                SignalOrState = signalText,
                RssiDbm = signal,
                FreeSpaceKb = freeSpaceKb,
                ProgramSizeKb = programSizeKb,
                PowerOnState = powerOnState,
                IsMinimal = isMinimal,
                AutoDetectedTarget = autoTarget,
                SelectedTarget = autoTarget,
                IsSelected = category == DeviceCategory.EzHome && autoTarget != EzHomeTarget.None,
                StatusText = isMinimal ? "Minimal Firmware (needs full image)" : (category == DeviceCategory.EzHome ? "Ready" : "Non-EZHome Tasmota")
            };

            device.PopulateAvailableTargets();
            ApplyEzHomeFooterVersion(device, rootHtml);
            return device;
        }
    }

    private static (DeviceCategory Category, string Model, EzHomeTarget Target) ClassifyEzHome(
        string moduleName, int moduleId, string friendlyName, string topic, string hostname, string chipFamily, string version)
    {
        var modU = moduleName.ToUpperInvariant();
        var fnU = friendlyName.ToUpperInvariant();
        var topicU = topic.ToUpperInvariant();
        var hostU = hostname.ToUpperInvariant();
        var chipU = chipFamily.ToUpperInvariant();
        var verU = version.ToUpperInvariant();
        bool isEsp32 = chipU.Contains("ESP32");
        bool isEsp8266 = chipU.Contains("ESP8266") || chipU.Contains("ESP8285");

        // Strong match by exact module name (V1/V2/V3.0/V4.1/V5.0)
        if (modU.Contains("EZPLUG_V2") || modU.Contains("EZPLUG V2"))
            return (DeviceCategory.EzHome, "EZPlug V2", EzHomeTarget.EZPlugV2);

        if (modU.Contains("EZPLUG+") || modU.Contains("EZPLUG_PLUS") || modU.Contains("EZPLUG PLUS"))
            return (DeviceCategory.EzHome, "EZPlug+ V1", EzHomeTarget.EZPlugPlus);

        if (modU.Contains("EZBULB"))
            return (DeviceCategory.EzHome, "EZBulb V1", EzHomeTarget.EZBulb);

        if (modU.Contains("EZPLUG"))
            return (DeviceCategory.EzHome, isEsp32 ? "EZPlug V2" : "EZPlug V1", isEsp32 ? EzHomeTarget.EZPlugV2 : EzHomeTarget.EZPlug);

        // Fallback match for minimal firmware or custom templates using TH3D topics/names/version strings
        bool mentionsEzPlugV2 = topicU.Contains("EZPLUGV2") || hostU.Contains("EZPLUGV2") || fnU.Contains("EZPLUG V2") || fnU.Contains("EZPLUGV2");
        bool mentionsEzPlugPlus = topicU.Contains("EZPLUGPLUS") || hostU.Contains("EZPLUGPLUS") || fnU.Contains("EZPLUG+") || fnU.Contains("EZPLUG PLUS");
        bool mentionsEzBulb = topicU.Contains("EZBULB") || hostU.Contains("EZBULB") || fnU.Contains("EZBULB");
        bool mentionsEzPlug = topicU.Contains("EZPLUG") || hostU.Contains("EZPLUG") || fnU.Contains("EZPLUG");
        bool mentionsEzHome = verU.Contains("EZHOME") || verU.Contains("EZPLUG") || verU.Contains("EZBULB");

        if (isEsp32 && (mentionsEzPlugV2 || mentionsEzPlug || (mentionsEzHome && moduleId == 0)))
            return (DeviceCategory.EzHome, "EZPlug V2", EzHomeTarget.EZPlugV2);

        if (isEsp8266 && mentionsEzPlugPlus)
            return (DeviceCategory.EzHome, "EZPlug+ V1", EzHomeTarget.EZPlugPlus);

        if (isEsp8266 && mentionsEzBulb)
            return (DeviceCategory.EzHome, "EZBulb V1", EzHomeTarget.EZBulb);

        if (isEsp8266 && mentionsEzPlug)
            return (DeviceCategory.EzHome, "EZPlug V1", EzHomeTarget.EZPlug);

        return (DeviceCategory.OtherTasmota, string.IsNullOrWhiteSpace(moduleName) ? "Tasmota Device" : moduleName, EzHomeTarget.None);
    }

    public static string NormalizeChipFamily(string hardware, string version)
    {
        var hw = (hardware ?? string.Empty).ToUpperInvariant();
        if (hw.Contains("ESP32-C3") || hw.Contains("ESP32C3")) return "ESP32-C3";
        if (hw.Contains("ESP32-S3") || hw.Contains("ESP32S3")) return "ESP32-S3";
        if (hw.Contains("ESP32-S2") || hw.Contains("ESP32S2")) return "ESP32-S2";
        if (hw.Contains("ESP32")) return "ESP32";
        if (hw.Contains("ESP8285")) return "ESP8285";
        if (hw.Contains("ESP8266")) return "ESP8266";

        // Older Tasmota versions omit Hardware field; infer from version string if present
        var ver = (version ?? string.Empty).ToUpperInvariant();
        if (ver.Contains("32C3")) return "ESP32-C3";
        if (ver.Contains("32")) return "ESP32";
        if (!string.IsNullOrWhiteSpace(ver)) return "ESP8266";
        return "Unknown";
    }

    private static string ParseModuleName(string? moduleJson)
    {
        if (string.IsNullOrWhiteSpace(moduleJson)) return string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(moduleJson);
            if (!TryGetPropertyCI(doc.RootElement, "Module", out var mod)) return string.Empty;

            if (mod.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in mod.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.String)
                        return prop.Value.GetString() ?? string.Empty;
                }
            }
            else if (mod.ValueKind == JsonValueKind.String)
            {
                return mod.GetString() ?? string.Empty;
            }
        }
        catch
        {
            // Ignore malformed module JSON
        }
        return string.Empty;
    }

    private async Task<string?> FetchRootHtmlAsync(string ip, string webPassword, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            using var req = new HttpRequestMessage(HttpMethod.Get, $"http://{ip}/");
            if (!string.IsNullOrEmpty(webPassword))
            {
                var raw = Encoding.UTF8.GetBytes($"admin:{webPassword}");
                req.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(raw));
            }
            using var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    private async Task<(HttpStatusCode StatusCode, string? Body)> FetchTasmotaCommandAsync(
        string ip, string encodedCommand, string webPassword, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);

            var url = string.IsNullOrEmpty(webPassword)
                ? $"http://{ip}/cm?cmnd={encodedCommand}"
                : $"http://{ip}/cm?user=admin&password={Uri.EscapeDataString(webPassword)}&cmnd={encodedCommand}";

            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrEmpty(webPassword))
            {
                var raw = Encoding.UTF8.GetBytes($"admin:{webPassword}");
                req.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(raw));
            }

            using var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.Unauthorized)
            {
                // Confirm Tasmota header signature so random routers returning 401 aren't flagged
                var server = resp.Headers.Server?.ToString() ?? string.Empty;
                var wwwAuth = string.Join(" ", resp.Headers.WwwAuthenticate.Select(a => a.ToString()));
                if (wwwAuth.Contains("Tasmota", StringComparison.OrdinalIgnoreCase) ||
                    server.Contains("Tasmota", StringComparison.OrdinalIgnoreCase) ||
                    wwwAuth.Contains("Sonoff", StringComparison.OrdinalIgnoreCase))
                {
                    return (HttpStatusCode.Unauthorized, null);
                }
                return (HttpStatusCode.NotFound, null);
            }

            if (!resp.IsSuccessStatusCode) return (resp.StatusCode, null);
            var body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            return (resp.StatusCode, body);
        }
        catch
        {
            return (HttpStatusCode.RequestTimeout, null);
        }
    }

    private static bool TryGetPropertyCI(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string GetStringCI(JsonElement obj, string name)
    {
        if (TryGetPropertyCI(obj, name, out var el) && el.ValueKind == JsonValueKind.String)
            return el.GetString() ?? string.Empty;
        return string.Empty;
    }

    private static bool TryGetIntCI(JsonElement obj, string name, out int value)
    {
        if (TryGetPropertyCI(obj, name, out var el))
        {
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out value)) return true;
            if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out value)) return true;
        }
        value = 0;
        return false;
    }
}
