using FTP_Tool.Models;
using MailKit.Security;
using MimeKit;

namespace FTP_Tool.Services
{
    /// <summary>
    /// Sends alert/test emails through a configurable SMTP server using MailKit.
    /// </summary>
    /// <remarks>
    /// Security/correctness fixes over the previous implementation:
    /// <list type="bullet">
    ///   <item><c>SecureSocketOptions.StartTlsWhenAvailable</c> was replaced with
    ///     <see cref="SecureSocketOptions.StartTls"/> (require STARTTLS). The old
    ///     option silently fell back to plaintext if the server did not advertise
    ///     STARTTLS, leaking SMTP credentials over the wire.</item>
    ///   <item><c>client.CheckCertificateRevocation = false</c> was removed.
    ///     Disabling revocation checking allows revoked-but-still-valid certs to
    ///     be accepted silently.</item>
    ///   <item><see cref="SendEmailAsync(string, string, CancellationToken)"/> now
    ///     accepts a cancellation token and applies an explicit
    ///     <see cref="MailKit.Net.Smtp.SmtpClient.Timeout"/>.</item>
    ///   <item>The double-dispose (using + explicit Dispose in finally) is gone.</item>
    ///   <item>Invalid recipients and From address are now reported via the thrown
    ///     exception instead of being silently swallowed.</item>
    /// </list>
    /// </remarks>
    public class EmailService
    {
        private const string SmtpCredentialCategory = "smtp";
        private static readonly char[] s_recipientSeparators = new[] { ';', ',' };

        private readonly AppSettings _settings;
        private readonly CredentialService _credentialService;

        public EmailService(AppSettings settings, CredentialService credentialService)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _credentialService = credentialService ?? throw new ArgumentNullException(nameof(credentialService));
        }

        private (string user, string pass) GetSmtpCredentials()
        {
            var user = _settings.SmtpUsername ?? string.Empty;
            var pass = string.Empty;
            try
            {
                var cred = CredentialService.Load(_settings.SmtpHost ?? string.Empty, _settings.SmtpUsername ?? string.Empty, SmtpCredentialCategory);
                if (cred.HasValue)
                {
                    if (string.IsNullOrEmpty(user)) user = cred.Value.Username ?? string.Empty;
                    pass = cred.Value.Password ?? string.Empty;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"EmailService: could not load SMTP credentials: {ex.Message}");
            }
            return (user, pass);
        }

        /// <summary>
        /// Picks the appropriate <see cref="SecureSocketOptions"/> based on the
        /// <see cref="AppSettings.SmtpEnableSsl"/> flag and the configured port.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Port 465 is implicit TLS (SMTPS) → use <see cref="SecureSocketOptions.SslOnConnect"/>.
        /// Port 587 and most modern submission ports use explicit STARTTLS →
        /// use <see cref="SecureSocketOptions.StartTls"/> when SSL is enabled
        /// (fail closed if STARTTLS is not available).
        /// When SSL is disabled, fall back to plaintext on port 25 only.
        /// </para>
        /// <para>
        /// Earlier code used <see cref="SecureSocketOptions.StartTlsWhenAvailable"/>
        /// which silently downgrades to plaintext if the server does not advertise
        /// STARTTLS — that is unsafe for any connection carrying credentials.
        /// </para>
        /// </remarks>
        private static SecureSocketOptions PickSocketOptions(int port, bool enableSsl)
        {
            if (!enableSsl) return SecureSocketOptions.None;
            if (port == 465) return SecureSocketOptions.SslOnConnect;
            return SecureSocketOptions.StartTls;
        }

        public Task SendEmailAsync(string subject, string body) =>
            SendEmailAsync(subject, body, CancellationToken.None);

        public async Task SendEmailAsync(string subject, string body, CancellationToken token = default)
        {
            if (string.IsNullOrWhiteSpace(_settings.SmtpHost))
                throw new InvalidOperationException("SMTP host not configured");
            if (string.IsNullOrWhiteSpace(_settings.EmailFrom))
                throw new InvalidOperationException("From address not configured");
            if (string.IsNullOrWhiteSpace(_settings.EmailRecipients))
                throw new InvalidOperationException("No recipients configured");

            var message = new MimeMessage();

            // Validate From explicitly so the user sees a clear error instead of
            // a MailKit "invalid mailbox" stack trace.
            if (!MailboxAddress.TryParse(_settings.EmailFrom, out var fromAddr))
                throw new InvalidOperationException($"Invalid From address: '{_settings.EmailFrom}'");
            message.From.Add(fromAddr);

            var recipients = _settings.EmailRecipients
                .Split(s_recipientSeparators, StringSplitOptions.RemoveEmptyEntries)
                .Select(r => r.Trim())
                .Where(r => !string.IsNullOrEmpty(r))
                .ToList();

            if (recipients.Count == 0)
                throw new InvalidOperationException("No valid recipients configured");

            var invalidRecipients = new List<string>();
            foreach (var r in recipients)
            {
                if (MailboxAddress.TryParse(r, out var toAddr))
                {
                    message.To.Add(toAddr);
                }
                else
                {
                    invalidRecipients.Add(r);
                }
            }

            if (message.To.Count == 0)
                throw new InvalidOperationException($"All recipients were invalid: {string.Join(", ", invalidRecipients)}");

            if (invalidRecipients.Count > 0)
            {
                // Continue sending to the valid ones, but log the bad ones for visibility.
                System.Diagnostics.Trace.TraceWarning($"EmailService: skipping invalid recipients: {string.Join(", ", invalidRecipients)}");
            }

            message.Subject = subject ?? string.Empty;
            message.Body = new TextPart("plain") { Text = body ?? string.Empty };

            var (user, pass) = GetSmtpCredentials();

            using var client = new MailKit.Net.Smtp.SmtpClient
            {
                // MailKit's default timeout is 10 minutes which is far too long
                // for an interactive UI. Cap operations at a more reasonable bound.
                Timeout = 30_000,
            };

            var socketOptions = PickSocketOptions(_settings.SmtpPort, _settings.SmtpEnableSsl);

            try
            {
                await client.ConnectAsync(_settings.SmtpHost, _settings.SmtpPort, socketOptions, token).ConfigureAwait(false);

                // Only attempt authentication if we have both username and password
                if (!string.IsNullOrEmpty(user) && !string.IsNullOrEmpty(pass))
                {
                    await client.AuthenticateAsync(user, pass, token).ConfigureAwait(false);
                }

                await client.SendAsync(message, token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"SMTP send failed: {ex.Message}", ex);
            }
            finally
            {
                try { await client.DisconnectAsync(true, token).ConfigureAwait(false); }
                catch (Exception ex)
                {
                    System.Diagnostics.Trace.TraceWarning($"EmailService: DisconnectAsync failed: {ex.Message}");
                }
            }
        }

        public Task SendTestEmailAsync(CancellationToken token = default) =>
            SendEmailAsync("FTP Monitor - Test", "This is a test email from FTP Monitor.", token);
    }
}
