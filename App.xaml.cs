using FTP_Tool.Models;
using FTP_Tool.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using MessageBox = System.Windows.MessageBox;

namespace FTP_Tool
{
    /// <summary>
    /// Interaction logic for App.xaml. Implements <see cref="IDisposable"/> for
    /// CA1001 compliance — the <see cref="_singleInstanceMutex"/> field is
    /// disposable and the analyzer needs the interface on the type.
    /// </summary>
    public partial class App : System.Windows.Application, IDisposable
    {
        private const string SingleInstanceMutexName = "FTP_Tool_SingleInstance_Mutex";
        private const string AppDataFolderName = "FTP_Tool";
        private const int SwRestore = 9;

        private IHost? _host;
        private Mutex? _singleInstanceMutex;

        // Serializes writes to the fatal.log file so concurrent exception handlers
        // do not interleave bytes.
        private static readonly object s_fatalLogLock = new();

        protected override void OnStartup(StartupEventArgs e)
        {
            bool createdNew;
            try
            {
                _singleInstanceMutex = new Mutex(initiallyOwned: true, name: SingleInstanceMutexName, out createdNew);
            }
            catch (Exception ex)
            {
                // UnauthorizedAccess can happen on multi-user terminal servers.
                System.Diagnostics.Trace.TraceWarning($"App.OnStartup: Mutex construction failed: {ex.Message}");
                createdNew = false;
            }

            if (!createdNew)
            {
                if (AnotherLiveInstanceExists())
                {
                    TryBringExistingInstanceToFront();
                    Shutdown();
                    return;
                }

                // No other live instance — the mutex was abandoned. Dispose the
                // stale handle and create a fresh one we actually own.
                System.Diagnostics.Trace.TraceInformation("App.OnStartup: mutex existed but no live instance found; reclaiming.");
                try { _singleInstanceMutex?.Dispose(); } catch { }
                try
                {
                    _singleInstanceMutex = new Mutex(initiallyOwned: true, name: SingleInstanceMutexName, out createdNew);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Trace.TraceWarning($"App.OnStartup: Mutex re-construction failed: {ex.Message}");
                }
            }

            // Install global exception handlers BEFORE base.OnStartup so the
            // narrow window between WPF startup and handler installation is closed.
            AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
            TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;
            DispatcherUnhandledException += App_DispatcherUnhandledException;

            base.OnStartup(e);

            // Choose the UI language before any window (and its DynamicResource lookups) exists.
            var languageSettingsPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                AppDataFolderName,
                "settings.json");
            Loc.Apply(Loc.Resolve(Loc.ReadSavedLanguage(languageSettingsPath)));

            try
            {
                _host = Host.CreateDefaultBuilder()
                    .ConfigureServices((_, services) =>
                    {
                        var settingsPath = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                            AppDataFolderName,
                            "settings.json");
                        services.AddSingleton<SettingsService>(_ => new SettingsService(settingsPath));
                        services.AddSingleton<CredentialService>();
                        services.AddSingleton<FtpService>();
                        services.AddSingleton<MainWindow>();
                        services.AddLogging();
                    })
                    .Build();

                _host.Start();

