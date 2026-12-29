namespace EZFinder.Models;

public enum EzHomeTarget
{
    None,
    EZPlug,
    EZPlugPlus,
    EZBulb,
    EZPlugV2
}

public static class EzHomeTargetExtensions
{
    public static string GetAssetFileName(this EzHomeTarget target) => target switch
    {
        EzHomeTarget.EZPlug => "EZPlug.bin.gz",
        EzHomeTarget.EZPlugPlus => "EZPlugPlus.bin.gz",
        EzHomeTarget.EZBulb => "EZBulb.bin.gz",
        EzHomeTarget.EZPlugV2 => "EZPlugV2.bin",
        _ => string.Empty
    };

    public static string GetDisplayName(this EzHomeTarget target) => target switch
    {
        EzHomeTarget.EZPlug => "EZPlug V1 (EZPlug.bin.gz)",
        EzHomeTarget.EZPlugPlus => "EZPlug+ V1 (EZPlugPlus.bin.gz)",
        EzHomeTarget.EZBulb => "EZBulb V1 (EZBulb.bin.gz)",
        EzHomeTarget.EZPlugV2 => "EZPlug V2 (EZPlugV2.bin)",
        _ => "Skip / None"
    };

    public static string GetShortLabel(this EzHomeTarget target) => target switch
    {
        EzHomeTarget.EZPlug => "EZPlug V1",
        EzHomeTarget.EZPlugPlus => "EZPlug+ V1",
        EzHomeTarget.EZBulb => "EZBulb V1",
        EzHomeTarget.EZPlugV2 => "EZPlug V2",
        _ => "Skip"
    };

    public static bool IsEsp32C3(this EzHomeTarget target) => target == EzHomeTarget.EZPlugV2;

    public static bool IsEsp8266(this EzHomeTarget target) =>
        target is EzHomeTarget.EZPlug or EzHomeTarget.EZPlugPlus or EzHomeTarget.EZBulb;

    public static bool MatchesArchitecture(this EzHomeTarget target, string chipFamily)
    {
        if (target == EzHomeTarget.None) return true;
        var norm = (chipFamily ?? string.Empty).ToUpperInvariant();
        if (target.IsEsp32C3()) return norm.Contains("ESP32");
        if (target.IsEsp8266()) return norm.Contains("ESP8266") || norm.Contains("ESP8285");
        return false;
    }
}

public sealed record TargetOption(EzHomeTarget Target, string Label)
{
    public override string ToString() => Label;
}
