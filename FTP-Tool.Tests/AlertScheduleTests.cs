using System.Globalization;
using FTP_Tool.Models;
using FTP_Tool.Services;

namespace FTP_Tool.Tests;

public class AlertScheduleTests
{
    // 2026-11-23 is a Monday, 2026-11-28 a Saturday.
    private static DateTime Mon(int h, int m = 0) => new(2026, 11, 23, h, m, 0);
    private static DateTime Sat(int h, int m = 0) => new(2026, 11, 28, h, m, 0);

    private static AppSettings Enabled() => new() { AlertsEnabled = true };

    [Fact]
    public void Sanity_test_dates_are_the_weekdays_we_think()
    {
        Assert.Equal(DayOfWeek.Monday, Mon(0).DayOfWeek);
        Assert.Equal(DayOfWeek.Saturday, Sat(0).DayOfWeek);
    }

    [Fact]
    public void Null_settings_never_alert() =>
        Assert.False(AlertSchedule.IsAlertTime(null, Mon(10)));

    [Fact]
    public void Disabled_alerts_never_fire_even_when_AlertAlways()
    {
        var s = new AppSettings { AlertsEnabled = false, AlertAlways = true };
        Assert.False(AlertSchedule.IsAlertTime(s, Mon(10)));
    }

    [Fact]
    public void AlertAlways_ignores_weekdays_and_shifts()
    {
        var s = Enabled();
        s.AlertAlways = true;
        s.AlertWeekdays = string.Empty;
        Assert.True(AlertSchedule.IsAlertTime(s, Sat(3)));
    }

    [Fact]
    public void No_schedule_defined_means_no_alert()
    {
        var s = Enabled(); // weekdays default Mon-Fri, but no AllDay and no shifts
        Assert.False(AlertSchedule.IsAlertTime(s, Mon(10)));
    }

    [Fact]
    public void AllDay_respects_selected_weekdays()
    {
        var s = Enabled();
        s.AllDay = true;
        s.AlertWeekdays = "Mon,Tue";
        Assert.True(AlertSchedule.IsAlertTime(s, Mon(3)));
        Assert.False(AlertSchedule.IsAlertTime(s, Sat(3)));
    }

    [Fact]
    public void AllDay_respects_excluded_intervals()
    {
        var s = Enabled();
        s.AllDay = true;
        s.AlertWeekdays = "Mon";
        s.ExcludedIntervals = "12:00-13:00";
        Assert.True(AlertSchedule.IsAlertTime(s, Mon(11, 59)));
        Assert.False(AlertSchedule.IsAlertTime(s, Mon(12, 30)));
        Assert.True(AlertSchedule.IsAlertTime(s, Mon(13, 1)));
    }

    [Fact]
    public void Shift_mode_alerts_only_inside_shift()
    {
        var s = Enabled();
        s.AlertWeekdays = "Mon";
        s.WorkShifts = "08:00-17:00";
        Assert.False(AlertSchedule.IsAlertTime(s, Mon(7, 59)));
        Assert.True(AlertSchedule.IsAlertTime(s, Mon(8)));
        Assert.True(AlertSchedule.IsAlertTime(s, Mon(17)));
        Assert.False(AlertSchedule.IsAlertTime(s, Mon(17, 1)));
    }

    [Fact]
    public void Shift_mode_excluded_interval_wins_over_shift()
    {
        var s = Enabled();
        s.AlertWeekdays = "Mon";
        s.WorkShifts = "08:00-17:00";
        s.ExcludedIntervals = "12:00-13:00;15:00-15:15";
        Assert.False(AlertSchedule.IsAlertTime(s, Mon(12, 30)));
        Assert.False(AlertSchedule.IsAlertTime(s, Mon(15, 10)));
        Assert.True(AlertSchedule.IsAlertTime(s, Mon(14)));
    }

    [Fact]
    public void Three_shift_setup_covers_the_whole_day()
    {
        var s = Enabled();
        s.AlertWeekdays = "Mon";
        s.WorkShifts = "00:00-08:00;08:00-16:00;16:00-00:00";
        foreach (var h in new[] { 0, 5, 9, 15, 17, 23 })
            Assert.True(AlertSchedule.IsAlertTime(s, Mon(h)), $"hour {h}");
    }

    [Fact]
    public void Weekday_list_tolerates_spaces_and_semicolons()
    {
        var s = Enabled();
        s.AllDay = true;
        s.AlertWeekdays = " Mon ; Tue ";
        Assert.True(AlertSchedule.IsAlertTime(s, Mon(10)));
    }

