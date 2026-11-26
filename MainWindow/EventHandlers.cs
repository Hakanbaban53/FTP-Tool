using FTP_Tool.Services;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Media.Animation;
using MailKit;
using MimeKit;
// The project enables both WPF (System.Windows) and WinForms
// (System.Windows.Forms, for NotifyIcon/ContextMenuStrip). Both expose
// `MessageBox`, so alias the WPF one unambiguously.
using MessageBox = System.Windows.MessageBox;

namespace FTP_Tool
{
    public partial class MainWindow
    {
        /// <summary>
        /// Build a <see cref="NetworkCredential"/> from the current UI inputs.
        /// </summary>
        /// <remarks>
        /// If the UI is not accessible (e.g., window closing) we now throw rather
        /// than silently returning empty credentials — the previous behavior
        /// caused "530 Login incorrect" errors with no diagnostic context, which
        /// is what the user reported as "VIN not found" (the FTP server's own
        /// error string when authentication fails).
        /// </remarks>
        private NetworkCredential GetCredentials()
        {
            string user, pass;
            if (Dispatcher.CheckAccess())
            {
                user = txtUsername.Text.Trim();
                pass = txtPassword.Password;
            }
            else
            {
                user = Dispatcher.Invoke(() => txtUsername.Text.Trim());
                pass = Dispatcher.Invoke(() => txtPassword.Password);
            }

            if (string.IsNullOrEmpty(user))
            {
                throw new InvalidOperationException("FTP username is empty — cannot authenticate.");
            }

            return new NetworkCredential(user, pass);
        }

        private void UpdateDownloadedLabel()
        {
            Dispatcher.Invoke(() => lblDownloaded.Text = _downloadedCount.ToString(System.Globalization.CultureInfo.InvariantCulture));
            try { UpdateTray(); } catch { }
        }

        private async void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            if (!ValidateInputs()) return;

            // Prevent multiple concurrent starts
            if (_monitoringTask != null && !_monitoringTask.IsCompleted)
            {
                Log(Loc.T("c.already_running"), LogLevel.Warning);
                return;
            }

            _settings.Host = txtHost.Text.Trim();
            _settings.Port = int.TryParse(txtPort.Text, out var p) ? p : 21;
            _settings.Username = txtUsername.Text.Trim();
            _settings.RemoteFolder = txtRemoteFolder.Text.Trim();
            _settings.LocalFolder = txtLocalFolder.Text.Trim();
            _settings.IntervalSeconds = int.TryParse(txtInterval.Text, out var s) ? s : 30;
            _settings.DeleteAfterDownload = chkDeleteAfterDownload.IsChecked == true;
            _ = _settingsService.SaveAsync(_settings);

            try
            {
                // explicitly save as 'ftp' category
                Services.CredentialService.Save(_settings.Host ?? string.Empty, _settings.Username ?? string.Empty, txtPassword.Password ?? string.Empty, "ftp");
            }
            catch (Exception ex)
            {
                Log(Loc.F("c.ftp_cred_save_failed", ex.Message), LogLevel.Warning);
            }

            UpdateUiState(true);
            UpdateSidebarStatus(true);
            btnCheckNow.IsEnabled = false;

            // Set monitoring started time for alert tracking
            _monitoringStartedAt = DateTime.Now;

            // Create a single CTS for the monitoring lifetime. Exchange so any
            // stale reference is cleanly replaced.
            var oldCts = Interlocked.Exchange(ref _cts, new CancellationTokenSource());
            try { oldCts?.Cancel(); } catch { }
            try { oldCts?.Dispose(); } catch { }

            int seconds = _settings.IntervalSeconds > 0 ? _settings.IntervalSeconds : 30;

