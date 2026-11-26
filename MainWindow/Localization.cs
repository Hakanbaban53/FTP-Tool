using System.Windows.Controls;

namespace FTP_Tool
{
    /// <summary>
    /// Language picker (General Settings) and the code paths that re-render text after a
    /// language switch. The translation table lives in Localization/Strings.cs.
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>Selects the saved language in the picker and wires it. Call once after settings load.</summary>
        private void InitLanguagePicker()
        {
            if (FindName("cmbLanguage") is not System.Windows.Controls.ComboBox picker) return;

            foreach (var item in picker.Items.OfType<ComboBoxItem>())
            {
                if (string.Equals(item.Tag as string, Loc.Language, StringComparison.Ordinal))
                {
                    picker.SelectedItem = item;
                    break;
                }
            }

            picker.SelectionChanged += (s, e) =>
            {
                if (picker.SelectedItem is not ComboBoxItem selected) return;
                if (selected.Tag is not string tag || tag == Loc.Language) return;
                ApplyLanguage(tag);
            };
        }

        private void ApplyLanguage(string language)
        {
            Loc.Apply(language);
            _settings.Language = language;
            _ = SaveSettingsAsync();
            RefreshLocalizedText();
        }

        /// <summary>
        /// XAML text updates by itself through DynamicResource. This re-renders the text that
        /// code generates. The tray menu keeps its texts until the next start.
        /// </summary>
        private void RefreshLocalizedText()
        {
            UpdateSidebarStatus(IsMonitoringActive);
            UpdateSidebarStats();
            UpdateSetupChecklist();

            if (FindName("txtMobileTitle") is System.Windows.Controls.TextBlock title)
            {
                title.Text = Loc.T("nav." + (_settings.LastPage ?? "Monitor").ToLowerInvariant());
            }
        }
    }
}
