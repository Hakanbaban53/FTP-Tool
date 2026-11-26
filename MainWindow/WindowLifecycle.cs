using FTP_Tool.Models;
using FTP_Tool.Services;
using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using MessageBox = System.Windows.MessageBox;

namespace FTP_Tool
{
    // Window lifecycle: Loaded, Closing, autostart wiring. See MainWindow.xaml.cs
    // for the rest of the partial class.
    public partial class MainWindow
    {
        private ObservableCollection<IntervalItem> _workShifts = new();
        private ObservableCollection<IntervalItem> _excludedIntervals = new();

        // Guard against double-Loaded wiring. WPF fires Loaded every time a
        // window is shown after being hidden, and without this guard every
        // checkbox/radio handler would be re-subscribed on each show.
        private bool _handlersWired;

        private async void MainWindow_Loaded(object? sender, RoutedEventArgs e)
        {
            // Load settings first
            try
            {
                _settings = await _settingsService.LoadAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Log($"Failed to load settings, using defaults: {ex.Message}", LogLevel.Warning);
                _settings = new Models.AppSettings();
            }

            // Initialize logging service (best-effort)
            try
            {
                _loggingService = new LoggingService(_logFilePath, _settings);
            }
            catch (Exception ex)
            {
                Log($"Failed to initialize logging service: {ex.Message}", LogLevel.Warning);
            }

            // Apply FTP options and forward ftp logging
            try
            {
                _ftpService.ApplyOptions(_settings.ConnectionTimeoutSeconds, _settings.MaxRetryAttempts, _settings.UsePassiveMode);
                _ftpService.Logger = (msg, lvl) => Log(msg, lvl);
            }
            catch (Exception ex)
            {
                Log($"Failed to apply FTP options: {ex.Message}", LogLevel.Warning);
            }

            // Populate common UI fields from settings
            try
            {
                txtHost.Text = _settings.Host ?? string.Empty;
                txtPort.Text = (_settings.Port > 0) ? _settings.Port.ToString() : "21";
                txtUsername.Text = _settings.Username ?? string.Empty;
                txtRemoteFolder.Text = string.IsNullOrWhiteSpace(_settings.RemoteFolder) ? "/" : _settings.RemoteFolder!;
                txtLocalFolder.Text = _settings.LocalFolder ?? string.Empty;
                txtInterval.Text = (_settings.IntervalSeconds > 0) ? _settings.IntervalSeconds.ToString() : "30";
                chkDeleteAfterDownload.IsChecked = _settings.DeleteAfterDownload;

                chkLogToFile.IsChecked = _settings.LogToFile;
                try { chkAutoStart.IsChecked = _settings.StartWithWindows; } catch { }

                try
                {
                    if (cmbStartupMode != null)
                        cmbStartupMode.SelectedIndex = _settings.StartMinimizedOnStartup ? 1 : 0;
                }
                catch (Exception ex) { Log($"cmbStartupMode init failed: {ex.Message}", LogLevel.Debug); }

                chkMinimizeToTray.IsChecked = _settings.MinimizeToTray;
                try { chkStartMonitoringOnLaunch.IsChecked = _settings.StartMonitoringOnLaunch; } catch { }

                // advanced
                txtConnectionTimeout.Text = _settings.ConnectionTimeoutSeconds.ToString();
                txtMaxRetries.Text = _settings.MaxRetryAttempts.ToString();
                chkUsePassiveMode.IsChecked = _settings.UsePassiveMode;
                txtLogRetentionDays.Text = _settings.LogRetentionDays.ToString();

                // logging
                if (!string.IsNullOrWhiteSpace(_settings.MinimumLogLevel))
                {
                    foreach (var item in cmbMinimumLogLevel.Items)
                    {
                        if (item is ComboBoxItem cbi && string.Equals(cbi.Content?.ToString(), _settings.MinimumLogLevel, StringComparison.OrdinalIgnoreCase))
                        {
                            cmbMinimumLogLevel.SelectedItem = item;
                            break;
                        }
                    }
                }

                txtMaxLogLines.Text = _settings.MaxLogLines.ToString();
            }
            catch (Exception ex) { Log($"UI field population failed: {ex.Message}", LogLevel.Warning); }

            // Apply theme from settings (before UI fully shown)
            try
            {
                var themeStr = string.IsNullOrWhiteSpace(_settings.Theme) ? "Light" : _settings.Theme;
                var themeEnum = string.Equals(themeStr, "System", StringComparison.OrdinalIgnoreCase) ? ThemeService.Theme.System
                              : string.Equals(themeStr, "Dark", StringComparison.OrdinalIgnoreCase) ? ThemeService.Theme.Dark
                              : ThemeService.Theme.Light;
                ThemeService.ApplyTheme(themeEnum);

                // update combobox selection if present. CRITICAL: do this AFTER
                // applying the theme — earlier code set SelectedIndex, then later
                // cleared-and-re-added the items which reset selection to 0 and
                // clobbered the user's saved choice.
                try
                {
                    if (cmbTheme != null)
                    {
                        if (string.Equals(themeStr, "System", StringComparison.OrdinalIgnoreCase)) cmbTheme.SelectedIndex = 2;
                        else if (string.Equals(themeStr, "Dark", StringComparison.OrdinalIgnoreCase)) cmbTheme.SelectedIndex = 1;
                        else cmbTheme.SelectedIndex = 0;
                    }
                }
                catch (Exception ex) { Log($"cmbTheme selection failed: {ex.Message}", LogLevel.Debug); }
            }
            catch (Exception ex) { Log($"Theme apply failed: {ex.Message}", LogLevel.Warning); }

            // Load saved FTP password from credential store (best-effort)
            try
            {
                var cred = Services.CredentialService.Load(_settings.Host ?? string.Empty, _settings.Username ?? string.Empty, "ftp");
                if (cred.HasValue && !string.IsNullOrEmpty(cred.Value.Password)) txtPassword.Password = cred.Value.Password;
            }
            catch (Exception ex) { Log($"Load FTP credential failed: {ex.Message}", LogLevel.Debug); }

            // Load email related settings and alert settings FIRST (before wiring handlers)
            try
            {
                txtSmtpHost.Text = _settings.SmtpHost ?? string.Empty;
                txtSmtpPort.Text = _settings.SmtpPort.ToString();
                chkSmtpSsl.IsChecked = _settings.SmtpEnableSsl;
                txtSmtpUser.Text = _settings.SmtpUsername ?? string.Empty;

                try
                {
                    var smtpCred = Services.CredentialService.Load(_settings.SmtpHost ?? string.Empty, _settings.SmtpUsername ?? string.Empty, "smtp");
                    if (smtpCred.HasValue) txtSmtpPass.Password = smtpCred.Value.Password ?? string.Empty;
                }
                catch (Exception ex) { Log($"Load SMTP credential failed: {ex.Message}", LogLevel.Debug); }

                txtEmailFrom.Text = _settings.EmailFrom ?? string.Empty;
                LoadRecipientsFromSettings();

                // Load editable alert templates
                try
                {
                    if (txtAlertEmailSubjectTemplate != null) txtAlertEmailSubjectTemplate.Text = _settings.AlertEmailSubjectTemplate ?? string.Empty;
                    if (txtAlertEmailBodyTemplate != null) txtAlertEmailBodyTemplate.Text = _settings.AlertEmailBodyTemplate ?? string.Empty;
                }
                catch (Exception ex) { Log($"Alert template load failed: {ex.Message}", LogLevel.Debug); }

                // Weekday selections
                try
                {
                    var days = (_settings.AlertWeekdays ?? string.Empty).Split(s_listSeparators, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim());
                    chkMon.IsChecked = days.Contains("Mon");
                    chkTue.IsChecked = days.Contains("Tue");
                    chkWed.IsChecked = days.Contains("Wed");
                    chkThu.IsChecked = days.Contains("Thu");
                    chkFri.IsChecked = days.Contains("Fri");
                    chkSat.IsChecked = days.Contains("Sat");
                    chkSun.IsChecked = days.Contains("Sun");
                }
                catch (Exception ex) { Log($"Weekday load failed: {ex.Message}", LogLevel.Debug); }

                txtAlertThreshold.Text = (_settings.AlertThresholdMinutes > 0 ? _settings.AlertThresholdMinutes : 15).ToString();

                // CRITICAL: Load alert states BEFORE ApplyAlertUiState is called
                if (chkAlertsEnabled != null) chkAlertsEnabled.IsChecked = _settings.AlertsEnabled;
                if (chkAlertAlways != null) chkAlertAlways.IsChecked = _settings.AlertAlways;
                if (chkAllDay != null) chkAllDay.IsChecked = _settings.AllDay;
                if (chkUseMultiShift != null) chkUseMultiShift.IsChecked = _settings.UseMultiShift;
                if (chkSendDownloadAlerts != null) chkSendDownloadAlerts.IsChecked = _settings.SendDownloadAlerts;
                if (chkSendAlertsWhenNotMonitoring != null) chkSendAlertsWhenNotMonitoring.IsChecked = _settings.SendAlertsWhenNotMonitoring;

                // Multi-shift UI population (load data AND set checkbox state)
                _workShifts = new ObservableCollection<IntervalItem>();
                if (!string.IsNullOrWhiteSpace(_settings.WorkShifts))
                {
                    var parts = _settings.WorkShifts.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim());
                    foreach (var p in parts) _workShifts.Add(IntervalItem.ParseFromString(p));
                }
                dgWorkShifts.ItemsSource = _workShifts;

                _excludedIntervals = new ObservableCollection<IntervalItem>();
                if (!string.IsNullOrWhiteSpace(_settings.ExcludedIntervals))
                {
                    var parts = _settings.ExcludedIntervals.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim());
                    foreach (var p in parts) _excludedIntervals.Add(IntervalItem.ParseFromString(p));
                }
                dgExcluded.ItemsSource = _excludedIntervals;
            }
            catch (Exception ex) { Log($"Alert/email UI load failed: {ex.Message}", LogLevel.Warning); }

