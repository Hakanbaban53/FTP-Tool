using FTP_Tool.Models;
using FTP_Tool.Services;

namespace FTP_Tool.Tests;

public sealed class SettingsServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ftptool-tests-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_dir, "sub", "settings.json");

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public async Task Load_without_file_returns_defaults()
    {
        using var svc = new SettingsService(FilePath);
        var s = await svc.LoadAsync();
        Assert.Equal(21, s.Port);
        Assert.Equal(30, s.IntervalSeconds);
    }

    [Fact]
    public void Constructor_creates_parent_directory()
    {
        using var svc = new SettingsService(FilePath);
        Assert.True(Directory.Exists(Path.GetDirectoryName(FilePath)));
    }

    [Fact]
    public async Task Save_then_load_roundtrips_values()
    {
        using var svc = new SettingsService(FilePath);
        var s = new AppSettings
        {
            Host = "ftp.example.com",
            Port = 2121,
            Username = "ürün-kullanıcı", // non-ASCII must survive
            RemoteFolder = "/in/öğ",
            IntervalSeconds = 99,
            WindowWidth = 812.5,
            LastPage = "Alerts",
            AlertWeekdays = "Mon,Sat",
            WorkShifts = "08:00-17:00",
        };
        await svc.SaveAsync(s);

        var loaded = await svc.LoadAsync();
        Assert.Equal("ftp.example.com", loaded.Host);
        Assert.Equal(2121, loaded.Port);
        Assert.Equal("ürün-kullanıcı", loaded.Username);
        Assert.Equal("/in/öğ", loaded.RemoteFolder);
        Assert.Equal(99, loaded.IntervalSeconds);
        Assert.Equal(812.5, loaded.WindowWidth);
        Assert.Null(loaded.WindowHeight);
        Assert.Equal("Alerts", loaded.LastPage);
        Assert.Equal("Mon,Sat", loaded.AlertWeekdays);
        Assert.Equal("08:00-17:00", loaded.WorkShifts);
    }

    [Fact]
    public async Task Every_public_property_survives_a_roundtrip()
    {
        // Guards against serializer-behaviour changes across runtime versions and
        // against newly added AppSettings properties that do not serialize.
        using var svc = new SettingsService(FilePath);
        var original = new AppSettings();
        foreach (var p in typeof(AppSettings).GetProperties().Where(p => p.CanWrite))
        {
            object v;
            if (p.PropertyType == typeof(int)) v = 4242;
            else if (p.PropertyType == typeof(string)) v = "x-" + p.Name;
            else if (p.PropertyType == typeof(double?)) v = 3.25;
            else if (p.PropertyType == typeof(bool)) v = !(bool)p.GetValue(original)!;
            else throw new NotSupportedException($"Add a case for {p.PropertyType} ({p.Name})");
            p.SetValue(original, v);
        }

        await svc.SaveAsync(original);
        var loaded = await svc.LoadAsync();

        foreach (var p in typeof(AppSettings).GetProperties().Where(p => p.CanWrite))
            Assert.Equal(p.GetValue(original), p.GetValue(loaded));
    }

    [Fact]
    public async Task Save_overwrites_existing_file_and_leaves_no_tmp()
    {
        using var svc = new SettingsService(FilePath);
        await svc.SaveAsync(new AppSettings { Host = "one" });
        await svc.SaveAsync(new AppSettings { Host = "two" });

        Assert.Equal("two", (await svc.LoadAsync()).Host);
        Assert.False(File.Exists(FilePath + ".tmp"));
    }

    [Fact]
    public async Task Concurrent_saves_keep_the_file_valid()
    {
        using var svc = new SettingsService(FilePath);
        await Task.WhenAll(Enumerable.Range(0, 25).Select(i =>
            svc.SaveAsync(new AppSettings { Host = "host" + i, IntervalSeconds = i + 1 })));

        var loaded = await svc.LoadAsync();
        Assert.StartsWith("host", loaded.Host);
        Assert.False(File.Exists(FilePath + ".tmp"));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(FilePath)!, "*.bak"));
    }

    [Fact]
    public async Task Corrupt_file_returns_defaults_and_is_backed_up()
    {
        using var svc = new SettingsService(FilePath);
        await File.WriteAllTextAsync(FilePath, "{ this is not json");

        var s = await svc.LoadAsync();

        Assert.Equal(21, s.Port);
        var backups = Directory.GetFiles(Path.GetDirectoryName(FilePath)!, "settings.json.corrupt-*.bak");
        Assert.Single(backups);
        Assert.Equal("{ this is not json", await File.ReadAllTextAsync(backups[0]));
    }

    [Fact]
    public async Task Json_literal_null_returns_defaults()
    {
        using var svc = new SettingsService(FilePath);
        await File.WriteAllTextAsync(FilePath, "null");
        var s = await svc.LoadAsync();
        Assert.Equal(21, s.Port);
    }

    [Fact]
    public async Task Load_is_case_insensitive_and_missing_fields_keep_defaults()
    {
        using var svc = new SettingsService(FilePath);
        await File.WriteAllTextAsync(FilePath, "{\"host\":\"h\",\"PORT\":2200}");

        var s = await svc.LoadAsync();

        Assert.Equal("h", s.Host);
        Assert.Equal(2200, s.Port);
        Assert.Equal(30, s.IntervalSeconds);   // default kept
        Assert.Equal(587, s.SmtpPort);          // default kept
    }

    [Fact]
    public async Task Save_null_throws()
    {
        using var svc = new SettingsService(FilePath);
        await Assert.ThrowsAsync<ArgumentNullException>(() => svc.SaveAsync(null!));
    }

    [Fact]
    public void Dispose_is_idempotent()
    {
        var svc = new SettingsService(FilePath);
        svc.Dispose();
        svc.Dispose();
    }

    [Fact]
    public void Password_is_not_part_of_AppSettings()
    {
        // Secrets must live in Credential Manager, never in settings.json.
        Assert.DoesNotContain(typeof(AppSettings).GetProperties(),
            p => p.Name.Contains("Password", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AppSettings_key_defaults_are_pinned()
    {
        var s = new AppSettings();
        Assert.Equal(21, s.Port);
        Assert.Equal("/", s.RemoteFolder);
        Assert.Equal(30, s.IntervalSeconds);
        Assert.Equal(587, s.SmtpPort);
        Assert.True(s.SmtpEnableSsl);
        Assert.False(s.AlertsEnabled);
        Assert.Equal(15, s.AlertThresholdMinutes);
        Assert.Equal("Mon,Tue,Wed,Thu,Fri", s.AlertWeekdays);
        Assert.True(s.UsePassiveMode);
        Assert.Equal(3, s.MaxRetryAttempts);
        Assert.Equal("Info", s.MinimumLogLevel);
    }
}
