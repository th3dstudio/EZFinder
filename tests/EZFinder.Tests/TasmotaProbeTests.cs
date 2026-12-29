using EZFinder.Models;
using EZFinder.Services;
using Xunit;

namespace EZFinder.Tests;

public sealed class TasmotaProbeTests
{
    [Fact]
    public void ParsesV30_EzPlugPlus()
    {
        var status = """
            {"Status":{"Module":1,"FriendlyName":["Garage Plug"],"Topic":"EZPlug_123456","PowerOnState":1},
             "StatusNET":{"Hostname":"EZPlug-1234","Mac":"AA:BB:CC:DD:EE:FF"},
             "StatusFWR":{"Version":"11.1.0(EZHome)","Hardware":"ESP8266EX"},
             "StatusMEM":{"ProgramSize":560,"Free":440},
             "StatusSTS":{"Wifi":{"RSSI":82,"Signal":-59}}}
            """;
        var module = """{"Module":{"1":"EZPlug+ V1"}}""";

        var dev = TasmotaEzHomeProbe.ParseTasmotaPayloads("192.168.1.50", status, module);
        Assert.NotNull(dev);
        Assert.Equal(DeviceCategory.EzHome, dev.Category);
        Assert.Equal("EZPlug+ V1", dev.DetectedModel);
        Assert.Equal(EzHomeTarget.EZPlugPlus, dev.AutoDetectedTarget);
        Assert.True(dev.IsSelected);
        Assert.Equal("ESP8266", dev.ChipFamily);
        Assert.Equal(560, dev.ProgramSizeKb);
        Assert.Equal(1, dev.PowerOnState);
        Assert.Equal("ON (1)", dev.PowerOnStateBadge);
        Assert.Equal("Power-On: ON (1)", dev.PowerOnStateDisplay);
        Assert.DoesNotContain(dev.AvailableTargets, t => t.Target == EzHomeTarget.EZPlugV2);
    }

    [Fact]
    public void ParsesV30_EzBulb()
    {
        var status = """
            {"Status":{"Module":2,"FriendlyName":["Desk Bulb"],"Topic":"EZBulb_AABBCC","PowerOnState":3},
             "StatusFWR":{"Version":"11.1.0(tasmota)","Hardware":"ESP8285"}}
            """;
        var module = """{"Module":{"2":"EZBulb V1"}}""";

        var dev = TasmotaEzHomeProbe.ParseTasmotaPayloads("192.168.1.51", status, module);
        Assert.NotNull(dev);
        Assert.Equal(DeviceCategory.EzHome, dev.Category);
        Assert.Equal(EzHomeTarget.EZBulb, dev.AutoDetectedTarget);
        Assert.Equal("ESP8285", dev.ChipFamily);
        Assert.Equal(3, dev.PowerOnState);
        Assert.Equal("Last (3)", dev.PowerOnStateBadge);
        Assert.Equal("Power-On: Last Saved (3)", dev.PowerOnStateDisplay);
    }

    [Fact]
    public void ParsesV41_EzPlugV2_Esp32C3_LocksToV2Only()
    {
        var status = """
            {"Status":{"Module":0,"FriendlyName":["Printer Plug V2"],"Topic":"EZPlugV2_112233","PowerOnState":0},
             "StatusFWR":{"Version":"13.2.0(tasmota32c3)","Hardware":"ESP32-C3 rev v0.4"}}
            """;
        var module = """{"Module":{"0":"EZPLUG_V2"}}""";

        var dev = TasmotaEzHomeProbe.ParseTasmotaPayloads("192.168.1.52", status, module);
        Assert.NotNull(dev);
        Assert.Equal(DeviceCategory.EzHome, dev.Category);
        Assert.Equal("EZPlug V2", dev.DetectedModel);
        Assert.Equal(EzHomeTarget.EZPlugV2, dev.AutoDetectedTarget);
        Assert.Equal("ESP32-C3", dev.ChipFamily);
        Assert.Equal(0, dev.PowerOnState);
        Assert.Equal("OFF (0)", dev.PowerOnStateBadge);
        Assert.Equal("Power-On: OFF (0)", dev.PowerOnStateDisplay);
        Assert.Contains(dev.AvailableTargets, t => t.Target == EzHomeTarget.EZPlugV2);
        Assert.DoesNotContain(dev.AvailableTargets, t => t.Target == EzHomeTarget.EZPlugPlus);
    }

