using System;
using Provenance.Modules.Cosmic.Logic;

namespace Provenance.Modules.Cosmic.Game;

/// <summary>Samples all eleven classes on the framework thread while this character's research is readable.</summary>
internal sealed class CosmicToolJournal(Configuration config)
{
    private readonly object sync = new();
    private readonly CosmicResearchSession session = new();
    public bool Live { get { lock (sync) return live; } }
    private ulong owner;
    private bool live;
    private long nextSample;

    public (ConfirmedTool? Record, bool Live) Reading(uint job)
    {
        lock (sync) return (config.Cosmic.ToolHistory.For(owner, job), live);
    }

    public void Observe(ulong character)
    {
        if (StellarPlayer.LoggedOut) character = 0;
        if (character == 0) session.CanRead(0, false, false);
        var available = character != 0 && StellarPlayer.PlayerLoaded && session.CanRead(character,
            CosmicResearch.ToolsReadable, Cosmic.CurrentPlanet != null && Cosmic.MissionReadable);
        bool save = false;
        lock (sync)
        {
            if (owner != character || !available)
            {
                owner = character;
                live = false;
                nextSample = 0;
            }

            var now = Environment.TickCount64;
            if (available && now >= nextSample)
            {
                var time = DateTime.UtcNow;
                for (uint job = 8; job <= 18; job++)
                    save |= config.Cosmic.ToolHistory.Remember(owner, job, CosmicResearch.Tool(job), time);
                live = true;
                nextSample = now + 5_000;
            }
        }
        if (save) config.Save();
    }
}
