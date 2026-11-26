using System.Windows;
using MessageBox = System.Windows.MessageBox;

namespace FTP_Tool
{
    public partial class MainWindow
    {
        private void MainWindow_SizeChanged(object? sender, SizeChangedEventArgs e)
        {
            // Already on the UI thread — no need for Dispatcher.Invoke.
            UpdateResponsiveSidebar();
        }

        /// <summary>
        /// Validate required user inputs before starting/testing monitoring.
        /// </summary>
        /// <remarks>
        /// Strings kept in Turkish to match the original UI; future versions
        /// should move to localized resources.
        /// </remarks>
        private bool ValidateInputs()
        {
            if (string.IsNullOrWhiteSpace(txtHost.Text))
            {
                MessageBox.Show("FTP Host girin.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            if (string.IsNullOrWhiteSpace(txtUsername.Text))
            {
                MessageBox.Show("FTP kullanici adini girin.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            if (string.IsNullOrWhiteSpace(txtPassword.Password))
            {
                MessageBox.Show("FTP sifresini girin.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            if (string.IsNullOrWhiteSpace(txtLocalFolder.Text) || !System.IO.Directory.Exists(txtLocalFolder.Text))
            {
                MessageBox.Show("Geçerli bir local klasör seçin.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            return true;
        }

        private async Task<bool> TestFtpConnectionAsync()
        {
            var host = Dispatcher.Invoke(() => txtHost.Text.Trim());
            var port = Dispatcher.Invoke(() => int.TryParse(txtPort.Text, out var p) ? p : 21);
            var creds = GetCredentials();
            var remoteFolder = Dispatcher.Invoke(() => txtRemoteFolder.Text);

            try
            {
                return await _ftpService.DirectoryExistsAsync(host, port, creds, remoteFolder, System.Threading.CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Surface the failure to the UI and the log; previous code only
                // logged ex.Message (no stack), making remote connection issues
                // hard to diagnose.
                try { Dispatcher.Invoke(() => txtLastError.Text = ex.Message); } catch { }
                Log($"Test connection failed: {ex}", LogLevel.Error);
                return false;
            }
        }

        private async Task RefreshRemoteFileCount()
        {
            try
            {
                var host = Dispatcher.Invoke(() => txtHost.Text.Trim());
                var port = Dispatcher.Invoke(() => int.TryParse(txtPort.Text, out var p) ? p : 21);
                var creds = GetCredentials();
                var remoteFolder = Dispatcher.Invoke(() => txtRemoteFolder.Text);

                var files = await _ftpService.ListFilesAsync(host, port, creds, remoteFolder, System.Threading.CancellationToken.None).ConfigureAwait(false);
                Interlocked.Exchange(ref _currentFilesInRemote, files.Length);
                UpdateSidebarStats();
            }
            catch (Exception ex)
            {
                // Log the underlying failure instead of silently showing "Remote: 0".
                Log($"RefreshRemoteFileCount failed: {ex.Message}", LogLevel.Warning);
                Interlocked.Exchange(ref _currentFilesInRemote, 0);
                UpdateSidebarStats();
            }
        }

        private void ShowPage(string page, bool animate = true)
        {
            // Already on UI thread; the previous code wrapped everything in
            // Dispatcher.Invoke which was a no-op.
            if (!_isLoaded) animate = false;

            UIElement toShow = page switch
            {
                "Settings" => SettingsPage,
                "Alerts" => AlertsPage,
                "About" => AboutPage,
                _ => MonitorPage,
            };

            // hide the main pages then show the requested one
            MonitorPage.Visibility = Visibility.Collapsed;
            SettingsPage.Visibility = Visibility.Collapsed;
            AlertsPage.Visibility = Visibility.Collapsed;
            AboutPage.Visibility = Visibility.Collapsed;

            if (animate)
            {
                toShow.Opacity = 0;
                toShow.Visibility = Visibility.Visible;
                var da = new System.Windows.Media.Animation.DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(300)));
                toShow.BeginAnimation(UIElement.OpacityProperty, da);
            }
            else
            {
                toShow.Visibility = Visibility.Visible;
            }

            // TryFindResource instead of casting FindResource — the latter throws
            // if the key is missing.
            if (TryFindResource("NavButtonActive") is Style active && TryFindResource("NavButton") is Style normal)
            {
                btnNavMonitor.Style = page == "Monitor" ? active : normal;
                btnNavSettings.Style = page == "Settings" ? active : normal;
                btnNavAlerts.Style = page == "Alerts" ? active : normal;
                btnNavAbout.Style = page == "About" ? active : normal;
            }

            txtNavStatus.Text = page;
            _settings.LastPage = page;
        }
    }
}
