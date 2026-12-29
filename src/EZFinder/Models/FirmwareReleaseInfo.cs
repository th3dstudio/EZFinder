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
    public FirmwareChannel Channel { get; init; }
    public string TagName { get; init; } = string.Empty;
    public string ReleaseName { get; init; } = string.Empty;
    public bool IsPreRelease { get; init; }
    public string SourceDirectory { get; init; } = string.Empty;
    public Dictionary<string, FirmwareAssetInfo> Assets { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string SummaryLabel => Channel switch
    {
        FirmwareChannel.LocalFolder => $"Local: {TagName}",
        FirmwareChannel.GitHubBeta => $"Beta: {ReleaseName}",
        _ => $"Stable: {TagName}"
    };
}
