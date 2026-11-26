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

        // Plain-language description of the monitoring state, shown under the status headline.
        private string MonitoringStateDescription(bool isMonitoring)
        {
            var host = txtHost.Text.Trim();
            if (host.Length == 0) return Loc.T("desc.setup");

            var folder = string.IsNullOrWhiteSpace(txtRemoteFolder.Text) ? "/" : txtRemoteFolder.Text.Trim();
            if (!isMonitoring) return Loc.F("desc.stopped", folder, host);

            var interval = string.IsNullOrWhiteSpace(txtInterval.Text) ? "30" : txtInterval.Text.Trim();
            return Loc.F("desc.watching", folder, host, interval);
        }

        private void UpdateSidebarStatus(bool isMonitoring)
        {
            Dispatcher.BeginInvoke(() =>
            {
                // Single source of truth for the state headline on the Monitor page.
                if (FindName("txtStatusText") is System.Windows.Controls.TextBlock heroText)
                {
                    heroText.Text = Loc.T(isMonitoring ? "state.monitoring" : "state.stopped");
                }

                if (FindName("txtStatusDetail") is System.Windows.Controls.TextBlock heroDetail)
                {
                    heroDetail.Text = MonitoringStateDescription(isMonitoring);
                }

                if (FindName("ellipseStatus") is System.Windows.Shapes.Ellipse heroDot)
                {
                    heroDot.Fill = isMonitoring ? s_statusRunningBrush : s_statusIdleBrush;
                }

                if (FindName("ellipseNavStatus") is System.Windows.Shapes.Ellipse ellipse)
                {
                    ellipse.Fill = isMonitoring ? s_statusRunningBrush : s_statusIdleBrush;
                }

                if (FindName("txtNavStatus") is System.Windows.Controls.TextBlock txtStatus)
                {
                    txtStatus.Text = Loc.T(isMonitoring ? "state.monitoring" : "state.stopped");
                    txtStatus.Foreground = isMonitoring ? s_textRunningBrush : s_textIdleBrush;
                }

                if (FindName("ellipseMobileStatus") is System.Windows.Shapes.Ellipse me)
                {
                    me.Fill = isMonitoring ? s_statusRunningBrush : s_statusIdleBrush;
                }

                if (FindName("ellipseFloatingNavStatus") is System.Windows.Shapes.Ellipse fe)
                {
                    fe.Fill = isMonitoring ? s_statusRunningBrush : s_statusIdleBrush;
                }

                if (FindName("txtFloatingNavStatus") is System.Windows.Controls.TextBlock ftxtStatus)
                {
                    ftxtStatus.Text = Loc.T(isMonitoring ? "state.monitoring" : "state.stopped");
                    ftxtStatus.Foreground = isMonitoring ? s_textRunningBrush : s_textIdleBrush;
                }
            });
        }

        private void UpdateSidebarStats()
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (FindName("txtNavFiles") is System.Windows.Controls.TextBlock txtFiles) txtFiles.Text = Loc.F("side.processed", _totalFilesMonitored);
                if (FindName("txtNavRemote") is System.Windows.Controls.TextBlock txtRemote) txtRemote.Text = Loc.F("side.remote", _currentFilesInRemote);
                if (FindName("txtNavErrors") is System.Windows.Controls.TextBlock txtErrors) txtErrors.Text = Loc.F("side.errors", _errorCount);

                if (FindName("txtNavLastCheck") is System.Windows.Controls.TextBlock txtLast)
                {
                    txtLast.Text = _lastSuccessfulCheck != DateTime.MinValue
                        ? Loc.F("side.last", _lastSuccessfulCheck.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture))
                        : Loc.T("side.last_never");
                }

                if (FindName("txtNavLastAlert") is System.Windows.Controls.TextBlock txtAlert)
                {
                    txtAlert.Text = _lastAlertSent != DateTime.MinValue
                        ? Loc.F("side.last_alert", _lastAlertSent.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture))
                        : Loc.T("side.last_alert_none");
                }

                if (FindName("txtFloatingNavFiles") is System.Windows.Controls.TextBlock fFiles) fFiles.Text = Loc.F("side.processed", _totalFilesMonitored);
                if (FindName("txtFloatingNavRemote") is System.Windows.Controls.TextBlock fRemote) fRemote.Text = Loc.F("side.remote", _currentFilesInRemote);
                if (FindName("txtFloatingNavErrors") is System.Windows.Controls.TextBlock fErrors) fErrors.Text = Loc.F("side.errors", _errorCount);

                if (FindName("txtFloatingNavLastCheck") is System.Windows.Controls.TextBlock fLast)
                {
                    fLast.Text = _lastSuccessfulCheck != DateTime.MinValue
                        ? Loc.F("side.last", _lastSuccessfulCheck.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture))
                        : Loc.T("side.last_never");
                }

                if (FindName("txtFloatingNavLastAlert") is System.Windows.Controls.TextBlock fAlert)
                {
                    fAlert.Text = _lastAlertSent != DateTime.MinValue
                        ? Loc.F("side.last_alert", _lastAlertSent.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture))
                        : Loc.T("side.last_alert_none");
                }
            });
        }

        // Narrow windows: the sidebar turns into a drawer opened from a top bar.
        // Wide windows: the sidebar is docked on the left.
        // Must match Height="56" on MobileTopBar in MainWindow.xaml.
        private const double MobileTopBarHeight = 56;

        private void UpdateResponsiveSidebar()
        {
            // Already called on UI thread; no need for Dispatcher.Invoke.
            bool narrow = ActualWidth < SidebarCollapseWidth;

            SidebarColumn.Width = new System.Windows.GridLength(narrow ? 0 : SidebarWidth);
            SidebarBorder.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            MobileTopBar.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;

            // Push page content below the top bar on narrow windows.
            ContentHost.Margin = narrow
                ? new System.Windows.Thickness(16, MobileTopBarHeight + 16, 16, 16)
                : new System.Windows.Thickness(20);

            if (!narrow)
            {
                HideFloatingSidebar();
                DrawerScrim.Visibility = Visibility.Collapsed;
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

                        Log(Loc.T("ui.log_cleared"), LogLevel.Info);
                    }
                }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"ClearLogIfNeeded failed: {ex.Message}"); }
            });
        }
    }
}
