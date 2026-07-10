namespace FTP_Tool.Services
{
    /// <summary>
    /// Runs the periodic monitoring loop. Pure static utility — there is no
    /// per-instance state, so this class is NOT registered in DI.
    /// </summary>
    /// <remarks>
    /// The previous version was registered as a Singleton in <c>App.xaml.cs</c>
    /// even though every member was static. The DI registration was dead.
    /// </remarks>
    public static class MonitoringService
    {
        /// <summary>
        /// Run a check immediately, then on a <see cref="PeriodicTimer"/> every
        /// <paramref name="seconds"/> seconds until the cancellation token fires.
        /// Exceptions thrown by <paramref name="onCheck"/> are logged but do not
        /// stop the loop.
        /// </summary>
        /// <param name="seconds">Polling interval in seconds. Clamped to a minimum of 1.</param>
        /// <param name="onCheck">Function that performs one check.</param>
        /// <param name="logger">Optional logger callback.</param>
        /// <param name="token">Cancellation token.</param>
        public static async Task StartMonitoringLoopAsync(
            int seconds,
            Func<CancellationToken, Task<bool>> onCheck,
            Action<string, LogLevel>? logger = null,
            CancellationToken token = default)
        {
            if (seconds <= 0) seconds = 30;

            // Single helper for one iteration — avoids the duplicated initial/in-loop
            // try-catch blocks the previous version had.
            async Task RunOnceAsync()
            {
                if (token.IsCancellationRequested) return;
                try
                {
                    logger?.Invoke("Scheduled check starting...", LogLevel.Info);
                    await onCheck(token).ConfigureAwait(false);
                    logger?.Invoke("Scheduled check finished.", LogLevel.Info);
                }
                catch (OperationCanceledException)
                {
                    logger?.Invoke("Scheduled check cancelled.", LogLevel.Warning);
                }
                catch (Exception ex)
                {
                    logger?.Invoke($"Scheduled check error: {ex.Message}", LogLevel.Error);
                }
            }

            try
            {
                await RunOnceAsync().ConfigureAwait(false);

                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(seconds));
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                {
                    if (token.IsCancellationRequested) break;
                    await RunOnceAsync().ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                logger?.Invoke("Monitoring loop cancelled.", LogLevel.Warning);
            }
            catch (Exception ex)
            {
                // A non-cancellation exception here means the PeriodicTimer itself
                // faulted, which is unexpected. Log and rethrow so the caller's
                // ContinueWith sees a faulted task.
                logger?.Invoke($"Monitoring loop error: {ex.Message}", LogLevel.Error);
                throw;
            }
        }
    }
}
