using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Plugin.Services;
using SheetAction = Lumina.Excel.Sheets.Action;

namespace MitReminder.Game;

// Keep only IDs. The texture and its wrap belong to Dalamud and are valid for this draw call.
internal sealed class ActionIcons(IDataManager data, ITextureProvider textures, IPluginLog log)
{
    private readonly Dictionary<uint, uint> icons = [];
    private bool reported;

    public ImTextureID? Find(uint action)
    {
        try
        {
            if (!icons.TryGetValue(action, out var icon))
            {
                icon = (uint)(data.GetExcelSheet<SheetAction>().GetRowOrDefault(action)?.Icon ?? 0);
                icons[action] = icon;
            }
            if (icon != 0 && textures.TryGetFromGameIcon(new GameIconLookup(icon), out var image))
                return image.GetWrapOrDefault()?.Handle;
        }
        catch (Exception ex)
        {
            if (!reported)
                log.Warning("Action icons are unavailable ({ErrorType}).", ex.GetType().Name);
            reported = true;
        }
        return null;
    }
}
