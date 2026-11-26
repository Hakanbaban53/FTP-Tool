using FTP_Tool.Services;
using FTP_Tool.ViewModels;

namespace FTP_Tool.Tests;

public class MainViewModelTests
{
    [Fact]
    public void Constructor_rejects_null_service() =>
        Assert.Throws<ArgumentNullException>(() => new MainViewModel(null!));

    [Fact]
    public void Defaults_match_what_the_ui_shows_on_startup()
    {
        using var ftp = new FtpService();
        using var vm = new MainViewModel(ftp);
        Assert.Equal("Ready", vm.StatusText);
        Assert.Equal("-", vm.LastCheck);
        Assert.Equal("-", vm.LastError);
        Assert.Equal(0, vm.DownloadedCount);
    }

    [Fact]
    public void Property_changes_raise_PropertyChanged_once_per_real_change()
    {
        using var ftp = new FtpService();
        using var vm = new MainViewModel(ftp);
        var names = new List<string?>();
        vm.PropertyChanged += (_, e) => names.Add(e.PropertyName);

        vm.StatusText = "Monitoring";
        vm.StatusText = "Monitoring";   // no change -> no event
        vm.DownloadedCount = 5;
        vm.LastCheck = "12:00";
        vm.LastError = "oops";

        Assert.Equal(new[] { "StatusText", "DownloadedCount", "LastCheck", "LastError" }, names);
    }

    [Fact]
    public void Dispose_and_ClearCache_are_safe_to_call_repeatedly()
    {
        using var ftp = new FtpService();
        var vm = new MainViewModel(ftp);
        vm.ClearCache();
        vm.Dispose();
        vm.Dispose();
    }
}
