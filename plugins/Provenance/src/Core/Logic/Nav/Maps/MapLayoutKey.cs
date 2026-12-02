namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>Identifies the loaded geometry for one territory, including its stage and festivals.</summary>
internal readonly record struct MapLayoutKey(uint Territory, uint Content, uint LayerFilter, ulong Festivals)
{
    public static MapLayoutKey? For(uint clientTerritory, uint layoutTerritory, uint filterTerritory,
        uint content, uint layerFilter, ulong festivals)
    {
        // A staged area can name its territory through the active layer filter. A loading screen can
        // leave the previous layout visible after the client changes territory.
        var territory = layoutTerritory == 0 && layerFilter != 0 ? filterTerritory : layoutTerritory;
        return territory != 0 && territory == clientTerritory ? new(territory, content, layerFilter, festivals) : null;
    }
}