                var main = _host.Services.GetRequiredService<MainWindow>();
                main.Show();
            }
            catch (Exception ex)
            {
                // If startup fails, log to fatal.log and show a message box so the
                // user isn't left with a silently running process and no UI.
                HandleException(ex, "OnStartup");
                Shutdown();
            }
        }

        /// <summary>
        /// Returns true if there's another live FTP-Tool process (other than the
        /// current one) that owns a window handle. Used to distinguish "another
        /// instance is running" from "the mutex was abandoned by a killed
        /// instance".
        /// </summary>
        private static bool AnotherLiveInstanceExists()
        {
            try
            {
                var currentId = Environment.ProcessId;
                using var current = Process.GetCurrentProcess();
                var processes = Process.GetProcessesByName(current.ProcessName);
                try
                {
                    foreach (var p in processes)
                    {
                        try
                        {
                            if (p.Id == currentId) continue;
                            if (p.MainWindowHandle != IntPtr.Zero)
                            {
                                return true;
                            }
                        }
                        finally
                        {
                            p.Dispose();
                        }
                    }
                }
                finally
                {
                    foreach (var p in processes)
                    {
                        if (p.Id == currentId) continue;
                        p.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"AnotherLiveInstanceExists check failed: {ex.Message}");
            }
            return false;
        }

        /// <summary>
        /// Best-effort attempt to bring an already-running instance to the foreground.
        /// </summary>
        private static void TryBringExistingInstanceToFront()
        {
            try
            {
                using var current = Process.GetCurrentProcess();
                var processes = Process.GetProcessesByName(current.ProcessName);
                try
                {
                    foreach (var p in processes)
                    {
                        try
                        {
                            if (p.Id == current.Id) continue;
                            var handle = p.MainWindowHandle;
                            if (handle != IntPtr.Zero)
                            {
                                ShowWindowAsync(handle, SwRestore);
                                SetForegroundWindow(handle);
                                break;
                            }
                        }
                        finally
                        {
                            p.Dispose();
                        }
                    }
                }
                finally
                {
                    // GetProcessesByName returns fresh Process objects; those not
                    // iterated above still need disposal.
                    foreach (var p in processes)
                    {
                        if (p.Id == current.Id) continue;
                        p.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"App: could not bring existing instance to front: {ex.Message}");
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            // OnExit is not async-aware; block on the host shutdown so we actually
            // wait for hosted services to stop before the process exits.
            if (_host != null)
            {
                try
                {
                    _host.StopAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Trace.TraceWarning($"App.OnExit: host stop failed: {ex.Message}");
                }
                finally
                {
                    _host.Dispose();
                    _host = null;
                }
            }

            try
            {
                if (_singleInstanceMutex != null)
                {
                    // Only release if we actually own the mutex (initiallyOwned=true above).
                    _singleInstanceMutex.ReleaseMutex();
                    _singleInstanceMutex.Dispose();
                    _singleInstanceMutex = null;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"App.OnExit: mutex release failed: {ex.Message}");
            }

            base.OnExit(e);
        }

        /// <summary>
        /// Synchronous disposal for CA1001 compliance. The mutex is already
        /// released in <see cref="OnExit"/>; this is a safety net for cases
        /// where the app is disposed without going through the normal exit
        /// path (e.g., hosted in a test harness). Idempotent.
        /// </summary>
        private bool _appDisposed;
        public void Dispose()
        {
            if (_appDisposed) return;
            _appDisposed = true;
            try
            {
                if (_singleInstanceMutex != null)
                {
                    try { _singleInstanceMutex.ReleaseMutex(); } catch { }
                    _singleInstanceMutex.Dispose();
                    _singleInstanceMutex = null;
                }
            }
            catch { }
            GC.SuppressFinalize(this);
        }

        private void App_DispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
        {
            try { HandleException(e.Exception, "DispatcherUnhandledException"); }
            catch (Exception ex) { System.Diagnostics.Trace.TraceError($"App.App_DispatcherUnhandledException handler itself threw: {ex.Message}"); }

            // Mark as observed so the WPF crash dialog is suppressed — but only
            // for exceptions we actually logged. We always log above, so this is
            // safe.
            e.Handled = true;
        }

        private void TaskScheduler_UnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            try { HandleException(e.Exception, "UnobservedTaskException"); }
            catch (Exception ex) { System.Diagnostics.Trace.TraceError($"App.TaskScheduler_UnobservedTaskException handler itself threw: {ex.Message}"); }
            e.SetObserved();
        }

        private void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            try
            {
                var ex = e.ExceptionObject as Exception;
                HandleException(ex, "DomainUnhandledException");
            }
            catch (Exception ex) { System.Diagnostics.Trace.TraceError($"App.CurrentDomain_UnhandledException handler itself threw: {ex.Message}"); }
        }

        private void HandleException(Exception? ex, string source)
        {
            try
            {
                var baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppDataFolderName);
                var logDir = Path.Combine(baseDir, "logs");
                try { Directory.CreateDirectory(logDir); } catch (Exception dEx) { System.Diagnostics.Trace.TraceWarning($"HandleException: could not create log dir: {dEx.Message}"); }

                var fatalPath = Path.Combine(logDir, "fatal.log");
                var activityPath = Path.Combine(logDir, $"activity-{DateTime.Now:yyyy-MM-dd}.log");

                var msg = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}] {ex?.ToString() ?? "<no exception>"}{Environment.NewLine}";

                // File.AppendAllText is not thread-safe. Lock so concurrent
                // exception handlers do not interleave writes.
                lock (s_fatalLogLock)
                {
                    try { File.AppendAllText(fatalPath, msg); } catch (Exception wEx) { System.Diagnostics.Trace.TraceWarning($"HandleException: could not write to {fatalPath}: {wEx.Message}"); }
                    try { File.AppendAllText(activityPath, msg); } catch (Exception wEx) { System.Diagnostics.Trace.TraceWarning($"HandleException: could not write to {activityPath}: {wEx.Message}"); }
                }

                // Try to get main window from host and request graceful shutdown
                if (_host != null)
                {
                    try
                    {
                        var main = _host.Services.GetService<MainWindow>();
                        if (main != null)
                        {
                            // Request shutdown on UI thread
                            main.Dispatcher.BeginInvoke(new Action(() =>
                            {
                                try { main.RequestShutdown("A fatal error occurred. The application will close.\nSee logs for details."); }
                                catch (Exception mEx) { System.Diagnostics.Trace.TraceWarning($"HandleException: RequestShutdown failed: {mEx.Message}"); }
                            }));
                            return;
                        }
                    }
                    catch (Exception sEx) { System.Diagnostics.Trace.TraceWarning($"HandleException: could not reach MainWindow: {sEx.Message}"); }
                }

                // Fallback: show messagebox
                try
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try { MessageBox.Show($"A fatal error occurred and the application needs to close. See {fatalPath} for details.", "Fatal Error", MessageBoxButton.OK, MessageBoxImage.Error); }
                        catch { }
                        try { Shutdown(); } catch { }
                    }));
                }
                catch (Exception dEx) { System.Diagnostics.Trace.TraceWarning($"HandleException: dispatcher fallback failed: {dEx.Message}"); }
            }
            catch (Exception ex2) { System.Diagnostics.Trace.TraceError($"HandleException: outer catch: {ex2.Message}"); }
        }

        // P/Invoke to bring other instance to foreground
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);
    }
}
