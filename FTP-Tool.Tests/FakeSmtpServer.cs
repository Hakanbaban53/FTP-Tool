using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FTP_Tool.Tests;

/// <summary>
/// Minimal in-process SMTP server (no TLS, no AUTH) that records what a client sends.
/// Lets us exercise the real MailKit code path without any network access.
/// </summary>
public sealed class FakeSmtpServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;

    public int Port { get; }
    public List<string> Recipients { get; } = new();
    public string? MailFrom { get; private set; }
    public string? Data { get; private set; }
    public TaskCompletionSource MessageReceived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public FakeSmtpServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(AcceptAsync);
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                _ = Task.Run(() => HandleAsync(client));
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (SocketException) { }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using var owned = client;
        try
        {
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII);
            using var writer = new StreamWriter(stream, new ASCIIEncoding()) { NewLine = "\r\n", AutoFlush = true };

            await writer.WriteLineAsync("220 fake.local ESMTP ready");
            string? line;
            while ((line = await reader.ReadLineAsync()) != null)
            {
                var cmd = line.ToUpperInvariant();
                if (cmd.StartsWith("EHLO") || cmd.StartsWith("HELO"))
                {
                    await writer.WriteLineAsync("250 fake.local");
                }
                else if (cmd.StartsWith("MAIL FROM"))
                {
                    MailFrom = line;
                    await writer.WriteLineAsync("250 OK");
                }
                else if (cmd.StartsWith("RCPT TO"))
                {
                    lock (Recipients) Recipients.Add(line);
                    await writer.WriteLineAsync("250 OK");
                }
                else if (cmd.StartsWith("DATA"))
                {
                    await writer.WriteLineAsync("354 go ahead");
                    var sb = new StringBuilder();
                    while ((line = await reader.ReadLineAsync()) != null && line != ".")
                        sb.AppendLine(line);
                    Data = sb.ToString();
                    await writer.WriteLineAsync("250 queued");
                    MessageReceived.TrySetResult();
                }
                else if (cmd.StartsWith("QUIT"))
                {
                    await writer.WriteLineAsync("221 bye");
                    break;
                }
                else
                {
                    await writer.WriteLineAsync("250 OK");
                }
            }
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Stop();
        try { _acceptLoop.Wait(TimeSpan.FromSeconds(2)); } catch { }
        _cts.Dispose();
    }
}
