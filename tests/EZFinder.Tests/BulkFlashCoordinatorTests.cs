using EZFinder.Models;
using EZFinder.Services;
using Xunit;

namespace EZFinder.Tests;

public sealed class BulkFlashCoordinatorTests
{
    [Fact]
    public async Task CancelRemaining_FinishesActiveDevice_SkipsQueuedAndKeepsSelected()
    {
        var devices = new List<DiscoveredDevice>
        {
            new() { IpAddress = "192.168.1.10", IsSelected = true },
            new() { IpAddress = "192.168.1.11", IsSelected = true },
            new() { IpAddress = "192.168.1.12", IsSelected = true }
        };

        using var cts = new CancellationTokenSource();
        var started = new List<string>();
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowFirstToFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runTask = BulkFlashCoordinator.RunBatchAsync(
            devices,
            maxConcurrency: 1,
            async device =>
            {
                lock (started) started.Add(device.IpAddress);
                if (device.IpAddress == "192.168.1.10")
                {
                    firstStarted.SetResult();
                    await allowFirstToFinish.Task;
                }
                device.FlashSucceeded = true;
                return true;
            },
            (_, _, _, _) => { },
            cts.Token);

        await firstStarted.Task;
        cts.Cancel();
        await Task.Delay(50);
        allowFirstToFinish.SetResult();

        var result = await runTask;

        Assert.True(result.WasCancelled);
        Assert.Equal(3, result.Total);
        Assert.Equal(1, result.Succeeded);
        Assert.Equal(0, result.Failed);
        Assert.Equal(2, result.Skipped);
        Assert.Single(started);
        Assert.Equal("192.168.1.10", started[0]);
        Assert.True(devices[0].FlashSucceeded);
        Assert.Equal("Cancelled (not started)", devices[1].StatusText);
        Assert.Equal("Cancelled (not started)", devices[2].StatusText);
        Assert.True(devices[1].IsSelected);
        Assert.True(devices[2].IsSelected);
    }

    [Fact]
    public async Task NormalBatch_CompletesAllDevices()
    {
        var devices = new List<DiscoveredDevice>
        {
            new() { IpAddress = "192.168.1.20", IsSelected = true },
            new() { IpAddress = "192.168.1.21", IsSelected = true },
            new() { IpAddress = "192.168.1.22", IsSelected = true }
        };

        var result = await BulkFlashCoordinator.RunBatchAsync(
            devices,
            maxConcurrency: 2,
            async device =>
            {
                await Task.Delay(20);
                device.FlashSucceeded = true;
                return true;
            },
            (_, _, _, _) => { },
            CancellationToken.None);

        Assert.False(result.WasCancelled);
        Assert.Equal(3, result.Total);
        Assert.Equal(3, result.Succeeded);
        Assert.Equal(0, result.Failed);
        Assert.Equal(0, result.Skipped);
    }

    [Fact]
    public async Task ParallelBatch_SupportsUpTo8ConcurrentDevices()
    {
        var devices = Enumerable.Range(1, 8)
            .Select(i => new DiscoveredDevice { IpAddress = $"192.168.1.{100 + i}", IsSelected = true })
            .ToList();

        int inFlight = 0;
        int maxInFlight = 0;
        var allEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var result = await BulkFlashCoordinator.RunBatchAsync(
            devices,
            maxConcurrency: 8,
            async device =>
            {
                int cur = Interlocked.Increment(ref inFlight);
                int prev;
                do
                {
                    prev = Volatile.Read(ref maxInFlight);
                } while (cur > prev && Interlocked.CompareExchange(ref maxInFlight, cur, prev) != prev);

                if (cur == 8) allEntered.TrySetResult();
                await Task.WhenAny(allEntered.Task, Task.Delay(500));
                Interlocked.Decrement(ref inFlight);
                device.FlashSucceeded = true;
                return true;
            },
            (_, _, _, _) => { },
            CancellationToken.None);

        Assert.Equal(8, result.Succeeded);
        Assert.True(maxInFlight >= 4);
    }
}