            // Start monitoring loop in dedicated service, pass delegate that performs the check
            var task = Services.MonitoringService.StartMonitoringLoopAsync(
                seconds,
                async (ct) =>
                {
                    try
                    {
                        var downloaded = await DownloadOnceAsync(ct, "Scheduled").ConfigureAwait(false);
                        try { await MaybeSendNoDownloadAlertAsync(ct).ConfigureAwait(false); } catch (Exception aex) { Log($"Alert evaluation failed: {aex.Message}", LogLevel.Debug); }
                        return downloaded;
                    }
                    catch (OperationCanceledException) { return false; }
                    catch (Exception ex)
                    {
                        Log(Loc.F("c.oncheck_error", ex.Message), LogLevel.Error);
                        return false;
                    }
                },
                (msg, lvl) => { try { Log(msg, lvl); } catch { } },
                _cts.Token);

            // Store and attach continuation to observe exceptions and clean up
            // state when done. The continuation is intentionally fire-and-forget
            // — assigning to `_` suppresses CS4014 and signals intent.
            _monitoringTask = task;
            _ = _monitoringTask.ContinueWith(t =>
            {
                if (t.IsFaulted)
                {
                    var ex = t.Exception?.Flatten().InnerException;
                    Log(Loc.F("c.monitor_task_failed", ex?.Message), LogLevel.Error);
                }
                else if (t.IsCanceled)
                {
                    Log(Loc.T("c.monitor_task_cancelled"), LogLevel.Info);
                }
                else
                {
                    Log(Loc.T("c.monitor_task_completed"), LogLevel.Info);
                }

                // The ContinueWith runs on a background thread; just schedule the
                // UI cleanup on the dispatcher. Do NOT touch _cts here —
                // StopMonitoringAsync owns its lifecycle.
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    UpdateUiState(false);
                    UpdateSidebarStatus(false);
                    btnCheckNow.IsEnabled = true;
                    SetStatus(Loc.T("status.monitor_stopped"));
                    try { UpdateTray(); } catch { }
                }));

            }, TaskScheduler.Default);

            SetStatus(Loc.T("status.monitor_started"));
            Log(Loc.T("status.monitor_started"), LogLevel.Info);

            try { UpdateTray(); } catch { }
        }

        private async void BtnStop_Click(object sender, RoutedEventArgs e)
        {
            await StopMonitoringAsync("Monitoring stopped by user").ConfigureAwait(false);
        }

        private async void BtnCheckNow_Click(object sender, RoutedEventArgs e)
        {
            if (!ValidateInputs()) return;
            btnCheckNow.IsEnabled = false;
            SetStatus(Loc.T("status.checking"));

            // Use a SEPARATE CTS for manual checks so stopping monitoring does
            // not cancel an in-flight manual download. Previous code linked the
            // CTS to _cts.Token which caused ObjectDisposedException when
            // StopMonitoring ran concurrently.
            using var localCts = new CancellationTokenSource();
            try
            {
                Log(Loc.T("c.manual_check_start"), LogLevel.Info);
                var res = await DownloadOnceAsync(localCts.Token, "Manual").ConfigureAwait(false);
                Log(Loc.T("c.manual_check_done"), LogLevel.Info);
                if (res)
                {
                    try
                    {
                        await Dispatcher.BeginInvoke(new Action(() => txtLastCheck.Text = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                Log(Loc.F("c.manual_check_failed", ex.Message), LogLevel.Error);
            }
            finally
            {
                btnCheckNow.IsEnabled = true;
                SetStatus(Loc.T("status.checked"));
                try { UpdateTray(); } catch { }
            }
        }

        private void BtnBrowse_Click(object sender, RoutedEventArgs e)
        {
            using var dlg = new System.Windows.Forms.FolderBrowserDialog();
            dlg.Description = "Select download folder";
            dlg.ShowNewFolderButton = true;
            var result = dlg.ShowDialog();
            if (result == System.Windows.Forms.DialogResult.OK)
            {
                txtLocalFolder.Text = dlg.SelectedPath;
                _settings.LocalFolder = dlg.SelectedPath;
                _ = SaveSettingsAsync();
            }
        }

        /// <summary>
        /// Fire-and-forget settings save. Catches and logs any error so unobserved
        /// task exceptions do not surface in the global handler.
        /// </summary>
        private async Task SaveSettingsAsync()
        {
            try { await _settingsService.SaveAsync(_settings).ConfigureAwait(false); }
            catch (Exception ex) { Log(Loc.F("c.settings_save_failed", ex.Message), LogLevel.Warning); }
        }

        private async void BtnTestConnection_Click(object sender, RoutedEventArgs e)
        {
            if (!ValidateInputs()) return;
            SetStatus(Loc.T("status.testing"));
            bool ok = await TestFtpConnectionAsync();
            SetConnectionVerified(ok);
            SetStatus(ok ? Loc.T("status.conn_ok") : Loc.T("status.conn_failed"));
            Log(ok ? Loc.T("c.test_ok") : Loc.T("c.test_failed"), LogLevel.Info);
            if (ok)
            {
                try
                {
                    await Dispatcher.BeginInvoke(new Action(() =>
                    {
                        txtLastCheck.Text = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                        txtLastError.Text = "-";
                        _lastSuccessfulCheck = DateTime.Now;
                    }));
                }
                catch { }

                await RefreshRemoteFileCount();

                // Save FTP credential when test succeeds (user-initiated save via Test button)
                try
                {
                    _settings.Host = txtHost.Text.Trim();
                    _settings.Port = int.TryParse(txtPort.Text, out var p) ? p : 21;
                    _settings.Username = txtUsername.Text.Trim();
                    _ = SaveSettingsAsync();

                    try { Services.CredentialService.Save(_settings.Host ?? string.Empty, _settings.Username ?? string.Empty, txtPassword.Password ?? string.Empty, "ftp"); }
                    catch (Exception ex) { Log(Loc.F("c.cred_after_test_failed", ex.Message), LogLevel.Warning); }
                }
                catch (Exception ex) { Log($"Error while saving settings/credential after test: {ex.Message}", LogLevel.Debug); }
            }
            UpdateSidebarStats();
            try { UpdateTray(); } catch { }
        }

        private void BtnClearLog_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _displayedLogEntries.Clear();
                // Reset only the visible counter — the lifetime totals
                // (_totalFilesMonitored, _errorCount) are intentionally preserved
                // because they describe session history, not just the visible log.
                _downloadedCount = 0;
                UpdateDownloadedLabel();
                try { UpdateTray(); } catch { }
            }
            catch (Exception ex) { Log($"ClearLog failed: {ex.Message}", LogLevel.Debug); }
        }

        private void BtnOpenLogFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dir = Path.GetDirectoryName(_logFilePath);
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                {
                    MessageBox.Show(Loc.T("c.log_folder_missing"), Loc.T("title.error"), MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                var psi = new ProcessStartInfo { FileName = dir, UseShellExecute = true };
                using var p = Process.Start(psi);
            }
            catch (Exception ex)
            {
                try { MessageBox.Show(Loc.F("c.log_folder_open_failed", ex.Message), Loc.T("title.error"), MessageBoxButton.OK, MessageBoxImage.Error); } catch { }
            }
        }

        private void BtnNavMonitor_Click(object sender, RoutedEventArgs e)
        {
            ShowPage("Monitor");
            SetFloatingSidebarActive("Monitor");
            if (FloatingSidebar.Visibility == Visibility.Visible) HideFloatingSidebar();
        }

        private void BtnNavConnection_Click(object sender, RoutedEventArgs e)
        {
            ShowPage("Connection");
            SetFloatingSidebarActive("Connection");
            if (FloatingSidebar.Visibility == Visibility.Visible) HideFloatingSidebar();
        }

        private void BtnNavSettings_Click(object sender, RoutedEventArgs e)
        {
            ShowPage("Settings");
            SetFloatingSidebarActive("Settings");
            if (FloatingSidebar.Visibility == Visibility.Visible) HideFloatingSidebar();
        }

        private void BtnNavAlerts_Click(object sender, RoutedEventArgs e)
        {
            ShowPage("Alerts");
            SetFloatingSidebarActive("Alerts");
            if (FloatingSidebar.Visibility == Visibility.Visible) HideFloatingSidebar();
        }

        private void BtnNavAbout_Click(object sender, RoutedEventArgs e)
        {
            ShowPage("About");
            SetFloatingSidebarActive("About");
            if (FloatingSidebar.Visibility == Visibility.Visible) HideFloatingSidebar();
        }

        private void BtnToggleSidebar_Click(object sender, RoutedEventArgs e)
        {
            if (FloatingSidebar.Visibility == Visibility.Visible) HideFloatingSidebar(); else ShowFloatingSidebar();
        }

        // Closes the drawer from its own ✕ button.
        private void BtnCloseDrawer_Click(object sender, RoutedEventArgs e) => HideFloatingSidebar();

        // Tapping the dimmed area behind the drawer closes it.
        private void DrawerScrim_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            HideFloatingSidebar();
            e.Handled = true;
        }

        // Simple show/hide for floating sidebar (narrow-window drawer)
        private void HideFloatingSidebar()
        {
            try
            {
                // animate off-screen using TranslateTransform
                double width = (FloatingSidebar.ActualWidth > 0) ? FloatingSidebar.ActualWidth : 280;
                if (FloatingSidebar.RenderTransform is not System.Windows.Media.TranslateTransform tt)
                {
                    tt = new System.Windows.Media.TranslateTransform(0, 0);
                    FloatingSidebar.RenderTransform = tt;
                }

                var anim = new DoubleAnimation
                {
                    To = -width,
                    Duration = TimeSpan.FromMilliseconds(220),
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
                };
                anim.Completed += (s, e) => FloatingSidebar.Visibility = Visibility.Collapsed;
                tt.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, anim);

                // Fade the scrim out together with the drawer, then take it out of hit-testing.
                if (DrawerScrim.Visibility == Visibility.Visible)
                {
                    var fadeOut = new DoubleAnimation
                    {
                        To = 0,
                        Duration = TimeSpan.FromMilliseconds(220)
                    };
                    fadeOut.Completed += (s, e) => DrawerScrim.Visibility = Visibility.Collapsed;
                    DrawerScrim.BeginAnimation(UIElement.OpacityProperty, fadeOut);
                }
            }
            catch (Exception ex) { Log($"HideFloatingSidebar failed: {ex.Message}", LogLevel.Debug); }
        }

        private void ShowFloatingSidebar()
        {
            try
            {
                // ensure visible then animate into view
                FloatingSidebar.Visibility = Visibility.Visible;

                // Scrim fades in behind the drawer; it blocks clicks on the page while open.
                DrawerScrim.Visibility = Visibility.Visible;
                DrawerScrim.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation
                {
                    From = DrawerScrim.Opacity,
                    To = 1,
                    Duration = TimeSpan.FromMilliseconds(220)
                });

                // give layout a chance to measure so ActualWidth is valid
                FloatingSidebar.UpdateLayout();

                // Ensure floating sidebar buttons reflect the currently active page on first show
                try { SetFloatingSidebarActive(_settings?.LastPage ?? "Monitor"); } catch { }

                if (FloatingSidebar.RenderTransform is not System.Windows.Media.TranslateTransform tt)
                {
                    tt = new System.Windows.Media.TranslateTransform(-FloatingSidebar.ActualWidth, 0);
                    FloatingSidebar.RenderTransform = tt;
                }

                var anim = new DoubleAnimation
                {
                    To = 0,
                    Duration = TimeSpan.FromMilliseconds(220),
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
                };
                tt.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, anim);
            }
            catch (Exception ex) { Log($"ShowFloatingSidebar failed: {ex.Message}", LogLevel.Debug); }
        }

        // update floating sidebar button styles so the active page is visually selected
        private void SetFloatingSidebarActive(string page)
        {
            try
            {
                var btnL = FindName("btnFloatingNavAlerts") as System.Windows.Controls.Button; // optional

                if (FindName("btnFloatingNavMonitor") is System.Windows.Controls.Button btnM
                    && FindName("btnFloatingNavSettings") is System.Windows.Controls.Button btnS
                    && FindName("btnFloatingNavAbout") is System.Windows.Controls.Button btnA)
                {
                    // reset all to NavButton
                    btnM.Style = (Style)FindResource("NavButton");
                    btnS.Style = (Style)FindResource("NavButton");
                    btnA.Style = (Style)FindResource("NavButton");

                    if (btnL != null) btnL.Style = (Style)FindResource("NavButton");
                    if (FindName("btnFloatingNavConnection") is System.Windows.Controls.Button btnC) btnC.Style = (Style)FindResource("NavButton");

                    switch (page)
                    {
                        case "Monitor":
                            btnM.Style = (Style)FindResource("NavButtonActive");
                            break;
                        case "Settings":
                            btnS.Style = (Style)FindResource("NavButtonActive");
                            break;
                        case "Alerts":
                            if (btnL != null) btnL.Style = (Style)FindResource("NavButtonActive");
                            break;
                        case "Connection":
                            if (FindName("btnFloatingNavConnection") is System.Windows.Controls.Button btnCa) btnCa.Style = (Style)FindResource("NavButtonActive");
                            break;
                        case "About":
                            btnA.Style = (Style)FindResource("NavButtonActive");
                            break;
                    }
                }
            }
            catch (Exception ex) { Log($"SetFloatingSidebarActive failed: {ex.Message}", LogLevel.Debug); }
        }

        // update saved credentials list
        private void BtnRefreshCredentials_Click(object sender, RoutedEventArgs e)
        {
            PopulateSavedCredentialsList();
        }

        /// <summary>
        /// Shared listbox populator for saved credentials.
        /// </summary>
        private void PopulateSavedCredentialsList()
        {
            try
            {
                if (this.FindName("lstSavedCredentials") is not System.Windows.Controls.ListBox lb) return;

                lb.Items.Clear();
                // Bind to actual records (not formatted strings) so deletion does
                // not have to parse the display string back.
                var ftpList = Services.CredentialService.ListSavedCredentials("ftp");
                foreach (var item in ftpList)
                {
                    lb.Items.Add(new SavedCredentialRecord("FTP", item.Host, item.Username));
                }

                var smtpList = Services.CredentialService.ListSavedCredentials("smtp");
                foreach (var item in smtpList)
                {
                    lb.Items.Add(new SavedCredentialRecord("SMTP", item.Host, item.Username));
                }
            }
            catch (Exception ex)
            {
                Log(Loc.F("c.refresh_creds_failed", ex.Message), LogLevel.Error);
            }
        }

        /// <summary>Simple record so the delete handler can recover Host/Username/Category
        /// without parsing the display string. Previously the code split on ':'
        /// which breaks on IPv6 hosts and usernames containing ':'.</summary>
        private sealed record SavedCredentialRecord(string Category, string Host, string Username)
        {
            public override string ToString() => $"[{Category}] {Host} : {Username}";
        }

        // Test email click handler added (implementation in MainWindow)
        private async void BtnTestEmail_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await this.SendTestEmailAsync();
            }
            catch (Exception ex)
            {
                Log(Loc.F("c.test_email_failed", ex.Message), LogLevel.Error);
                MessageBox.Show(Loc.F("c.test_email_failed_box", ex.Message), Loc.T("title.email_error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnDeleteSavedCredential_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (this.FindName("lstSavedCredentials") is not System.Windows.Controls.ListBox lb || lb.SelectedItem == null) return;

                // Pull the underlying record directly — no string parsing.
                if (lb.SelectedItem is not SavedCredentialRecord rec) return;

                var res = MessageBox.Show(Loc.F("c.delete_cred_confirm", $"{rec.Category} {rec.Host} : {rec.Username}"), Loc.T("title.confirm"), MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (res != MessageBoxResult.Yes) return;

                Services.CredentialService.Delete(rec.Host, rec.Username, rec.Category.ToLowerInvariant());
                lb.Items.Remove(rec);

                try
                {
                    // Only clear the appropriate password field depending on category
                    if (string.Equals(rec.Category, "ftp", StringComparison.OrdinalIgnoreCase))
                    {
                        txtPassword.Password = string.Empty;
                    }
                    else if (string.Equals(rec.Category, "smtp", StringComparison.OrdinalIgnoreCase))
                    {
                        try { txtSmtpPass.Password = string.Empty; } catch { }
                    }
                    _ = SaveSettingsAsync();
                }
                catch (Exception ex) { Log($"Post-delete UI sync failed: {ex.Message}", LogLevel.Debug); }

                Log(Loc.F("c.cred_deleted", $"{rec.Category} {rec.Host} : {rec.Username}"), LogLevel.Info);
            }
            catch (Exception ex)
            {
                Log(Loc.F("c.cred_delete_failed", ex.Message), LogLevel.Error);
            }
        }

        private void BtnAddRecipient_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var text = txtNewRecipient.Text?.Trim();
                if (string.IsNullOrEmpty(text)) return;

                // Use MailKit (consistent with EmailService) instead of deprecated
                // System.Net.Mail.MailAddress.
                if (!MailboxAddress.TryParse(text, out _))
                {
                    MessageBox.Show(Loc.T("c.invalid_email"), Loc.T("title.invalid"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                // prevent duplicates (case-insensitive)
                var exists = lstEmailRecipients.Items.Cast<object>()
                    .Any(o => string.Equals(o?.ToString()?.Trim(), text, StringComparison.OrdinalIgnoreCase));
                if (exists)
                {
                    MessageBox.Show(Loc.T("c.duplicate_recipient"), Loc.T("title.duplicate"), MessageBoxButton.OK, MessageBoxImage.Information);
                    txtNewRecipient.Text = string.Empty;
                    return;
                }

                lstEmailRecipients.Items.Add(text);
                txtNewRecipient.Text = string.Empty;

                // select newly added item
                lstEmailRecipients.SelectedIndex = lstEmailRecipients.Items.Count - 1;

                // persist into settings as semicolon separated
                SaveRecipientsToSettings();
            }
            catch (Exception ex)
            {
                Log(Loc.F("c.add_recipient_failed", ex.Message), LogLevel.Error);
            }
        }

        private void BtnRemoveRecipient_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                int count = lstEmailRecipients.Items.Count;
                if (count == 0) return;

                // Only remove when something is selected — silently removing the
                // last item when the user clicked "Remove" with no selection is
                // destructive and surprising.
                if (lstEmailRecipients.SelectedIndex < 0)
                {
                    MessageBox.Show(Loc.T("c.select_recipient"), Loc.T("title.no_selection"), MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                int removeIndex = lstEmailRecipients.SelectedIndex;
                lstEmailRecipients.Items.RemoveAt(removeIndex);

                // restore a sensible selection
                if (lstEmailRecipients.Items.Count > 0)
                {
                    var sel = Math.Min(removeIndex, lstEmailRecipients.Items.Count - 1);
                    lstEmailRecipients.SelectedIndex = sel;
                }

                SaveRecipientsToSettings();
            }
            catch (Exception ex)
            {
                Log(Loc.F("c.remove_recipient_failed", ex.Message), LogLevel.Error);
            }
        }

        private void SaveRecipientsToSettings()
        {
            try
            {
                // Null-safe ToString — previous code would NRE if an item was null.
                var items = lstEmailRecipients.Items
                    .Cast<object>()
                    .Select(o => o?.ToString())
                    .Where(s => !string.IsNullOrEmpty(s))
                    .ToArray()!;
                _settings.EmailRecipients = string.Join(";", items);
                _ = SaveSettingsAsync();
            }
            catch (Exception ex) { Log($"SaveRecipientsToSettings failed: {ex.Message}", LogLevel.Debug); }
        }

        private void LoadRecipientsFromSettings()
        {
            try
            {
                lstEmailRecipients.Items.Clear();
                if (string.IsNullOrWhiteSpace(_settings.EmailRecipients)) return;
                var parts = _settings.EmailRecipients.Split([';', ','], StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase);
                foreach (var p in parts) lstEmailRecipients.Items.Add(p);
            }
            catch (Exception ex) { Log($"LoadRecipientsFromSettings failed: {ex.Message}", LogLevel.Debug); }
        }

        private void PersistWeekdays()
        {
            try
            {
                var days = new[]
                {
                    chkMon.IsChecked == true ? "Mon" : null,
                    chkTue.IsChecked == true ? "Tue" : null,
                    chkWed.IsChecked == true ? "Wed" : null,
                    chkThu.IsChecked == true ? "Thu" : null,
                    chkFri.IsChecked == true ? "Fri" : null,
                    chkSat.IsChecked == true ? "Sat" : null,
                    chkSun.IsChecked == true ? "Sun" : null,
                }.Where(s => s != null).ToArray()!;

                _settings.AlertWeekdays = string.Join(",", days);
                _ = SaveSettingsAsync();
            }
            catch (Exception ex) { Log($"PersistWeekdays failed: {ex.Message}", LogLevel.Debug); }
        }

        private void BtnPreviewAlertTemplate_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_settings == null) return;

                var subjectTemplate = !string.IsNullOrWhiteSpace(txtAlertEmailSubjectTemplate?.Text) ? txtAlertEmailSubjectTemplate.Text : _settings.AlertEmailSubjectTemplate;
                var bodyTemplate = !string.IsNullOrWhiteSpace(txtAlertEmailBodyTemplate?.Text) ? txtAlertEmailBodyTemplate.Text : _settings.AlertEmailBodyTemplate;

                var now = DateTime.Now;
                var lastActivity = (_lastSuccessfulCheck != DateTime.MinValue) ? _lastSuccessfulCheck : (_monitoringStartedAt != DateTime.MinValue ? _monitoringStartedAt : now);
                var monitoringStatus = IsMonitoringActive ? "Monitoring is running" : "Monitoring is NOT running";

                string host = string.Empty, remote = string.Empty, local = string.Empty;
                try { host = txtHost.Text.Trim(); } catch { host = _settings.Host ?? string.Empty; }
                try { remote = txtRemoteFolder.Text.Trim(); } catch { remote = _settings.RemoteFolder ?? string.Empty; }
                try { local = txtLocalFolder.Text.Trim(); } catch { local = _settings.LocalFolder ?? string.Empty; }

                var ctx = new AlertTemplateContext(
                    Threshold: _settings.AlertThresholdMinutes,
                    Status: monitoringStatus,
                    Host: host,
                    Remote: remote,
                    Local: local,
                    LastActivity: lastActivity,
                    Now: now);

                var subject = RenderAlertTemplate(subjectTemplate ?? string.Empty, ctx);
                var body = RenderAlertTemplate(bodyTemplate ?? string.Empty, ctx);

                var preview = $"Subject:\n{subject}\n\nBody:\n{body}";
                MessageBox.Show(preview, Loc.T("title.preview"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                Log(Loc.F("c.preview_failed", ex.Message), LogLevel.Error);
                try { MessageBox.Show(Loc.F("c.preview_error_box", ex.Message), Loc.T("title.preview_error"), MessageBoxButton.OK, MessageBoxImage.Error); } catch { }
            }
        }

        private void BtnRestoreAlertTemplates_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (txtAlertEmailSubjectTemplate != null) txtAlertEmailSubjectTemplate.Text = DefaultAlertSubjectTemplate;
                if (txtAlertEmailBodyTemplate != null) txtAlertEmailBodyTemplate.Text = DefaultAlertBodyTemplate;

                _settings.AlertEmailSubjectTemplate = DefaultAlertSubjectTemplate;
                _settings.AlertEmailBodyTemplate = DefaultAlertBodyTemplate;
                _ = SaveSettingsAsync();

                Log(Loc.T("c.templates_restored"), LogLevel.Info);
            }
            catch (Exception ex)
            {
                Log(Loc.F("c.restore_failed", ex.Message), LogLevel.Error);
                try { MessageBox.Show(Loc.F("c.restore_failed", ex.Message), Loc.T("title.restore_error"), MessageBoxButton.OK, MessageBoxImage.Error); } catch { }
            }
        }
    }
}
