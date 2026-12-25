using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Core.UI;
using Provenance.Core.UI.Theme;
using Provenance.Modules.Orders.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.UI;

internal sealed partial class PlanPage
{
    private QueuePrep? prep;
    private (Order Current, Order Next, bool Count, DateTime Until)? noOverlap;
    private DateTime nextProgress;
    private IReadOnlyList<(long Have, long Want)>? progress;

    private void PreviewNext(OrderQueue queue)
    {
        prep = null;
        noOverlap = null;
        if (queue != Config.OrderQueue || queue.Pending.Count == 0 || module.Runs.Active || module.Runs.Checkpoint != null
            || Plans.Catalog is not { } catalog || !Services.PlayerState.IsLoaded || Context.Recovery.Owner == 0
            || Services.PlayerState.ContentId != Context.Recovery.Owner) return;
        var options = Plans.OptionsFor(catalog);
        prep = QueuePrep.Preview(Config.Order, queue, Config.Stock.CountFinishedItems,
            order => Planner.Build(order, catalog, Plans.Owned, options));
        if (prep == null)
            noOverlap = (QueuePrep.Copy(Config.Order), QueuePrep.Copy(queue.Pending[0]), Config.Stock.CountFinishedItems, DateTime.UtcNow.AddSeconds(12));
    }

    private void DrawSharedPreparation(OrderQueue queue)
    {
        var current = Config.Order;
        var active = module.Runs.Active;
        if (!active && module.Runs.Checkpoint != null)
        {
            prep = null;
            noOverlap = null;
            Ui.Wrapped(L("Review the interrupted order on the Run page first."), Palette.Warn);
            return;
        }
        if (active || current.IsEmpty || queue.Pending.Count == 0 || prep != null
            && (Config.Stock.CountFinishedItems || !QueuePrep.Same(prep.Current, current) || !QueuePrep.Same(prep.Next, queue.Pending[0])))
        {
            prep = null;
            noOverlap = null;
        }
        if (queue.Prepared is { } batch && batch.Matches(current))
        {
            if (!active) { progress = null; nextProgress = default; }
            else if (DateTime.UtcNow >= nextProgress)
            {
                nextProgress = DateTime.UtcNow.AddSeconds(1);
                Services.Framework.RunOnFrameworkThread(() =>
                {
                    progress = queue.Prepared == batch && batch.Matches(Config.Order)
                        && module.Runs.PreparedGains() is { } gains ? batch.Progress(gains.Of, Config.Order, Services.PlayerState.ContentId) : null;
                });
            }
            ImGui.Dummy(new Vector2(0, 2 * Ui.S));
            using (Ui.F.Strong.Push()) Ui.Text(L("Combined orders"));
            for (var i = 0; i < batch.Originals.Count; i++)
            {
                var shownProgress = active && progress?.Count == batch.Originals.Count;
                Ui.ListRow(RowLead.Of(FontAwesomeIcon.LayerGroup, Palette.Accent), batch.Originals[i].Name,
                    value: shownProgress ? L($"{progress![i].Have:N0} of {progress[i].Want:N0} gained") : null,
                    valueColor: shownProgress && progress![i].Have >= progress[i].Want ? Palette.Accent : Palette.TextMuted);
            }
            if (!active && !current.Lines.Any(l => l.Done || l.TimedGathered is { Count: > 0 })
                && Ui.Button(L("Split orders"), Ui.Kind.Secondary, FontAwesomeIcon.Undo, id: "##splitPlan",
                    tooltip: L("Restore the full quantities and put the other orders back at the front of the queue. Items made before stopping may be made again.")))
            {
                Services.Framework.RunOnFrameworkThread(() => Split(queue, batch, current));
                return;
            }
        }
        if (active || current.IsEmpty || queue.Pending.Count == 0) return;
        if (Plans.Catalog is not { } catalog || Context.Recovery.Owner == 0)
        {
            prep = null;
            noOverlap = null;
            Ui.Wrapped(L("The preview is not available yet. Wait for your character and game data to load."), Palette.TextMuted);
            return;
        }
        if (Ui.Button(L("Preview shared materials"), Ui.Kind.Secondary, FontAwesomeIcon.List, id: "##prepPreview"))
            Services.Framework.RunOnFrameworkThread(() => PreviewNext(queue));
        if (noOverlap is { } last && (!QueuePrep.Same(last.Current, current) || !QueuePrep.Same(last.Next, queue.Pending[0])
            || last.Count != Config.Stock.CountFinishedItems || DateTime.UtcNow >= last.Until)) noOverlap = null;
        if (noOverlap != null) Ui.Wrapped(L("No compatible overlap with the next order. Use Make more, keep recipe, source and quality choices alike and turn off counting finished items."), Palette.TextMuted);
        if (prep == null) return;
        ImGui.Dummy(new Vector2(0, 4 * Ui.S));
        using (Ui.F.Strong.Push()) Ui.Text(L("Shared materials"));
        using (Ui.F.Small.Push())
            Ui.Wrapped(L($"Still needed for {prep.Current.Name} and {prep.Next.Name} together, counting your stock once."), Palette.TextMuted);
        foreach (var item in prep.Shared)
            Ui.ListRow(RowLead.Item(catalog.ItemIcon(item.Item), prep.HqOnly.Contains(item.Item)), catalog.ItemName(item.Item),
                value: L($"{item.Remaining:N0} still needed"), valueColor: Palette.Text);
        ImGui.Dummy(new Vector2(0, 2 * Ui.S));
        using (Ui.F.Small.Push())
            Ui.Wrapped(L("Combining moves the next order into this plan. Check the full plan before starting."), Palette.TextMuted);
        if (!Ui.Button(L("Combine orders"), Ui.Kind.Primary, FontAwesomeIcon.Plus, id: "##combinePlan")) return;
        var shown = prep;
        Services.Framework.RunOnFrameworkThread(() => CombineNext(queue, shown));
    }

    private void Split(OrderQueue queue, PreparedOrders batch, Order current)
    {
        if (queue != Config.OrderQueue || current != Config.Order || module.Runs.Active || module.Runs.Checkpoint != null
            || batch.Undo(current, queue) is not { } original) return;
        SavePreparation(original);
    }

    private void CombineNext(OrderQueue queue, QueuePrep shown)
    {
        if (queue != Config.OrderQueue || module.Runs.Active || prep != shown || !QueuePrep.Same(shown.Current, Config.Order)
            || queue.Pending.Count == 0 || !QueuePrep.Same(shown.Next, queue.Pending[0])) return;
        // Never apply a stale projection. A changed material list needs a second look.
        PreviewNext(queue);
        if (prep is { } fresh && fresh.Shared.SequenceEqual(shown.Shared) && fresh.HqOnly.SetEquals(shown.HqOnly)
            && fresh.Apply(Config.Order, queue) is { } combined)
            SavePreparation(combined);
    }

    private void SavePreparation(Order order)
    {
        Config.Order = order;
        prep = null;
        noOverlap = null;
        try { Changed(); }
        catch (Exception e)
        {
            Plans.Invalidate();
            Services.Log.Error(e, "Could not save the order queue");
        }
    }
}
