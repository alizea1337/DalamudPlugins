namespace Provenance.Modules.Cosmic.Logic;

/// <summary>A loaded module on initial attachment belongs to the logged-in player. Across a character
/// change, wait for a fresh module load or the new player's own planet before trusting it again.</summary>
internal sealed class CosmicResearchSession
{
    private bool observed;
    private ulong owner;
    private bool belongsToOwner;

    public bool CanRead(ulong character, bool researchLoaded, bool planetReady)
    {
        if (!observed || character != owner)
        {
            belongsToOwner = !observed && character != 0;
            observed = true;
            owner = character;
        }
        if (owner == 0) return false;
        if (!researchLoaded || planetReady) belongsToOwner = true;
        return belongsToOwner && researchLoaded;
    }
}
