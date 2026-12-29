using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace EZFinder.Services;

public sealed record AppUpdateInfo(
    string TagName,
    string ReleaseName,
    string DownloadUrl,
    string HtmlUrl,
    long AssetSizeBytes);

public sealed class AppUpdaterService
{
    public const string CurrentVersion = "1.0.1";
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/th3dstudio/EZFinder/releases/latest";
    public const string ExpectedAssetName = "EZFinder.exe";

    private readonly HttpClient _http;

    public AppUpdaterService()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(180) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"TH3D-EZFinder/{CurrentVersion}");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public AppUpdaterService(HttpClient httpClient)
    {
        _http = httpClient;
    }

    public static void CleanupStaleUpdateFiles()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath)) return;
            var oldPath = exePath + ".old";
            var newPath = exePath + ".new";
            if (File.Exists(oldPath)) File.Delete(oldPath);
            if (File.Exists(newPath)) File.Delete(newPath);
        }
        catch
        {
            // Ignore cleanup errors (e.g. read-only location or file still exiting)
        }
    }

    public static bool IsNewerVersion(string? latestTag, string? currentVersion)
    {
        if (string.IsNullOrWhiteSpace(latestTag) || string.IsNullOrWhiteSpace(currentVersion))
            return false;

        var (latVer, latPre) = ParseVersionParts(latestTag);
        var (curVer, curPre) = ParseVersionParts(currentVersion);
        if (latVer == null || curVer == null) return false;

        int cmp = latVer.CompareTo(curVer);
        if (cmp != 0) return cmp > 0;

        // Same numeric version: stable (no prerelease tag) is newer than prerelease
        if (string.IsNullOrEmpty(latPre) && !string.IsNullOrEmpty(curPre)) return true;
        if (!string.IsNullOrEmpty(latPre) && string.IsNullOrEmpty(curPre)) return false;
        return string.Compare(latPre, curPre, StringComparison.OrdinalIgnoreCase) > 0;
    }

    private static (Version? Core, string PreRelease) ParseVersionParts(string raw)
    {
        var s = raw.Trim().TrimStart('v', 'V');
        string pre = string.Empty;
        int dash = s.IndexOf('-');
        if (dash >= 0)
        {
            pre = s[(dash + 1)..];
            s = s[..dash];
        }
        if (!Version.TryParse(s, out var v))
        {
            if (Version.TryParse(s + ".0", out var v2)) v = v2;
            else return (null, pre);
        }
        // Normalize 2-part/3-part/4-part versions to 3-part comparison when build is -1
        v = new Version(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build), Math.Max(0, v.Revision));
        return (v, pre);
    }

    public static bool ValidateWindowsPeFile(string filePath, long expectedSize, out string error)
    {
        error = string.Empty;
        if (!File.Exists(filePath))
        {
            error = "Downloaded update file is missing.";
            return false;
        }

        var fi = new FileInfo(filePath);
        if (fi.Length < 1_000_000)
        {
            error = $"Downloaded file is unexpectedly small ({fi.Length:N0} bytes).";
            return false;
        }

        if (expectedSize > 0 && fi.Length != expectedSize)
        {
            error = $"Downloaded size mismatch ({fi.Length:N0} bytes, expected {expectedSize:N0}).";
            return false;
        }

        Span<byte> header = stackalloc byte[2];
        using (var fs = File.OpenRead(filePath))
        {
            if (fs.Read(header) != 2 || header[0] != 0x4D || header[1] != 0x5A)
            {
                error = "Downloaded file is not a valid Windows executable (missing MZ header).";
                return false;
            }
        }

        return true;
    }

    public async Task<AppUpdateInfo?> CheckForUpdateAsync(CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            using var resp = await _http.GetAsync(LatestReleaseApiUrl, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? string.Empty : string.Empty;
            var name = root.TryGetProperty("name", out var n) ? n.GetString() ?? tag : tag;
            var htmlUrl = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? "https://github.com/th3dstudio/EZFinder/releases/latest" : "https://github.com/th3dstudio/EZFinder/releases/latest";

            if (!IsNewerVersion(tag, CurrentVersion))
                return null;

            if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                return null;

            foreach (var a in assets.EnumerateArray())
            {
                var fname = a.TryGetProperty("name", out var fn) ? fn.GetString() ?? string.Empty : string.Empty;
                if (!fname.Equals(ExpectedAssetName, StringComparison.OrdinalIgnoreCase)) continue;

                var dlUrl = a.TryGetProperty("browser_download_url", out var dl) ? dl.GetString() ?? string.Empty : string.Empty;
                var sz = a.TryGetProperty("size", out var s) ? s.GetInt64() : 0;
                if (!string.IsNullOrWhiteSpace(dlUrl))
                    return new AppUpdateInfo(tag, name, dlUrl, htmlUrl, sz);
            }
        }
        catch
        {
            // Offline or rate-limited: fail silently without blocking startup
        }

        return null;
    }

    public static bool IsSupportedExecutablePath(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            return false;

        var fileName = Path.GetFileName(exePath);
        if (string.IsNullOrWhiteSpace(fileName) || !fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return false;

        if (fileName.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("testhost.exe", StringComparison.OrdinalIgnoreCase))
            return false;

        return true;
    }

    public static string BuildUpdateScript(string currentExe, string newExe, string oldExe, bool relaunch = true)
    {
        var relaunchLine = relaunch ? "start \"\" \"!EXE!\"\r\n" : string.Empty;
        return
            "@echo off\r\n" +
            "setlocal\r\n" +
            $"set \"EXE={currentExe}\"\r\n" +
            $"set \"NEW={newExe}\"\r\n" +
            $"set \"OLD={oldExe}\"\r\n" +
            "setlocal EnableDelayedExpansion\r\n" +
            "set /a TRIES=0\r\n" +
            ":waitloop\r\n" +
            "set /a TRIES+=1\r\n" +
            "ping -n 2 127.0.0.1 >nul\r\n" +
            "move /Y \"!EXE!\" \"!OLD!\" >nul 2>nul\r\n" +
            "if errorlevel 1 goto retry_move\r\n" +
            "goto replace_new\r\n" +
            ":retry_move\r\n" +
            "if !TRIES! LSS 25 goto waitloop\r\n" +
            "goto cleanup\r\n" +
            ":replace_new\r\n" +
            "move /Y \"!NEW!\" \"!EXE!\" >nul 2>nul\r\n" +
            "if errorlevel 1 goto rollback\r\n" +
            "del /F /Q \"!OLD!\" >nul 2>nul\r\n" +
            relaunchLine +
            "goto cleanup\r\n" +
            ":rollback\r\n" +
            "move /Y \"!OLD!\" \"!EXE!\" >nul 2>nul\r\n" +
            ":cleanup\r\n" +
            "(goto) 2>nul & del \"%~f0\"\r\n";
    }

    public async Task DownloadAndInstallUpdateAsync(
        AppUpdateInfo update,
        Action<double, string> onProgress,
        CancellationToken ct)
    {
        var currentExe = Environment.ProcessPath;
        if (!IsSupportedExecutablePath(currentExe))
        {
            throw new InvalidOperationException("Auto-update can only run from a standalone EZFinder Windows executable (.exe).");
        }

        var exeDir = Path.GetDirectoryName(currentExe!);
        if (string.IsNullOrWhiteSpace(exeDir) || !Directory.Exists(exeDir))
        {
            throw new InvalidOperationException("Auto-update could not determine the folder containing EZFinder.");
        }

        var writeProbe = Path.Combine(exeDir, $".ezfinder_write_{Guid.NewGuid():N}.tmp");
        try
        {
            using (File.Create(writeProbe, 1, FileOptions.DeleteOnClose)) { }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new InvalidOperationException(
                $"EZFinder cannot update itself in '{exeDir}' because the folder is read-only or requires administrator permission. Move EZFinder to a writable folder (such as Downloads or Desktop) and try again.",
                ex);
        }

        var newExe = currentExe + ".new";
        var oldExe = currentExe + ".old";

        try
        {
            onProgress(0, $"Downloading {update.TagName}...");
            using (var resp = await _http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? update.AssetSizeBytes;
                await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var dst = File.Create(newExe);

                var buffer = new byte[65536];
                long readTotal = 0;
                int read;
                while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    readTotal += read;
                    double pct = total > 0 ? (double)readTotal / total * 100.0 : 0;
                    onProgress(pct, $"Downloading {update.TagName}: {readTotal / 1_048_576.0:F1} / {Math.Max(total, readTotal) / 1_048_576.0:F1} MB");
                }
            }

            if (!ValidateWindowsPeFile(newExe, update.AssetSizeBytes, out var err))
            {
                try { File.Delete(newExe); } catch { }
                throw new InvalidDataException(err);
            }

            onProgress(100, "Installing update and restarting...");

            var scriptPath = Path.Combine(Path.GetTempPath(), $"ezfinder_update_{Environment.ProcessId}.cmd");
            var script = BuildUpdateScript(currentExe!, newExe, oldExe, relaunch: true);

            await File.WriteAllTextAsync(scriptPath, script, ct).ConfigureAwait(false);

            var psi = new ProcessStartInfo("cmd.exe", $"/c \"\"{scriptPath}\"\"")
            {
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                UseShellExecute = false
            };
            Process.Start(psi);
        }
        catch
        {
            try { if (File.Exists(newExe)) File.Delete(newExe); } catch { }
            throw;
        }
    }
}
