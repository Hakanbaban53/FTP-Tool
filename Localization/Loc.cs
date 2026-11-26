global using FTP_Tool.Localization;

using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;

namespace FTP_Tool.Localization
{
    /// <summary>
    /// Runtime language support. The strings live in <see cref="Strings"/>.
    /// </summary>
    /// <remarks>
    /// Code uses <see cref="T"/> and <see cref="F"/>. XAML uses <c>{DynamicResource key}</c>,
    /// which is served by a ResourceDictionary that <see cref="Apply"/> swaps in. This is the
    /// same mechanism the theme switch uses, so XAML text updates immediately.
    /// </remarks>
    public static class Loc
    {
        public const string Turkish = "tr";
        public const string English = "en";

        private static Dictionary<string, string> s_current = new(StringComparer.Ordinal);
        private static ResourceDictionary? s_resources;

        /// <summary>Active language code: "tr" or "en".</summary>
        public static string Language { get; private set; } = Turkish;

        /// <summary>
        /// A saved choice wins. Without one, English systems get English and everything else
        /// gets Turkish, which is the app's default language.
        /// </summary>
        public static string Resolve(string? savedLanguage)
        {
            if (string.Equals(savedLanguage, Turkish, StringComparison.OrdinalIgnoreCase)) return Turkish;
            if (string.Equals(savedLanguage, English, StringComparison.OrdinalIgnoreCase)) return English;
            return IsEnglishSystem() ? English : Turkish;
        }

        internal static bool IsEnglishSystem() =>
            string.Equals(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName, "en", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Reads the saved "Language" value from settings.json before the app host exists.
        /// Returns null when the file or the value is missing or unreadable.
        /// </summary>
        public static string? ReadSavedLanguage(string settingsPath)
        {
            try
            {
                if (!File.Exists(settingsPath)) return null;

                using var doc = JsonDocument.Parse(File.ReadAllText(settingsPath));
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (string.Equals(prop.Name, "Language", StringComparison.OrdinalIgnoreCase)
                        && prop.Value.ValueKind == JsonValueKind.String)
                    {
                        return prop.Value.GetString();
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // Unreadable settings: fall back to the system language. SettingsService reports the problem later.
            }
            return null;
        }

        /// <summary>
        /// Switches the active language and the XAML resources. Works before a window exists
        /// (the table is built even when there is no WPF application, e.g. in unit tests).
        /// </summary>
        public static void Apply(string language)
        {
            var lang = language == English ? English : Turkish;
            Language = lang;

            var table = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, en, tr) in Strings.Table)
            {
                table[key] = lang == English ? en : tr;
            }
            s_current = table;

            var app = System.Windows.Application.Current;
            if (app == null) return;

            var resources = new ResourceDictionary();
            foreach (var kv in table)
            {
                resources[kv.Key] = kv.Value;
            }

            var merged = app.Resources.MergedDictionaries;
            if (s_resources != null) merged.Remove(s_resources);
            merged.Insert(0, resources);
            s_resources = resources;
        }

        /// <summary>Looks up a string. Returns the key itself when it is unknown, so gaps are visible.</summary>
        public static string T(string key) => s_current.TryGetValue(key, out var value) ? value : key;

        /// <summary>Looks up a format string and fills in its {0}, {1}... placeholders.</summary>
        public static string F(string key, params object?[] args) =>
            string.Format(CultureInfo.InvariantCulture, T(key), args);
    }
}
