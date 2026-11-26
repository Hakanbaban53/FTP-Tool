using System.Windows;
using Microsoft.Win32;

namespace FTP_Tool.Services
{
    /// <summary>
    /// Applies Light/Dark/System themes to the WPF application resources.
    /// </summary>
    /// <remarks>
    /// Made static intentionally — it just swaps entries in
    /// <see cref="System.Windows.Application.Resources"/>. The
    /// <see cref="SystemEvents.UserPreferenceChanged"/> subscription is now
    /// filtered to <see cref="UserPreferenceCategory.Color"/> only (was firing
    /// on every preference change including mouse/keyboard/power).
    /// </remarks>
    public static class ThemeService
    {
        public enum Theme { Light, Dark, System }

        private const string LightThemeResource = "Theme/LightTheme.xaml";
        private const string DarkThemeResource = "Theme/DarkTheme.xaml";
        private const string RegistryThemesPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        private const string AppsUseLightThemeValue = "AppsUseLightTheme";

        private static bool _listeningToSystem;
        private static UserPreferenceChangedEventHandler? _sysHandler;

        public static void ApplyTheme(Theme theme)
        {
            // If requested theme is System we resolve to Light/Dark based on registry
            if (theme == Theme.System)
            {
                StartSystemThemeMonitoring();
                theme = GetSystemTheme() == true ? Theme.Light : Theme.Dark;
            }
            else
            {
                StopSystemThemeMonitoring();
            }

            var app = System.Windows.Application.Current;
            if (app == null) return;
            var mergedDictionaries = app.Resources.MergedDictionaries;

            // Remove ALL existing theme dictionaries to prevent accumulation.
            for (int i = mergedDictionaries.Count - 1; i >= 0; i--)
            {
                var d = mergedDictionaries[i];
                if (d.Source != null &&
                    (d.Source.OriginalString.Contains("LightTheme.xaml", StringComparison.OrdinalIgnoreCase)
                     || d.Source.OriginalString.Contains("DarkTheme.xaml", StringComparison.OrdinalIgnoreCase)))
                {
                    mergedDictionaries.RemoveAt(i);
                }
            }

            string themeUri = theme == Theme.Light ? LightThemeResource : DarkThemeResource;
            ResourceDictionary newTheme;
            try
            {
                newTheme = new ResourceDictionary { Source = new Uri(themeUri, UriKind.Relative) };
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError($"ThemeService: failed to load '{themeUri}': {ex.Message}");
                return;
            }
            mergedDictionaries.Add(newTheme);
        }

        private static void StartSystemThemeMonitoring()
        {
            if (_listeningToSystem) return;
            try
            {
                _sysHandler = OnUserPreferenceChanged;
                SystemEvents.UserPreferenceChanged += _sysHandler;
                _listeningToSystem = true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"ThemeService: could not subscribe to SystemEvents: {ex.Message}");
            }
        }

        private static void StopSystemThemeMonitoring()
        {
            if (!_listeningToSystem) return;
            try
            {
                if (_sysHandler != null) SystemEvents.UserPreferenceChanged -= _sysHandler;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"ThemeService: could not unsubscribe from SystemEvents: {ex.Message}");
            }
            _listeningToSystem = false;
            _sysHandler = null;
        }

        private static void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
        {
            // Only react to color/personalization changes; ignore mouse, keyboard, etc.
            if (e.Category != UserPreferenceCategory.Color) return;

            try
            {
                var isLight = GetSystemTheme();
                var themeToApply = (isLight == true) ? Theme.Light : Theme.Dark;
                var app = System.Windows.Application.Current;
                if (app == null) return;
                app.Dispatcher.BeginInvoke(new Action(() => ApplyTheme(themeToApply)));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"ThemeService.OnUserPreferenceChanged failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Returns true when system/apps theme is light, false for dark, null when unknown.
        /// </summary>
        private static bool? GetSystemTheme()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RegistryThemesPath);
                if (key == null) return null;
                var val = key.GetValue(AppsUseLightThemeValue);
                // AppsUseLightTheme is always REG_DWORD (int) on Windows; the byte
                // branch in earlier code was dead.
                if (val is int i) return i != 0;
                return null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"ThemeService.GetSystemTheme failed: {ex.Message}");
                return null;
            }
        }
    }
}
