using ECommons.UIHelpers.AddonMasterImplementations;

namespace Provenance.Integrations;

/// <summary>
/// The game's hand-over window (<c>Request</c>), where an NPC asks for items: whether its button can be pressed, and
/// pressing it. The button follows ECommons' AddonMaster (MIT).
/// </summary>
internal static unsafe class ItemRequest
{
    /// <summary>The hand-over button can be pressed (the item is in).</summary>
    public static bool CanHandOver
    {
        get
        {
            if (Scene.Busy || Interact.Ready("Request") is var addon && addon == null) return false;
            return Interact.ButtonReady(new AddonMaster.Request((nint)addon).HandOverButton);
        }
    }

    public static bool HandOver()
    {
        if (!CanHandOver) return false;
        new AddonMaster.Request((nint)Interact.Ready("Request")).HandOver();
        return true;
    }
}
