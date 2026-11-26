using System.Windows;
using MessageBox = System.Windows.MessageBox;

namespace FTP_Tool
{
    public partial class MainWindow
    {
        /// <summary>
        /// Called from <see cref="App"/> to request application shutdown in fatal
        /// situations. Cancels monitoring without blocking the UI thread, shows
        /// a modal message, then shuts down.
        /// </summary>
        public void RequestShutdown(string message)
        {
            // Don't await — RequestShutdown is the terminal step and we don't
            // want a slow FTP cancel to delay the user-facing error dialog.
            _ = StopMonitoringAsync("Shutting down due to fatal error");

            try { MessageBox.Show(message, Loc.T("title.app_error"), MessageBoxButton.OK, MessageBoxImage.Error); }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"RequestShutdown: MessageBox failed: {ex.Message}"); }

            try { System.Windows.Application.Current.Shutdown(); }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"RequestShutdown: Shutdown failed: {ex.Message}"); }
        }

        // The previous Window_StateChanged had an empty body wrapped in try/catch.
        // Removed as dead code. If the XAML still references StateChanged, hook up
        // an empty no-op handler or remove the XAML attribute (we did the latter
        // in MainWindow.xaml).
    }
}
