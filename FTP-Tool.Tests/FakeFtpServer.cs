using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FTP_Tool.Tests;

/// <summary>
/// Minimal in-memory passive-mode FTP server (plain text, UNIX-style LIST, no MLST),
/// just enough for FluentFTP to connect, list, stat, download and delete.
/// Single user: <see cref="User"/> / <see cref="Password"/>.
/// </summary>
public sealed class FakeFtpServer : IDisposable
{
    public const string User = "tester";
    public const string Password = "pw";

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;

    public int Port { get; }
    public ConcurrentDictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);
    public ConcurrentDictionary<string, bool> Dirs { get; } = new(StringComparer.Ordinal);
    public ConcurrentQueue<string> DeletedPaths { get; } = new();
    public ConcurrentQueue<string> Commands { get; } = new();
    public int ConnectionCount;

    /// <summary>Number of upcoming RETR commands to answer with 451 (simulates flaky transfers).</summary>
    public int FailNextRetrs;

    public FakeFtpServer()
    {
        Dirs["/"] = true;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(AcceptAsync);
    }

    public void AddDir(string path) => Dirs[path] = true;
    public void AddFile(string path, byte[] data) => Files[path] = data;
    public void AddFile(string path, string text) => Files[path] = Encoding.UTF8.GetBytes(text);

    private async Task AcceptAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var c = await _listener.AcceptTcpClientAsync(_cts.Token);
                Interlocked.Increment(ref ConnectionCount);
                _ = Task.Run(() => HandleAsync(c));
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (SocketException) { }
    }

    private static string Parent(string path)
    {
        var i = path.LastIndexOf('/');
        return i <= 0 ? "/" : path[..i];
    }

    private static string Name(string path) => path[(path.LastIndexOf('/') + 1)..];

    private string Resolve(string cwd, string arg)
    {
        if (string.IsNullOrEmpty(arg)) return cwd;
        var p = arg.StartsWith('/') ? arg : (cwd == "/" ? "/" + arg : cwd + "/" + arg);
        if (p.Length > 1) p = p.TrimEnd('/');
        return p;
    }

    private string ListLine(string path, bool isDir, long size) =>
        $"{(isDir ? "d" : "-")}rw-r--r-- 1 owner group {size,12} Nov 23 10:00 {Name(path)}";

    private IEnumerable<string> ListingFor(string path)
    {
        if (Files.TryGetValue(path, out var f))
        {
            yield return ListLine(path, false, f.Length);
            yield break;
        }
        foreach (var d in Dirs.Keys.Where(d => d != "/" && Parent(d) == path).OrderBy(d => d, StringComparer.Ordinal))
            yield return ListLine(d, true, 0);
        foreach (var kv in Files.Where(kv => Parent(kv.Key) == path).OrderBy(kv => kv.Key, StringComparer.Ordinal))
            yield return ListLine(kv.Key, false, kv.Value.Length);
    }

    private async Task HandleAsync(TcpClient client)
    {
        TcpListener? pasv = null;
        try
        {
            using var owned = client;
            using var stream = client.GetStream();
            var utf8 = new UTF8Encoding(false);
            using var reader = new StreamReader(stream, utf8);
            using var writer = new StreamWriter(stream, utf8) { NewLine = "\r\n", AutoFlush = true };

            var cwd = "/";
            string? user = null;
            var loggedIn = false;

            await writer.WriteLineAsync("220 fake ftp ready");

            string? line;
            while ((line = await reader.ReadLineAsync()) != null)
            {
                Commands.Enqueue(line);
                var sp = line.IndexOf(' ');
                var cmd = (sp < 0 ? line : line[..sp]).ToUpperInvariant();
                var arg = sp < 0 ? string.Empty : line[(sp + 1)..];

                switch (cmd)
                {
                    case "USER":
                        user = arg;
                        await writer.WriteLineAsync("331 password please");
                        break;
                    case "PASS":
                        if (user == User && arg == Password)
                        {
                            loggedIn = true;
                            await writer.WriteLineAsync("230 logged in");
                        }
                        else
                        {
                            await writer.WriteLineAsync("530 Login incorrect (bad username or password)");
                        }
                        break;
                    case "AUTH":
                    case "PBSZ":
                    case "PROT":
                        await writer.WriteLineAsync("502 not implemented");
                        break;
                    case "FEAT":
                        await writer.WriteAsync("211-Features:\r\n UTF8\r\n SIZE\r\n MDTM\r\n211 End\r\n");
                        break;
                    case "OPTS":
                        await writer.WriteLineAsync("200 OK");
                        break;
                    case "SYST":
                        await writer.WriteLineAsync("215 UNIX Type: L8");
                        break;
                    case "PWD":
                        await writer.WriteLineAsync($"257 \"{cwd}\" is the current directory");
                        break;
                    case "TYPE":
                    case "NOOP":
                    case "MODE":
                    case "STRU":
                        await writer.WriteLineAsync("200 OK");
                        break;
                    case "CWD":
                        {
                            var p = Resolve(cwd, arg);
                            if (Dirs.ContainsKey(p)) { cwd = p; await writer.WriteLineAsync("250 OK"); }
                            else await writer.WriteLineAsync("550 No such directory");
                            break;
                        }
                    case "SIZE":
                        {
                            var p = Resolve(cwd, arg);
                            if (Files.TryGetValue(p, out var d)) await writer.WriteLineAsync($"213 {d.Length}");
                            else await writer.WriteLineAsync("550 No such file");
                            break;
                        }
                    case "MDTM":
                        {
                            var p = Resolve(cwd, arg);
                            if (Files.ContainsKey(p)) await writer.WriteLineAsync("213 20261123100000");
                            else await writer.WriteLineAsync("550 No such file");
                            break;
                        }
                    case "PASV":
                        pasv?.Stop();
                        pasv = new TcpListener(IPAddress.Loopback, 0);
                        pasv.Start();
                        var port = ((IPEndPoint)pasv.LocalEndpoint).Port;
                        await writer.WriteLineAsync($"227 Entering Passive Mode (127,0,0,1,{port >> 8},{port & 255})");
                        break;
                    case "EPSV":
                        await writer.WriteLineAsync("502 use PASV");
                        break;
                    case "LIST":
                    case "NLST":
                        {
                            if (!loggedIn) { await writer.WriteLineAsync("530 not logged in"); break; }
                            var path = cwd;
                            var rest = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => !t.StartsWith('-')).ToArray();
                            if (rest.Length > 0) path = Resolve(cwd, string.Join(' ', rest));

                            if (!Dirs.ContainsKey(path) && !Files.ContainsKey(path))
                            {
                                await writer.WriteLineAsync("550 No such file or directory");
                                break;
                            }
                            if (pasv == null) { await writer.WriteLineAsync("425 use PASV first"); break; }

                            await writer.WriteLineAsync("150 Here comes the listing");
                            using (var data = await pasv.AcceptTcpClientAsync(_cts.Token))
                            using (var ds = data.GetStream())
                            {
                                var text = string.Concat(ListingFor(path).Select(l => l + "\r\n"));
                                var bytes = utf8.GetBytes(text);
                                await ds.WriteAsync(bytes, _cts.Token);
                            }
                            pasv.Stop(); pasv = null;
                            await writer.WriteLineAsync("226 Transfer complete");
                            break;
                        }
                    case "RETR":
                        {
                            var path = Resolve(cwd, arg);
                            if (!Files.TryGetValue(path, out var bytes)) { await writer.WriteLineAsync("550 No such file"); break; }
                            if (pasv == null) { await writer.WriteLineAsync("425 use PASV first"); break; }

                            if (Interlocked.Decrement(ref FailNextRetrs) >= 0)
                            {
                                await writer.WriteLineAsync("451 Simulated transfer failure");
                                pasv.Stop(); pasv = null;
                                break;
                            }
                            Interlocked.Exchange(ref FailNextRetrs, 0);

                            await writer.WriteLineAsync("150 Opening data connection");
                            using (var data = await pasv.AcceptTcpClientAsync(_cts.Token))
                            using (var ds = data.GetStream())
                            {
                                await ds.WriteAsync(bytes, _cts.Token);
                            }
                            pasv.Stop(); pasv = null;
                            await writer.WriteLineAsync("226 Transfer complete");
                            break;
                        }
                    case "DELE":
                        {
                            var path = Resolve(cwd, arg);
                            if (Files.TryRemove(path, out _))
                            {
                                DeletedPaths.Enqueue(path);
                                await writer.WriteLineAsync("250 Deleted");
                            }
                            else await writer.WriteLineAsync("550 No such file");
                            break;
                        }
                    case "QUIT":
                        await writer.WriteLineAsync("221 bye");
                        pasv?.Stop();
                        return;
                    default:
                        await writer.WriteLineAsync("502 Command not implemented");
                        break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        catch (SocketException) { }
        finally
        {
            try { pasv?.Stop(); } catch { }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Stop();
        try { _acceptLoop.Wait(TimeSpan.FromSeconds(2)); } catch { }
        _cts.Dispose();
    }
}
