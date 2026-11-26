using FTP_Tool.Services;

namespace FTP_Tool.Tests;

public class MonitoringServiceTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Runs_first_check_immediately_before_any_timer_tick()
    {
        using var cts = new CancellationTokenSource();
        var first = new TaskCompletionSource();
        var loop = MonitoringService.StartMonitoringLoopAsync(3600, _ =>
        {
            first.TrySetResult();
            return Task.FromResult(true);
        }, token: cts.Token);

        await first.Task.WaitAsync(Patience);
        cts.Cancel();
        await loop.WaitAsync(Patience); // must complete without throwing
    }

    [Fact]
    public async Task Keeps_checking_periodically()
    {
        using var cts = new CancellationTokenSource();
        var count = 0;
        var three = new TaskCompletionSource();
        var loop = MonitoringService.StartMonitoringLoopAsync(1, _ =>
        {
            if (Interlocked.Increment(ref count) >= 3) three.TrySetResult();
            return Task.FromResult(true);
        }, token: cts.Token);

        await three.Task.WaitAsync(Patience);
        cts.Cancel();
        await loop.WaitAsync(Patience);
        Assert.True(count >= 3);
    }

    [Fact]
    public async Task Exception_in_a_check_is_logged_and_does_not_stop_the_loop()
    {
        using var cts = new CancellationTokenSource();
        var calls = 0;
        var second = new TaskCompletionSource();
        var logs = new List<(string Msg, LogLevel Level)>();

        var loop = MonitoringService.StartMonitoringLoopAsync(1, _ =>
        {
            var n = Interlocked.Increment(ref calls);
            if (n == 1) throw new InvalidOperationException("boom");
            second.TrySetResult();
            return Task.FromResult(true);
        }, (m, l) => { lock (logs) logs.Add((m, l)); }, cts.Token);

        await second.Task.WaitAsync(Patience);
        cts.Cancel();
        await loop.WaitAsync(Patience);

        lock (logs)
            Assert.Contains(logs, x => x.Level == LogLevel.Error && x.Msg.Contains("boom"));
    }

    [Fact]
    public async Task Cancellation_ends_loop_gracefully_and_logs_it()
    {
        using var cts = new CancellationTokenSource();
        var started = new TaskCompletionSource();
        var logs = new List<string>();

        var loop = MonitoringService.StartMonitoringLoopAsync(3600, _ =>
        {
            started.TrySetResult();
            return Task.FromResult(true);
        }, (m, _) => { lock (logs) logs.Add(m); }, cts.Token);

        await started.Task.WaitAsync(Patience);
        cts.Cancel();
        await loop.WaitAsync(Patience);

        Assert.True(loop.IsCompletedSuccessfully);
        lock (logs) Assert.Contains("Monitoring loop cancelled.", logs);
    }

    [Fact]
    public async Task Already_cancelled_token_runs_no_check()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var calls = 0;

        await MonitoringService.StartMonitoringLoopAsync(1, _ =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(true);
        }, token: cts.Token).WaitAsync(Patience);

        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Cancelling_during_a_running_check_logs_cancelled_check()
    {
        using var cts = new CancellationTokenSource();
        var inCheck = new TaskCompletionSource();
        var logs = new List<(string Msg, LogLevel Level)>();

        var loop = MonitoringService.StartMonitoringLoopAsync(3600, async t =>
        {
            inCheck.TrySetResult();
            await Task.Delay(Timeout.Infinite, t);
            return true;
        }, (m, l) => { lock (logs) logs.Add((m, l)); }, cts.Token);

        await inCheck.Task.WaitAsync(Patience);
        cts.Cancel();
        await loop.WaitAsync(Patience);

        lock (logs)
            Assert.Contains(logs, x => x.Level == LogLevel.Warning && x.Msg == "Scheduled check cancelled.");
    }

    [Fact]
    public async Task Logger_is_optional()
    {
        using var cts = new CancellationTokenSource();
        var first = new TaskCompletionSource();
        var loop = MonitoringService.StartMonitoringLoopAsync(1, _ =>
        {
            first.TrySetResult();
            throw new InvalidOperationException("x"); // would log, but logger is null
        }, null, cts.Token);

        await first.Task.WaitAsync(Patience);
        cts.Cancel();
        await loop.WaitAsync(Patience);
    }

    [Fact]
    public async Task Checks_never_overlap()
    {
        using var cts = new CancellationTokenSource();
        var running = 0;
        var maxRunning = 0;
        var done = new TaskCompletionSource();
        var calls = 0;

        var loop = MonitoringService.StartMonitoringLoopAsync(1, async _ =>
        {
            var now = Interlocked.Increment(ref running);
            maxRunning = Math.Max(maxRunning, now);
            await Task.Delay(1500); // longer than the 1s interval
            Interlocked.Decrement(ref running);
            if (Interlocked.Increment(ref calls) >= 2) done.TrySetResult();
            return true;
        }, token: cts.Token);

        await done.Task.WaitAsync(TimeSpan.FromSeconds(15));
        cts.Cancel();
        await loop.WaitAsync(Patience);
        Assert.Equal(1, maxRunning);
    }
}
