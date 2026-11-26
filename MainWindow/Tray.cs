using System.Diagnostics;
using System.Windows;

namespace FTP_Tool
{
    public partial class MainWindow
    {
        // tray menu items we update dynamically
        private ToolStripMenuItem? _trayStatusItem;
        private ToolStripMenuItem? _trayHostItem;
        private ToolStripMenuItem? _trayProcessedItem;
        private ToolStripMenuItem? _trayRemoteItem;
        private ToolStripMenuItem? _trayErrorsItem;
        private ToolStripMenuItem? _trayLastCheckItem;
        private ToolStripMenuItem? _trayLastAlertItem;
        private ToolStripMenuItem? _trayStartItem;
        private ToolStripMenuItem? _trayStopItem;

        // Hold the extracted Icon so we can dispose it on shutdown.
        private System.Drawing.Icon? _extractedIcon;
        private System.Windows.Forms.ContextMenuStrip? _trayContextMenu;

        private void InitializeTray()
        {
            try
            {
                _trayIcon = new NotifyIcon();
                try
                {
                    // Use `using` for the Process — Process implements IDisposable
                    // and the previous code leaked it on every call.
                    using var proc = Process.GetCurrentProcess();
                    var exePath = proc.MainModule?.FileName ?? string.Empty;
                    if (!string.IsNullOrEmpty(exePath))
                    {
                        _extractedIcon = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
                        _trayIcon.Icon = _extractedIcon;
                    }
                }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"InitializeTray: icon extraction failed: {ex.Message}"); }

                _trayIcon.Visible = false;
                _trayIcon.DoubleClick += (s, e) => ShowFromTray();

                _trayContextMenu = new System.Windows.Forms.ContextMenuStrip();

                // Info group (disabled headers)
                _trayStatusItem = new ToolStripMenuItem("Status: -") { Enabled = false };
                _trayHostItem = new ToolStripMenuItem("Host: -") { Enabled = false };
                _trayProcessedItem = new ToolStripMenuItem("Processed: 0 files") { Enabled = false };
                _trayRemoteItem = new ToolStripMenuItem("Remote: 0 files") { Enabled = false };
                _trayErrorsItem = new ToolStripMenuItem("Errors: 0") { Enabled = false };
                _trayLastCheckItem = new ToolStripMenuItem("Last: -") { Enabled = false };
                _trayLastAlertItem = new ToolStripMenuItem("Last alert: -") { Enabled = false };

                _trayContextMenu.Items.Add(_trayStatusItem);
                _trayContextMenu.Items.Add(_trayHostItem);
                _trayContextMenu.Items.Add(_trayProcessedItem);
                _trayContextMenu.Items.Add(_trayRemoteItem);
                _trayContextMenu.Items.Add(_trayErrorsItem);
                _trayContextMenu.Items.Add(_trayLastCheckItem);
                _trayContextMenu.Items.Add(_trayLastAlertItem);

                _trayContextMenu.Items.Add(new ToolStripSeparator());

                var showItem = _trayContextMenu.Items.Add("Show");
                showItem.ToolTipText = "Restore the application window from the tray";
                showItem.Click += (s, e) => ShowFromTray();

                _trayStartItem = new ToolStripMenuItem("Start Monitoring")
                {
                    ToolTipText = "Begin monitoring immediately"
                };
                _trayStartItem.Click += (s, e) => Dispatcher.Invoke(() => BtnStart_Click(this, new RoutedEventArgs()));
                _trayContextMenu.Items.Add(_trayStartItem);

                _trayStopItem = new ToolStripMenuItem("Stop Monitoring")
                {
                    ToolTipText = "Stop monitoring"
                };
                _trayStopItem.Click += (s, e) => Dispatcher.Invoke(() => BtnStop_Click(this, new RoutedEventArgs()));
                _trayContextMenu.Items.Add(_trayStopItem);

                _trayContextMenu.Items.Add(new ToolStripSeparator());
                var exitItem = _trayContextMenu.Items.Add("Exit");
                exitItem.ToolTipText = "Exit the application";
                exitItem.Click += (s, e) => Dispatcher.Invoke(() =>
                {
                    try
                    {
                        _suppressHideOnClose = true;
                        if (_trayIcon != null) { _trayIcon.Visible = false; }
                        this.Close();
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Trace.TraceWarning($"Tray exit click failed: {ex.Message}");
                        try { System.Windows.Application.Current.Shutdown(); } catch { }
                    }
                });
                _trayIcon.ContextMenuStrip = _trayContextMenu;

                _trayIcon.Text = "FTP Monitor";

