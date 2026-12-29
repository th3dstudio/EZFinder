using EZFinder.Models;
using EZFinder.Services;
using Xunit;

namespace EZFinder.Tests;

public sealed class SubnetHelperTests
{
    [Fact]
    public void ParseCidr24_ExcludesNetworkAndBroadcast()
    {
        bool ok = SubnetHelper.TryParseTargetHosts("192.168.10.0/24", out var hosts, out var err);
        Assert.True(ok, err);
        Assert.Equal(254, hosts.Count);
        Assert.Equal("192.168.10.1", hosts[0]);
        Assert.Equal("192.168.10.254", hosts[^1]);
    }

    [Fact]
    public void ParseRange_HandlesReversedBounds()
    {
        bool ok = SubnetHelper.TryParseTargetHosts("10.0.0.20-10.0.0.10", out var hosts, out var err);
        Assert.True(ok, err);
        Assert.Equal(11, hosts.Count);
        Assert.Equal("10.0.0.10", hosts[0]);
        Assert.Equal("10.0.0.20", hosts[^1]);
    }

    [Fact]
    public void ParseSingleIp_ReturnsOneHost()
    {
        bool ok = SubnetHelper.TryParseTargetHosts("192.168.1.42", out var hosts, out var err);
        Assert.True(ok, err);
        Assert.Single(hosts);
        Assert.Equal("192.168.1.42", hosts[0]);
    }

    [Fact]
    public void ParseOversizedSubnet_RejectedBySafetyCap()
    {
        bool ok = SubnetHelper.TryParseTargetHosts("10.0.0.0/16", out _, out var err);
        Assert.False(ok);
        Assert.Contains("safety cap", err, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SubnetInterfaceInfo_ToString_ReturnsPlainEnglishLabel()
    {
        var info = new SubnetInterfaceInfo("Ethernet - 192.168.1.0/24", "192.168.1.0/24", "192.168.1.50");
        Assert.Equal("Ethernet - 192.168.1.0/24", info.ToString());
        Assert.DoesNotContain("{", info.ToString());
        Assert.DoesNotContain("SubnetInterfaceInfo", info.ToString());
    }
}