            // Wire handlers ONCE per window instance — even if Loaded fires again
            // after a hide/show cycle.
            if (!_handlersWired)
            {
                _handlersWired = true;
                try { WireUiHandlers(); }
                catch (Exception ex) { Log($"WireUiHandlers failed: {ex.Message}", LogLevel.Warning); }
            }

            // Final initialization steps
            try
            {
                PopulateSavedCredentialsList();

                UpdateResponsiveSidebar();
                ClearLogIfNeeded();
                UpdateSidebarStatus(false);
                UpdateSidebarStats();

                // Start log flush timer
                _logFlushTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
                _logFlushTimer.Tick += (s, ev) => FlushPendingLogs();
                _logFlushTimer.Start();

                // Initialize background alert timer (checks every minute). Tick
                // is dispatched to an async helper so unobserved exceptions do not
                // crash the app (the previous code used an async void lambda).
                _alertTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };
                _alertTimer.Tick += (s, ev) => { _ = OnAlertTimerTickAsync(); };
                _alertTimer.Start();
                // Note: the timer always runs; OnAlertTimerTickAsync decides whether
                // to actually evaluate alerts based on SendAlertsWhenNotMonitoring.

                // Restore last page without animation
                try
                {
                    var page = string.IsNullOrWhiteSpace(_settings?.LastPage) ? "Monitor" : (_settings.LastPage ?? "Monitor");
                    ShowPage(page, animate: false);
                }
                catch (Exception ex) { Log($"Restore last page failed: {ex.Message}", LogLevel.Debug); }

