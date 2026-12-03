using System;

namespace Provenance.Modules.Tribes.Logic;

/// <summary>Gives the quest script two seconds to set up its objects after an area load.</summary>
internal sealed class QuestAreaSettle
{
    private (uint Territory, uint Load)? lastArea;
    private DateTime readyAt;

    public bool Ready((uint Territory, uint Load) area, bool loading, DateTime now)
    {
        if (loading || area.Territory == 0)
        {
            lastArea = null;
            return false;
        }
        if (area != lastArea)
        {
            lastArea = area;
            readyAt = now.AddSeconds(2);
        }
        return now >= readyAt;
    }
}
