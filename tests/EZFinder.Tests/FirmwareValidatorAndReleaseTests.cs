using System.IO;
using EZFinder.Models;
using EZFinder.Services;
using Xunit;

namespace EZFinder.Tests;

public sealed class FirmwareValidatorAndReleaseTests
{
    private const string EzHomeBinariesDir = @"i:\ServerAG\EZHomeTasmota\Binaries";

    [Fact]
    public void ValidatesRealEzHomeBinaries_AndBlocksCrossArchAndFactory()
    {
        if (!Directory.Exists(EzHomeBinariesDir))
            return;

        Assert.True(FirmwareValidator.ValidateForDevice(Path.Combine(EzHomeBinariesDir, "EZPlug.bin.gz"), EzHomeTarget.EZPlug, "ESP8266").IsValid);
        Assert.True(FirmwareValidator.ValidateForDevice(Path.Combine(EzHomeBinariesDir, "EZPlugPlus.bin.gz"), EzHomeTarget.EZPlugPlus, "ESP8266").IsValid);
        Assert.True(FirmwareValidator.ValidateForDevice(Path.Combine(EzHomeBinariesDir, "EZBulb.bin.gz"), EzHomeTarget.EZBulb, "ESP8285").IsValid);
        Assert.True(FirmwareValidator.ValidateEsp8266GzipBinary(Path.Combine(EzHomeBinariesDir, "EZHome-minimal.bin.gz")).IsValid);
        Assert.True(FirmwareValidator.ValidateForDevice(Path.Combine(EzHomeBinariesDir, "EZPlugV2.bin"), EzHomeTarget.EZPlugV2, "ESP32-C3").IsValid);

        // Cross-architecture blocks
        Assert.False(FirmwareValidator.ValidateForDevice(Path.Combine(EzHomeBinariesDir, "EZPlugV2.bin"), EzHomeTarget.EZPlugV2, "ESP8266").IsValid);
        Assert.False(FirmwareValidator.ValidateForDevice(Path.Combine(EzHomeBinariesDir, "EZPlugPlus.bin.gz"), EzHomeTarget.EZPlugPlus, "ESP32-C3").IsValid);

        // Factory binary rejected for OTA
        var factoryCheck = FirmwareValidator.ValidateForDevice(Path.Combine(EzHomeBinariesDir, "EZPlugV2.factory.bin"), EzHomeTarget.EZPlugV2, "ESP32-C3");
        Assert.False(factoryCheck.IsValid);
        Assert.Contains("factory", factoryCheck.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task LiveGitHubReleases_ResolveStableAndBeta()
    {
        var svc = new GitHubFirmwareService();
        var stable = await svc.ResolveReleaseAsync(FirmwareChannel.GitHubStable, null, CancellationToken.None);
        Assert.False(string.IsNullOrWhiteSpace(stable.TagName));
        Assert.False(stable.IsPreRelease);
        Assert.True(stable.Assets.ContainsKey("EZPlug.bin.gz"));
        Assert.True(stable.Assets.ContainsKey("EZPlugPlus.bin.gz"));
        Assert.True(stable.Assets.ContainsKey("EZBulb.bin.gz"));
        Assert.True(stable.Assets.ContainsKey("EZHome-minimal.bin.gz"));
        Assert.True(stable.Assets.ContainsKey("EZPlugV2.bin"));

        var beta = await svc.ResolveReleaseAsync(FirmwareChannel.GitHubBeta, null, CancellationToken.None);
        Assert.Equal("beta", beta.TagName);
        Assert.True(beta.IsPreRelease);
        Assert.True(beta.Assets.ContainsKey("EZPlug.bin.gz"));
        Assert.True(beta.Assets.ContainsKey("EZPlugPlus.bin.gz"));
        Assert.True(beta.Assets.ContainsKey("EZBulb.bin.gz"));
        Assert.True(beta.Assets.ContainsKey("EZHome-minimal.bin.gz"));
        Assert.True(beta.Assets.ContainsKey("EZPlugV2.bin"));
    }

    [Fact]
    public async Task EnsureAssetDownloadedAsync_Handles8ConcurrentDownloadsWithoutFileLock()
    {
        var svc = new GitHubFirmwareService();
        var release = await svc.ResolveReleaseAsync(FirmwareChannel.GitHubStable, null, CancellationToken.None);

        var tempDir = Path.Combine(Path.GetTempPath(), "ezfinder_conc_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var srcAsset = release.Assets["EZPlugPlus.bin.gz"];
            var isolatedRelease = new FirmwareReleaseInfo
            {
                Channel = release.Channel,
                TagName = release.TagName,
                ReleaseName = release.ReleaseName,
                IsPreRelease = true, // Force download path even if previously cached
                SourceDirectory = tempDir
            };
            isolatedRelease.Assets["EZPlugPlus.bin.gz"] = new FirmwareAssetInfo
            {
                FileName = "EZPlugPlus.bin.gz",
                DownloadUrl = srcAsset.DownloadUrl,
                SizeBytes = srcAsset.SizeBytes,
                LocalPath = Path.Combine(tempDir, "EZPlugPlus.bin.gz")
            };

            var tasks = Enumerable.Range(0, 8)
                .Select(_ => svc.EnsureAssetDownloadedAsync(isolatedRelease, "EZPlugPlus.bin.gz", null, CancellationToken.None))
                .ToArray();

            var paths = await Task.WhenAll(tasks);
            Assert.All(paths, p => Assert.True(File.Exists(p)));
            Assert.All(paths, p => Assert.Equal(srcAsset.SizeBytes, new FileInfo(p).Length));
            Assert.Empty(Directory.GetFiles(tempDir, "*.tmp"));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }
}
