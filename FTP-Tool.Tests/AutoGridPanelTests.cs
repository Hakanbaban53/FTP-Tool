using FTP_Tool.Controls;

namespace FTP_Tool.Tests;

public class AutoGridPanelTests
{
    // Connection page: at least 380 px per card, at most 2 columns.
    [Theory]
    [InlineData(800, 2)]    // 816 / 396 = 2.06
    [InlineData(700, 1)]    // 716 / 396 = 1.81
    [InlineData(1600, 2)]   // plenty of room, capped at MaxColumns
    public void Connection_page_uses_two_columns_only_when_both_fit(double width, int expected) =>
        Assert.Equal(expected, AutoGridPanel.ColumnCount(width, 380, 16, 2));

    // Settings page: at least 420 px per card, at most 2 columns.
    [Theory]
    [InlineData(800, 1)]    // 816 / 436 = 1.87, so a single column
    [InlineData(868, 2)]    // 884 / 436 = 2.03, the narrow-window width
    public void Settings_page_switches_to_two_columns_at_868(double width, int expected) =>
        Assert.Equal(expected, AutoGridPanel.ColumnCount(width, 420, 16, 2));

    [Theory]
    [InlineData(1200, 5)]   // 1216 / 216 = 5.6, MaxColumns allows 6
    public void Column_count_follows_minimum_width_and_gap(double width, int expected) =>
        Assert.Equal(expected, AutoGridPanel.ColumnCount(width, 200, 16, 6));

    [Theory]
    [InlineData(0)]
    [InlineData(-50)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Unusable_width_gives_one_column(double width) =>
        Assert.Equal(1, AutoGridPanel.ColumnCount(width, 380, 16, 2));

    [Fact]
    public void Max_columns_below_one_is_treated_as_one() =>
        Assert.Equal(1, AutoGridPanel.ColumnCount(2000, 380, 16, 0));
}