    [Fact]
    public void ParsesMinimal_EzPlugPlus_FromTopic()
    {
        var status = """
            {"Status":{"Module":1,"FriendlyName":["Bench"],"Topic":"EZPlugPlus_445566"},
             "StatusFWR":{"Version":"16.1.0(minimal)","Hardware":"ESP8266EX"}}
            """;
        var dev = TasmotaEzHomeProbe.ParseTasmotaPayloads("192.168.1.53", status, null);
        Assert.NotNull(dev);
        Assert.True(dev.IsMinimal);
        Assert.Equal(EzHomeTarget.EZPlugPlus, dev.AutoDetectedTarget);
    }

    [Fact]
    public void ParsesOtherTasmota_UncheckedByDefault()
    {
        var status = """
            {"Status":{"Module":1,"FriendlyName":["Hall Light"],"Topic":"tasmota_998877"},
             "StatusFWR":{"Version":"14.0.0(tasmota)","Hardware":"ESP8266EX"}}
            """;
        var module = """{"Module":{"1":"Sonoff Basic"}}""";

        var dev = TasmotaEzHomeProbe.ParseTasmotaPayloads("192.168.1.54", status, module);
        Assert.NotNull(dev);
        Assert.Equal(DeviceCategory.OtherTasmota, dev.Category);
        Assert.Equal(EzHomeTarget.None, dev.AutoDetectedTarget);
        Assert.False(dev.IsSelected);
    }

    [Fact]
    public void UpToDateDevice_UncheckedByDefault_OutdatedDevice_CheckedByDefault()
    {
        var status = """
            {"Status":{"Module":1,"FriendlyName":["Lab Plug"],"Topic":"EZPlug_111111"},
             "StatusFWR":{"Version":"16.1.0(EZHome)","Hardware":"ESP8266EX"}}
            """;
        var module = """{"Module":{"1":"EZPlug+ V1"}}""";

        var upToDateHtml = "<a href='https://github.com/th3dstudio/EZHome'>EZHome 5.0.0 by TH3D Studio LLC | Tasmota 16.1.0 Based</a>";
        var betaHtml = "<a href='https://github.com/th3dstudio/EZHome'>EZHome 5.0.0-beta3 by TH3D Studio LLC | Tasmota 16.1.0 Based</a>";

        Assert.Equal("5.0.0", TasmotaEzHomeProbe.ExtractEzHomeVersionFromHtml(upToDateHtml));
        Assert.Equal("5.0.0-beta3", TasmotaEzHomeProbe.ExtractEzHomeVersionFromHtml(betaHtml));
        Assert.Equal("5.0.0", FirmwareReleaseInfo.ExtractNormalizedVersion("TH3D EZHome V5.0.0", "V5.0.0"));
        Assert.Equal("5.0.0-beta3", FirmwareReleaseInfo.ExtractNormalizedVersion("EZHome 5.0.0-beta3 (BETA - TESTING ONLY)", "beta"));

        var devCurrent = TasmotaEzHomeProbe.ParseTasmotaPayloads("192.168.1.60", status, module, upToDateHtml);
        Assert.NotNull(devCurrent);
        devCurrent.ApplyTargetReleaseVersion("5.0.0");
        Assert.True(devCurrent.IsUpToDate);
        Assert.False(devCurrent.IsSelected);
        Assert.Contains("Up to date", devCurrent.StatusText);

        var devBeta = TasmotaEzHomeProbe.ParseTasmotaPayloads("192.168.1.61", status, module, betaHtml);
        Assert.NotNull(devBeta);
        devBeta.ApplyTargetReleaseVersion("5.0.0");
        Assert.False(devBeta.IsUpToDate);
        Assert.True(devBeta.IsSelected);

        var devLegacy = TasmotaEzHomeProbe.ParseTasmotaPayloads("192.168.1.62", status, module, null);
        Assert.NotNull(devLegacy);
        devLegacy.ApplyTargetReleaseVersion("5.0.0");
        Assert.False(devLegacy.IsUpToDate);
        Assert.True(devLegacy.IsSelected);
    }
}
