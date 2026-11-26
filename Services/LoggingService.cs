using Serilog;
using Serilog.Events;

namespace FTP_Tool.Services
{
    /// <summary>
    /// Wraps Serilog and exposes a simple <see cref="Log(FTP_Tool.LogLevel, string)"/> API.
    /// </summary>
    /// <remarks>
    /// The settings snapshot parameter on <see cref="Log(FTP_Tool.Models.AppSettings, FTP_Tool.LogLevel, string)"/>
    /// has been removed — it was never used. The current minimum level is fixed at
    /// <see cref="ApplySettings(string, Models.AppSettings?)"/> time and the caller
    /// (<c>MainWindow.Log</c>) is responsible for the higher-level UI filter.
    /// </remarks>
    public class LoggingService : IDisposable
    {
        private ILogger? _logger;
        private bool _enabled;
        private readonly object _sync = new();

        public LoggingService(string filePath, Models.AppSettings settings)
        {
            ApplySettings(filePath, settings);
        }

        /// <summary>
        /// Apply new settings at runtime and recreate the Serilog logger accordingly.
        /// Thread-safe and disposes previous logger if any.
        /// </summary>
        public void ApplySettings(string filePath, Models.AppSettings? settings)
        {
            lock (_sync)
            {
                _enabled = settings?.LogToFile ?? true;
                var minLevel = MapLevel(settings?.MinimumLogLevel);
                var retention = Math.Max(1, settings?.LogRetentionDays ?? 30);

                // dispose existing logger if any
                try { (_logger as IDisposable)?.Dispose(); }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"LoggingService: disposing previous logger failed: {ex.Message}"); }

                if (_enabled)
                {
                    var cfg = new LoggerConfiguration()
                        .MinimumLevel.Is(minLevel);

                    // Serilog's async sink is fine; if it fails (e.g., path locked)
                    // fall back to synchronous writes so we still get logs.
                    try
                    {
                        cfg = cfg.WriteTo.Async(a => a.File(
                            path: filePath,
                            rollingInterval: RollingInterval.Day,
                            retainedFileCountLimit: retention,
                            outputTemplate: "[{Timestamp:yyyy-MM-dd HH:mm:ss}] [{Level}] {Message}{NewLine}"));
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Trace.TraceWarning($"LoggingService: async sink init failed, falling back to sync: {ex.Message}");
                        cfg = cfg.WriteTo.File(
                            path: filePath,
                            rollingInterval: RollingInterval.Day,
                            retainedFileCountLimit: retention,
                            outputTemplate: "[{Timestamp:yyyy-MM-dd HH:mm:ss}] [{Level}] {Message}{NewLine}");
                    }

                    _logger = cfg.CreateLogger();
                }
                else
                {
                    _logger = null;
                }
            }
        }

        public void Log(FTP_Tool.LogLevel level, string message)
        {
            // Snapshot the logger under the lock so a concurrent ApplySettings()
            // cannot dispose it while we are mid-call.
            ILogger? logger;
            lock (_sync)
            {
                if (!_enabled) return;
                logger = _logger;
            }

            if (logger == null) return;

            var ev = MapLevel(level);
            try
            {
                logger.Write(ev, message);
            }
            catch (Exception ex)
            {
                // Logging should never bring down the app.
                System.Diagnostics.Trace.TraceWarning($"LoggingService.Write failed: {ex.Message}");
            }
        }

        // Back-compat: keep the old signature so MainWindow.xaml.cs callers compile
        // without forcing a wider refactor. The settings parameter is ignored.
        public void Log(Models.AppSettings settings, FTP_Tool.LogLevel level, string message) => Log(level, message);

        public static bool ShouldLog(Models.AppSettings? settings, FTP_Tool.LogLevel level)
        {
            var min = MapLevel(settings?.MinimumLogLevel);
            return MapLevel(level) >= min;
        }

        private static LogEventLevel MapLevel(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return LogEventLevel.Information;
            return s.Trim().ToLowerInvariant() switch
            {
                "debug" => LogEventLevel.Debug,
                "info" => LogEventLevel.Information,
                "warning" => LogEventLevel.Warning,
                "error" => LogEventLevel.Error,
                _ => LogEventLevel.Information,
            };
        }

        private static LogEventLevel MapLevel(FTP_Tool.LogLevel level) => level switch
        {
            FTP_Tool.LogLevel.Debug => LogEventLevel.Debug,
            FTP_Tool.LogLevel.Info => LogEventLevel.Information,
            FTP_Tool.LogLevel.Warning => LogEventLevel.Warning,
            FTP_Tool.LogLevel.Error => LogEventLevel.Error,
            _ => LogEventLevel.Information,
        };

        public void Dispose()
        {
            lock (_sync)
            {
                try { (_logger as IDisposable)?.Dispose(); }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"LoggingService.Dispose failed: {ex.Message}"); }
                _logger = null;
            }
        }
    }
}
