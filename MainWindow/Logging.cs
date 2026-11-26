using FTP_Tool.Models;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
// The project enables both WPF (System.Windows.Media) and WinForms
// (System.Drawing, for NotifyIcon/ContextMenuStrip). Both namespaces expose a
// `Brush` and a `Color` type, so `using System.Windows.Media;` alone is
// ambiguous. Alias the WPF types unambiguously.
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;

namespace FTP_Tool
{
    public partial class MainWindow
    {
        // pending log entries produced by background threads
        private readonly ConcurrentQueue<LogEntry> _pendingLogEntries = new();
        // displayed entries bound to ListBox (virtualized)
        private readonly ObservableCollection<LogEntry> _displayedLogEntries = new();
        private DispatcherTimer? _logFlushTimer;
        private int _newLogCount;
        private bool _isUserAtBottom = true; // whether we should auto-scroll when new lines arrive

        // Frozen brushes for the status indicator — created once, never re-allocated.
        // (The previous version allocated a new SolidColorBrush on every Log call,
        // which is wasteful and leaks thread-affine Freezable instances.)
        private static readonly Brush s_infoBrush = Freeze(new SolidColorBrush(Color.FromRgb(107, 182, 255)));
        private static readonly Brush s_warningBrush = Freeze(new SolidColorBrush(Color.FromRgb(255, 204, 0)));
        private static readonly Brush s_errorBrush = Freeze(new SolidColorBrush(Color.FromRgb(209, 52, 56)));
        private static readonly Brush s_debugBrush = Freeze(new SolidColorBrush(Color.FromRgb(200, 200, 200)));

        private static Brush Freeze(Brush b)
        {
            if (b is Freezable f) f.Freeze();
            return b;
        }

        private void SetStatus(string text)
        {
            // Use BeginInvoke to avoid blocking calling threads
            Dispatcher.BeginInvoke(() => txtStatusText.Text = text);
        }

