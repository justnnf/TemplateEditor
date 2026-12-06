using ArcGIS.Core.Data;
using Xunit;

namespace TemplateEditor.Tests;

public class PlacementAttributeEditorFieldStateTests
{
    [Fact]
    public void ConvertsTypedOverridesBeforePlacement()
    {
        Assert.Equal(new DateOnly(2026, 12, 6), Parse(FieldType.DateOnly, "2026-12-06"));
        Assert.Equal(new TimeOnly(13, 45), Parse(FieldType.TimeOnly, "13:45:00"));
        Assert.Equal(new DateTime(2026, 12, 6, 13, 45, 0), Parse(FieldType.Date, "2026-12-06T13:45:00"));
        var timestamp = Assert.IsType<DateTimeOffset>(Parse(FieldType.TimestampOffset, "2026-12-06T13:45:00-07:00"));
        Assert.Equal(TimeSpan.FromHours(-7), timestamp.Offset);
        Assert.Equal((short)12, Parse(FieldType.SmallInteger, "12"));
        Assert.Throws<OverflowException>(() => Parse(FieldType.SmallInteger, "40000"));
        Assert.Throws<FormatException>(() => Parse(FieldType.Integer, "1.5"));
    }

    private static object Parse(FieldType type, string value) =>
        new PlacementAttributeEditorFieldState { FieldType = type, CurrentValue = value }.GetOverrideValue();
}
