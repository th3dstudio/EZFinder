using System.Net;
using System.Net.Http;
using System.Text;
using EZFinder.Models;
using EZFinder.Services;
using Xunit;

namespace EZFinder.Tests;

public sealed class PowerOnStateTests
{
    private sealed class MockHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public List<Uri> RequestedUris { get; } = new();

        public MockHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri != null)
                RequestedUris.Add(request.RequestUri);
            return Task.FromResult(_responder(request));
        }
    }

    private static DiscoveredDevice MakePlug(int? initialPowerOnState = 1) => new()
    {
        IpAddress = "192.168.1.77",
        Category = DeviceCategory.EzHome,
        DetectedModel = "EZPlug V2",
        DisplayName = "Printer Plug",
        ChipFamily = "ESP32-C3",
        AutoDetectedTarget = EzHomeTarget.EZPlugV2,
        SelectedTarget = EzHomeTarget.EZPlugV2,
        PowerOnState = initialPowerOnState
    };

    [Theory]
    [InlineData(0, "OFF (0)", "Power-On: OFF (0)", "Off")]
    [InlineData(1, "ON (1)", "Power-On: ON (1)", "On")]
    [InlineData(2, "Toggle (2)", "Power-On: Toggle (2)", "Other")]
    [InlineData(3, "Last (3)", "Power-On: Last Saved (3)", "Last")]
    [InlineData(4, "Always ON", "Power-On: Always ON (4)", "On")]
    [InlineData(5, "Pulse ON", "Power-On: Pulse ON (5)", "Other")]
    [InlineData(null, "", "", "Other")]
    public void FormatHelpers_ReturnExpectedLabels(int? raw, string badge, string display, string category)
    {
        Assert.Equal(badge, PowerOnStateHelper.FormatBadgeText(raw));
        Assert.Equal(display, PowerOnStateHelper.FormatShortLabel(raw));
        Assert.Equal(category, PowerOnStateHelper.FormatCategory(raw));
    }

    [Theory]
    [InlineData("""{"PowerOnState":0}""", true, 0)]
    [InlineData("""{"poweronstate":3}""", true, 3)]
    [InlineData("""{"PowerOnState":"1"}""", true, 1)]
    [InlineData("""{"Backlog":"Queued"}""", false, -1)]
    [InlineData("not json", false, -1)]
    [InlineData("", false, -1)]
    public void TryParsePowerOnStateResponse_HandlesValidAndInvalidPayloads(string json, bool expectedOk, int expectedValue)
    {
        bool ok = PowerOnStateHelper.TryParsePowerOnStateResponse(json, out int actual);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedValue, actual);
    }

    [Fact]
    public async Task SetPowerOnStateAsync_Off_SendsCommandAndUpdatesDevice()
    {
        var handler = new MockHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"PowerOnState":0}""", Encoding.UTF8, "application/json")
        });
        var flasher = new TasmotaFlasherService(new GitHubFirmwareService(), new HttpClient(handler));
        var dev = MakePlug(initialPowerOnState: 1);

        var result = await flasher.SetPowerOnStateAsync(dev, PowerOnStateMode.Off, string.Empty, _ => { }, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(0, result.ActualState);
        Assert.Equal(0, dev.PowerOnState);
        Assert.Single(handler.RequestedUris);
        Assert.Contains("cmnd=PowerOnState%200", handler.RequestedUris[0].Query);
    }

    [Fact]
    public async Task SetPowerOnStateAsync_LastSaved_SendsSaveStateThenPowerOnState3()
    {
        var handler = new MockHttpHandler(req =>
        {
            var body = req.RequestUri!.Query.Contains("SaveState", StringComparison.OrdinalIgnoreCase)
                ? """{"SaveState":"ON"}"""
                : """{"PowerOnState":3}""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
        });
        var flasher = new TasmotaFlasherService(new GitHubFirmwareService(), new HttpClient(handler));
        var dev = MakePlug(initialPowerOnState: 1);

        var result = await flasher.SetPowerOnStateAsync(dev, PowerOnStateMode.LastSaved, string.Empty, _ => { }, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(3, result.ActualState);
        Assert.Equal(3, dev.PowerOnState);
        Assert.Equal(2, handler.RequestedUris.Count);
        Assert.Contains("cmnd=SaveState%201", handler.RequestedUris[0].Query);
        Assert.Contains("cmnd=PowerOnState%203", handler.RequestedUris[1].Query);
    }

    [Fact]
    public async Task SetPowerOnStateAsync_HttpFailureOrMismatch_PreservesOriginalState()
    {
        var failHandler = new MockHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var failFlasher = new TasmotaFlasherService(new GitHubFirmwareService(), new HttpClient(failHandler));
        var dev1 = MakePlug(initialPowerOnState: 1);

        var failRes = await failFlasher.SetPowerOnStateAsync(dev1, PowerOnStateMode.Off, string.Empty, _ => { }, CancellationToken.None);
        Assert.False(failRes.Success);
        Assert.Equal(1, dev1.PowerOnState);

        var mismatchHandler = new MockHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"PowerOnState":1}""", Encoding.UTF8, "application/json")
        });
        var mismatchFlasher = new TasmotaFlasherService(new GitHubFirmwareService(), new HttpClient(mismatchHandler));
        var dev2 = MakePlug(initialPowerOnState: 1);

        var mismatchRes = await mismatchFlasher.SetPowerOnStateAsync(dev2, PowerOnStateMode.Off, string.Empty, _ => { }, CancellationToken.None);
        Assert.False(mismatchRes.Success);
        Assert.Equal(1, dev2.PowerOnState);
    }
}