                _isLoaded = true;

                // Auto-start monitoring if requested and inputs valid
                try
                {
                    if (_settings != null && _settings.StartMonitoringOnLaunch && ValidateInputs())
                    {
                        BtnStart_Click(this, new RoutedEventArgs());
                    }
                }
                catch (Exception ex) { Log($"Failed to auto-start monitoring: {ex.Message}", LogLevel.Error); }

                // Handle startup args
                try
                {
                    var args = Environment.GetCommandLineArgs();
                    bool startedFromRun = args.Any(a => string.Equals(a, "--startup", StringComparison.OrdinalIgnoreCase) || string.Equals(a, "/startup", StringComparison.OrdinalIgnoreCase));
                    bool minimized = args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
                    if (startedFromRun && _settings != null && (_settings.StartMinimizedOnStartup || minimized)) HideToTray();
                }
                catch (Exception ex) { Log($"Startup arg handling failed: {ex.Message}", LogLevel.Debug); }
            }
            catch (Exception ex) { Log($"Final init failed: {ex.Message}", LogLevel.Warning); }
        }

        /// <summary>
        /// Tick handler for the 1-minute alert timer. Decides whether to evaluate
        /// alerts and guards against re-entry if the previous tick is still
        /// awaiting a slow SMTP send.
        /// </summary>
        private async Task OnAlertTimerTickAsync()
        {
            // Re-entrancy guard: skip if a previous tick is still in flight.
            if (Interlocked.CompareExchange(ref _alertInFlight, 1, 0) != 0) return;
            try
            {
                if (_settings?.SendAlertsWhenNotMonitoring == true && !IsMonitoringActive)
                {
                    await MaybeSendNoDownloadAlertAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Log($"Alert timer error: {ex.Message}", LogLevel.Debug);
            }
            finally
            {
                Interlocked.Exchange(ref _alertInFlight, 0);
            }
        }

        /// <summary>
        /// Subscribe to all checkbox/combobox/textbox change events. Called once
        /// per window instance via the <see cref="_handlersWired"/> guard.
        /// </summary>
        private void WireUiHandlers()
        {
            // Auto start handlers
            if (chkAutoStart != null)
            {
                chkAutoStart.Checked += (s, ev) => { _settings.StartWithWindows = true; _ = SaveSettingsAsync(); EnableAutoStart(); if (cmbStartupMode != null) cmbStartupMode.IsEnabled = true; };
                chkAutoStart.Unchecked += (s, ev) => { _settings.StartWithWindows = false; _ = SaveSettingsAsync(); DisableAutoStart(); if (cmbStartupMode != null) cmbStartupMode.IsEnabled = false; };
            }

            if (cmbStartupMode != null)
            {
                // Only re-write the Run key when autostart is actually on. Previous
                // code rewrote the key on every SelectionChanged, leaving a stale
                // entry when autostart was disabled.
                cmbStartupMode.SelectionChanged += (s, ev) =>
                {
                    _settings.StartMinimizedOnStartup = cmbStartupMode.SelectedIndex == 1;
                    _ = SaveSettingsAsync();
                    if (chkAutoStart?.IsChecked == true) EnableAutoStart();
                };
            }

            chkMinimizeToTray.Checked += (s, ev) => { _settings.MinimizeToTray = true; _ = SaveSettingsAsync(); };
            chkMinimizeToTray.Unchecked += (s, ev) => { _settings.MinimizeToTray = false; _ = SaveSettingsAsync(); };

            chkStartMonitoringOnLaunch.Checked += (s, ev) => { _settings.StartMonitoringOnLaunch = true; _ = SaveSettingsAsync(); };
            chkStartMonitoringOnLaunch.Unchecked += (s, ev) => { _settings.StartMonitoringOnLaunch = false; _ = SaveSettingsAsync(); };

            // Advanced options
            txtConnectionTimeout.LostFocus += (s, ev) =>
            {
                if (int.TryParse(txtConnectionTimeout.Text, out var val))
                {
                    _settings.ConnectionTimeoutSeconds = Math.Max(1, val);
                    _ftpService.ApplyOptions(_settings.ConnectionTimeoutSeconds, _settings.MaxRetryAttempts, _settings.UsePassiveMode);
                    _ = SaveSettingsAsync();
                }
                else { txtConnectionTimeout.Text = _settings.ConnectionTimeoutSeconds.ToString(); }
            };

            // Theme selection — do NOT clear+re-add items here, XAML already
            // declares them. Just subscribe to SelectionChanged.
            if (cmbTheme != null)
            {
                cmbTheme.SelectionChanged += (s, ev) =>
                {
                    try
                    {
                        if (cmbTheme.SelectedItem is ComboBoxItem cbi)
                        {
                            var theme = cbi.Content?.ToString() ?? "Light";
                            _settings.Theme = theme;
                            _ = SaveSettingsAsync();
                            var themeEnum = string.Equals(theme, "System", StringComparison.OrdinalIgnoreCase) ? ThemeService.Theme.System
                                          : string.Equals(theme, "Dark", StringComparison.OrdinalIgnoreCase) ? ThemeService.Theme.Dark
                                          : ThemeService.Theme.Light;
                            ThemeService.ApplyTheme(themeEnum);
                        }
                    }
                    catch (Exception ex) { Log($"Theme change failed: {ex.Message}", LogLevel.Debug); }
                };
            }

            txtMaxRetries.LostFocus += (s, ev) =>
            {
                if (int.TryParse(txtMaxRetries.Text, out var val))
                {
                    _settings.MaxRetryAttempts = Math.Max(0, val);
                    _ftpService.ApplyOptions(_settings.ConnectionTimeoutSeconds, _settings.MaxRetryAttempts, _settings.UsePassiveMode);
                    _ = SaveSettingsAsync();
                }
                else { txtMaxRetries.Text = _settings.MaxRetryAttempts.ToString(); }
            };

            chkUsePassiveMode.Checked += (s, ev) => { _settings.UsePassiveMode = true; _ftpService.ApplyOptions(_settings.ConnectionTimeoutSeconds, _settings.MaxRetryAttempts, _settings.UsePassiveMode); _ = SaveSettingsAsync(); };
            chkUsePassiveMode.Unchecked += (s, ev) => { _settings.UsePassiveMode = false; _ftpService.ApplyOptions(_settings.ConnectionTimeoutSeconds, _settings.MaxRetryAttempts, _settings.UsePassiveMode); _ = SaveSettingsAsync(); };

            txtLogRetentionDays.LostFocus += (s, ev) =>
            {
                if (int.TryParse(txtLogRetentionDays.Text, out var val))
                {
                    _settings.LogRetentionDays = Math.Max(1, val);
                    _loggingService?.ApplySettings(_logFilePath, _settings);
                    _ = SaveSettingsAsync();
                }
                else { txtLogRetentionDays.Text = _settings.LogRetentionDays.ToString(); }
            };

            // Logging handlers
            chkLogToFile.Checked += (s, ev) => { _settings.LogToFile = true; _loggingService?.ApplySettings(_logFilePath, _settings); _ = SaveSettingsAsync(); };
            chkLogToFile.Unchecked += (s, ev) => { _settings.LogToFile = false; _loggingService?.ApplySettings(_logFilePath, _settings); _ = SaveSettingsAsync(); };

            cmbMinimumLogLevel.SelectionChanged += (s, ev) =>
            {
                if (cmbMinimumLogLevel.SelectedItem is ComboBoxItem selected)
                {
                    _settings.MinimumLogLevel = selected.Content?.ToString() ?? "Info";
                    _loggingService?.ApplySettings(_logFilePath, _settings);
                    _ = SaveSettingsAsync();
                }
            };

            txtMaxLogLines.LostFocus += (s, ev) =>
            {
                if (int.TryParse(txtMaxLogLines.Text, out var maxLines))
                {
                    _settings.MaxLogLines = Math.Max(0, maxLines);
                    _ = SaveSettingsAsync();
                }
                else { txtMaxLogLines.Text = _settings.MaxLogLines.ToString(); }
            };

            // Credentials list actions
            btnRefreshCredentials.Click += (s, ev) => BtnRefreshCredentials_Click(s, ev);
            btnDeleteCredential.Click += (s, ev) => BtnDeleteSavedCredential_Click(s, ev);

            // Recipient management
            btnAddRecipient.Click += (s, ev) => BtnAddRecipient_Click(s, ev);
            btnRemoveRecipient.Click += (s, ev) => BtnRemoveRecipient_Click(s, ev);

            // Template persistence handlers
            if (txtAlertEmailSubjectTemplate != null)
            {
                txtAlertEmailSubjectTemplate.LostFocus += (s, ev) =>
                {
                    _settings.AlertEmailSubjectTemplate = txtAlertEmailSubjectTemplate.Text;
                    _ = SaveSettingsAsync();
                };
            }
            if (txtAlertEmailBodyTemplate != null)
            {
                txtAlertEmailBodyTemplate.LostFocus += (s, ev) =>
                {
                    _settings.AlertEmailBodyTemplate = txtAlertEmailBodyTemplate.Text;
                    _ = SaveSettingsAsync();
                };
            }

            // Weekday changes persist
            void persist() => PersistWeekdays();
            if (chkMon != null) { chkMon.Checked += (s, ev) => persist(); chkMon.Unchecked += (s, ev) => persist(); }
            if (chkTue != null) { chkTue.Checked += (s, ev) => persist(); chkTue.Unchecked += (s, ev) => persist(); }
            if (chkWed != null) { chkWed.Checked += (s, ev) => persist(); chkWed.Unchecked += (s, ev) => persist(); }
            if (chkThu != null) { chkThu.Checked += (s, ev) => persist(); chkThu.Unchecked += (s, ev) => persist(); }
            if (chkFri != null) { chkFri.Checked += (s, ev) => persist(); chkFri.Unchecked += (s, ev) => persist(); }
            if (chkSat != null) { chkSat.Checked += (s, ev) => persist(); chkSat.Unchecked += (s, ev) => persist(); }
            if (chkSun != null) { chkSun.Checked += (s, ev) => persist(); chkSun.Unchecked += (s, ev) => persist(); }

            // Alerts master switches
            if (chkAlertsEnabled != null)
            {
                chkAlertsEnabled.Checked += (s, ev) => { _settings.AlertsEnabled = true; _ = SaveSettingsAsync(); ApplyAlertUiState(); };
                chkAlertsEnabled.Unchecked += (s, ev) => { _settings.AlertsEnabled = false; _ = SaveSettingsAsync(); ApplyAlertUiState(); };
            }

            // AlertAlways (24/7) - when checked, clear other modes
            if (chkAlertAlways != null)
            {
                chkAlertAlways.Checked += (s, ev) =>
                {
                    _settings.AlertAlways = true;
                    if (chkAllDay != null) chkAllDay.IsChecked = false;
                    if (chkUseMultiShift != null) chkUseMultiShift.IsChecked = false;
                    _settings.AlertsEnabled = true;
                    if (chkAlertsEnabled != null) chkAlertsEnabled.IsChecked = true;
                    _ = SaveSettingsAsync();
                    ApplyAlertUiState();
                };
                chkAlertAlways.Unchecked += (s, ev) => { _settings.AlertAlways = false; _ = SaveSettingsAsync(); ApplyAlertUiState(); };
            }

            // All-day handlers
            if (chkAllDay != null)
            {
                chkAllDay.Checked += (s, ev) =>
                {
                    _settings.AllDay = true;
                    if (chkAlertAlways != null) chkAlertAlways.IsChecked = false;
                    if (chkUseMultiShift != null) chkUseMultiShift.IsChecked = false;
                    _ = SaveSettingsAsync();
                    ApplyAlertUiState();
                };
                chkAllDay.Unchecked += (s, ev) => { _settings.AllDay = false; _ = SaveSettingsAsync(); ApplyAlertUiState(); };
            }

            // Multi-shift mode handlers
            if (chkUseMultiShift != null)
            {
                chkUseMultiShift.Checked += (s, ev) =>
                {
                    _settings.UseMultiShift = true;
                    if (chkAlertAlways != null) chkAlertAlways.IsChecked = false;
                    if (chkAllDay != null) chkAllDay.IsChecked = false;
                    _ = SaveSettingsAsync();
                    ApplyAlertUiState();
                };
                chkUseMultiShift.Unchecked += (s, ev) => { _settings.UseMultiShift = false; _ = SaveSettingsAsync(); ApplyAlertUiState(); };
            }

            // Send-downloads checkbox handlers
            if (chkSendDownloadAlerts != null)
            {
                chkSendDownloadAlerts.Checked += (s, ev) => { _settings.SendDownloadAlerts = true; _ = SaveSettingsAsync(); ApplyAlertUiState(); };
                chkSendDownloadAlerts.Unchecked += (s, ev) => { _settings.SendDownloadAlerts = false; _ = SaveSettingsAsync(); ApplyAlertUiState(); };
            }

            // Send alerts when not monitoring handlers
            if (chkSendAlertsWhenNotMonitoring != null)
            {
                chkSendAlertsWhenNotMonitoring.Checked += (s, ev) => { _settings.SendAlertsWhenNotMonitoring = true; _ = SaveSettingsAsync(); };
                chkSendAlertsWhenNotMonitoring.Unchecked += (s, ev) => { _settings.SendAlertsWhenNotMonitoring = false; _ = SaveSettingsAsync(); };
            }

            // Persist alert threshold on focus loss
            if (txtAlertThreshold != null)
            {
                txtAlertThreshold.LostFocus += (s, ev) =>
                {
                    if (int.TryParse(txtAlertThreshold.Text, out var val))
                    {
                        _settings.AlertThresholdMinutes = Math.Max(1, val);
                        _ = SaveSettingsAsync();
                    }
                    else { txtAlertThreshold.Text = (_settings.AlertThresholdMinutes > 0 ? _settings.AlertThresholdMinutes : 15).ToString(); }
                };
            }

            // Final initialization step for alerts UI
            ApplyAlertUiState();
        }

        /// <summary>
        /// Window_Closing: if minimize-to-tray is on, cancel close and hide instead.
        /// Otherwise perform the (async) shutdown sequence. The shutdown is awaited
        /// by cancelling the close and re-issuing Close() once cleanup completes.
        /// </summary>
        /// <remarks>
        /// The previous implementation fire-and-forget <c>_ = MainWindow_ClosingAsync()</c>,
        /// which let the process exit before FTP connections were disposed and
        /// settings were saved — a direct cause of the user-reported "FTP installer
        /// crash" symptom.
        /// </remarks>
        // _isShuttingDown is latched true once real shutdown begins so the
        // re-entrant Close()/Shutdown() call from MainWindow_ClosingAsync cannot
        // re-enter the cleanup path.
        private bool _isShuttingDown;

        private async void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            // Re-entry guard for the Close()/Shutdown() we issue ourselves at the
            // end of MainWindow_ClosingAsync.
            if (_isShuttingDown) return;

            // If minimize to tray is enabled, cancel close and hide instead
            if (!_suppressHideOnClose && _settings.MinimizeToTray && WindowState != WindowState.Minimized)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }

            // Perform the real shutdown. Cancel this Close so the window stays
            // alive long enough for the async cleanup to finish; then call
            // Shutdown() once cleanup is done (Shutdown will close the window
            // and re-enter Window_Closing, which the _isShuttingDown guard
            // above will short-circuit).
            e.Cancel = true;
            _isShuttingDown = true;
            try
            {
                await MainWindow_ClosingAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Log($"Shutdown cleanup failed: {ex.Message}", LogLevel.Error);
            }
            finally
            {
                try { System.Windows.Application.Current.Shutdown(); }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"Shutdown failed: {ex.Message}"); }
            }
        }

        private async Task MainWindow_ClosingAsync()
        {
            // Save current settings from UI
            try
            {
                if (_settings.AlertThresholdMinutes >= 1 && int.TryParse(txtAlertThreshold.Text, out var t))
                {
                    _settings.AlertThresholdMinutes = Math.Max(1, t);
                }

                _settings.Host = txtHost.Text.Trim();
                _settings.Port = int.TryParse(txtPort.Text, out var p) ? p : 21;
                _settings.Username = txtUsername.Text.Trim();
                _settings.RemoteFolder = txtRemoteFolder.Text.Trim();
                _settings.LocalFolder = txtLocalFolder.Text.Trim();
                _settings.IntervalSeconds = int.TryParse(txtInterval.Text, out var s) ? s : 30;
                _settings.DeleteAfterDownload = chkDeleteAfterDownload.IsChecked == true;
                _settings.WindowWidth = Width;
                _settings.WindowHeight = Height;

                _settings.LogToFile = chkLogToFile.IsChecked == true;
                _settings.StartMonitoringOnLaunch = chkStartMonitoringOnLaunch?.IsChecked == true;

                if (this.FindName("chkAutoStart") is System.Windows.Controls.CheckBox autoCb)
                    _settings.StartWithWindows = autoCb.IsChecked == true;

                if (this.FindName("cmbStartupMode") is System.Windows.Controls.ComboBox cmb)
                    _settings.StartMinimizedOnStartup = cmb.SelectedIndex == 1;

                if (cmbMinimumLogLevel.SelectedItem is ComboBoxItem selected)
                    _settings.MinimumLogLevel = selected.Content?.ToString() ?? "Info";

                if (int.TryParse(txtMaxLogLines.Text, out var maxLines))
                    _settings.MaxLogLines = Math.Max(0, maxLines);

                if (int.TryParse(txtConnectionTimeout.Text, out var timeout))
                    _settings.ConnectionTimeoutSeconds = Math.Max(1, timeout);
                if (int.TryParse(txtMaxRetries.Text, out var retries))
                    _settings.MaxRetryAttempts = Math.Max(0, retries);
                _settings.UsePassiveMode = chkUsePassiveMode.IsChecked == true;
                if (int.TryParse(txtLogRetentionDays.Text, out var days))
                    _settings.LogRetentionDays = Math.Max(1, days);

                _settings.AlertsEnabled = chkAlertsEnabled?.IsChecked == true;
                _settings.AlertAlways = chkAlertAlways?.IsChecked == true;
                _settings.SendDownloadAlerts = chkSendDownloadAlerts?.IsChecked == true;
                _settings.SendAlertsWhenNotMonitoring = chkSendAlertsWhenNotMonitoring?.IsChecked == true;

                _settings.AlertEmailSubjectTemplate = txtAlertEmailSubjectTemplate?.Text ?? _settings.AlertEmailSubjectTemplate;
                _settings.AlertEmailBodyTemplate = txtAlertEmailBodyTemplate?.Text ?? _settings.AlertEmailBodyTemplate;

                _settings.AllDay = chkAllDay?.IsChecked == true;
                _settings.UseMultiShift = chkUseMultiShift?.IsChecked == true;

                if (_workShifts != null)
                {
                    _settings.WorkShifts = string.Join(';', _workShifts.Select(i => i.IntervalString));
                }
                if (_excludedIntervals != null)
                {
                    _settings.ExcludedIntervals = string.Join(';', _excludedIntervals.Select(i => i.IntervalString));
                }

                await _settingsService.SaveAsync(_settings).ConfigureAwait(true);

                try { Services.CredentialService.Save(_settings.Host ?? string.Empty, _settings.Username ?? string.Empty, txtPassword.Password ?? string.Empty, "ftp"); }
                catch (Exception ex) { Log($"Save FTP credential on close failed: {ex.Message}", LogLevel.Debug); }
            }
            catch (Exception ex)
            {
                Log($"Settings save on shutdown failed: {ex.Message}", LogLevel.Error);
            }

            // Stop the log flush timer first so it does not race with the logging
            // service disposal.
            try { if (_logFlushTimer != null) { _logFlushTimer.Stop(); _logFlushTimer = null; } } catch { }

            // Stop the alert timer.
            try { if (_alertTimer != null) { _alertTimer.Stop(); _alertTimer = null; } } catch { }

            // Cancel monitoring FIRST so the background loop releases the FTP
            // service BEFORE we dispose it. Old code disposed FTP first, then
            // cancelled — guaranteed ObjectDisposedException race.
            await StopMonitoringAsync("Shutting down").ConfigureAwait(true);

            // Dispose FTP service. Use DisposeAsync (non-blocking) — CA1849.
            try { if (_ftpService != null) await _ftpService.DisposeAsync().ConfigureAwait(true); }
            catch (Exception ex) { Log($"FtpService dispose failed: {ex.Message}", LogLevel.Debug); }

            // Dispose logging service.
            try { _loggingService?.Dispose(); } catch (Exception ex) { Log($"LoggingService dispose failed: {ex.Message}", LogLevel.Debug); }

            // Dispose tray icon AND its context menu / icon handles.
            try { DisposeTray(); } catch (Exception ex) { Log($"Tray dispose failed: {ex.Message}", LogLevel.Debug); }
        }

        // Add/Remove Run registry entries to enable start-with-windows
        private void EnableAutoStart()
        {
            const string runKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
            const string runValueName = "FTP_Tool";

            try
            {
                // `using var` so the key is disposed even if SetValue throws.
                using var runKey = Registry.CurrentUser.OpenSubKey(runKeyPath, true);
                if (runKey == null) return;

                var entryPath = ProcessExecutablePathFallback();
                if (string.IsNullOrEmpty(entryPath)) return;

                var args = "--startup" + (_settings.StartMinimizedOnStartup ? " --minimized" : string.Empty);
                var value = $"\"{entryPath}\" {args}";

                runKey.SetValue(runValueName, value, RegistryValueKind.String);
            }
            catch (Exception ex)
            {
                Log($"EnableAutoStart failed: {ex.Message}", LogLevel.Warning);
            }
        }

        private static void DisableAutoStart()
        {
            const string runKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
            const string runValueName = "FTP_Tool";

            try
            {
                using var runKey = Registry.CurrentUser.OpenSubKey(runKeyPath, true);
                if (runKey == null) return;
                try { runKey.DeleteValue(runValueName, false); }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"DisableAutoStart: DeleteValue failed: {ex.Message}"); }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"DisableAutoStart failed: {ex.Message}");
            }
        }

        private static string ProcessExecutablePathFallback()
        {
            try
            {
                using var p = Process.GetCurrentProcess();
                return p.MainModule?.FileName ?? string.Empty;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"ProcessExecutablePathFallback failed: {ex.Message}");
                return string.Empty;
            }
        }

        // XAML Click handlers - delegate to core implementations.
        private void BtnRemoveWorkShift_Click(object sender, RoutedEventArgs e) => BtnRemoveWorkShift_Click_Core();

        private void BtnRemoveExcludedInterval_Click(object sender, RoutedEventArgs e) => BtnRemoveExcludedInterval_Click_Core();

        private void BtnRemoveWorkShift_Click_Core()
        {
            try
            {
                if (dgWorkShifts.SelectedItem is IntervalItem it)
                {
                    _workShifts.Remove(it);
                    PersistWorkShifts();
                }
            }
            catch (Exception ex) { Log($"RemoveWorkShift error: {ex.Message}", LogLevel.Debug); }
        }

        private void BtnRemoveExcludedInterval_Click_Core()
        {
            try
            {
                if (dgExcluded.SelectedItem is IntervalItem it)
                {
                    _excludedIntervals.Remove(it);
                    PersistExcludedIntervals();
                }
            }
            catch (Exception ex) { Log($"RemoveExcludedInterval error: {ex.Message}", LogLevel.Debug); }
        }

        // RowEditEnding handlers for inline validation and persistence
        private void DgWorkShifts_RowEditEnding(object? sender, DataGridRowEditEndingEventArgs e)
        {
            if (e.EditAction != DataGridEditAction.Commit) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (e.Row.Item is IntervalItem item)
                {
                    if (!item.IsValid())
                    {
                        MessageBox.Show("Invalid interval. Please use HH:mm format for start and end.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    if (string.IsNullOrWhiteSpace(item.Start) && string.IsNullOrWhiteSpace(item.End))
                    {
                        _workShifts.Remove(item);
                    }
                    PersistWorkShifts();
                }
            }));
        }

        private void DgExcluded_RowEditEnding(object? sender, DataGridRowEditEndingEventArgs e)
        {
            if (e.EditAction != DataGridEditAction.Commit) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (e.Row.Item is IntervalItem item)
                {
                    if (!item.IsValid())
                    {
                        MessageBox.Show("Invalid interval. Please use HH:mm format for start and end.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    if (string.IsNullOrWhiteSpace(item.Start) && string.IsNullOrWhiteSpace(item.End))
                    {
                        _excludedIntervals.Remove(item);
                    }
                    PersistExcludedIntervals();
                }
            }));
        }

        // Persist helpers
        private void PersistWorkShifts()
        {
            try
            {
                _settings.WorkShifts = string.Join(';', _workShifts.Select(i => i.IntervalString));
                _ = SaveSettingsAsync();
            }
            catch (Exception ex) { Log($"PersistWorkShifts failed: {ex.Message}", LogLevel.Debug); }
        }

        private void PersistExcludedIntervals()
        {
            try
            {
                _settings.ExcludedIntervals = string.Join(';', _excludedIntervals.Select(i => i.IntervalString));
                _ = SaveSettingsAsync();
            }
            catch (Exception ex) { Log($"PersistExcludedIntervals failed: {ex.Message}", LogLevel.Debug); }
        }

        private void ApplyAlertUiState()
        {
            try
            {
                var enabled = chkAlertsEnabled?.IsChecked == true;
                var alertAlways = chkAlertAlways?.IsChecked == true; // 24/7: ignore days AND hours
                var allDay = chkAllDay?.IsChecked == true; // All day: respect days, ignore hours
                var useMultiShift = chkUseMultiShift?.IsChecked == true; // Custom schedule: use shift tables

                var pnlAlertContent = this.FindName("pnlAlertScheduleContent") as FrameworkElement;
                var pnlWeekdays = this.FindName("pnlWeekdays") as StackPanel;
                var pnlShiftTables = this.FindName("pnlShiftTables") as Border;
                var pnlDownloadAlertSettings = this.FindName("pnlDownloadAlertSettings") as StackPanel;

                if (pnlAlertContent != null)
                {
                    pnlAlertContent.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
                }

                if (chkAlertAlways != null) chkAlertAlways.IsEnabled = enabled;
                if (chkAllDay != null) chkAllDay.IsEnabled = enabled;
                if (chkUseMultiShift != null) chkUseMultiShift.IsEnabled = enabled;

                var showWeekdays = enabled && !alertAlways;
                if (pnlWeekdays != null)
                {
                    pnlWeekdays.Visibility = showWeekdays ? Visibility.Visible : Visibility.Collapsed;
                }

                if (chkMon != null) chkMon.IsEnabled = showWeekdays;
                if (chkTue != null) chkTue.IsEnabled = showWeekdays;
                if (chkWed != null) chkWed.IsEnabled = showWeekdays;
                if (chkThu != null) chkThu.IsEnabled = showWeekdays;
                if (chkFri != null) chkFri.IsEnabled = showWeekdays;
                if (chkSat != null) chkSat.IsEnabled = showWeekdays;
                if (chkSun != null) chkSun.IsEnabled = showWeekdays;

                if (pnlShiftTables != null)
                {
                    pnlShiftTables.Visibility = (enabled && useMultiShift && !alertAlways) ? Visibility.Visible : Visibility.Collapsed;
                }

                var sendDownloads = chkSendDownloadAlerts?.IsChecked == true;
                if (pnlDownloadAlertSettings != null)
                {
                    pnlDownloadAlertSettings.Visibility = sendDownloads ? Visibility.Visible : Visibility.Collapsed;
                }

                if (chkSendDownloadAlerts != null) chkSendDownloadAlerts.IsEnabled = enabled;
                if (txtAlertThreshold != null) txtAlertThreshold.IsEnabled = enabled && sendDownloads;
            }
            catch (Exception ex) { Log($"ApplyAlertUiState failed: {ex.Message}", LogLevel.Debug); }
        }
    }
}
