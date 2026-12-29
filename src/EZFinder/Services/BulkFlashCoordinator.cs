using EZFinder.Models;

namespace EZFinder.Services;

public sealed record BulkFlashResult(int Total, int Succeeded, int Failed, int Skipped, bool WasCancelled);

public static class BulkFlashCoordinator
{
    public static async Task<BulkFlashResult> RunBatchAsync(
        IReadOnlyList<DiscoveredDevice> devices,
        int maxConcurrency,
        Func<DiscoveredDevice, Task<bool>> flashOneAsync,
        Action<int, int, int, int> onProgress,
        CancellationToken queueCancelToken)
    {
        int total = devices.Count;
        int completed = 0;
        int succeeded = 0;
        int failed = 0;
        int skipped = 0;

        foreach (var d in devices)
        {
            d.StatusText = "Queued";
            d.ProgressPercent = 0;
            d.FlashSucceeded = false;
            d.FlashFailed = false;
        }

        using var gate = new SemaphoreSlim(Math.Clamp(maxConcurrency, 1, 4));

        var tasks = devices.Select(async device =>
        {
            bool acquired = false;
            try
            {
                await gate.WaitAsync(queueCancelToken).ConfigureAwait(false);
                acquired = true;
            }
            catch (OperationCanceledException)
            {
                device.StatusText = "Cancelled (not started)";
                device.ProgressPercent = 0;
                device.FlashSucceeded = false;
                device.FlashFailed = false;
                // Keep device.IsSelected = true for easy retry

                int s = Interlocked.Increment(ref skipped);
                int done = Interlocked.Increment(ref completed);
                onProgress(done, total, Volatile.Read(ref succeeded), s);
                return;
            }

            if (queueCancelToken.IsCancellationRequested)
            {
                gate.Release();
                device.StatusText = "Cancelled (not started)";
                device.ProgressPercent = 0;
                device.FlashSucceeded = false;
                device.FlashFailed = false;

                int s = Interlocked.Increment(ref skipped);
                int done = Interlocked.Increment(ref completed);
                onProgress(done, total, Volatile.Read(ref succeeded), s);
                return;
            }

            try
            {
                // Active flashes ALWAYS run to completion without cancellation
                bool ok = await flashOneAsync(device).ConfigureAwait(false);
                if (ok)
                    Interlocked.Increment(ref succeeded);
                else
                    Interlocked.Increment(ref failed);
            }
            catch
            {
                Interlocked.Increment(ref failed);
                device.FlashFailed = true;
            }
            finally
            {
                if (acquired)
                    gate.Release();

                int done = Interlocked.Increment(ref completed);
                onProgress(done, total, Volatile.Read(ref succeeded), Volatile.Read(ref skipped));
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);

        return new BulkFlashResult(
            Total: total,
            Succeeded: succeeded,
            Failed: failed,
            Skipped: skipped,
            WasCancelled: queueCancelToken.IsCancellationRequested);
    }
}
