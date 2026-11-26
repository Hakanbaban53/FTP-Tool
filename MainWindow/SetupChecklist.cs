using System.Windows;
using System.Windows.Controls;

namespace FTP_Tool
{
    /// <summary>
    /// Live status of the five setup steps on the Connection page. A step is done when its
    /// input is filled in. Step 5 is done only after a successful connection test, and any
    /// change to the connection inputs clears that result again.
    /// </summary>
    public partial class MainWindow
    {
        private const int SetupStepCount = 5;

        // True after a successful "Test connection", until one of the inputs changes.
        private bool _connectionVerified;

        private void InitSetupChecklist()
        {
            txtHost.TextChanged += (s, e) => ConnectionInputChanged();
            txtPort.TextChanged += (s, e) => ConnectionInputChanged();
            txtUsername.TextChanged += (s, e) => ConnectionInputChanged();
            txtPassword.PasswordChanged += (s, e) => ConnectionInputChanged();
            txtRemoteFolder.TextChanged += (s, e) => ConnectionInputChanged();
            txtLocalFolder.TextChanged += (s, e) => ConnectionInputChanged();

            UpdateSetupChecklist();
        }

        /// <summary>Called by the connection test with its result.</summary>
        private void SetConnectionVerified(bool ok)
        {
            _connectionVerified = ok;
            UpdateSetupChecklist();
        }

        private void ConnectionInputChanged()
        {
            _connectionVerified = false;
            UpdateSetupChecklist();
        }

        private void UpdateSetupChecklist()
        {
            bool hostDone = !string.IsNullOrWhiteSpace(txtHost.Text);
            bool loginDone = !string.IsNullOrWhiteSpace(txtUsername.Text) && txtPassword.Password.Length > 0;
            bool remoteDone = !string.IsNullOrWhiteSpace(txtRemoteFolder.Text);
            bool localDone = !string.IsNullOrWhiteSpace(txtLocalFolder.Text);
            bool testedDone = _connectionVerified;

            SetStepDone(stepStatus1, hostDone);
            SetStepDone(stepStatus2, loginDone);
            SetStepDone(stepStatus3, remoteDone);
            SetStepDone(stepStatus4, localDone);
            SetStepDone(stepStatus5, testedDone);

            int done = (hostDone ? 1 : 0) + (loginDone ? 1 : 0) + (remoteDone ? 1 : 0)
                       + (localDone ? 1 : 0) + (testedDone ? 1 : 0);

            txtSetupProgress.Text = Loc.F("setup.progress", done);
            txtSetupDone.Visibility = done == SetupStepCount ? Visibility.Visible : Visibility.Collapsed;
        }

        private static void SetStepDone(TextBlock glyph, bool done)
        {
            glyph.Text = done ? "✓" : "○";
            glyph.SetResourceReference(TextBlock.ForegroundProperty, done ? "SuccessBrush" : "SecondaryTextBrush");
        }
    }
}
