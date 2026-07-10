using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace FTP_Tool
{
    // Monitoring-related logic for MainWindow. See MainWindow.xaml.cs for the
    // full partial-class picture.
    public partial class MainWindow
    {
        private Task? _monitoringTask;
        // Track when monitoring started so threshold can be measured even before first download
        private DateTime _monitoringStartedAt = DateTime.MinValue;
        // Track when we last sent an alert
        private DateTime _lastAlertSent = DateTime.MinValue;

        // Background alert timer for sending alerts when monitoring is not running
        private System.Windows.Threading.DispatcherTimer? _alertTimer;

        // True when an alert evaluation is in flight so the 1-minute timer does
        // not re-enter it.
        private int _alertInFlight; // 0/1 via Interlocked

        // Property to check if monitoring is currently active
        private bool IsMonitoringActive => _monitoringTask != null && !_monitoringTask.IsCompleted;

        // Shared separator for the few places that still parse "Mon,Tue;Wed" style strings.
        private static readonly char[] s_listSeparators = new[] { ',', ';' };

        // Default alert templates — single source of truth.
        private const string DefaultAlertSubjectTemplate = "FTP Monitor - No downloads for {threshold} minutes";
        private const string DefaultAlertBodyTemplate =
            "No downloads detected for at least {threshold} minutes.\n\n" +
            "Status: {status}\nHost: {host}\nRemote folder: {remote}\n" +
            "Local folder: {local}\nLast activity: {lastActivity}\nNow: {now}";

        private async Task<bool> DownloadOnceAsync(CancellationToken token, string source = "Manual")
        {
            bool anyDownloaded = false;
            var sw = Stopwatch.StartNew();
            int totalEntries = 0, fileCount = 0, dirCount = 0, downloaded = 0, skipped = 0, errors = 0;

            // Read UI inputs once at start to avoid repeated Dispatcher calls.
            // Use await on each operation (instead of .Task.Result) to avoid
            // synchronous blocking — CA1849 flags .Result as a deadlock risk.
            string host, portText, remoteFolderText, localFolderText;
            bool deleteAfter;

            try
            {
                var hostOp = Dispatcher.InvokeAsync(() => txtHost.Text.Trim());
                var portOp = Dispatcher.InvokeAsync(() => txtPort.Text);
                var remoteOp = Dispatcher.InvokeAsync(() => txtRemoteFolder.Text);
                var localOp = Dispatcher.InvokeAsync(() => txtLocalFolder.Text);
                var delOp = Dispatcher.InvokeAsync(() => chkDeleteAfterDownload.IsChecked == true);

                await Task.WhenAll(hostOp.Task, portOp.Task, remoteOp.Task, localOp.Task, delOp.Task).ConfigureAwait(false);

                host = await hostOp.Task.ConfigureAwait(false);
                portText = await portOp.Task.ConfigureAwait(false);
                remoteFolderText = await remoteOp.Task.ConfigureAwait(false);
                localFolderText = await localOp.Task.ConfigureAwait(false);
                deleteAfter = await delOp.Task.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // On failure to read UI, fall back to using settings values (best-effort)
                Log($"Could not read UI inputs for monitoring ({ex.Message}); using saved settings.", LogLevel.Warning);
                host = _settings?.Host ?? string.Empty;
                portText = (_settings?.Port > 0) ? _settings.Port.ToString() : "21";
                remoteFolderText = _settings?.RemoteFolder ?? "/";
                localFolderText = _settings?.LocalFolder ?? string.Empty;
                deleteAfter = _settings?.DeleteAfterDownload == true;
            }

            Log($"{source} run: connecting to {host}:{portText} folder={remoteFolderText}", LogLevel.Info);

            try
            {
                var port = int.TryParse(portText, out var p) ? p : 21;
                var creds = GetCredentials();
                var remoteFolder = remoteFolderText;
                var localFolder = localFolderText;

                // Use ListEntriesAsync to get file/directory information so we can
                // both count files vs dirs AND skip directories.
                var entries = await _ftpService.ListEntriesAsync(host, port, creds, remoteFolder, token).ConfigureAwait(false);
                totalEntries = entries.Length;

                // Count files and directories
                foreach (var (name, isDirectory) in entries)
                {
                    if (isDirectory)
                        dirCount++;
                    else
                        fileCount++;
                }

                // Thread-safe: snapshot the count for the UI.
                Interlocked.Exchange(ref _currentFilesInRemote, fileCount);

                Log($"{source} run: found {totalEntries} entries ({fileCount} files, {dirCount} directories)", LogLevel.Info);

                if (fileCount == 0)
                {
                    if (dirCount > 0)
                        Log($"No files to download (found {dirCount} directories).", LogLevel.Info);
                    else
                        Log("No files found.", LogLevel.Info);

                    if (errors > 0) Interlocked.Add(ref _errorCount, errors);
                    UpdateSidebarStats();
                    return false;
                }

                foreach (var (name, isDirectory) in entries)
                {
                    if (token.IsCancellationRequested) break;

                    if (string.IsNullOrWhiteSpace(name) || name == "." || name == "..") continue;

                    if (isDirectory)
                    {
                        Log($"Skipping directory: {name}", LogLevel.Debug);
                        continue;
                    }

                    var (Success, LocalPath, RemotePath, Deleted, ErrorMessage, Skipped) =
                        await _ftpService.DownloadFileAsync(host, port, creds, remoteFolder, name, localFolder, deleteAfter, token).ConfigureAwait(false);

                    if (Success)
                    {
                        if (Skipped)
                        {
                            skipped++;
                            Log($"Already exists, skipping: {name}", LogLevel.Debug);
                        }
                        else
                        {
                            downloaded++;
                            anyDownloaded = true;

                            // Schedule UI updates without blocking the background thread
                            try
                            {
                                await Dispatcher.BeginInvoke(new Action(() =>
                                {
                                    try
                                    {
                                        _downloadedCount++;
                                        UpdateDownloadedLabel();
                                        Log($"Downloaded: {name} -> {LocalPath}", LogLevel.Info);
                                        txtLastCheck.Text = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                                    }
                                    catch (Exception ex) { Log($"UI update after download failed: {ex.Message}", LogLevel.Debug); }
                                }));
                            }
                            catch (Exception ex) { Log($"BeginInvoke after download failed: {ex.Message}", LogLevel.Debug); }

                            if (Deleted)
                            {
                                Log($"Deleted remote file: {RemotePath}", LogLevel.Info);
                            }
                        }
                    }
                    else
                    {
                        errors++;
                        if (!string.IsNullOrEmpty(ErrorMessage))
                        {
                            Log($"DownloadFile error ({name}): {ErrorMessage}", LogLevel.Warning);
                            try { await Dispatcher.BeginInvoke(new Action(() => txtLastError.Text = ErrorMessage)); } catch { }
                        }
                    }
                }

                Interlocked.Add(ref _totalFilesMonitored, downloaded);
                if (errors > 0) Interlocked.Add(ref _errorCount, errors);

                // Only consider an actual file download as a successful check for alert purposes.
                if (downloaded > 0)
                {
                    _lastSuccessfulCheck = DateTime.Now;
                    // reset last alert sent so future threshold breaches can alert again
                    _lastAlertSent = DateTime.MinValue;

                    // update UI for last alert (cleared)
                    try { await Dispatcher.BeginInvoke(new Action(() => { try { txtLastAlert.Text = "-"; } catch { } })); } catch { }
                }
            }
            catch (OperationCanceledException)
            {
                Log("Download cancelled", LogLevel.Warning);
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _errorCount);
                Log($"DownloadOnce error: {ex.Message}", LogLevel.Error);
                try { await Dispatcher.BeginInvoke(new Action(() => txtLastError.Text = ex.Message)); } catch { }
            }
            finally
            {
                sw.Stop();
                var duration = sw.Elapsed.ToString(@"mm\:ss");

                // Build a clear summary message
                var summary = $"{source} run finished: total={totalEntries}";
                if (dirCount > 0)
                    summary += $" (files={fileCount}, dirs={dirCount})";
                else
                    summary += $" files={fileCount}";

                summary += $", downloaded={downloaded}, skipped={skipped}";

                if (errors > 0)
                    summary += $", errors={errors}";

                summary += $", duration={duration}";

                Log(summary, LogLevel.Info);

                UpdateSidebarStats();
            }

            return anyDownloaded;
        }

        // Evaluate alert threshold and send alert emails repeatedly at AlertThresholdMinutes while no downloads occur.
        private async Task MaybeSendNoDownloadAlertAsync(CancellationToken token)
        {
            try
            {
                if (token.IsCancellationRequested) return;

                // Basic guard: alerts must be enabled and sending download alerts allowed
                if (_settings == null) return;
                if (!_settings.AlertsEnabled) return;
                if (!_settings.SendDownloadAlerts) return;
                if (_settings.AlertThresholdMinutes <= 0) return;

                // If monitoring is not active and SendAlertsWhenNotMonitoring is false, skip
                if (!IsMonitoringActive && !_settings.SendAlertsWhenNotMonitoring) return;

                var now = DateTime.Now;

                // Use new helper for schedule check
                if (!IsAlertTime(now)) return;

                // Determine reference time for last activity: either last successful download or monitoring started time
                var lastActivity = (_lastSuccessfulCheck != DateTime.MinValue) ? _lastSuccessfulCheck : _monitoringStartedAt;

                // If monitoring never started and SendAlertsWhenNotMonitoring is enabled, use app start time
                if (lastActivity == DateTime.MinValue && _settings.SendAlertsWhenNotMonitoring)
                {
                    lastActivity = DateTime.Now.AddMinutes(-_settings.AlertThresholdMinutes - 1);
                }

                if (lastActivity == DateTime.MinValue) return; // nothing to compare yet

                var minutesSince = (DateTime.Now - lastActivity).TotalMinutes;
                if (minutesSince < _settings.AlertThresholdMinutes) return;

                // Determine if we should send (first time after threshold OR repeat interval elapsed)
                var shouldSend = false;
                if (_lastAlertSent == DateTime.MinValue)
                {
                    shouldSend = true; // first alert
                }
                else
                {
                    // repeat every AlertThresholdMinutes while no downloads occur
                    var repeatMinutes = Math.Max(1, _settings.AlertThresholdMinutes);
                    if ((DateTime.Now - _lastAlertSent).TotalMinutes >= repeatMinutes)
                        shouldSend = true;
                }

                if (!shouldSend) return;

                // prepare and send email
                try
                {
                    // Capture UI strings safely. Await each Task instead of
                    // accessing .Result — CA1849.
                    string uiHost = string.Empty, uiRemote = string.Empty, uiLocal = string.Empty;
                    try
                    {
                        var hostOp = Dispatcher.InvokeAsync(() => txtHost.Text.Trim());
                        var remoteOp = Dispatcher.InvokeAsync(() => txtRemoteFolder.Text.Trim());
                        var localOp = Dispatcher.InvokeAsync(() => txtLocalFolder.Text.Trim());
                        await Task.WhenAll(hostOp.Task, remoteOp.Task, localOp.Task).ConfigureAwait(false);
                        uiHost = await hostOp.Task.ConfigureAwait(false);
                        uiRemote = await remoteOp.Task.ConfigureAwait(false);
                        uiLocal = await localOp.Task.ConfigureAwait(false);
                    }
                    catch
                    {
                        uiHost = _settings.Host ?? string.Empty;
                        uiRemote = _settings.RemoteFolder ?? string.Empty;
                        uiLocal = _settings.LocalFolder ?? string.Empty;
                    }

                    var monitoringStatus = IsMonitoringActive ? "Monitoring is running" : "Monitoring is NOT running";
                    var ctx = new AlertTemplateContext(
                        Threshold: _settings.AlertThresholdMinutes,
                        Status: monitoringStatus,
                        Host: uiHost,
                        Remote: uiRemote,
                        Local: uiLocal,
                        LastActivity: lastActivity,
                        Now: now);

                    var subjectTemplate = string.IsNullOrWhiteSpace(_settings.AlertEmailSubjectTemplate)
                        ? DefaultAlertSubjectTemplate
                        : _settings.AlertEmailSubjectTemplate;
                    var bodyTemplate = string.IsNullOrWhiteSpace(_settings.AlertEmailBodyTemplate)
                        ? DefaultAlertBodyTemplate
                        : _settings.AlertEmailBodyTemplate;

                    var subject = RenderAlertTemplate(subjectTemplate, ctx);
                    var body = RenderAlertTemplate(bodyTemplate, ctx);

                    Log("Alert threshold exceeded, sending alert email...", LogLevel.Warning);
                    var svc = GetEmailService();
                    await svc.SendEmailAsync(subject, body, token).ConfigureAwait(false);
                    _lastAlertSent = DateTime.Now;
                    Log("Alert email sent.", LogLevel.Info);

                    // Update UI with last alert time
                    try { await Dispatcher.BeginInvoke(new Action(() => { try { txtLastAlert.Text = _lastAlertSent.ToString("yyyy-MM-dd HH:mm:ss"); } catch { } })); } catch { }
                }
                catch (Exception ex)
                {
                    Log($"Failed to send alert email: {ex.Message}", LogLevel.Error);
                }
            }
            catch (Exception ex)
            {
                Log($"MaybeSendNoDownloadAlertAsync error: {ex.Message}", LogLevel.Debug);
            }
        }

        /// <summary>
        /// Context passed to <see cref="RenderAlertTemplate"/>. Single source of
        /// truth for placeholder values used by both the preview button and the
        /// actual alert send path.
        /// </summary>
        private sealed record AlertTemplateContext(
            int Threshold,
            string Status,
            string Host,
            string Remote,
            string Local,
            DateTime LastActivity,
            DateTime Now);

        /// <summary>
        /// Replaces the documented placeholders ({threshold}, {status}, {host},
        /// {remote}, {local}, {lastActivity}, {now}) in <paramref name="template"/>
        /// using values from <paramref name="ctx"/>. Shared by the preview button
        /// and the live alert send path so they cannot drift.
        /// </summary>
        private static string RenderAlertTemplate(string template, AlertTemplateContext ctx)
        {
            if (string.IsNullOrEmpty(template)) return string.Empty;
            return template
                .Replace("{threshold}", ctx.Threshold.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Replace("{status}", ctx.Status)
                .Replace("{host}", ctx.Host)
                .Replace("{remote}", ctx.Remote)
                .Replace("{local}", ctx.Local)
                .Replace("{lastActivity}", ctx.LastActivity.ToString("yyyy-MM-dd HH:mm:ss"))
                .Replace("{now}", ctx.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        }

        // Determines if the current time is within the allowed alert schedule.
        /// <summary>
        /// Determines if the current time is within the allowed alert schedule.
        /// </summary>
        /// <param name="now">The time to check (usually DateTime.Now).</param>
        /// <returns>True if alerts are allowed at this time.</returns>
        private bool IsAlertTime(DateTime now)
        {
            if (_settings == null) return false;
            if (!_settings.AlertsEnabled) return false;

            // AlertAlways (24/7 mode): Ignore ALL schedule settings
            if (_settings.AlertAlways) return true;

            // Check weekday - both AllDay and normal schedule respect selected days
            var days = (_settings.AlertWeekdays ?? string.Empty)
                .Split(s_listSeparators, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim());
            var shortDay = now.ToString("ddd"); // Mon, Tue, ...
            if (!days.Contains(shortDay)) return false;

            // If AllDay is enabled, we honor the selected weekdays but ignore work hours
            if (_settings.AllDay)
            {
                // Still respect daily excluded intervals if provided
                return !IsInExcludedIntervals(now.TimeOfDay, _settings.ExcludedIntervals);
            }

            // Multi-shift mode: check the configured shifts
            if (!string.IsNullOrWhiteSpace(_settings.WorkShifts))
            {
                var shifts = ParseIntervals(_settings.WorkShifts);
                var t = now.TimeOfDay;

                // If any shift contains the current time and it's not inside an excluded interval, allow alerts
                var inAnyShift = shifts.Any(si => IsTimeInInterval(t, si.start, si.end));
                if (!inAnyShift) return false;

                return !IsInExcludedIntervals(t, _settings.ExcludedIntervals);
            }

            // If no WorkShifts configured and not in AllDay or AlertAlways, default to false (no schedule defined)
            return false;
        }

        // Helper: parse a semicolon/comma-separated list of HH:mm-HH:mm into list of intervals
        private static List<(TimeSpan start, TimeSpan end)> ParseIntervals(string? input)
        {
            var result = new List<(TimeSpan, TimeSpan)>();
            if (string.IsNullOrWhiteSpace(input)) return result;

            var parts = input.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var part in parts.Select(p => p.Trim()))
            {
                if (string.IsNullOrWhiteSpace(part)) continue;
                var range = part.Split('-', 2, StringSplitOptions.RemoveEmptyEntries);
                if (range.Length != 2) continue;
                if (TimeSpan.TryParse(range[0].Trim(), out var s) && TimeSpan.TryParse(range[1].Trim(), out var e))
                {
                    result.Add((s, e));
                }
            }
            return result;
        }

        // Helper: check if a time is inside interval [start, end]. Supports overnight intervals (end <= start).
        private static bool IsTimeInInterval(TimeSpan time, TimeSpan start, TimeSpan end)
        {
            if (start == end)
            {
                // treat as full-day if both equal
                return true;
            }
            if (start < end)
            {
                return time >= start && time <= end;
            }
            else
            {
                // overnight interval, e.g., 22:00-06:00
                return time >= start || time <= end;
            }
        }

        // Helper: check excluded intervals string quickly
        private static bool IsInExcludedIntervals(TimeSpan time, string? excludedIntervals)
        {
            if (string.IsNullOrWhiteSpace(excludedIntervals)) return false;
            var intervals = ParseIntervals(excludedIntervals);
            foreach (var (start, end) in intervals)
            {
                if (IsTimeInInterval(time, start, end)) return true;
            }
            return false;
        }

        /// <summary>
        /// Cancels the monitoring loop and (asynchronously) waits for it to stop.
        /// </summary>
        /// <remarks>
        /// The previous implementation called <c>_monitoringTask.Wait(500)</c>
        /// on the UI thread, which deadlocks if the monitoring task is mid-await
        /// on a <c>Dispatcher.BeginInvoke</c> call. We now cancel, then schedule
        /// the cleanup on the dispatcher so the UI thread is never blocked.
        /// </remarks>
        private async Task StopMonitoringAsync(string message)
        {
            // Atomically take and cancel the CTS so a concurrent Start cannot
            // race with our disposal.
            var cts = Interlocked.Exchange(ref _cts, null);
            if (cts != null)
            {
                // CancelAsync is the non-blocking equivalent of Cancel —
                // CA1849 flags the sync Cancel() in async contexts.
                try { await cts.CancelAsync().ConfigureAwait(false); }
                catch (Exception ex) { Log($"StopMonitoring: cancel failed: {ex.Message}", LogLevel.Debug); }
                try { cts.Dispose(); }
                catch (Exception ex) { Log($"StopMonitoring: dispose failed: {ex.Message}", LogLevel.Debug); }
            }

            var task = _monitoringTask;
            if (task != null)
            {
                try
                {
                    // Wait for the loop to observe cancellation without blocking the
                    // UI thread. Cap at 2 seconds so a stuck FTP call cannot freeze
                    // the app indefinitely.
                    await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false);
                }
                catch
                {
                    // Swallow — the loop logs its own cancellation.
                }
            }

            // UI updates must happen on the dispatcher.
            await Dispatcher.BeginInvoke(new Action(() =>
            {
                UpdateUiState(false);
                UpdateSidebarStatus(false);
                btnCheckNow.IsEnabled = true;
                SetStatus(message);
                try { UpdateTray(); } catch { }
            }));

            Log(message, LogLevel.Info);
        }

        /// <summary>
        /// Synchronous wrapper used by BtnStop_Click (an async void handler that
        /// can fire-andforget the await) and by RequestShutdown. Internally
        /// delegates to <see cref="StopMonitoringAsync"/> without blocking.
        /// </summary>
        private void StopMonitoring(string message)
        {
            _ = StopMonitoringAsync(message);
        }
    }
}
