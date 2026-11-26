using FTP_Tool.Models;
using FTP_Tool.Services;

namespace FTP_Tool.Tests;

public class EmailServiceTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

    private static AppSettings Valid(int port = 25) => new()
    {
        SmtpHost = "127.0.0.1",
        SmtpPort = port,
        SmtpEnableSsl = false,
        EmailFrom = "monitor@example.com",
        EmailRecipients = "ops@example.com",
    };

    private static EmailService Svc(AppSettings s) => new(s, new CredentialService());

    // ---- constructor / validation (no network involved) ----

    [Fact]
    public void Constructor_rejects_nulls()
    {
        Assert.Throws<ArgumentNullException>(() => new EmailService(null!, new CredentialService()));
        Assert.Throws<ArgumentNullException>(() => new EmailService(new AppSettings(), null!));
    }

    [Fact]
    public async Task Missing_host_is_reported()
    {
        var s = Valid(); s.SmtpHost = "";
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(s).SendEmailAsync("s", "b"));
        Assert.Contains("SMTP host", ex.Message);
    }

    [Fact]
    public async Task Missing_from_is_reported()
    {
        var s = Valid(); s.EmailFrom = " ";
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(s).SendEmailAsync("s", "b"));
        Assert.Contains("From", ex.Message);
    }

    [Fact]
    public async Task Missing_recipients_is_reported()
    {
        var s = Valid(); s.EmailRecipients = "";
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(s).SendEmailAsync("s", "b"));
        Assert.Contains("recipients", ex.Message);
    }

    [Fact]
    public async Task Invalid_from_address_is_reported()
    {
        var s = Valid(); s.EmailFrom = "not an address@@";
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(s).SendEmailAsync("s", "b"));
        Assert.Contains("Invalid From", ex.Message);
    }

    [Fact]
    public async Task Only_separators_as_recipients_is_reported()
    {
        var s = Valid(); s.EmailRecipients = " ; , ;";
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(s).SendEmailAsync("s", "b"));
        Assert.Contains("recipient", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task All_invalid_recipients_is_reported()
    {
        var s = Valid(); s.EmailRecipients = "foo@@bar; @; a@";
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(s).SendEmailAsync("s", "b"));
        Assert.Contains("invalid", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Connection_failure_is_wrapped_with_a_clear_message()
    {
        // Grab a free port and close it so nothing is listening there.
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Svc(Valid(port)).SendEmailAsync("s", "b").WaitAsync(Patience));
        Assert.StartsWith("SMTP send failed", ex.Message);
        Assert.NotNull(ex.InnerException);
    }

    // ---- real MailKit conversation against the fake server ----

    [Fact]
    public async Task Sends_message_to_all_valid_recipients_and_skips_invalid_ones()
    {
        using var server = new FakeSmtpServer();
        var s = Valid(server.Port);
        s.EmailRecipients = "a@example.com; b@example.com , bad@@x";

        await Svc(s).SendEmailAsync("Hello Subject", "Body line 1\nBody line 2").WaitAsync(Patience);
        await server.MessageReceived.Task.WaitAsync(Patience);

        Assert.Contains("monitor@example.com", server.MailFrom);
        lock (server.Recipients)
        {
            Assert.Equal(2, server.Recipients.Count);
            Assert.Contains(server.Recipients, r => r.Contains("a@example.com"));
            Assert.Contains(server.Recipients, r => r.Contains("b@example.com"));
        }
        Assert.Contains("Subject: Hello Subject", server.Data);
        Assert.Contains("Body line 1", server.Data);
        Assert.Contains("Body line 2", server.Data);
    }

    [Fact]
    public async Task Non_ascii_subject_and_body_are_delivered()
    {
        using var server = new FakeSmtpServer();
        await Svc(Valid(server.Port)).SendEmailAsync("Uyarı: İndirme yok ğüşiöç", "Gövde: şğüöçıİ").WaitAsync(Patience);
        await server.MessageReceived.Task.WaitAsync(Patience);

        // MailKit encodes non-ASCII subject/body (RFC 2047 / transfer-encoding); we only check it arrived.
        Assert.False(string.IsNullOrWhiteSpace(server.Data));
        Assert.Contains("Subject:", server.Data);
    }

    [Fact]
    public async Task Test_email_helper_sends_a_message()
    {
        using var server = new FakeSmtpServer();
        await Svc(Valid(server.Port)).SendTestEmailAsync().WaitAsync(Patience);
        await server.MessageReceived.Task.WaitAsync(Patience);
        Assert.Contains("Subject: FTP Monitor - Test", server.Data);
    }

    [Fact]
    public async Task Cancelled_token_aborts_the_send()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var server = new FakeSmtpServer();

        await Assert.ThrowsAnyAsync<Exception>(
            () => Svc(Valid(server.Port)).SendEmailAsync("s", "b", cts.Token));
    }
}
