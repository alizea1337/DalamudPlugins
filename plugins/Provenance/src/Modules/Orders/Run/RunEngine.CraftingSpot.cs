using System;
using System.Linq;
using Provenance.Core.Game;
using Provenance.Core.Workers;
using Provenance.Modules.Orders.Logic;

namespace Provenance.Modules.Orders.Run;

// The order run: where crafting happens (the crafting spot, or somewhere safe from monsters) and the trip there between windows.
internal sealed partial class RunEngine
{
    /// <summary>The crafting spot, when one is saved and switched on: crafting happens there.</summary>
    private CraftingSpotSettings? CraftSpot => core.Config.CraftingSpot is { Enabled: true, IsSet: true } s ? s : null;

    /// <summary>With a crafting spot, crafting while the nodes are closed happens there, when the wait is long enough to go.</summary>
    private bool CraftAtSpotMeanwhile(TimeSpan? next)
        => CraftSpot is { } spot && !CraftingSpots.IsAt(spot) && Settings.CraftWhileWaiting && next is { } n && n >= SpotTripWait && Crafter.HasReadyWork();

    /// <summary>
    /// Crafting here can't be interrupted by monsters: at the crafting spot, in a city, a housing district, an inn room
    /// or a house, or next to an aetheryte (out in the field, monsters attack while the character crafts).
    /// </summary>
    private bool SafeHere()
    {
        if (CraftSpot is { } spot && CraftingSpots.IsAt(spot)) return true;
        var territory = Services.ClientState.TerritoryType;
        if (Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territory)?.TerritoryIntendedUse.RowId != 1) return true;
        if (Services.Objects.LocalPlayer is not { } me) return false;
        return Teleporter.Unlocked().Where(d => d.TerritoryId == territory && d.Estate == null)
            .Any(d => Teleporter.Position(d.AetheryteId) is { } p && System.Numerics.Vector2.Distance(new(p.X, p.Z), new(me.Position.X, me.Position.Z)) <= AetheryteSafe);
    }

    /// <summary>
    /// Somewhere safe to craft while waiting: the aetheryte in the zone of the next timed node that's nearest to where
    /// it spawns (else the one nearest here), as a spot to walk to. Null when the zone has no aetheryte to go to.
    /// </summary>
    private CraftingSpotSettings? SafePlace()
    {
        var next = NextTimedSpot();
        var territory = next?.Spot.TerritoryId ?? Services.ClientState.TerritoryType;
        var near = next is { } n ? n.Spot.Position
            : Services.Objects.LocalPlayer is { } me ? new System.Numerics.Vector2(me.Position.X, me.Position.Z) : System.Numerics.Vector2.Zero;
        var best = Teleporter.Unlocked().Where(d => d.TerritoryId == territory && d.Estate == null)
            .Select(d => (Dest: d, At: Teleporter.Position(d.AetheryteId)))
            .Where(x => x.At != null)
            .OrderBy(x => System.Numerics.Vector2.Distance(new(x.At!.Value.X, x.At.Value.Z), near))
            .FirstOrDefault();
        if (best.Dest is not { } dest || best.At is not { } at) return null;
        return new CraftingSpotSettings
        {
            Enabled = true, Kind = CraftingSpotKind.OpenWorld, Territory = territory, X = at.X, Y = at.Y, Z = at.Z,
            Label = $"the {dest.Name} aetheryte",
        };
    }

    /// <summary>Crafting meanwhile will happen: at the crafting spot, here (safe already), or at an aetheryte with time to go.</summary>
    private bool WillCraftMeanwhile(TimeSpan next)
        => Settings.CraftWhileWaiting && Crafter.HasReadyWork()
           && (CraftAtSpotMeanwhile(next) || SafeHere() || (next >= SafeTripWait && SafePlace() != null));

    /// <summary>Crafting between timed windows: hand back in time, or when nothing more can be crafted.</summary>
    /// <summary>Sets off to craft somewhere safe while the nodes are closed (the trip is ticked by <see cref="TickSpotBetween"/>).</summary>
    private void GoCraftAt(string label, TimeSpan next)
    {
        CancelNodeTrip();
        Gather.Pause();
        Fish.Pause();
        spotBetween = true;
        spotBetweenWhat = label;
        Headline = "Going to craft at " + label;
        Add(CraftMeanwhileReason(next) + $"; crafting at {label} in the meantime, away from monsters.", false);
    }

    /// <summary>
    /// Only closed windows left, none opening for a while: craft what can be crafted until shortly before. The rod
    /// is in, so the crafter can change jobs (and it gets off the mount by itself).
    /// </summary>
    private void StartCraftingBetween(TimeSpan next)
    {
        Gather.Pause();
        Fish.Pause();
        craftingBetween = true;
        yielding = false;
        spotWaitSaid = false;
        Crafter.DeferMissing = true;
        Crafter.Resume();
        Headline = CraftingWhile();
        Add(CraftMeanwhileReason(next) + "; crafting in the meantime.", false);
    }

    /// <summary>
    /// On the way to the crafting spot to craft while the nodes are closed: once there, craft; when the next window
    /// comes too close on the way, or the trip fails, back to gathering (waiting by the node).
    /// </summary>
    private void TickSpotBetween()
    {
        var decision = Decide();
        NextWindow = decision.NextWindow;
        Detail = Home.Status;
        if (!Home.Finished)
        {
            Headline = "Going to craft at " + spotBetweenWhat;
            if (decision.Mode != GatherMode.CraftMeanwhile)
            {
                Add($"A window opens soon; back to the nodes instead of crafting at {spotBetweenWhat}.", false);
                HandBackToGathering(log: false);
            }
            return;
        }
        spotBetween = false;
        if (Home.Failure is { } why)
        {
            Add($"Couldn't get to {spotBetweenWhat}: {why} Waiting for the window instead.", true);
            spotWaitSaid = true;
            HandBackToGathering(log: false);
            return;
        }
        if (decision.Mode != GatherMode.CraftMeanwhile) { HandBackToGathering(log: false); return; }
        StartCraftingBetween(decision.NextWindow ?? TimeSpan.Zero);
    }
}
