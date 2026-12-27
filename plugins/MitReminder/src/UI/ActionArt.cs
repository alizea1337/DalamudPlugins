using System.Numerics;
using Dalamud.Bindings.ImGui;
using MitReminder.Logic;
using static MitReminder.UI.Kit;

namespace MitReminder.UI;

internal readonly record struct ActionArt(Func<uint, ImTextureID?>? Resolve)
{
    public void Draw(ImDrawListPtr dl, Skill? skill, Vector2 pos, float size)
    {
        var end = pos + new Vector2(size);
        var radius = size * .18f;
        if (skill != null && Resolve?.Invoke(skill.Id) is { } icon && icon.Handle != 0)
        {
            dl.AddImageRounded(icon, pos, end, Vector2.Zero, Vector2.One, uint.MaxValue, radius);
            return;
        }

        // Retain the same layout if the texture is still loading or an imported name is unknown.
        dl.AddRectFilled(pos, end, U(Selected), radius);
        var centre = pos + new Vector2(size / 2);
        var r = size * .24f;
        dl.AddLine(centre - new Vector2(r, 0), centre + new Vector2(r, 0), U(Accent), 2 * S);
        dl.AddLine(centre - new Vector2(0, r), centre + new Vector2(0, r), U(Accent), 2 * S);
    }
}
