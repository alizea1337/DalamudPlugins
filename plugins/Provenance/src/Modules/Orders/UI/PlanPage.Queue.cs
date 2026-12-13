using System;
using System.Collections.Generic;
using System.Linq;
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
    private bool noOverlap;
    private DateTime nextProgress;
    private IReadOnlyList<(long Have, long Want)>? progress;

    private QueuePrep? PreviewNext(OrderQueue queue)
    {
        if (Plans.Catalog is not { } catalog || module.Runs.Active || !Services.PlayerState.IsLoaded) return null;
        var options = Plans.OptionsFor(catalog);
        return QueuePrep.Preview(Config.Order, queue, Config.Stock.CountFinishedItems,
            order => Planner.Build(order, catalog, Plans.Owned, options));
    }

    private void DrawSharedPreparation(OrderQueue queue)
    {
        var current = Config.Order;
        var active = module.Runs.Active;
        if (active || current.IsEmpty || queue.Pending.Count == 0 || prep != null
            && (!QueuePrep.Same(prep.Current, current) || !QueuePrep.Same(prep.Next, queue.Pending[0])))
        {
            prep = null;
            noOverlap = false;
        }
        if (queue.Prepared is { } batch && batch.Matches(current))
        {
            if (!active) { progress = null; nextProgress = default; }
            else if (DateTime.UtcNow >= nextProgress)
            {
                nextProgress = DateTime.UtcNow.AddSeconds(1);
                progress = module.Runs.PreparedGains() is { } gains ? batch.Progress(gains.Of) : null;
            }
            Ui.Wrapped(L("Combined orders"), Palette.Text);
            for (var i = 0; i < batch.Originals.Count; i++)
            {
                var name = batch.Originals[i].Name;
                Ui.Wrapped(active && progress?.Count == batch.Originals.Count
                    ? L($"{name}: {progress[i].Have:N0} of {progress[i].Want:N0} gained") : name);
            }
            if (!active && !current.Lines.Any(l => l.TimedGathered is { Count: > 0 })
                && Ui.Button(L("Split orders"), Ui.Kind.Secondary, FontAwesomeIcon.Undo, id: "##splitPlan",
                    tooltip: L("Restore the original quantities and put the other orders back at the front of the queue."))
                && batch.Undo(current, queue) is { } original)
            {
                Config.Order = original;
                Changed();
                prep = null;
                return;
            }
        }
        if (active || current.IsEmpty || queue.Pending.Count == 0) return;
        if (Ui.Button(L("Preview shared materials"), Ui.Kind.Secondary, FontAwesomeIcon.List, id: "##prepPreview"))
        {
            prep = PreviewNext(queue);
            noOverlap = prep == null;
        }
        if (noOverlap) Ui.Wrapped(L("No compatible overlap with the next order. Use Make more, keep recipe, source and quality choices alike and turn off counting finished items."), Palette.TextMuted);
        if (prep == null || Plans.Catalog is not { } catalog) return;
        Ui.Wrapped(L($"Still needed across {prep.Current.Name} and {prep.Next.Name}, counting stock once"), Palette.Text);
        foreach (var item in prep.Shared)
            Ui.Wrapped($"{item.Remaining:N0} × {catalog.ItemName(item.Item)}", Palette.TextMuted);
        Ui.Wrapped(L("Combining moves the next order into this plan. Check the full plan before starting."), Palette.TextMuted);
        if (!Ui.Button(L("Combine orders"), Ui.Kind.Primary, FontAwesomeIcon.Plus, id: "##combinePlan")) return;
        // Never apply a stale projection. A changed material list needs a second look.
        var fresh = PreviewNext(queue);
        if (fresh != null && fresh.Shared.SequenceEqual(prep.Shared) && fresh.HqOnly.SetEquals(prep.HqOnly)
            && fresh.Apply(current, queue) is { } combined)
        {
            Config.Order = combined;
            Changed();
            prep = null;
            return;
        }
        prep = fresh;
        noOverlap = prep == null;
    }
}
