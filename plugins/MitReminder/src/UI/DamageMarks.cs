using System.Numerics;
using Dalamud.Bindings.ImGui;
using MitReminder.Logic;
using static MitReminder.UI.Kit;

namespace MitReminder.UI;

// The two silhouettes lean in opposite directions and stay legible without an icon font.
internal static class DamageMarks
{
    private const int Blue = 0x59BFFF, Lilac = 0xDE8DFF;
    public static int ColourFor(DamageIcon icon) => icon switch
    {
        DamageIcon.Sword => Blue, DamageIcon.Wand => Lilac, _ => Muted
    };

    public static float Width(DamageIcon icon) => icon switch
    {
        DamageIcon.None => 0, DamageIcon.Both => 29 * S, _ => 14 * S
    };

    public static void Draw(ImDrawListPtr dl, Vector2 topLeft, DamageIcon icon)
    {
        Vector2 At(float x, float y) => topLeft + new Vector2(x, y) * S;
        if (icon is DamageIcon.Sword or DamageIcon.Both)
        {
            dl.AddLine(At(2, 12), At(6, 8), U(Blue), 2 * S);
            dl.AddQuadFilled(At(4.1f, 8.3f), At(9.8f, 2.5f), At(13, 1), At(5.9f, 10.1f), U(Blue));
            dl.AddTriangleFilled(At(5.7f, 9.8f), At(13, 1), At(11.7f, 4.5f), U(0x288EDD));
            dl.AddLine(At(5.2f, 8.8f), At(12.1f, 2), U(0xDAF6FF), 1.15f * S);
            dl.AddLine(At(2.4f, 6.7f), At(7.4f, 11.7f), U(Blue), 1.7f * S);
            dl.AddCircleFilled(At(2, 12), 1.15f * S, U(0xB4EAFF));
        }
        if (icon is DamageIcon.Wand or DamageIcon.Both)
        {
            if (icon == DamageIcon.Both)
                topLeft.X += 15 * S;
            dl.AddLine(At(5.5f, 5.5f), At(11.6f, 11.6f), U(Lilac), 2.1f * S);
            dl.AddLine(At(7.1f, 6.8f), At(11, 10.7f), U(0xFFE2FF), S);
            dl.AddQuadFilled(At(1, 1.1f), At(6.7f, 2.2f), At(7.8f, 7.8f), At(2.2f, 6.7f), U(Lilac));
            dl.AddCircleFilled(At(4.5f, 4.5f), 1.9f * S, U(0x842AC4));
            dl.AddCircleFilled(At(4.5f, 4.5f), 1.1f * S, U(0xFFE7FF));
            dl.AddLine(At(5.5f, 8.8f), At(8.8f, 5.5f), U(0xF5C4FF), 1.15f * S);
        }
        if (icon == DamageIcon.Untyped)
            dl.AddQuad(At(7, 2), At(12, 7), At(7, 12), At(2, 7), U(Muted), 1.4f * S);
        if (icon == DamageIcon.Unknown)
            dl.AddText(At(2, 7) - new Vector2(0, ImGui.GetFontSize() / 2), U(Muted), "?");
    }
}
