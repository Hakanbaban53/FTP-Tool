using FTP_Tool.Models;
using FTP_Tool.Services;
using FTP_Tool.ViewModels;
using Microsoft.Extensions.Logging;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using MessageBox = System.Windows.MessageBox;

namespace FTP_Tool
{
    /// <summary>
    /// Main window code-behind. Split across several partial files:
    /// <list type="bullet">
    ///   <item><see cref="WindowLifecycle"/> — Loaded/Closing, settings load, autostart</item>
    ///   <item><see cref="EventHandlers"/> — button click handlers, sidebar animations</item>
    ///   <item><see cref="Monitoring"/> — monitoring loop, alert threshold evaluation</item>
    ///   <item><see cref="Logging"/> — UI log buffering, level filtering</item>
    ///   <item><see cref="Tray"/> — system tray icon and context menu</item>
    ///   <item><see cref="Helpers"/> — input validation, page navigation</item>
    ///   <item><see cref="UIHelpers"/> — sidebar/brush helpers</item>
    ///   <item><see cref="PublicApi"/> — shutdown requests from <see cref="App"/></item>
    /// </list>
    /// Implements <see cref="IDisposable"/> so CA1001 is satisfied — the actual
    /// disposal happens in <see cref="WindowLifecycle.MainWindow_ClosingAsync"/>
    /// (tray icon, logging service, FTP service) but the analyzer needs the
    /// interface on the type to prove it.
    /// </summary>
    public partial class MainWindow : Window, IDisposable
    {
        // Cancellation token source for the monitoring loop. Lifecycle is owned by
        // BtnStart_Click + StopMonitoring; both use Interlocked.Exchange for safety.
        private CancellationTokenSource? _cts;
        private int _downloadedCount;

        // Monitoring statistics — mutated from UI and background threads.
        // Use Interlocked helpers when touching these from background code.
        private int _totalFilesMonitored;
        private int _currentFilesInRemote;
        private int _errorCount;
        private DateTime _lastSuccessfulCheck = DateTime.MinValue;

        private readonly FtpService _ftpService;
        private readonly SettingsService _settingsService;
        private readonly CredentialService _credentialService;

        private AppSettings _settings = new();

        // Track whether the initial Loaded pass completed. Used by ShowPage to
        // decide whether to animate page transitions.
        private bool _isLoaded;

        private readonly string _logFilePath;

        // Layout budget in DIPs. The docked sidebar is only shown when the window is wide
        // enough for the sidebar AND the Monitor page's minimum content width; otherwise the
        // sidebar becomes a drawer and the page gets the whole window.
        private const double SidebarWidth = 260;             // SidebarColumn width (MainWindow.xaml)
        private const double ContentMarginTotal = 40;        // ContentHost Margin="20" on both sides
        private const double MonitorPageMinWidth = 800;      // hero: dot 30 + status text 260 + 3 buttons ~430 + padding 44 (+ gaps)
        // 260 + 40 + 800 = 1100. Below this the drawer mode is used. The window's MinWidth (900)
        // minus the narrow-mode margins (32) is 868, which still fits MonitorPageMinWidth.
        private const double SidebarCollapseWidth = SidebarWidth + ContentMarginTotal + MonitorPageMinWidth;

        private LoggingService? _loggingService;

        // Tray icon
        private NotifyIcon? _trayIcon;

        // suppress hide-to-tray when performing real exit from tray
        private bool _suppressHideOnClose;

        // expose collection for XAML binding
        public ObservableCollection<LogEntry> DisplayedLogEntriesPublic => _displayedLogEntries;

        // Email service — created lazily. Lock-guarded because MaybeSendNoDownloadAlertAsync
        // (background) and the test buttons (UI) both touch it.
        private EmailService? _emailService;
        private readonly object _emailServiceLock = new();

        // ILogger for structured logging
        private readonly ILogger<MainWindow>? _logger;

        // Constructor uses DI. Note: MonitoringService is a static utility class
        // and is therefore NOT injected — callers invoke its static methods directly.
        public MainWindow(FtpService ftpService, SettingsService settingsService, CredentialService credentialService, ILogger<MainWindow> logger)
        {
            InitializeComponent();

            _ftpService = ftpService ?? throw new ArgumentNullException(nameof(ftpService));
            _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
            _credentialService = credentialService ?? throw new ArgumentNullException(nameof(credentialService));
            _logger = logger;

            DataContext = this; // XAML binds to DisplayedLogEntriesPublic on `this`

            // initial UI state
            UpdateUiState(false);

            // wire lifetime events (implemented in partial files)
            Loaded += MainWindow_Loaded;
            Closing += Window_Closing;
            SizeChanged += MainWindow_SizeChanged;

            // prepare directories for logs
            var baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FTP_Tool");
            var logDir = Path.Combine(baseDir, "logs");
            try { Directory.CreateDirectory(logDir); }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"MainWindow: could not create log dir '{logDir}': {ex.Message}"); }

