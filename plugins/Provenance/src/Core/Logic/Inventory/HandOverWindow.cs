namespace Provenance.Core.Logic.Inventory;

internal enum FillAction { Open, WaitForList, Pick, WaitForClose, CheckOffer }

/// <summary>One visit to Request. A visible menu is not evidence that we opened it.
/// Press limits and deadlines belong to the activity.</summary>
internal sealed class HandOverWindow(ushort id)
{
    private int opened = -1;

    public bool Owns(ushort current) => id != 0 && current == id;

    // Not all menus report a parent. If one is supplied, the trade slot alone isn't proof of ownership.
    public bool MayUseMenu(ushort parent, ushort blockedParent, ushort host)
        => id != 0 && (parent == 0 && blockedParent == 0 && host == 0 || parent == id || blockedParent == id || host == id);

    // On cancellation there is no trade selection to corroborate a parentless list. Leave that one alone.
    public bool OwnsMenu(ushort parent, ushort blockedParent, ushort host)
        => opened >= 0 && (Owns(parent) || Owns(blockedParent) || Owns(host));

    public static bool RequestReady(int displayed, int requested, int capacity)
        => requested > 0 && requested <= capacity && requested == displayed;

    /// <summary>Record only callbacks actually sent. Never reuse a choice while the old list is closing.</summary>
    public void Opened(int slot) => opened = slot;
    public void Picked() => opened = -1;

    public FillAction Next(int slot, bool visible, int selected, int options, int capacity)
    {
        if (!visible) return slot < 0 ? FillAction.CheckOffer : FillAction.Open;
        if (slot < 0 || opened != slot) return FillAction.WaitForClose;
        // The signed count can still be zero when the menu becomes visible. Never index a partial list.
        return selected == slot && options > 0 && options <= capacity ? FillAction.Pick : FillAction.WaitForList;
    }
}
