using System;

namespace Provenance.Core.Logic.Appearance;

/// <summary>One column for a group of labelled steppers. Measurements are in screen pixels.</summary>
internal readonly record struct StepperLayout(float FieldX, float LabelY, float FieldWidth, float FieldHeight)
{
    public const float Width = 140;
    public const float Height = 34;
    public const float ButtonSpace = 34;
    public const float PaddingX = 8;
    public const float PaddingY = 4;
    public bool Stacked => FieldX == 0;

    public static float ValueInset(float fieldWidth, float textWidth, float scale, bool editing)
        => editing ? PaddingX * scale : MathF.Max(0, MathF.Floor((fieldWidth - textWidth) / 2));

    public static StepperLayout Fit(float available, float scale, float labelWidth, float lineHeight, float valueWidth)
    {
        var column = labelWidth + 10 * scale;
        // Text size can grow independently of the controls. Reserve space for the largest editable value.
        var width = MathF.Max(Width * scale, valueWidth + 2 * (ButtonSpace + PaddingX) * scale);
        var height = MathF.Max(Height * scale, lineHeight + 2 * PaddingY * scale);
        return new(column + width <= available ? column : 0, (height - lineHeight) / 2, width, height);
    }
}