            // Use a dated log filename (daily) so logs are separated per day
            var datedName = $"activity-{DateTime.Now:yyyy-MM-dd}.log";
            _logFilePath = Path.Combine(logDir, datedName);

            // initialize tray and other platform-specific bits
            try { InitializeTray(); }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"MainWindow: InitializeTray failed: {ex.Message}"); }

            // Try to instantiate logging service eagerly (will be re-applied on load with settings)
            try
            {
                _loggingService = new LoggingService(_logFilePath, _settings);
            }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"MainWindow: LoggingService init failed: {ex.Message}"); }
        }

        /// <summary>
        /// Persist current SMTP settings from the UI to disk and credential store.
        /// Shared by <see cref="SendTestEmailAsync"/> and <see cref="BtnTestAlert_Click"/>.
        /// </summary>
        private async Task PersistSmtpSettingsFromUiAsync()
        {
            _settings.SmtpHost = txtSmtpHost.Text.Trim();
            _settings.SmtpPort = int.TryParse(txtSmtpPort.Text, out var p) ? p : 587;
            _settings.SmtpEnableSsl = chkSmtpSsl.IsChecked == true;
            _settings.SmtpUsername = txtSmtpUser.Text.Trim();

            // store smtp password securely
            try
            {
                Services.CredentialService.Save(_settings.SmtpHost ?? string.Empty, _settings.SmtpUsername ?? string.Empty, txtSmtpPass.Password ?? string.Empty, "smtp");
            }
            catch (Exception ex)
            {
                Log(Loc.F("c.smtp_cred_failed", ex.Message), LogLevel.Warning);
            }

            _settings.EmailFrom = txtEmailFrom.Text.Trim();

            try
            {
                var recips = lstEmailRecipients.Items
                    .Cast<object>()
                    .Select(o => o?.ToString())
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .ToArray()!;
                _settings.EmailRecipients = string.Join(";", recips);
            }
            catch (Exception ex)
            {
                Log($"Failed to gather recipients: {ex.Message}", LogLevel.Debug);
                _settings.EmailRecipients = string.Empty;
            }

            _settings.AlertThresholdMinutes = int.TryParse(txtAlertThreshold.Text, out var th) ? th : 15;

            await _settingsService.SaveAsync(_settings).ConfigureAwait(false);
        }

        /// <summary>
        /// Returns a fresh <see cref="EmailService"/> bound to the current settings.
        /// Thread-safe so background alert sends and UI test clicks can coexist.
        /// </summary>
        private EmailService GetEmailService()
        {
            lock (_emailServiceLock)
            {
                _emailService ??= new EmailService(_settings, _credentialService);
                return _emailService;
            }
        }

        private async Task SendTestEmailAsync()
        {
            try
            {
                await PersistSmtpSettingsFromUiAsync().ConfigureAwait(false);

                var svc = GetEmailService();
                try
                {
                    await svc.SendTestEmailAsync().ConfigureAwait(false);
                    Log(Loc.T("c.test_email_ok"), LogLevel.Info);
                    MessageBox.Show(Loc.T("c.test_email_sent_box"), Loc.T("title.email"), MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    Log(Loc.F("c.test_email_send_failed", ex.Message), LogLevel.Error);
                    throw;
                }
            }
            catch (Exception ex)
            {
                Log(Loc.F("c.test_email_error", ex.Message), LogLevel.Error);
                throw;
            }
        }

        private async void BtnTestAlert_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await PersistSmtpSettingsFromUiAsync().ConfigureAwait(false);

                var svc = GetEmailService();
                await svc.SendEmailAsync("FTP Monitor - Alert (test)", "This is a simulated alert from FTP Monitor (test). Please ignore.").ConfigureAwait(false);
                Log(Loc.T("c.test_alert_ok"), LogLevel.Info);
                MessageBox.Show(Loc.T("c.test_alert_sent_box"), Loc.T("title.email"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                Log(Loc.F("c.test_alert_failed", ex.Message), LogLevel.Error);
                MessageBox.Show(Loc.F("c.test_alert_failed_box", ex.Message), Loc.T("title.email_error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Synchronous disposal for CA1001 compliance. The full async cleanup
        /// (settings save, FTP disconnect, monitoring cancellation) happens in
        /// <see cref="WindowLifecycle.MainWindow_ClosingAsync"/>. This method
        /// only handles the resources that are safe to dispose synchronously
        /// (tray icon + GDI handles, logging service). It is idempotent.
        /// </summary>
        private bool _disposed;
        void IDisposable.Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { DisposeTray(); } catch { }
            try { _loggingService?.Dispose(); } catch { }
            try { _ftpService?.Dispose(); } catch { }
            GC.SuppressFinalize(this);
        }
    }
}
