using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using EZFinder.Models;

namespace EZFinder.Services;

public sealed class TasmotaFlasherService
{
    public const string WifiTuningBacklog =
        "Backlog WifiPower 200; SetOption127 1; SetOption41 30; SetOption56 1; SetOption57 1";

    private readonly HttpClient _http;
    private readonly GitHubFirmwareService _firmwareService;

    public TasmotaFlasherService(GitHubFirmwareService firmwareService)
    {
        _firmwareService = firmwareService;
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(1),
            AllowAutoRedirect = true
        };
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(120)
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("TH3D-EZFinder/1.0");
    }

    public TasmotaFlasherService(GitHubFirmwareService firmwareService, HttpClient httpClient)
    {
        _firmwareService = firmwareService;
        _http = httpClient;
    }

    public static string GetDefaultBackupDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "TH3D EZFinder", "Backups");

    public async Task<bool> FlashDeviceAsync(
        DiscoveredDevice device,
        FirmwareReleaseInfo release,
        FlashOptions options,
        Action<string> log,
        CancellationToken ct)
    {
        var ip = device.IpAddress;
        var target = device.SelectedTarget;

        device.IsFlashing = true;
        device.FlashSucceeded = false;
        device.FlashFailed = false;
        device.ProgressPercent = 2;

        try
        {
            if (target == EzHomeTarget.None)
                throw new InvalidOperationException("No target firmware selected.");

            if (!target.MatchesArchitecture(device.ChipFamily))
                throw new InvalidOperationException($"Architecture mismatch: {target.GetDisplayName()} cannot flash onto {device.ChipFamily}.");

            // 1. Download & validate target binary (+ minimal binary for ESP8266 safety fallback)
            SetPhase(device, 5, "Preparing firmware...");
            var targetFileName = target.GetAssetFileName();
            var targetPath = await _firmwareService.EnsureAssetDownloadedAsync(
                release, targetFileName, msg => log($"[{ip}] {msg}"), ct).ConfigureAwait(false);

            var validation = FirmwareValidator.ValidateForDevice(targetPath, target, device.ChipFamily);
            if (!validation.IsValid)
                throw new InvalidOperationException(validation.Message);
            log($"[{ip}] Validated {targetFileName}: {validation.Message}");

            string? minimalPath = null;
            if (target.IsEsp8266() && release.Assets.ContainsKey(GitHubFirmwareService.MinimalAssetName))
            {
                try
                {
                    minimalPath = await _firmwareService.EnsureAssetDownloadedAsync(
                        release, GitHubFirmwareService.MinimalAssetName, msg => log($"[{ip}] {msg}"), ct).ConfigureAwait(false);
                    var minVal = FirmwareValidator.ValidateEsp8266GzipBinary(minimalPath);
                    if (!minVal.IsValid)
                    {
                        log($"[{ip}] Warning: minimal binary failed validation ({minVal.Message}); skipping proactive staging.");
                        minimalPath = null;
                    }
                }
                catch (Exception ex)
                {
                    log($"[{ip}] Warning: could not prepare minimal fallback ({ex.Message}).");
                    minimalPath = null;
                }
            }

            // 2. Automatic pre-flash config backup (/dl)
            SetPhase(device, 12, "Backing up config...");
            await BackupConfigAsync(device, options.BackupDirectory, options.WebPassword, log, ct).ConfigureAwait(false);

            // 3. Branch by architecture
            if (target.IsEsp32C3())
            {
                // Safeboot switch for single-OTA ESP32-C3 (EZPlug V2)
                await EnsureEsp32SafebootAsync(device, options.WebPassword, log, ct).ConfigureAwait(false);

                SetPhase(device, 30, "Uploading EZPlugV2.bin...");
                var upRes = await UploadFirmwareFileAsync(device, targetPath, options.WebPassword, 30, 80, log, ct).ConfigureAwait(false);
                if (!upRes.Success)
                    throw new InvalidOperationException($"Upload failed: {upRes.Message}");
            }
            else
            {
                // ESP8266: decide whether 2-step minimal staging is needed
                bool needsMinimal = false;
                if (!device.IsMinimal && minimalPath != null && device.ProgramSizeKb.HasValue)
                {
                    // On 1MB ESP8266, total OTA sketch area is ~1004 KB; need current + compressed (or raw) to fit safely
                    int approxTotalKb = device.ProgramSizeKb.Value + (int)((validation.RawSizeBytes + 1023) / 1024);
                    if (approxTotalKb >= 960)
                    {
                        needsMinimal = true;
                        log($"[{ip}] Proactive 2-step staging enabled (current {device.ProgramSizeKb}KB + {validation.RawSizeBytes / 1024}KB gz).");
                    }
                }

                if (needsMinimal && minimalPath != null)
                {
                    await PerformMinimalStagingAsync(device, minimalPath, options.WebPassword, log, ct).ConfigureAwait(false);
                    SetPhase(device, 58, $"Uploading {targetFileName}...");
                    var up2 = await UploadFirmwareFileAsync(device, targetPath, options.WebPassword, 58, 84, log, ct).ConfigureAwait(false);
                    if (!up2.Success)
                        throw new InvalidOperationException($"Stage 2 upload failed: {up2.Message}");
                }
                else
                {
                    SetPhase(device, 20, $"Uploading {targetFileName}...");
                    var up1 = await UploadFirmwareFileAsync(device, targetPath, options.WebPassword, 20, 80, log, ct).ConfigureAwait(false);
                    if (!up1.Success)
                    {
                        bool spaceError = up1.Message.Contains("space", StringComparison.OrdinalIgnoreCase) ||
                                          up1.Message.Contains("size", StringComparison.OrdinalIgnoreCase) ||
                                          up1.Message.Contains("failed", StringComparison.OrdinalIgnoreCase);

                        if (spaceError && !device.IsMinimal && minimalPath != null)
                        {
                            log($"[{ip}] 1-step upload reported '{up1.Message}'. Switching to 2-step minimal staging...");
                            await PerformMinimalStagingAsync(device, minimalPath, options.WebPassword, log, ct).ConfigureAwait(false);
                            SetPhase(device, 58, $"Uploading {targetFileName}...");
                            var up2 = await UploadFirmwareFileAsync(device, targetPath, options.WebPassword, 58, 84, log, ct).ConfigureAwait(false);
                            if (!up2.Success)
                                throw new InvalidOperationException($"Stage 2 upload failed: {up2.Message}");
                        }
                        else
                        {
                            throw new InvalidOperationException($"Upload failed: {up1.Message}");
                        }
                    }
                }
            }

            // 4. Wait for reboot and verify device is back online on full firmware
            SetPhase(device, 86, "Rebooting & verifying...");
            var verified = await WaitForDeviceOnlineAsync(ip, options.WebPassword, requireNonMinimal: true, TimeSpan.FromSeconds(80), log, ct).ConfigureAwait(false);
            if (verified == null)
                throw new TimeoutException("Device did not respond after reboot within 80s. Check it in your browser before retrying.");

            device.FirmwareVersion = verified.FirmwareVersion;
            device.PowerOnState = verified.PowerOnState;
            if (!string.IsNullOrWhiteSpace(verified.EzHomeVersion))
            {
                device.EzHomeVersion = verified.EzHomeVersion;
                device.IsUpToDate = !string.IsNullOrWhiteSpace(release.ResolvedVersion) &&
                                    verified.EzHomeVersion.Equals(release.ResolvedVersion, StringComparison.OrdinalIgnoreCase);
            }
            log($"[{ip}] Verified back online on version: {verified.FirmwareVersion}");

            // 5. Optional rock-solid Wi-Fi tuning
            if (options.ApplyWifiTuning)
            {
                SetPhase(device, 94, "Applying Wi-Fi tuning...");
                await SendCommandAsync(ip, WifiTuningBacklog, options.WebPassword, ct).ConfigureAwait(false);
                log($"[{ip}] Applied 5.0 Wi-Fi tuning defaults.");
            }

            // 6. Optional post-flash Power-On State setting
            string statusSuffix = string.Empty;
            if (options.PostFlashPowerOnState != PowerOnStateMode.KeepCurrent)
            {
                SetPhase(device, 97, "Setting Power-On State...");
                var posResult = await SetPowerOnStateAsync(device, options.PostFlashPowerOnState, options.WebPassword, log, ct).ConfigureAwait(false);
                if (!posResult.Success)
                {
                    log($"[{ip}] WARNING: firmware updated, but Power-On State failed: {posResult.Message}");
                    statusSuffix = " (Power-On failed)";
                }
            }

            device.FlashSucceeded = true;
            device.IsSelected = false;
            SetPhase(device, 100, $"Done ({device.FirmwareVersion}){statusSuffix}");
            return true;
        }
        catch (OperationCanceledException)
        {
            device.FlashFailed = true;
            SetPhase(device, 0, "Cancelled");
            log($"[{ip}] Cancelled.");
            return false;
        }
        catch (Exception ex)
        {
            device.FlashFailed = true;
            device.StatusText = $"Failed: {ex.Message}";
            log($"[{ip}] ERROR: {ex.Message}");
            return false;
        }
        finally
        {
            device.IsFlashing = false;
        }
    }

    private async Task PerformMinimalStagingAsync(
        DiscoveredDevice device, string minimalPath, string webPassword, Action<string> log, CancellationToken ct)
    {
        var ip = device.IpAddress;
        SetPhase(device, 20, "Staging EZHome-minimal...");
        var stageRes = await UploadFirmwareFileAsync(device, minimalPath, webPassword, 20, 44, log, ct).ConfigureAwait(false);
        if (!stageRes.Success)
            throw new InvalidOperationException($"Minimal staging upload failed: {stageRes.Message}");

        SetPhase(device, 46, "Waiting for minimal reboot...");
        log($"[{ip}] Minimal uploaded; waiting for device reboot...");
        var minOnline = await WaitForDeviceOnlineAsync(ip, webPassword, requireNonMinimal: false, TimeSpan.FromSeconds(65), log, ct).ConfigureAwait(false);
        if (minOnline == null)
            throw new TimeoutException("Device did not respond after flashing EZHome-minimal.");

        await Task.Delay(1500, ct).ConfigureAwait(false);
        log($"[{ip}] Minimal online ({minOnline.FirmwareVersion}); proceeding to full firmware.");
    }

    private async Task EnsureEsp32SafebootAsync(
        DiscoveredDevice device, string webPassword, Action<string> log, CancellationToken ct)
    {
        var ip = device.IpAddress;
        SetPhase(device, 16, "Switching to Safeboot...");

        var deadline = DateTime.UtcNow.AddSeconds(70);
        bool triggered = false;

        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var req = BuildRequest(HttpMethod.Get, $"http://{ip}/u4?u4=fct&api=", webPassword, $"http://{ip}/up");
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(5));
                using var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);

                if (resp.StatusCode == HttpStatusCode.NotFound)
                {
                    log($"[{ip}] /u4 endpoint not found (dual-OTA layout); continuing direct upload.");
                    return;
                }

                if (resp.IsSuccessStatusCode)
                {
                    var text = (await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false)).Trim();
                    if (text.Equals("true", StringComparison.OrdinalIgnoreCase))
                    {
                        log($"[{ip}] Safeboot partition active.");
                        await Task.Delay(1000, ct).ConfigureAwait(false);
                        return;
                    }
                    if (text.Equals("none", StringComparison.OrdinalIgnoreCase))
                    {
                        log($"[{ip}] Device reports no safeboot partition; continuing direct upload.");
                        return;
                    }
                    if (!triggered)
                    {
                        triggered = true;
                        log($"[{ip}] Rebooting into Safeboot partition...");
                    }
                }
            }
            catch
            {
                // Expected while ESP32-C3 reboots into safeboot
            }

            await Task.Delay(2500, ct).ConfigureAwait(false);
        }

        throw new TimeoutException("Timed out waiting for ESP32-C3 to enter Safeboot mode.");
    }

    private async Task BackupConfigAsync(
        DiscoveredDevice device, string backupDir, string webPassword, Action<string> log, CancellationToken ct)
    {
        var ip = device.IpAddress;
        try
        {
            Directory.CreateDirectory(string.IsNullOrWhiteSpace(backupDir) ? GetDefaultBackupDirectory() : backupDir);
            var safeHost = string.Concat(device.Hostname.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
            var fileName = $"{safeHost}_{ip}_{DateTime.Now:yyyyMMdd_HHmmss}.dmp";
            var fullPath = Path.Combine(string.IsNullOrWhiteSpace(backupDir) ? GetDefaultBackupDirectory() : backupDir, fileName);

            using var req = BuildRequest(HttpMethod.Get, $"http://{ip}/dl", webPassword, $"http://{ip}/cn");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            using var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);

            if (resp.IsSuccessStatusCode)
            {
                var bytes = await resp.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
                if (bytes.Length >= 512)
                {
                    await File.WriteAllBytesAsync(fullPath, bytes, ct).ConfigureAwait(false);
                    log($"[{ip}] Saved config backup ({bytes.Length:N0} B): {fileName}");
                    return;
                }
            }
            log($"[{ip}] Warning: backup returned HTTP {(int)resp.StatusCode} (device may be on minimal).");
        }
        catch (Exception ex)
        {
            log($"[{ip}] Warning: config backup skipped ({ex.Message}).");
        }
    }

    private async Task<(bool Success, string Message)> UploadFirmwareFileAsync(
        DiscoveredDevice device,
        string filePath,
        string webPassword,
        double startPct,
        double endPct,
        Action<string> log,
        CancellationToken ct)
    {
        var ip = device.IpAddress;
        var fileName = Path.GetFileName(filePath);
        byte[] fileBytes = await File.ReadAllBytesAsync(filePath, ct).ConfigureAwait(false);

        // Mandatory: GET /up sets Web.upload_file_type = UPL_TASMOTA on the device!
        try
        {
            using var prepReq = BuildRequest(HttpMethod.Get, $"http://{ip}/up", webPassword, $"http://{ip}/");
            using var prepCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            prepCts.CancelAfter(TimeSpan.FromSeconds(10));
            using var prepResp = await _http.SendAsync(prepReq, prepCts.Token).ConfigureAwait(false);
            if (!prepResp.IsSuccessStatusCode)
                return (false, $"Could not prepare /up page (HTTP {(int)prepResp.StatusCode})");
        }
        catch (Exception ex)
        {
            return (false, $"Could not reach /up page: {ex.Message}");
        }

        // Multipart POST /u2?fsz=<len>
        using var form = new MultipartFormDataContent();
        var progressContent = new ProgressStreamContent(fileBytes, (sent, total) =>
        {
            double frac = total > 0 ? (double)sent / total : 0;
            double pct = startPct + (endPct - startPct) * frac;
            int disp = (int)(frac * 100);
            SetPhase(device, pct, $"Uploading {fileName} ({disp}%)...");
        });
        progressContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(progressContent, "u2", fileName);

        using var req = BuildRequest(HttpMethod.Post, $"http://{ip}/u2?fsz={fileBytes.Length}", webPassword, $"http://{ip}/up");
        req.Content = form;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(110));

        log($"[{ip}] Uploading {fileName} ({fileBytes.Length:N0} B)...");
        using var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
            return (false, $"HTTP {(int)resp.StatusCode}");

        if (body.Contains("Successful", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("restart", StringComparison.OrdinalIgnoreCase))
        {
            log($"[{ip}] Upload accepted by device.");
            return (true, "OK");
        }

        if (body.Contains("Not enough space", StringComparison.OrdinalIgnoreCase))
            return (false, "Not enough space");

        if (body.Contains("Failed", StringComparison.OrdinalIgnoreCase))
        {
            // Extract short message if available
            if (body.Contains("Invalid file", StringComparison.OrdinalIgnoreCase))
                return (false, "Invalid file signature");
            if (body.Contains("flash size", StringComparison.OrdinalIgnoreCase))
                return (false, "Flash size mismatch");
            return (false, "Upload Failed");
        }

        // Some Tasmota builds redirect or return brief HTML after /u2 success
        log($"[{ip}] Upload completed (HTTP {(int)resp.StatusCode}).");
        return (true, "OK");
    }

    private async Task<DiscoveredDevice?> WaitForDeviceOnlineAsync(
        string ip, string webPassword, bool requireNonMinimal, TimeSpan timeout, Action<string> log, CancellationToken ct)
    {
        // Give device a short window to start rebooting before polling
        await Task.Delay(5000, ct).ConfigureAwait(false);
        var deadline = DateTime.UtcNow + timeout;

        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var url = string.IsNullOrEmpty(webPassword)
                    ? $"http://{ip}/cm?cmnd=Status%200"
                    : $"http://{ip}/cm?user=admin&password={Uri.EscapeDataString(webPassword)}&cmnd=Status%200";
                using var req = BuildRequest(HttpMethod.Get, url, webPassword, $"http://{ip}/");
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(4));
                using var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    var json = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                    var parsed = TasmotaEzHomeProbe.ParseTasmotaPayloads(ip, json, null);
                    if (parsed != null)
                    {
                        if (!requireNonMinimal || !parsed.IsMinimal)
                        {
                            try
                            {
                                using var rootReq = BuildRequest(HttpMethod.Get, $"http://{ip}/", webPassword, $"http://{ip}/");
                                using var rootCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                                rootCts.CancelAfter(TimeSpan.FromSeconds(3));
                                using var rootResp = await _http.SendAsync(rootReq, rootCts.Token).ConfigureAwait(false);
                                if (rootResp.IsSuccessStatusCode)
                                {
                                    var html = await rootResp.Content.ReadAsStringAsync(rootCts.Token).ConfigureAwait(false);
                                    TasmotaEzHomeProbe.ApplyEzHomeFooterVersion(parsed, html);
                                }
                            }
                            catch
                            {
                                // Footer fetch is best-effort enrichment
                            }
                            return parsed;
                        }
                    }
                }
            }
            catch
            {
                // Still rebooting
            }

            await Task.Delay(2500, ct).ConfigureAwait(false);
        }

        return null;
    }

    public async Task<(bool Success, int? ActualState, string Message)> SetPowerOnStateAsync(
        DiscoveredDevice device,
        PowerOnStateMode mode,
        string webPassword,
        Action<string> log,
        CancellationToken ct)
    {
        if (mode == PowerOnStateMode.KeepCurrent)
            return (true, device.PowerOnState, "Unchanged");

        var ip = device.IpAddress;
        int expected = (int)mode;

        try
        {
            // Send SaveState 1 separately (not via Backlog) so PowerOnState returns synchronous JSON
            if (mode == PowerOnStateMode.LastSaved)
            {
                var saveResp = await SendCommandWithResponseAsync(ip, "SaveState 1", webPassword, ct).ConfigureAwait(false);
                if (!saveResp.Ok)
                {
                    var err = $"SaveState 1 failed (HTTP {(int)saveResp.StatusCode})";
                    log($"[{ip}] ERROR: {err}");
                    return (false, null, err);
                }
            }

            var posResp = await SendCommandWithResponseAsync(ip, $"PowerOnState {expected}", webPassword, ct).ConfigureAwait(false);
            if (!posResp.Ok)
            {
                var err = posResp.StatusCode == HttpStatusCode.Unauthorized
                    ? "Unauthorized (check Web Password)"
                    : $"HTTP {(int)posResp.StatusCode}";
                log($"[{ip}] ERROR setting PowerOnState {expected}: {err}");
                return (false, null, err);
            }

            if (!PowerOnStateHelper.TryParsePowerOnStateResponse(posResp.Body, out int actual))
            {
                var err = "Unexpected response from device";
                log($"[{ip}] ERROR setting PowerOnState {expected}: {err} ({posResp.Body})");
                return (false, null, err);
            }

            if (actual != expected)
            {
                var err = $"Device returned {actual} (expected {expected})";
                log($"[{ip}] ERROR setting PowerOnState {expected}: {err}");
                return (false, null, err);
            }

            device.PowerOnState = actual;
            var label = PowerOnStateHelper.FormatBadgeText(actual);
            log($"[{ip}] PowerOnState set to {actual} ({label}).");
            return (true, actual, label);
        }
        catch (OperationCanceledException)
        {
            return (false, null, "Cancelled");
        }
        catch (Exception ex)
        {
            log($"[{ip}] ERROR setting PowerOnState {expected}: {ex.Message}");
            return (false, null, ex.Message);
        }
    }

    private async Task SendCommandAsync(string ip, string command, string webPassword, CancellationToken ct)
    {
        await SendCommandWithResponseAsync(ip, command, webPassword, ct).ConfigureAwait(false);
    }

    private async Task<(bool Ok, HttpStatusCode StatusCode, string Body)> SendCommandWithResponseAsync(
        string ip, string command, string webPassword, CancellationToken ct)
    {
        var encoded = Uri.EscapeDataString(command);
        var url = string.IsNullOrEmpty(webPassword)
            ? $"http://{ip}/cm?cmnd={encoded}"
            : $"http://{ip}/cm?user=admin&password={Uri.EscapeDataString(webPassword)}&cmnd={encoded}";

        using var req = BuildRequest(HttpMethod.Get, url, webPassword, $"http://{ip}/");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(8));
        using var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        return (resp.IsSuccessStatusCode, resp.StatusCode, body);
    }

    private static HttpRequestMessage BuildRequest(HttpMethod method, string url, string webPassword, string referer)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Referrer = new Uri(referer);
        if (!string.IsNullOrEmpty(webPassword))
        {
            var raw = Encoding.UTF8.GetBytes($"admin:{webPassword}");
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(raw));
        }
        return req;
    }

    private static void SetPhase(DiscoveredDevice device, double pct, string status)
    {
        device.ProgressPercent = pct;
        device.StatusText = status;
    }

    private sealed class ProgressStreamContent : HttpContent
    {
        private const int ChunkSize = 4096;
        private readonly byte[] _data;
        private readonly Action<long, long> _onProgress;

        public ProgressStreamContent(byte[] data, Action<long, long> onProgress)
        {
            _data = data;
            _onProgress = onProgress;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            long sent = 0;
            long total = _data.Length;
            while (sent < total)
            {
                int count = (int)Math.Min(ChunkSize, total - sent);
                await stream.WriteAsync(_data.AsMemory((int)sent, count)).ConfigureAwait(false);
                sent += count;
                _onProgress(sent, total);
            }
            await stream.FlushAsync().ConfigureAwait(false);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _data.Length;
            return true;
        }
    }
}