    // The settings file stores English day names ("Mon", "Tue"...). The check must not
    // depend on the user's Windows regional settings. On a Turkish machine "ddd" yields
    // "Pzt", "Sal", ... and alerts would silently never fire.
    [Theory]
    [InlineData("tr-TR")]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    public void Weekday_matching_is_culture_independent(string culture)
    {
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(culture);
            var s = Enabled();
            s.AllDay = true;
            s.AlertWeekdays = "Mon,Tue,Wed,Thu,Fri,Sat,Sun";
            Assert.True(AlertSchedule.IsAlertTime(s, Mon(10)));
            Assert.True(AlertSchedule.IsAlertTime(s, Sat(10)));
        }
        finally { CultureInfo.CurrentCulture = old; }
    }

    // ---- interval helpers ----

    [Fact]
    public void ParseIntervals_skips_garbage_and_accepts_both_separators()
    {
        var r = AlertSchedule.ParseIntervals("08:00-12:00, 13:00-17:00;bad;10:00;aa:bb-cc:dd");
        Assert.Equal(2, r.Count);
        Assert.Equal((TimeSpan.FromHours(8), TimeSpan.FromHours(12)), r[0]);
        Assert.Equal((TimeSpan.FromHours(13), TimeSpan.FromHours(17)), r[1]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ParseIntervals_empty_input_gives_empty_list(string? input) =>
        Assert.Empty(AlertSchedule.ParseIntervals(input));

    [Fact]
    public void Overnight_interval_wraps_midnight()
    {
        var start = TimeSpan.FromHours(22);
        var end = TimeSpan.FromHours(6);
        Assert.True(AlertSchedule.IsTimeInInterval(TimeSpan.FromHours(23), start, end));
        Assert.True(AlertSchedule.IsTimeInInterval(TimeSpan.FromHours(2), start, end));
        Assert.False(AlertSchedule.IsTimeInInterval(TimeSpan.FromHours(12), start, end));
    }

    [Fact]
    public void Equal_start_and_end_means_full_day() =>
        Assert.True(AlertSchedule.IsTimeInInterval(TimeSpan.FromHours(5), TimeSpan.Zero, TimeSpan.Zero));

    [Fact]
    public void IsInExcludedIntervals_handles_null_and_empty()
    {
        Assert.False(AlertSchedule.IsInExcludedIntervals(TimeSpan.FromHours(12), null));
        Assert.False(AlertSchedule.IsInExcludedIntervals(TimeSpan.FromHours(12), ""));
    }

    // ---- templates ----

    [Fact]
    public void RenderTemplate_replaces_all_placeholders()
    {
        var ctx = new AlertTemplateContext(15, "Running", "ftp.example.com", "/in", @"C:\data",
            new DateTime(2026, 11, 23, 9, 5, 7), new DateTime(2026, 11, 23, 9, 20, 8));
        var r = AlertSchedule.RenderTemplate(
            "{threshold}|{status}|{host}|{remote}|{local}|{lastActivity}|{now}", ctx);
        Assert.Equal(@"15|Running|ftp.example.com|/in|C:\data|2026-11-23 09:05:07|2026-11-23 09:20:08", r);
    }

    [Fact]
    public void RenderTemplate_is_culture_independent()
    {
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("ar-SA"); // different calendar/digits
            var ctx = new AlertTemplateContext(15, "s", "h", "r", "l",
                new DateTime(2026, 11, 23, 9, 5, 7), new DateTime(2026, 11, 23, 9, 20, 8));
            Assert.Equal("15 2026-11-23 09:05:07", AlertSchedule.RenderTemplate("{threshold} {lastActivity}", ctx));
        }
        finally { CultureInfo.CurrentCulture = old; }
    }

    [Fact]
    public void RenderTemplate_leaves_unknown_placeholders_and_handles_empty()
    {
        var ctx = new AlertTemplateContext(1, "s", "h", "r", "l", DateTime.Now, DateTime.Now);
        Assert.Equal("{unknown}", AlertSchedule.RenderTemplate("{unknown}", ctx));
        Assert.Equal(string.Empty, AlertSchedule.RenderTemplate("", ctx));
    }

    [Fact]
    public void Default_templates_in_settings_render_without_leftover_placeholders()
    {
        var s = new AppSettings();
        var ctx = new AlertTemplateContext(15, "Running", "h", "/r", "l", DateTime.Now, DateTime.Now);
        Assert.DoesNotContain("{", AlertSchedule.RenderTemplate(s.AlertEmailBodyTemplate, ctx));
        Assert.DoesNotContain("{", AlertSchedule.RenderTemplate(s.AlertEmailSubjectTemplate, ctx));
    }
}
