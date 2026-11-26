using FTP_Tool.Models;

namespace FTP_Tool.Tests;

public class IntervalItemTests
{
    [Theory]
    [InlineData("08:00", true)]
    [InlineData("23:59", true)]
    [InlineData("00:00", true)]
    [InlineData(" 08:00 ", true)]
    [InlineData("24:00", false)]
    [InlineData("8:00", false)]        // strict hh:mm
    [InlineData("36:00", false)]
    [InlineData("1.2:30:00", false)]   // TimeSpan.TryParse would accept this
    [InlineData("08:60", false)]
    [InlineData("abc", false)]
    [InlineData("", false)]
    public void Time_validation_is_strict_HH_mm(string value, bool valid)
    {
        var it = new IntervalItem { Start = value, End = "10:00" };
        Assert.Equal(valid, it.IsValid());
        Assert.Equal(valid ? string.Empty : "Invalid time (use HH:mm)", it[nameof(IntervalItem.Start)]);
    }

    [Fact]
    public void Overnight_interval_is_valid() =>
        Assert.True(new IntervalItem { Start = "22:00", End = "06:00" }.IsValid());

    [Fact]
    public void IntervalString_joins_start_and_end() =>
        Assert.Equal("08:00-17:00", new IntervalItem { Start = "08:00", End = "17:00" }.IntervalString);

    [Fact]
    public void Changing_Start_raises_PropertyChanged_for_Start_and_IntervalString()
    {
        var it = new IntervalItem();
        var changed = new List<string?>();
        it.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        it.Start = "09:00";
        Assert.Contains(nameof(IntervalItem.Start), changed);
        Assert.Contains(nameof(IntervalItem.IntervalString), changed);
    }

    [Fact]
    public void Setting_same_value_raises_nothing()
    {
        var it = new IntervalItem { Start = "09:00" };
        var raised = false;
        it.PropertyChanged += (_, _) => raised = true;
        it.Start = "09:00";
        Assert.False(raised);
    }

    [Fact]
    public void ParseFromString_reads_a_normal_interval()
    {
        var it = IntervalItem.ParseFromString("08:30 - 17:45");
        Assert.Equal("08:30", it.Start);
        Assert.Equal("17:45", it.End);
    }

    [Theory]
    [InlineData("08:00-17:00-20:00")] // three parts rejected
    [InlineData("")]
    [InlineData("   ")]
    public void ParseFromString_rejects_malformed_input_and_keeps_defaults(string input)
    {
        var it = IntervalItem.ParseFromString(input);
        Assert.Equal("00:00", it.Start);
        Assert.Equal("00:00", it.End);
    }

    [Fact]
    public void ParseFromString_single_valid_time_sets_only_start()
    {
        var it = IntervalItem.ParseFromString("09:15");
        Assert.Equal("09:15", it.Start);
        Assert.Equal("00:00", it.End);
    }
}
