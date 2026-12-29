using System.Text.RegularExpressions;

namespace EZFinder.Models;

public enum FirmwareChannel
{
    GitHubStable,
    GitHubBeta,
    LocalFolder
}

public sealed class FirmwareAssetInfo
{
    public string FileName { get; init; } = string.Empty;
    public string DownloadUrl { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public string LocalPath { get; set; } = string.Empty;
}

public sealed class FirmwareReleaseInfo
{
    private static readonly Regex VersionRegex = new(
        @"(?:^|[^A-Za-z0-9])[vV]?(\d+\.\d+(?:\.\d+)?(?:-[A-Za-z0-9.]+)?)",
        RegexOptions.Compiled);

    public FirmwareChannel Channel { get; init; }
    public string TagName { get; init; } = string.Empty;
    public string ReleaseName { get; init; } = string.Empty;
    public bool IsPreRelease { get; init; }
    public string SourceDirectory { get; init; } = string.Empty;
    public Dictionary<string, FirmwareAssetInfo> Assets { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string ResolvedVersion => ExtractNormalizedVersion(ReleaseName, TagName);

    public static string ExtractNormalizedVersion(string? releaseName, string? tagName)
    {
        foreach (var candidate in new[] { tagName, releaseName })
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            var m = VersionRegex.Match(candidate);
            if (m.Success)
                return m.Groups[1].Value;
        }
        return string.Empty;
    }

    public string SummaryLabel => Channel switch
    {
        FirmwareChannel.LocalFolder => $"Local: {TagName}",
        FirmwareChannel.GitHubBeta => $"Beta: {ReleaseName}",
        _ => $"Stable: {TagName}"
    };
}
