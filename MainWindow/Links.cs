using System.Diagnostics;
using System.Windows;

namespace FTP_Tool
{
    /// <summary>
    /// Links on the About page. Both open in the default browser. The addresses are fixed
    /// constants, so the app only ever opens these two pages.
    /// </summary>
    public partial class MainWindow
    {
        private const string SourceCodeUrl = "https://github.com/Hakanbaban53/FTP-Tool";
        private const string DonateUrl = "https://github.com/sponsors/Hakanbaban53";

        private void BtnSourceCode_Click(object sender, RoutedEventArgs e) => OpenLink(SourceCodeUrl);

        private void BtnDonate_Click(object sender, RoutedEventArgs e) => OpenLink(DonateUrl);

        private void OpenLink(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log(Loc.F("c.open_url_failed", ex.Message), LogLevel.Warning);
            }
        }
    }
}
