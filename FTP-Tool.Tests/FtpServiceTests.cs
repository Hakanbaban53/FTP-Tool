using System.Net;
using FTP_Tool.Services;

namespace FTP_Tool.Tests;

public sealed class FtpServiceTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly FakeFtpServer _server = new();
    private readonly FtpService _ftp = new();
    private readonly string _local = Path.Combine(Path.GetTempPath(), "ftptool-dl-" + Guid.NewGuid().ToString("N"));
    private readonly List<(string Msg, LogLevel Level)> _logs = new();

    public FtpServiceTests()
    {
        Directory.CreateDirectory(_local);
        _ftp.ApplyOptions(connectionTimeoutSeconds: 5, maxAttempts: 1, usePassive: true);
        _ftp.Logger = (m, l) => { lock (_logs) _logs.Add((m, l)); };
    }

    public void Dispose()
    {
        _ftp.Dispose();
        _server.Dispose();
        try { Directory.Delete(_local, true); } catch { }
    }

    private static NetworkCredential Good => new(FakeFtpServer.User, FakeFtpServer.Password);
    private string Host => "127.0.0.1";
    private int Port => _server.Port;

    // ---- argument validation (no network) ----

    [Fact]
    public async Task EnsureConnected_validates_arguments()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _ftp.EnsureConnectedAsync("", 21, Good, default));
        await Assert.ThrowsAsync<ArgumentNullException>(() => _ftp.EnsureConnectedAsync("h", 21, null!, default));
        await Assert.ThrowsAsync<ArgumentException>(() => _ftp.EnsureConnectedAsync("h", 21, new NetworkCredential("", "p"), default));
    }

    [Fact]
    public async Task Using_a_disposed_service_throws()
    {
        var svc = new FtpService();
        svc.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => svc.EnsureConnectedAsync("h", 21, Good, default));
    }

    [Fact]
    public void ApplyOptions_clamps_to_minimums_without_throwing()
    {
        _ftp.ApplyOptions(0, 0, false);
        _ftp.ApplyOptions(-5, -5, true);
    }

    // ---- connect ----

    [Fact]
    public async Task Connects_and_reports_IsConnected()
    {
        Assert.False(_ftp.IsConnected);
        await _ftp.EnsureConnectedAsync(Host, Port, Good, default).WaitAsync(Patience);
        Assert.True(_ftp.IsConnected);
    }

    [Fact]
    public async Task Second_call_with_same_credentials_reuses_the_connection()
    {
        await _ftp.EnsureConnectedAsync(Host, Port, Good, default).WaitAsync(Patience);
        await _ftp.EnsureConnectedAsync(Host, Port, Good, default).WaitAsync(Patience);
        Assert.Equal(1, _server.ConnectionCount);
    }

    [Fact]
    public async Task Changing_credentials_creates_a_new_connection()
    {
        await _ftp.EnsureConnectedAsync(Host, Port, Good, default).WaitAsync(Patience);
        // Same user, different password -> client must be rebuilt (and then fail auth).
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _ftp.EnsureConnectedAsync(Host, Port, new NetworkCredential(FakeFtpServer.User, "other"), default).WaitAsync(Patience));
        Assert.Equal(2, _server.ConnectionCount);
    }

    [Fact]
    public async Task Wrong_password_fails_with_authentication_error()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _ftp.EnsureConnectedAsync(Host, Port, new NetworkCredential(FakeFtpServer.User, "WRONG"), default).WaitAsync(Patience));
        Assert.Contains("Authentication failed", ex.Message);
    }

    [Fact]
    public async Task Unreachable_server_fails_with_clear_error()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var closedPort = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _ftp.EnsureConnectedAsync(Host, closedPort, Good, default).WaitAsync(Patience));
        Assert.Contains("Failed to connect", ex.Message);
    }

    [Fact]
    public async Task Cancelled_token_aborts_connect()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _ftp.EnsureConnectedAsync(Host, Port, Good, cts.Token));
    }

    // ---- listing ----

    private void SeedInbox()
    {
        _server.AddDir("/in");
        _server.AddDir("/in/RDB");
        _server.AddFile("/in/a.txt", "AAAA");
        _server.AddFile("/in/b.csv", "bb,bb\n1,2\n");
    }

    [Fact]
    public async Task ListFiles_returns_files_and_excludes_directories()
    {
        SeedInbox(); // contains a directory named RDB - the historical "1 KB garbage file" bug
        var files = await _ftp.ListFilesAsync(Host, Port, Good, "/in", default).WaitAsync(Patience);
        Assert.Equal(new[] { "a.txt", "b.csv" }, files.OrderBy(f => f, StringComparer.Ordinal));
    }

    [Fact]
    public async Task ListEntries_flags_directories()
    {
        SeedInbox();
        var entries = await _ftp.ListEntriesAsync(Host, Port, Good, "/in", default).WaitAsync(Patience);
        Assert.Contains(("RDB", true), entries);
        Assert.Contains(("a.txt", false), entries);
        Assert.Contains(("b.csv", false), entries);
    }

    [Fact]
    public async Task Empty_folder_lists_nothing()
    {
        _server.AddDir("/empty");
        var files = await _ftp.ListFilesAsync(Host, Port, Good, "/empty", default).WaitAsync(Patience);
        Assert.Empty(files);
    }

    [Theory]
    [InlineData("in")]
    [InlineData("/in/")]
    [InlineData("\\in")]
    public async Task Folder_path_is_normalised(string folder)
    {
        SeedInbox();
        var files = await _ftp.ListFilesAsync(Host, Port, Good, folder, default).WaitAsync(Patience);
        Assert.Equal(2, files.Length);
    }

    [Fact]
    public async Task Root_folder_can_be_listed()
    {
        _server.AddFile("/root.txt", "r");
        var files = await _ftp.ListFilesAsync(Host, Port, Good, "/", default).WaitAsync(Patience);
        Assert.Contains("root.txt", files);
    }

    [Fact]
    public async Task GetFileSize_returns_size_or_null()
    {
        SeedInbox();
        Assert.Equal(4, await _ftp.GetFileSizeAsync(Host, Port, Good, "/in/a.txt", default).WaitAsync(Patience));
        // FluentFTP reports a missing file as -1 (the XML doc says null); either means "no size".
        var missing = await _ftp.GetFileSizeAsync(Host, Port, Good, "/in/missing.txt", default).WaitAsync(Patience);
        Assert.True(missing is null or < 0, $"expected no size, got {missing}");
    }

    [Fact]
    public async Task DirectoryExists_distinguishes_present_and_absent()
    {
        SeedInbox();
        Assert.True(await _ftp.DirectoryExistsAsync(Host, Port, Good, "/in", default).WaitAsync(Patience));
        Assert.False(await _ftp.DirectoryExistsAsync(Host, Port, Good, "/nope", default).WaitAsync(Patience));
    }

    // ---- downloads ----

    [Fact]
    public async Task Download_saves_file_with_exact_content_and_leaves_no_part_file()
    {
        SeedInbox();
        var r = await _ftp.DownloadFileAsync(Host, Port, Good, "/in", "b.csv", _local, deleteAfter: false, default).WaitAsync(Patience);

        Assert.True(r.Success, r.ErrorMessage);
        Assert.False(r.Skipped);
        Assert.False(r.Deleted);
        Assert.Equal(Path.Combine(_local, "b.csv"), r.LocalPath);
        Assert.Equal("/in/b.csv", r.RemotePath);
        Assert.Equal("bb,bb\n1,2\n", await File.ReadAllTextAsync(r.LocalPath!));
        Assert.Empty(Directory.GetFiles(_local, "*.part"));
        Assert.True(_server.Files.ContainsKey("/in/b.csv"), "remote file must be kept when deleteAfter=false");
    }

    [Fact]
    public async Task Download_with_deleteAfter_removes_the_remote_file()
    {
        SeedInbox();
        var r = await _ftp.DownloadFileAsync(Host, Port, Good, "/in", "a.txt", _local, deleteAfter: true, default).WaitAsync(Patience);

        Assert.True(r.Success, r.ErrorMessage);
        Assert.True(r.Deleted);
        Assert.False(_server.Files.ContainsKey("/in/a.txt"));
        Assert.Contains("/in/a.txt", _server.DeletedPaths);
        Assert.Equal("AAAA", await File.ReadAllTextAsync(Path.Combine(_local, "a.txt")));
    }

    [Fact]
    public async Task Binary_file_of_several_hundred_KB_is_byte_identical()
    {
        _server.AddDir("/in");
        var data = new byte[700_000];
        new Random(42).NextBytes(data);
        _server.AddFile("/in/blob.bin", data);

        var r = await _ftp.DownloadFileAsync(Host, Port, Good, "/in", "blob.bin", _local, false, default).WaitAsync(Patience);

        Assert.True(r.Success, r.ErrorMessage);
        Assert.Equal(data, await File.ReadAllBytesAsync(r.LocalPath!));
    }

    [Fact]
    public async Task Existing_local_file_with_same_size_is_skipped()
    {
        SeedInbox();
        await File.WriteAllTextAsync(Path.Combine(_local, "a.txt"), "ZZZZ"); // same length as remote "AAAA"

        var r = await _ftp.DownloadFileAsync(Host, Port, Good, "/in", "a.txt", _local, deleteAfter: true, default).WaitAsync(Patience);

        Assert.True(r.Success);
        Assert.True(r.Skipped);
        Assert.Equal("ZZZZ", await File.ReadAllTextAsync(Path.Combine(_local, "a.txt"))); // untouched
        Assert.True(_server.Files.ContainsKey("/in/a.txt"), "skipped download must not delete the remote file");
    }

    [Fact]
    public async Task Existing_local_file_with_different_size_is_replaced()
    {
        SeedInbox();
        await File.WriteAllTextAsync(Path.Combine(_local, "a.txt"), "old and longer content");

        var r = await _ftp.DownloadFileAsync(Host, Port, Good, "/in", "a.txt", _local, false, default).WaitAsync(Patience);

        Assert.True(r.Success, r.ErrorMessage);
        Assert.False(r.Skipped);
        Assert.Equal("AAAA", await File.ReadAllTextAsync(Path.Combine(_local, "a.txt")));
    }

    [Fact]
    public async Task Directory_is_never_downloaded_as_a_file()
    {
        SeedInbox();
        var r = await _ftp.DownloadFileAsync(Host, Port, Good, "/in", "RDB", _local, false, default).WaitAsync(Patience);

        Assert.False(r.Success);
        Assert.Contains("directory", r.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.GetFileSystemEntries(_local));
    }

    [Fact]
    public async Task Missing_remote_file_fails_cleanly_without_leaving_files()
    {
        SeedInbox();
        var r = await _ftp.DownloadFileAsync(Host, Port, Good, "/in", "ghost.txt", _local, false, default).WaitAsync(Patience);

        Assert.False(r.Success);
        Assert.NotNull(r.ErrorMessage);
        Assert.Empty(Directory.GetFileSystemEntries(_local));
    }

    [Fact]
    public async Task Failed_transfer_is_retried_and_then_succeeds()
    {
        SeedInbox();
        _ftp.ApplyOptions(5, maxAttempts: 3, usePassive: true);
        _server.FailNextRetrs = 1; // first RETR returns 451

        var r = await _ftp.DownloadFileAsync(Host, Port, Good, "/in", "a.txt", _local, false, default).WaitAsync(Patience);

        Assert.True(r.Success, r.ErrorMessage);
        Assert.Equal("AAAA", await File.ReadAllTextAsync(Path.Combine(_local, "a.txt")));
        lock (_logs) Assert.Contains(_logs, l => l.Level == LogLevel.Warning && l.Msg.Contains("attempt 1"));
    }

    [Fact]
    public async Task Persistent_failure_gives_up_after_max_attempts_and_cleans_up()
    {
        SeedInbox();
        _ftp.ApplyOptions(5, maxAttempts: 2, usePassive: true);
        _server.FailNextRetrs = 99;

        var r = await _ftp.DownloadFileAsync(Host, Port, Good, "/in", "a.txt", _local, true, default).WaitAsync(Patience);

        Assert.False(r.Success);
        Assert.False(r.Deleted);
        Assert.True(_server.Files.ContainsKey("/in/a.txt"), "must not delete remote file after failed download");
        Assert.Empty(Directory.GetFileSystemEntries(_local));
        lock (_logs) Assert.Contains(_logs, l => l.Level == LogLevel.Error);
    }

    [Fact]
    public async Task Download_with_cancelled_token_does_not_succeed()
    {
        SeedInbox();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        try
        {
            var r = await _ftp.DownloadFileAsync(Host, Port, Good, "/in", "a.txt", _local, false, cts.Token).WaitAsync(Patience);
            Assert.False(r.Success);
        }
        catch (OperationCanceledException)
        {
            // also acceptable: cancellation surfaced while connecting
        }
        Assert.Empty(Directory.GetFileSystemEntries(_local));
    }

    [Fact]
    public async Task Unicode_file_name_roundtrips()
    {
        _server.AddDir("/in");
        _server.AddFile("/in/rapor-şğüöçİ.txt", "merhaba");

        var files = await _ftp.ListFilesAsync(Host, Port, Good, "/in", default).WaitAsync(Patience);
        Assert.Contains("rapor-şğüöçİ.txt", files);

        var r = await _ftp.DownloadFileAsync(Host, Port, Good, "/in", "rapor-şğüöçİ.txt", _local, false, default).WaitAsync(Patience);
        Assert.True(r.Success, r.ErrorMessage);
        Assert.Equal("merhaba", await File.ReadAllTextAsync(Path.Combine(_local, "rapor-şğüöçİ.txt")));
    }

    [Fact]
    public async Task Download_from_root_folder_builds_correct_remote_path()
    {
        _server.AddFile("/top.txt", "top");
        var r = await _ftp.DownloadFileAsync(Host, Port, Good, "/", "top.txt", _local, false, default).WaitAsync(Patience);
        Assert.True(r.Success, r.ErrorMessage);
        Assert.Equal("/top.txt", r.RemotePath);
    }

    [Fact]
    public async Task DisposeAsync_after_use_is_clean()
    {
        await _ftp.EnsureConnectedAsync(Host, Port, Good, default).WaitAsync(Patience);
        await _ftp.DisposeAsync();
        Assert.False(_ftp.IsConnected);
    }
}