                UpdateTray();
            }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"InitializeTray failed: {ex.Message}"); }
        }

        /// <summary>
        /// Disposes the tray icon, its context menu, and the extracted Icon handle.
        /// Called from <see cref="WindowLifecycle.MainWindow_ClosingAsync"/>. The
        /// previous code only disposed the NotifyIcon, leaking the ContextMenuStrip
        /// and the Icon GDI handles.
        /// </summary>
        private void DisposeTray()
        {
            try
            {
                if (_trayIcon != null)
                {
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                    _trayIcon = null;
                }
                _trayContextMenu?.Dispose();
                _trayContextMenu = null;
                _extractedIcon?.Dispose();
                _extractedIcon = null;
            }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"DisposeTray failed: {ex.Message}"); }
        }

        // Call to refresh tray menu contents from UI code.
        // Uses BeginInvoke (instead of Invoke) so a background thread calling this
        // during shutdown cannot deadlock against a UI thread blocked on the
        // background thread.
        public void UpdateTray()
        {
            try
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (_trayIcon == null || _trayIcon.ContextMenuStrip == null) return;

                    var isMonitoring = (_cts != null && !_cts.IsCancellationRequested);
                    if (_trayStatusItem != null) _trayStatusItem.Text = isMonitoring ? "Status: Monitoring" : "Status: Idle";

                    if (_trayHostItem != null)
                    {
                        var host = string.IsNullOrWhiteSpace(txtHost?.Text) ? "-" : txtHost.Text.Trim();
                        _trayHostItem.Text = $"Host: {host}";
                    }

                    if (_trayProcessedItem != null) _trayProcessedItem.Text = $"Processed: {_totalFilesMonitored} files";
                    if (_trayRemoteItem != null) _trayRemoteItem.Text = $"Remote: {_currentFilesInRemote} files";
                    if (_trayErrorsItem != null) _trayErrorsItem.Text = $"Errors: {_errorCount}";

                    if (_trayLastCheckItem != null)
                    {
                        _trayLastCheckItem.Text = _lastSuccessfulCheck != DateTime.MinValue
                            ? $"Last: {_lastSuccessfulCheck:yyyy-MM-dd HH:mm:ss}"
                            : "Last: Never";
                    }

                    if (_trayLastAlertItem != null)
                    {
                        _trayLastAlertItem.Text = _lastAlertSent != DateTime.MinValue
                            ? $"Last alert: {_lastAlertSent:yyyy-MM-dd HH:mm:ss}"
                            : "Last alert: -";
                    }

                    if (_trayStartItem != null) _trayStartItem.Enabled = !isMonitoring;
                    if (_trayStopItem != null) _trayStopItem.Enabled = isMonitoring;

                    try
                    {
                        var tooltip = isMonitoring ? "FTP Monitor - Monitoring" : "FTP Monitor - Idle";
                        tooltip += $" | Host: {(string.IsNullOrWhiteSpace(txtHost?.Text) ? "-" : txtHost.Text.Trim())}";
                        tooltip += $" | Processed: {_totalFilesMonitored}";
                        tooltip += $" | Errors: {_errorCount}";

                        // NotifyIcon.Text is limited to 63 characters on Windows.
                        // Truncate on a character boundary.
                        const int MaxTooltip = 63;
                        if (tooltip.Length > MaxTooltip)
                        {
                            tooltip = tooltip.Substring(0, MaxTooltip);
                        }
                        _trayIcon.Text = tooltip;
                    }
                    catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"UpdateTray: tooltip update failed: {ex.Message}"); }
                });
            }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"UpdateTray failed: {ex.Message}"); }
        }

        private void HideToTray()
        {
            try
            {
                Dispatcher.Invoke(() =>
                {
                    Hide();
                    if (_trayIcon != null)
                    {
                        _trayIcon.Visible = true;
                        _trayIcon.BalloonTipTitle = "FTP Monitor";
                        _trayIcon.BalloonTipText = "Application minimized to tray.";
                        // The timeout parameter is ignored by modern Windows; pass a
                        // small value for legacy compatibility.
                        _trayIcon.ShowBalloonTip(1000);
                        _trayIcon.Text = "FTP Monitor - Running in tray (double-click to open)";
                        UpdateTray();
                    }
                });
            }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"HideToTray failed: {ex.Message}"); }
        }

        private void ShowFromTray()
        {
            try
            {
                Dispatcher.Invoke(() =>
                {
                    Show();
                    WindowState = WindowState.Normal;
                    Activate();
                    if (_trayIcon != null) _trayIcon.Visible = false;
                });
            }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"ShowFromTray failed: {ex.Message}"); }
        }
    }
}
