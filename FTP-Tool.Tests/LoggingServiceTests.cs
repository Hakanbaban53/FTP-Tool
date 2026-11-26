using FTP_Tool.Models;
using FTP_Tool.Services;

namespace FTP_Tool.Tests;

public sealed class LoggingServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ftptool-log-" + Guid.NewGuid().ToString("N"));
    private string LogPath => Path.Combine(_dir, "activity-.log");

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private string ReadAllLogs() =>
        Directory.Exists(_dir)
            ? string.Join("\n", Directory.GetFiles(_dir, "activity-*.log").Select(f =>
              {
                  using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                  using var r = new StreamReader(fs);
                  return r.ReadToEnd();
              }))
            : string.Empty;

    [Fact]
    public void Writes_messages_with_level_to_a_daily_file()
    {
        var svc = new LoggingService(LogPath, new AppSettings { MinimumLogLevel = "Debug" });
        svc.Log(LogLevel.Info, "hello world");
        svc.Log(LogLevel.Error, "something broke");
        svc.Dispose(); // flushes the async sink

        var text = ReadAllLogs();
        Assert.Contains("[Information] hello world", text);
        Assert.Contains("[Error] something broke", text);
        Assert.Contains(DateTime.Now.ToString("yyyyMMdd"), string.Join(",", Directory.GetFiles(_dir)));
    }

    [Fact]
    public void Messages_below_minimum_level_are_dropped()
    {
        var svc = new LoggingService(LogPath, new AppSettings { MinimumLogLevel = "Warning" });
        svc.Log(LogLevel.Debug, "dbg");
        svc.Log(LogLevel.Info, "inf");
        svc.Log(LogLevel.Warning, "wrn");
        svc.Dispose();

        var text = ReadAllLogs();
        Assert.DoesNotContain("dbg", text);
        Assert.DoesNotContain("inf", text);
        Assert.Contains("wrn", text);
    }

    [Fact]
    public void LogToFile_false_writes_nothing()
    {
        var svc = new LoggingService(LogPath, new AppSettings { LogToFile = false });
        svc.Log(LogLevel.Error, "should not appear");
        svc.Dispose();
        Assert.Empty(ReadAllLogs());
    }

    [Fact]
    public void ApplySettings_can_switch_logging_on_at_runtime()
    {
        var svc = new LoggingService(LogPath, new AppSettings { LogToFile = false });
        svc.Log(LogLevel.Error, "before");
        svc.ApplySettings(LogPath, new AppSettings { LogToFile = true });
        svc.Log(LogLevel.Error, "after");
        svc.Dispose();

        var text = ReadAllLogs();
        Assert.DoesNotContain("before", text);
        Assert.Contains("after", text);
    }

    [Fact]
    public void Log_after_dispose_does_not_throw()
    {
        var svc = new LoggingService(LogPath, new AppSettings());
        svc.Dispose();
        svc.Log(LogLevel.Error, "late");
        svc.Dispose();
    }

    [Fact]
    public void Non_ascii_message_is_written_intact()
    {
        var svc = new LoggingService(LogPath, new AppSettings());
        svc.Log(LogLevel.Info, "İndirme tamamlandı: şğüöç.csv");
        svc.Dispose();
        Assert.Contains("İndirme tamamlandı: şğüöç.csv", ReadAllLogs());
    }

    [Theory]
    [InlineData("Debug", LogLevel.Debug, true)]
    [InlineData("Info", LogLevel.Debug, false)]
    [InlineData("Info", LogLevel.Info, true)]
    [InlineData("warning", LogLevel.Info, false)]   // case-insensitive
    [InlineData("WARNING", LogLevel.Error, true)]
    [InlineData("Error", LogLevel.Warning, false)]
    [InlineData("garbage", LogLevel.Info, true)]    // unknown -> Info
    [InlineData("garbage", LogLevel.Debug, false)]
    [InlineData("", LogLevel.Info, true)]
    public void ShouldLog_honours_minimum_level(string min, LogLevel level, bool expected) =>
        Assert.Equal(expected, LoggingService.ShouldLog(new AppSettings { MinimumLogLevel = min }, level));

    [Fact]
    public void ShouldLog_with_null_settings_defaults_to_info()
    {
        Assert.True(LoggingService.ShouldLog(null, LogLevel.Info));
        Assert.False(LoggingService.ShouldLog(null, LogLevel.Debug));
    }
}
