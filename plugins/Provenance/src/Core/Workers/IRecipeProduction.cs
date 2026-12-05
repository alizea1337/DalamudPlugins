using Provenance.Core.Logic.Catalog;

namespace Provenance.Core.Workers;

/// <summary>One expedition's supply and crafting work, with its own order and the expedition's gil budget.</summary>
internal interface IRecipeProduction
{
    void StartSession();
    void Begin(RecipeInfo recipe, int minimumQuality = 0);
    void Tick();
    bool PausedAfterHunt { get; }
    void ResumeHuntCheck();
    void InterruptHuntCheck();
    void RequestStop(bool resumeAfterHunt = false);
    void Cancel();
    bool OwnsSynthesis(uint itemId);
    bool Finished { get; }
    string Status { get; }
    string? Failure { get; }
    bool NeedsReview { get; }
}
