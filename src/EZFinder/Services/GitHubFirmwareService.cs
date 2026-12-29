using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using EZFinder.Models;

namespace EZFinder.Services;

public sealed class GitHubFirmwareService
{
    public const string RepoOwner = "th3dstudio";
    public const string RepoName = "EZHome";
    public const string MinimalAssetName = "EZHome-minimal.bin.gz";

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> DownloadLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _sessionDownloaded = new(StringComparer.OrdinalIgnoreCase);
    private readonly HttpClient _http;

    public GitHubFirmwareService()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("TH3D-EZFinder/1.0");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public GitHubFirmwareService(HttpClient httpClient)
    {
        _http = httpClient;
    }

    public static string GetCacheDirectory(string tag)
    {
        var safeTag = string.Concat(tag.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_'));
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TH3D", "EZFinder", "FirmwareCache", safeTag);
    }

    public async Task<FirmwareReleaseInfo> ResolveReleaseAsync(
        FirmwareChannel channel,
        string? localFolder,
        CancellationToken ct)
    {
        if (channel == FirmwareChannel.LocalFolder)
            return LoadLocalFolder(localFolder ?? string.Empty);

        var url = channel == FirmwareChannel.GitHubBeta
            ? $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/tags/beta"
            : $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";

        using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tagName = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "unknown" : "unknown";
        var releaseName = root.TryGetProperty("name", out var n) ? n.GetString() ?? tagName : tagName;
        bool isPre = root.TryGetProperty("prerelease", out var p) && p.GetBoolean();

        var cacheDir = GetCacheDirectory(tagName);
        var info = new FirmwareReleaseInfo
        {
            Channel = channel,
            TagName = tagName,
            ReleaseName = releaseName,
            IsPreRelease = isPre,
            SourceDirectory = cacheDir
        };

        if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assetsEl.EnumerateArray())
            {
                var name = a.TryGetProperty("name", out var an) ? an.GetString() ?? string.Empty : string.Empty;
                var dl = a.TryGetProperty("browser_download_url", out var ad) ? ad.GetString() ?? string.Empty : string.Empty;
                var sz = a.TryGetProperty("size", out var asz) ? asz.GetInt64() : 0;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dl)) continue;

                info.Assets[name] = new FirmwareAssetInfo
                {
                    FileName = name,
                    DownloadUrl = dl,
                    SizeBytes = sz,
                    LocalPath = Path.Combine(cacheDir, name)
                };
            }
        }

        return info;
    }

    public static FirmwareReleaseInfo LoadLocalFolder(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            throw new DirectoryNotFoundException($"Local firmware folder not found: {folder}");

        var dirName = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var info = new FirmwareReleaseInfo
        {
            Channel = FirmwareChannel.LocalFolder,
            TagName = string.IsNullOrWhiteSpace(dirName) ? folder : dirName,
            ReleaseName = folder,
            IsPreRelease = false,
            SourceDirectory = folder
        };

        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var ext = Path.GetExtension(file);
            var fname = Path.GetFileName(file);
            if (!ext.Equals(".bin", StringComparison.OrdinalIgnoreCase) &&
                !fname.EndsWith(".bin.gz", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var fi = new FileInfo(file);
            info.Assets[fname] = new FirmwareAssetInfo
            {
                FileName = fname,
                DownloadUrl = string.Empty,
                SizeBytes = fi.Length,
                LocalPath = fi.FullName
            };
        }

        return info;
    }

    public async Task PreDownloadAssetsAsync(
        FirmwareReleaseInfo release,
        IEnumerable<string> fileNames,
        Action<string>? onStatus,
        CancellationToken ct)
    {
        foreach (var fileName in fileNames.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            await EnsureAssetDownloadedAsync(release, fileName, onStatus, ct).ConfigureAwait(false);
        }
    }

    public async Task<string> EnsureAssetDownloadedAsync(
        FirmwareReleaseInfo release,
        string fileName,
        Action<string>? onStatus,
        CancellationToken ct)
    {
        if (!release.Assets.TryGetValue(fileName, out var asset))
            throw new FileNotFoundException($"Firmware asset '{fileName}' was not found in {release.SummaryLabel}.");

        if (release.Channel == FirmwareChannel.LocalFolder)
        {
            if (!File.Exists(asset.LocalPath))
                throw new FileNotFoundException($"Local firmware file not found: {asset.LocalPath}");
            return asset.LocalPath;
        }

        Directory.CreateDirectory(release.SourceDirectory);
        var dest = asset.LocalPath;
        var fileLock = DownloadLocks.GetOrAdd(dest, _ => new SemaphoreSlim(1, 1));

        await fileLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            bool sizeMatches = File.Exists(dest) && (asset.SizeBytes <= 0 || new FileInfo(dest).Length == asset.SizeBytes);
            if (sizeMatches && (!release.IsPreRelease || _sessionDownloaded.ContainsKey(dest)))
            {
                onStatus?.Invoke($"Using cached {fileName}");
                return dest;
            }

            onStatus?.Invoke($"Downloading {fileName} ({asset.SizeBytes / 1024.0:F0} KB)...");
            // Unique temp filename prevents collisions even with AV scanners or overlapping runs
            var tempPath = $"{dest}.{Guid.NewGuid():N}.tmp";
            try
            {
                using (var resp = await _http.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    resp.EnsureSuccessStatusCode();
                    await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    await using var dst = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true);
                    await src.CopyToAsync(dst, ct).ConfigureAwait(false);
                }

                if (asset.SizeBytes > 0 && new FileInfo(tempPath).Length != asset.SizeBytes)
                {
                    throw new IOException($"Downloaded size mismatch for {fileName}. Please retry.");
                }

                File.Move(tempPath, dest, overwrite: true);
                _sessionDownloaded[dest] = 1;
                onStatus?.Invoke($"Downloaded {fileName}");
                return dest;
            }
            catch
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                throw;
            }
        }
        finally
        {
            fileLock.Release();
        }
    }
}
