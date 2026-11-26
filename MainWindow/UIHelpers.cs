using FTP_Tool.Models;
using System.Windows;
using System.Windows.Media;
// The project enables both WPF (System.Windows.Media) and WinForms
// (System.Drawing, for NotifyIcon/ContextMenuStrip). Both expose `Brush` and
// `Color` types — alias the WPF ones so the compiler doesn't complain about
// ambiguity.
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;

namespace FTP_Tool
{
    public partial class MainWindow
    {
        // Shared frozen brushes — created once, never re-allocated. The previous
        // code allocated a fresh SolidColorBrush on every monitoring start/stop
        // and on every sidebar refresh.
        private static readonly Brush s_startEnabledBrush = FreezeBrush(new SolidColorBrush(Color.FromRgb(0x00, 0x78, 0xD4)));
        private static readonly Brush s_startDisabledBrush = FreezeBrush(new SolidColorBrush(Color.FromRgb(0xC8, 0xE6, 0xFA)));
        private static readonly Brush s_statusRunningBrush = FreezeBrush(new SolidColorBrush(Colors.Green));
        private static readonly Brush s_statusIdleBrush = FreezeBrush(new SolidColorBrush(Colors.Orange));
        private static readonly Brush s_textRunningBrush = FreezeBrush(new SolidColorBrush(Color.FromRgb(0, 120, 212)));
        private static readonly Brush s_textIdleBrush = FreezeBrush(new SolidColorBrush(Colors.Gray));

        private const int DefaultMaxLogLines = 1000;

        private static Brush FreezeBrush(Brush b)
        {
            if (b is Freezable f) f.Freeze();
            return b;
        }

        private void UpdateUiState(bool monitoring)
        {
            // Always called on UI thread; no need to wrap in Dispatcher.Invoke.
            btnStart.IsEnabled = !monitoring;
            btnStop.IsEnabled = monitoring;
            btnStart.Background = btnStart.IsEnabled ? s_startEnabledBrush : s_startDisabledBrush;
        }

        private void UpdateSidebarStatus(bool isMonitoring)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (FindName("ellipseNavStatus") is System.Windows.Shapes.Ellipse ellipse)
                {
                    ellipse.Fill = isMonitoring ? s_statusRunningBrush : s_statusIdleBrush;
                }

                if (FindName("txtNavStatus") is System.Windows.Controls.TextBlock txtStatus)
                {
                    txtStatus.Text = isMonitoring ? "Monitoring" : "Ready";
                    txtStatus.Foreground = isMonitoring ? s_textRunningBrush : s_textIdleBrush;
                }

                if (FindName("ellipseFloatingNavStatus") is System.Windows.Shapes.Ellipse fe)
                {
                    fe.Fill = isMonitoring ? s_statusRunningBrush : s_statusIdleBrush;
                }

                if (FindName("txtFloatingNavStatus") is System.Windows.Controls.TextBlock ftxtStatus)
                {
                    ftxtStatus.Text = isMonitoring ? "Monitoring" : "Ready";
                    ftxtStatus.Foreground = isMonitoring ? s_textRunningBrush : s_textIdleBrush;
                }
            });
        }

        private void UpdateSidebarStats()
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (FindName("txtNavFiles") is System.Windows.Controls.TextBlock txtFiles) txtFiles.Text = $"Processed: {_totalFilesMonitored} files";
                if (FindName("txtNavRemote") is System.Windows.Controls.TextBlock txtRemote) txtRemote.Text = $"Remote: {_currentFilesInRemote} files";
                if (FindName("txtNavErrors") is System.Windows.Controls.TextBlock txtErrors) txtErrors.Text = $"Errors: {_errorCount}";

                if (FindName("txtNavLastCheck") is System.Windows.Controls.TextBlock txtLast)
                {
                    txtLast.Text = _lastSuccessfulCheck != DateTime.MinValue
                        ? $"Last: {_lastSuccessfulCheck:HH:mm:ss}"
                        : "Last: Never";
                }

                if (FindName("txtNavLastAlert") is System.Windows.Controls.TextBlock txtAlert)
                {
                    txtAlert.Text = _lastAlertSent != DateTime.MinValue
                        ? $"Last alert: {_lastAlertSent:HH:mm:ss}"
                        : "Last alert: -";
                }

                if (FindName("txtFloatingNavFiles") is System.Windows.Controls.TextBlock fFiles) fFiles.Text = $"Processed: {_totalFilesMonitored} files";
                if (FindName("txtFloatingNavRemote") is System.Windows.Controls.TextBlock fRemote) fRemote.Text = $"Remote: {_currentFilesInRemote} files";
                if (FindName("txtFloatingNavErrors") is System.Windows.Controls.TextBlock fErrors) fErrors.Text = $"Errors: {_errorCount}";

                if (FindName("txtFloatingNavLastCheck") is System.Windows.Controls.TextBlock fLast)
                {
                    fLast.Text = _lastSuccessfulCheck != DateTime.MinValue
                        ? $"Last: {_lastSuccessfulCheck:HH:mm:ss}"
                        : "Last: Never";
                }

                if (FindName("txtFloatingNavLastAlert") is System.Windows.Controls.TextBlock fAlert)
                {
                    fAlert.Text = _lastAlertSent != DateTime.MinValue
                        ? $"Last alert: {_lastAlertSent:HH:mm:ss}"
                        : "Last alert: -";
                }
            });
        }

        private void UpdateResponsiveSidebar()
        {
            // Already called on UI thread; no need for Dispatcher.Invoke.
            if (ActualWidth < SidebarCollapseWidth)
            {
                SidebarColumn.Width = new System.Windows.GridLength(0);
                SidebarBorder.Visibility = Visibility.Collapsed;
                btnToggleSidebar.Visibility = Visibility.Visible;
            }
            else
            {
                SidebarColumn.Width = new System.Windows.GridLength(260);
                SidebarBorder.Visibility = Visibility.Visible;
                btnToggleSidebar.Visibility = Visibility.Collapsed;
                HideFloatingSidebar();
            }
        }

        private void ClearLogIfNeeded()
        {
            // Use the same default as FlushPendingLogs so the cap is consistent
            // regardless of whether settings has been loaded yet.
            int maxLines = _settings?.MaxLogLines ?? DefaultMaxLogLines;
            if (maxLines <= 0) return;

            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    int lineCount = _displayedLogEntries.Count;
                    if (lineCount == 0) return;

                    if (lineCount > maxLines)
                    {
                        _displayedLogEntries.Clear();

                        var notice1 = new LogEntry
                        {
                            Time = DateTime.Now,
                            Level = LogLevel.Info,
                            Message = $"--- Log cleared (reached {maxLines} line limit) ---"
                        };

                        var notice2 = new LogEntry
                        {
                            Time = DateTime.Now,
                            Level = LogLevel.Info,
                            Message = $"--- View complete logs in: {System.IO.Path.GetDirectoryName(_logFilePath)} ---"
                        };

                        _displayedLogEntries.Add(notice1);
                        _displayedLogEntries.Add(notice2);

                        Log("UI log cleared to maintain performance. Complete logs are saved to file.", LogLevel.Info);
                    }
                }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"ClearLogIfNeeded failed: {ex.Message}"); }
            });
        }
    }
}
