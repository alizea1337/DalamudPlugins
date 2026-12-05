using System;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using Provenance.Modules.Cosmic.Logic;

namespace Provenance.Modules.Cosmic.Game;

/// <summary>
/// The cosmic tools and class scores as the game holds them (WKSManager's research module and state): each class's
/// tool stage, the stage it may reach, the research it holds per type, and its cosmic class score. Read from memory,
/// no window needed; framework thread only, the manager looked up fresh on every call.
/// </summary>
internal static unsafe class CosmicResearch
{
    /// <summary>The research module has its numbers (after the first visit to a planet this session).</summary>
    public static bool Loaded
    {
        get
        {
            var m = WKSManager.Instance();
            return m != null && m->ResearchModule != null && m->ResearchModule->IsLoaded;
        }
    }

    public static bool ToolsReadable => WKSResearchModule.MemberFunctionPointers.GetCurrentAnalysis != null && Loaded;

    /// <summary>
    /// A class's tool (job 8 … 18), or null while the game hasn't loaded it. The game counts stages from 1 (the first
    /// prototype); the plugin from 0, like the stage table.
    /// </summary>
    public static ToolProgress? Tool(uint classJob)
    {
        if (classJob is < 8 or > 18 || WKSResearchModule.MemberFunctionPointers.GetCurrentAnalysis == null) return null;
        var m = WKSManager.Instance();
        if (m == null || m->ResearchModule == null || !m->ResearchModule->IsLoaded) return null;
        var r = m->ResearchModule;
        var index = (int)classJob - 8;
        var toolClass = (byte)(classJob - 7);
        int held = r->CurrentStages[index], unlocked = r->UnlockedStages[index];
        // No tool yet (stage 0): nothing to read for this class.
        if (held == 0) return null;
        var current = new int[CosmicTools.Types];
        for (var t = 0; t < CosmicTools.Types; t++)
            current[t] = r->GetCurrentAnalysis(toolClass, (byte)(t + 1));
        // The highest stage open: the game's own number, or what the opened planets allow, whichever is higher (should the
        // game's number mean something else, the upgrade at Researchingway still says whether it works).
        return new ToolProgress(classJob, held - 1, Math.Max(Math.Max(held, unlocked) - 1, PlanetLimit()), current);
    }

    /// <summary>The game's raw stage numbers for a class (counted from 1): held and open, for the debug log.</summary>
    public static (int Held, int Unlocked) Raw(uint classJob)
    {
        var m = WKSManager.Instance();
        if (classJob is < 8 or > 18 || m == null || m->ResearchModule == null || !m->ResearchModule->IsLoaded) return (-1, -1);
        return (m->ResearchModule->CurrentStages[(int)classJob - 8], m->ResearchModule->UnlockedStages[(int)classJob - 8]);
    }

    /// <summary>The last stage the opened planets allow (counted from 0): Cosmic on Sinus Ardorum, Stellar on Phaenna, Hyper on Oizys, the final tool on Auxesia.</summary>
    private static int PlanetLimit()
    {
        if (Cosmic.Unlocked(Planet.Auxesia)) return CosmicTools.FinalStage;
        if (Cosmic.Unlocked(Planet.Oizys)) return 16;
        if (Cosmic.Unlocked(Planet.Phaenna)) return 13;
        return 8;
    }

    /// <summary>What the game says the next stage needs of a type (to check the shipped table against), or -1.</summary>
    public static int Needed(uint classJob, int type)
    {
        var m = WKSManager.Instance();
        if (classJob is < 8 or > 18 || m == null || m->ResearchModule == null || !m->ResearchModule->IsLoaded) return -1;
        return m->ResearchModule->GetNeededAnalysis((byte)(classJob - 7), (byte)type);
    }

    /// <summary>A class's cosmic class score (job 8 … 18), or -1 while unknown.</summary>
    public static long Score(uint classJob)
    {
        var m = WKSManager.Instance();
        if (classJob is < 8 or > 18 || m == null || !m->IsLoaded) return -1;
        var scores = m->State.Scores;
        var index = (int)classJob - 8;
        return index < scores.Length ? scores[index] : -1;
    }
}
