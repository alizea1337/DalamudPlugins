using Provenance.Core.Logic.Appearance;
using Xunit;

namespace Provenance.Tests;

public sealed class StepperLayoutTests
{
    [Fact]
    public void The_allowance_labels_and_values_share_a_centre_line_and_a_column()
    {
        var row = StepperLayout.Fit(available: 344, scale: 1, labelWidth: 98, lineHeight: 14, valueWidth: 19);
        Assert.False(row.Stacked);
        Assert.Equal(108, row.FieldX);
        Assert.Equal(140, row.FieldWidth);
        Assert.Equal(17, row.LabelY + 7);
        Assert.Equal(34, row.FieldHeight);
    }

    [Theory]
    [InlineData(1, 150, 18, 24, 300)]
    [InlineData(1.5f, 216, 22, 30, 441)]
    [InlineData(2, 204, 28, 37, 504)]
    [InlineData(0.5f, 204, 28, 37, 288)]
    public void Longer_labels_expand_the_column_then_stack_both_rows_at_the_card_edge(
        float scale, float labelWidth, float lineHeight, float valueWidth, float exactWidth)
    {
        var row = StepperLayout.Fit(exactWidth, scale, labelWidth, lineHeight, valueWidth);
        Assert.False(row.Stacked);
        Assert.Equal(labelWidth + 10 * scale, row.FieldX);
        Assert.Equal(exactWidth, row.FieldX + row.FieldWidth);
        Assert.Equal(row.LabelY + lineHeight / 2, row.FieldHeight / 2);
        var stacked = StepperLayout.Fit(exactWidth - 1, scale, labelWidth, lineHeight, valueWidth);
        Assert.True(stacked.Stacked);
        Assert.Equal(row.FieldWidth, stacked.FieldWidth);
        Assert.Equal(row.FieldHeight, stacked.FieldHeight);
    }

    [Fact]
    public void Large_text_at_half_interface_size_leaves_room_to_type_100_between_the_buttons()
    {
        var row = StepperLayout.Fit(available: 344, scale: 0.5f, labelWidth: 204, lineHeight: 28, valueWidth: 37);
        Assert.True(row.FieldWidth - 2 * (34 + 8) * 0.5f >= 37);
        Assert.True(row.FieldHeight - 2 * 4 * 0.5f >= 28);
    }

    [Theory]
    [InlineData(7, 32)]
    [InlineData(14, 29)]
    [InlineData(24, 24)]
    public void The_idle_value_is_centred_but_typing_keeps_the_whole_field(float textWidth, float inset)
    {
        Assert.Equal(inset, StepperLayout.ValueInset(72, textWidth, 1, editing: false));
        Assert.Equal(8, StepperLayout.ValueInset(72, textWidth, 1, editing: true));
    }
}