        private void Log(string text, LogLevel level = LogLevel.Info)
        {
            // Thread-safe error count — Log() is called from UI, DispatcherTimer,
            // and background threads.
            if (level == LogLevel.Error)
            {
                Interlocked.Increment(ref _errorCount);
            }

            // Filter by minimum log level from settings
            if (!ShouldLog(level)) return;

            var entry = new LogEntry { Time = DateTime.Now, Level = level, Message = text };

            // Update the small status/indicator immediately.
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    ellipseStatus.Fill = level switch
                    {
                        LogLevel.Info => s_infoBrush,
                        LogLevel.Warning => s_warningBrush,
                        LogLevel.Error => s_errorBrush,
                        LogLevel.Debug => s_debugBrush,
                        _ => s_infoBrush,
                    };

                    txtStatusText.Text = level == LogLevel.Error ? "Error" : (level == LogLevel.Warning ? "Warning" : "Running");
                }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"Log: status update failed: {ex.Message}"); }
            });

            // enqueue for batched UI updates
            _pendingLogEntries.Enqueue(entry);

            // also log to file (if enabled) immediately via LoggingService
            try { _loggingService?.Log(level, text); }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"Log: file write failed: {ex.Message}"); }

            // Forward to Microsoft.Extensions.Logging if available
            try { _logger?.Log(MapToMicrosoftLogLevel(level), "{Message}", text); }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"Log: ILogger forward failed: {ex.Message}"); }
        }

        // Flush pending log lines to the UI. Should run on the UI thread.
        private void FlushPendingLogs()
        {
            try
            {
                if (!Dispatcher.CheckAccess())
                {
                    Dispatcher.BeginInvoke((Action)FlushPendingLogs);
                    return;
                }

                var toAdd = new List<LogEntry>();

                // Dequeue up to a reasonable cap per tick to avoid long UI freezes
                const int maxPerTick = 200;
                int count = 0;
                while (count < maxPerTick && _pendingLogEntries.TryDequeue(out var ln))
                {
                    toAdd.Add(ln);
                    count++;
                }

                if (toAdd.Count == 0) return;

                // add to displayed collection in one batch
                foreach (var e in toAdd)
                {
                    _displayedLogEntries.Add(e);
                }

                // enforce MaxLogLines — batch remove for O(n) instead of O(n²)
                try
                {
                    var max = Math.Max(0, _settings?.MaxLogLines ?? 1000);
                    int overflow = _displayedLogEntries.Count - max;
                    if (overflow > 0)
                    {
                        for (int i = 0; i < overflow; i++)
                        {
                            _displayedLogEntries.RemoveAt(0);
                        }
                    }
                }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"FlushPendingLogs: trim failed: {ex.Message}"); }

                // Auto-scroll only if the user is at the bottom
                if (_isUserAtBottom)
                {
                    try
                    {
                        if (_displayedLogEntries.Count > 0)
                        {
                            var last = _displayedLogEntries[^1];
                            lstLog.ScrollIntoView(last);
                        }

                        // hide jump button if visible
                        if (FindName("btnJumpToLatest") is System.Windows.Controls.Button btn) btn.Visibility = Visibility.Collapsed;
                        _newLogCount = 0;
                    }
                    catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"FlushPendingLogs: autoscroll failed: {ex.Message}"); }
                }
                else
                {
                    // show jump-to-latest indicator / button
                    _newLogCount += toAdd.Count;
                    try
                    {
                        if (FindName("btnJumpToLatest") is System.Windows.Controls.Button btn)
                        {
                            btn.Visibility = Visibility.Visible;
                            btn.Content = $"Jump to latest ({_newLogCount})";
                        }
                    }
                    catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"FlushPendingLogs: jump button update failed: {ex.Message}"); }
                }

                UpdateSidebarStats();
            }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"FlushPendingLogs: outer failure: {ex.Message}"); }
        }

        private void LogScrollViewer_ScrollChanged(object? sender, ScrollChangedEventArgs e)
        {
            try
            {
                // Consider user at bottom if within small threshold of the end
                const double threshold = 10.0; // pixels
                var atBottom = e != null && e.VerticalOffset >= (e.ExtentHeight - e.ViewportHeight - threshold);

                _isUserAtBottom = atBottom;

                if (_isUserAtBottom)
                {
                    _newLogCount = 0;
                    if (FindName("btnJumpToLatest") is System.Windows.Controls.Button btn) btn.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"LogScrollViewer_ScrollChanged failed: {ex.Message}"); }
        }

        private void BtnJumpToLatest_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _isUserAtBottom = true;
                _newLogCount = 0;
                if (FindName("btnJumpToLatest") is System.Windows.Controls.Button btn) btn.Visibility = Visibility.Collapsed;

                if (_displayedLogEntries.Count > 0)
                {
                    var last = _displayedLogEntries[^1];
                    lstLog.ScrollIntoView(last);
                }
            }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"BtnJumpToLatest_Click failed: {ex.Message}"); }
        }

        private bool ShouldLog(LogLevel level)
        {
            if (_settings == null) return true;
            var min = ParseLogLevel(_settings.MinimumLogLevel);
            return level >= min;
        }

        private static LogLevel ParseLogLevel(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return LogLevel.Info;
            // Enum.TryParse is the canonical way — earlier code rolled its own
            // ToLowerInvariant+switch which is harder to maintain.
            if (Enum.TryParse(s.Trim(), ignoreCase: true, out LogLevel lvl)) return lvl;
            return LogLevel.Info;
        }

        private static Microsoft.Extensions.Logging.LogLevel MapToMicrosoftLogLevel(LogLevel lvl) => lvl switch
        {
            LogLevel.Debug => Microsoft.Extensions.Logging.LogLevel.Debug,
            LogLevel.Info => Microsoft.Extensions.Logging.LogLevel.Information,
            LogLevel.Warning => Microsoft.Extensions.Logging.LogLevel.Warning,
            LogLevel.Error => Microsoft.Extensions.Logging.LogLevel.Error,
            _ => Microsoft.Extensions.Logging.LogLevel.Information,
        };
    }
}
