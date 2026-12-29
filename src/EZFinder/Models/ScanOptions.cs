namespace EZFinder.Models;

public sealed class ScanOptions
{
    public string SubnetInput { get; set; } = string.Empty;
    public string WebPassword { get; set; } = string.Empty;
    public int MaxConcurrency { get; set; } = 64;
    public int TcpTimeoutMs { get; set; } = 350;
    public int HttpTimeoutMs { get; set; } = 2200;
}

public sealed record SubnetInterfaceInfo(string Label, string Cidr, string LocalIp)
{
    public override string ToString() => Label;
}

public sealed class FlashOptions
{
    public bool ApplyWifiTuning { get; set; } = true;
    public PowerOnStateMode PostFlashPowerOnState { get; set; } = PowerOnStateMode.KeepCurrent;
    public int MaxConcurrency { get; set; } = 4;
    public string WebPassword { get; set; } = string.Empty;
    public string BackupDirectory { get; set; } = string.Empty;
}
