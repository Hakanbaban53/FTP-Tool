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
                    // The tray is small. Load the frame closest to the tray size from icon.ico;
                    // ExtractAssociatedIcon returns only the large frame, which the tray shrinks blurrily.
                    var iconStream = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("icon.ico");
                    if (iconStream != null)
                    {
                        using var buffer = new System.IO.MemoryStream();
                        iconStream.CopyTo(buffer);
                        buffer.Position = 0;
                        _extractedIcon = new System.Drawing.Icon(buffer, System.Windows.Forms.SystemInformation.SmallIconSize);
                    }
                    else if (!string.IsNullOrEmpty(exePath))
                    {
                        _extractedIcon = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
                    }
                    if (_extractedIcon != null) _trayIcon.Icon = _extractedIcon;
                }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"InitializeTray: icon extraction failed: {ex.Message}"); }

                _trayIcon.Visible = false;
                _trayIcon.DoubleClick += (s, e) => ShowFromTray();

                _trayContextMenu = new System.Windows.Forms.ContextMenuStrip();

                // Info group (disabled headers)
                _trayStatusItem = new ToolStripMenuItem(Loc.T("tray.status_none")) { Enabled = false };
                _trayHostItem = new ToolStripMenuItem(Loc.T("tray.host_none")) { Enabled = false };
                _trayProcessedItem = new ToolStripMenuItem(Loc.F("side.processed", 0)) { Enabled = false };
                _trayRemoteItem = new ToolStripMenuItem(Loc.F("side.remote", 0)) { Enabled = false };
                _trayErrorsItem = new ToolStripMenuItem(Loc.F("side.errors", 0)) { Enabled = false };
                _trayLastCheckItem = new ToolStripMenuItem(Loc.T("tray.last_none")) { Enabled = false };
                _trayLastAlertItem = new ToolStripMenuItem(Loc.T("side.last_alert_none")) { Enabled = false };

                _trayContextMenu.Items.Add(_trayStatusItem);
                _trayContextMenu.Items.Add(_trayHostItem);
                _trayContextMenu.Items.Add(_trayProcessedItem);
                _trayContextMenu.Items.Add(_trayRemoteItem);
                _trayContextMenu.Items.Add(_trayErrorsItem);
                _trayContextMenu.Items.Add(_trayLastCheckItem);
                _trayContextMenu.Items.Add(_trayLastAlertItem);

                _trayContextMenu.Items.Add(new ToolStripSeparator());

                var showItem = _trayContextMenu.Items.Add(Loc.T("tray.show"));
                showItem.ToolTipText = Loc.T("tray.restore_tip");
                showItem.Click += (s, e) => ShowFromTray();

                _trayStartItem = new ToolStripMenuItem(Loc.T("tray.start"))
                {
                    ToolTipText = Loc.T("tray.begin_tip")
                };
                _trayStartItem.Click += (s, e) => Dispatcher.Invoke(() => BtnStart_Click(this, new RoutedEventArgs()));
                _trayContextMenu.Items.Add(_trayStartItem);

                _trayStopItem = new ToolStripMenuItem(Loc.T("tray.stop"))
                {
                    ToolTipText = Loc.T("tray.stop_tip")
                };
                _trayStopItem.Click += (s, e) => Dispatcher.Invoke(() => BtnStop_Click(this, new RoutedEventArgs()));
                _trayContextMenu.Items.Add(_trayStopItem);

                _trayContextMenu.Items.Add(new ToolStripSeparator());
                var exitItem = _trayContextMenu.Items.Add(Loc.T("tray.exit"));
                exitItem.ToolTipText = Loc.T("tray.exit_tip");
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
                    if (_trayStatusItem != null) _trayStatusItem.Text = isMonitoring ? Loc.T("tray.status_monitoring") : Loc.T("tray.status_stopped");

                    if (_trayHostItem != null)
                    {
                        var host = string.IsNullOrWhiteSpace(txtHost?.Text) ? "-" : txtHost.Text.Trim();
                        _trayHostItem.Text = Loc.F("tray.host", host);
                    }

                    if (_trayProcessedItem != null) _trayProcessedItem.Text = Loc.F("side.processed", _totalFilesMonitored);
                    if (_trayRemoteItem != null) _trayRemoteItem.Text = Loc.F("side.remote", _currentFilesInRemote);
                    if (_trayErrorsItem != null) _trayErrorsItem.Text = Loc.F("side.errors", _errorCount);

                    if (_trayLastCheckItem != null)
                    {
                        _trayLastCheckItem.Text = _lastSuccessfulCheck != DateTime.MinValue
                            ? Loc.F("side.last", _lastSuccessfulCheck.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture))
                            : Loc.T("side.last_never");
                    }

                    if (_trayLastAlertItem != null)
                    {
                        _trayLastAlertItem.Text = _lastAlertSent != DateTime.MinValue
                            ? Loc.F("side.last_alert", _lastAlertSent.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture))
                            : Loc.T("side.last_alert_none");
                    }

                    if (_trayStartItem != null) _trayStartItem.Enabled = !isMonitoring;
                    if (_trayStopItem != null) _trayStopItem.Enabled = isMonitoring;

                    try
                    {
                        var tooltip = isMonitoring ? Loc.T("tray.tip_monitoring") : Loc.T("tray.tip_stopped");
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
                        _trayIcon.BalloonTipText = Loc.T("tray.minimized");
                        // The timeout parameter is ignored by modern Windows; pass a
                        // small value for legacy compatibility.
                        _trayIcon.ShowBalloonTip(1000);
                        _trayIcon.Text = Loc.T("tray.running");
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
