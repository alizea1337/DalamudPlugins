using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Provenance.Core.UI;

/// <summary>The same transparent phoenix as the plugin listing. Dalamud owns the shared texture.</summary>
internal static class PhoenixLogo
{
    /// <summary>False while the texture isn't loaded yet (nothing was drawn).</summary>
    public static bool Draw(ImDrawListPtr dl, Vector2 centre, float size, float opacity = 1)
    {
        var image = Services.Textures.GetFromManifestResource(typeof(PhoenixLogo).Assembly, "Provenance.Phoenix.png").GetWrapOrDefault();
        if (image == null) return false;
        var half = new Vector2(size / 2);
        dl.AddImage(image.Handle, centre - half, centre + half, Vector2.Zero, Vector2.One, ImGui.GetColorU32(new Vector4(1, 1, 1, opacity)));
        return true;
    }
}
