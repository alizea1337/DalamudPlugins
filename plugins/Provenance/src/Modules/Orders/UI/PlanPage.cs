using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Estimating;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.UI;

/// <summary>
/// The order as totals: what is being made, then every material once, summed over the whole order and
/// grouped by how it is obtained (gather, fish, buy, monsters, craft first), with have/need for each.
/// </summary>
internal sealed partial class PlanPage : Page
{
    private const float RowHeight = 36f;

    private DateTime favouriteSavedUntil;
    private string? copiedName;
    private double copiedUntil;
    private DateTime clearArmedUntil = DateTime.MinValue;
    private static OrderEstimate currentEstimate = OrderEstimate.Empty;

    /// <summary>", about 3 min" for a recipe's crafts in this order.</summary>
    private static string CraftTime(RecipeInfo recipe)
        => currentEstimate.Crafts.FirstOrDefault(c => c.Recipe.RecipeId == recipe.RecipeId) is { } c ? ", " + Estimator.Describe(c.Duration) : "";

    private readonly OrdersModule module;

    public PlanPage(CoreContext core, OrdersModule module) : base(core) => this.module = module;

    public override string Title => L("Plan");
    public override FontAwesomeIcon Icon => FontAwesomeIcon.Sitemap;

    /// <summary>No settings here: the search finds the page by its title only.</summary>
    public override bool InSearch => false;

    public override (int Count, Vector4 Color)? Badge
    {
        get
        {
            var n = Plans.Plan.Missing.Count + Plans.Readiness.Count(i => i.Blocking);
            return n > 0 ? (n, Palette.Danger) : null;
        }
    }

    public override (string Text, Vector4 Color)? Status
    {
        get
        {
            var plan = Plans.Plan;
            if (Takeover is { } lead) return lead.Status;
            if (Config.Order.IsEmpty) return (L("The order is empty"), Palette.TextFaint);
            if (Config.Order.AllDone) return (L("Everything on this order is done"), Palette.Accent);
            if (plan.Missing.Count > 0) return (plan.Missing.Count == 1 ? L("1 item to get yourself before starting") : L($"{plan.Missing.Count} items to get yourself before starting"), Palette.Danger);
            var blocking = Plans.Readiness.Count(i => i.Blocking);
            if (blocking > 0) return (blocking == 1 ? L("1 thing your character can't do yet") : L($"{blocking} things your character can't do yet"), Palette.Danger);
            var crafts = plan.CraftSteps.Sum(l => l.Crafts);
            var total = Plans.Estimate.Total;
            var parts = new List<string>();
            var gather = plan.Count(Supply.Gather) + plan.Count(Supply.GatherTimed);
            if (gather > 0) parts.Add(L($"{gather} to gather"));
            if (plan.Count(Supply.Fish) > 0) parts.Add(L($"{plan.Count(Supply.Fish)} to fish"));
            if (plan.Count(Supply.Vendor) > 0) parts.Add(L($"{plan.Count(Supply.Vendor)} to buy"));
            if (plan.Count(Supply.Exchange) > 0) parts.Add(L($"{plan.Count(Supply.Exchange)} to buy with scrips"));
            if (crafts > 0) parts.Add(CraftCount(crafts));
            var what = parts.Count > 0 ? string.Join(", ", parts) : L("everything is in your bags");
            return (total > TimeSpan.Zero ? L($"Ready: {what}, {Estimator.Describe(total)} in total") : L($"Ready: {what}"), Palette.Accent);
        }
    }

    public override IEnumerable<FooterAction> Actions
    {
        get
        {
            var runs = module.Runs;
            if (Takeover is { } lead)
            {
                foreach (var a in lead.Actions) yield return a;
                yield break;
            }
            if (runs.Active)
            {
                yield return new FooterAction(L("Show the run"), Ui.Kind.Primary, FontAwesomeIcon.Running, Go<RunPage>);
                yield break;
            }
            var why = runs.StartBlocker();
            yield return new FooterAction(L("Start"), Ui.Kind.Primary, FontAwesomeIcon.Play, () => { runs.Start(); Go<RunPage>(); },
                Enabled: why == null, Tooltip: why ?? L("Gets everything this order needs (retainers, books, vendors, monsters, gathering) and crafts it."));
        }
    }

    public override void Draw()
    {
        // After a skipped tour: what's still missing, until the note is closed.
        Core.UI.Tour.TourNote.Draw(Context);
        var catalog = Plans.Catalog;
        if (catalog == null)
        {
            Ui.Heading(L("Plan"), Plans.LoadError is { } err ? L($"Game data couldn't be read: {err}") : L("Reading recipes from the game data…"));
            return;
        }
        if (Lead is { } lead)
        {
            lead.Draw(catalog);
            if (Config.Order.IsEmpty) { DrawSections(catalog); return; }
            ImGui.Dummy(new Vector2(0, 8 * Ui.S));
        }
        DrawQueue();
        if (Config.Order.IsEmpty)
        {
            DrawEmpty();
            DrawSections(catalog);
            return;
        }

        var plan = Plans.Plan;
        currentEstimate = Plans.Estimate;
        DrawOrderHeader();
        DrawLearnFirst(plan, catalog);
        DrawScripsFirst(catalog);
        DrawMissing(plan, catalog);
        DrawReadiness(catalog);
        DrawTargets(plan, catalog);

        // Ordered items that aren't crafted (gathered, fished, bought) also show up with their progress. A line with
        // nothing to make is only there for bait still missing, which the card above lists.
        var materials = plan.Lines.Where(l => (!l.IsTarget || l.Supply != Supply.Craft) && !Items.IsCrystal(l.ItemId) && (l.IsTarget || l.Needed > 0)).ToList();
        Section(L("To gather"), FontAwesomeIcon.Leaf, Palette.SupplyColor(Supply.Gather),
            materials.Where(l => l.Supply is Supply.Gather or Supply.GatherTimed), catalog, null);
        Section(L("To fish"), FontAwesomeIcon.Fish, Palette.SupplyColor(Supply.Fish),
            materials.Where(l => l.Supply == Supply.Fish), catalog, null);
        Section(L("To reduce"), FontAwesomeIcon.Magic, Palette.SupplyColor(Supply.Reduce),
            materials.Where(l => l.Supply == Supply.Reduce), catalog, L("gathered or fished as collectables, then reduced"));
        Section(L("To buy"), FontAwesomeIcon.Store, Palette.SupplyColor(Supply.Vendor),
            materials.Where(l => l.Supply == Supply.Vendor), catalog, plan.VendorGil > 0 ? L($"about {plan.VendorGil:N0} gil") : null);
        Section(L("To buy with scrips"), FontAwesomeIcon.Coins, Palette.SupplyColor(Supply.Exchange),
            materials.Where(l => l.Supply == Supply.Exchange), catalog, ScripSpend(plan, catalog));
        Section(L("Monster drops"), FontAwesomeIcon.Paw, Palette.SupplyColor(Supply.Drop),
            materials.Where(l => l.Supply == Supply.Drop), catalog, null);
        Section(L("To craft first"), FontAwesomeIcon.Hammer, Palette.Accent,
            materials.Where(l => l.Supply == Supply.Craft), catalog, CraftSummary(plan));
        DrawCrystals(plan, catalog);
    }

    // ------------------------------------------------------------------ header and checks

    /// <summary>
    /// The module's plan that leads the page right now, if any (Cosmic Exploration's, while crafters or gatherers are
    /// ticked for it and there is no order, or while its loop runs).
    /// </summary>
    private IPlanLead? Lead => Context.PlanSections.OfType<IPlanLead>().FirstOrDefault(s => s.Shows);

    /// <summary>The page is a module's plan (no order): the action bar starts and clears that instead of the order.</summary>
    private IPlanLead? Takeover => Config.Order.IsEmpty ? Lead : null;

    /// <summary>With no order: the other modules' plans, each when it has one (this week's custom deliveries, today's allied societies).</summary>
    private void DrawSections(GameCatalog catalog)
    {
        foreach (var section in Context.PlanSections)
        {
            if (section is IPlanLead || !section.Shows) continue;
            ImGui.Dummy(new Vector2(0, 8 * Ui.S));
            section.Draw(catalog);
        }
    }

    private void DrawEmpty()
    {
        var s = Ui.S;
        Ui.Heading(L("Nothing planned yet"), L("Import a Teamcraft list or pick recipes in Browse. The plan lists every material down to the crystals and where each one comes from."));
        ImGui.Dummy(new Vector2(0, 6 * s));
        if (Ui.Button(L("Import a list"), Ui.Kind.Primary, FontAwesomeIcon.FileImport))
        {
            Go<BrowsePage>();
            Context.Main.Page<BrowsePage>()?.OpenImport();
        }
        ImGui.SameLine(0, 10 * s);
        if (Ui.Button(L("Browse recipes"), Ui.Kind.Secondary, FontAwesomeIcon.Search)) Go<BrowsePage>();
    }

    /// <summary>One line under the order name: the whole order, split into gathering, fishing and crafting.</summary>
    private void DrawEstimateLine()
    {
        var e = Plans.Estimate;
        if (e.Total <= TimeSpan.Zero) return;
        var parts = new List<string>();
        // Fishing is part of the gathering stage; a second or two apart is rounding.
        var gathering = e.Gathering - e.Fishing;
        if (gathering > TimeSpan.FromSeconds(1)) parts.Add(L($"{Short(gathering)} gathering"));
        if (e.Fishing > TimeSpan.Zero) parts.Add(L($"{Short(e.Fishing)} fishing"));
        if (e.Crafting > TimeSpan.Zero) parts.Add(L($"{Short(e.Crafting)} crafting"));
        var total = Capitalize(Estimator.Describe(e.Total));
        var joined = string.Join(", ", parts);
        var text = parts.Count > 0 ? L($"{total} for the whole order ({joined}).") : L($"{total} for the whole order.");
        if (e.GpWait.Wait > TimeSpan.Zero)
        {
            var wait = Estimator.Describe(e.GpWait.Wait);
            text += " " + (e.GpWait.Cordials > 0
                ? L($"Gathering includes {wait} of waiting for GP before collectables, after {CordialCount(e.GpWait.Cordials)}.")
                : L($"Gathering includes {wait} of waiting for GP before collectables."));
        }
        else if (e.GpWait.Cordials > 0)
        {
            var cordials = Capitalize(CordialCount(e.GpWait.Cordials));
            text += " " + (e.GpWait.Cordials == 1 ? L($"{cordials} keeps the GP up for the collectables.") : L($"{cordials} keep the GP up for the collectables."));
        }
        if (e.FishWait >= TimeSpan.FromMinutes(1))
            text += " " + L($"Fishing includes {Estimator.Describe(e.FishWait)} of waiting for fish to start biting; the run crafts in the meantime when it can.");
        // Fish with no window in the forecast block the start (the readiness card says so); fish whose windows there
        // don't hold all their catches are fished window by window as the forecast moves on.
        var days = PlanService.FishHorizon.TotalDays;
        var catalog = Plans.Catalog;
        if (catalog != null && e.FishBeyondForecast is { Count: > 0 } none)
        {
            var noneNames = Names(none, catalog);
            text += " " + (none.Count == 1
                ? L($"{noneNames} doesn't bite in the next {days:0} days of the weather forecast, so a run can't catch it yet.")
                : L($"{noneNames} don't bite in the next {days:0} days of the weather forecast, so a run can't catch them yet."));
        }
        if (catalog != null && e.FishShortOfWindows is { Count: > 0 } tight)
        {
            var tightNames = Names(tight, catalog);
            text += " " + (tight.Count == 1
                ? L($"{tightNames} takes more windows than the next {days:0} days of the forecast hold; waiting for the later ones comes on top.")
                : L($"{tightNames} take more windows than the next {days:0} days of the forecast hold; waiting for the later ones comes on top."));
        }
        if (e.HasTimedNodes) text += " " + L("Waiting for timed nodes comes on top.");
        if (e.Approximate) text += " " + (Plans.Profile == null ? L("Check your character for closer crafting times.") : L("Still working out some rotations."));
        Ui.Icon(FontAwesomeIcon.Clock, Palette.TextMuted, small: true);
        ImGui.SameLine(0, 8 * Ui.S);
        Ui.Wrapped(text, Palette.TextMuted);
        Ui.Tooltip(L("Estimates follow your own runs: each craft and gathering session adjusts the timings. Fish go by their bite times, the casts a catch usually takes and when they bite."));
    }

    /// <summary>"12 min", "1 h 05 min", "under a minute".</summary>
    private static string Short(TimeSpan span) => Estimator.Describe(span).Replace("about ", "");

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    private static string CordialCount(int n) => n == 1 ? L("one cordial") : L($"{n} cordials");

    private static string CraftCount(int crafts) => crafts == 1 ? L("1 craft") : L($"{crafts} crafts");

    private bool queueOpen = true;
    private IReadOnlyList<DropdownItem>? queueChoices;

    private void DrawQueue()
    {
        var queue = Config.OrderQueue;
        if (Config.Favourites.Count == 0 && queue.Pending.Count == 0 && queue.Prepared == null) return;
        var s = Ui.S;
        Ui.BeginCard();
        using (Ui.F.Strong.Push())
            if (Ui.LinkButton(L($"Order queue ({queue.Pending.Count})"), Palette.Text,
                    queueOpen ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight, id: "##orderQueue"))
                queueOpen = !queueOpen;
        if (!queueOpen)
        {
            Ui.EndCard();
            ImGui.Dummy(new Vector2(0, 8 * s));
            return;
        }
        using (Ui.F.Small.Push()) Ui.Wrapped(L("After the current order finishes, the run starts the next one in this list."), Palette.TextMuted);
        ImGui.Dummy(new Vector2(0, 4 * s));
        if (Config.Favourites.Count > 0)
        {
            if (Ui.DropdownField("##queueOrder", null, L("Add a favourite order"), MathF.Min(360 * s, Ui.CardInnerWidth), FontAwesomeIcon.Star))
                queueChoices = Config.Favourites.Select(f => new DropdownItem(f.Name,
                    Detail: f.Lines.Count == 1 ? L("1 item") : L($"{f.Lines.Count} items"))).ToList();
            var pick = Ui.DropdownList("##queueOrder", queueChoices, -1, "");
            if (pick >= 0 && pick < Config.Favourites.Count)
            {
                var favourite = Config.Favourites[pick];
                if (Config.Order.IsEmpty && !module.Runs.Active)
                {
                    Config.Order = favourite.ToOrder();
                    Changed();
                }
                else
                {
                    queue.Add(favourite);
                    Config.Save();
                }
            }
        }
        if (queue.Pending.Count > 0 && (Config.Order.IsEmpty || Config.Order.AllDone || module.Runs.Phase == Run.RunPhase.Finished)
            && !module.Runs.Active && Ui.Button(L("Load next order"), Ui.Kind.Secondary, FontAwesomeIcon.FolderOpen,
                tooltip: L("Put the next queued order on Plan so you can check and start it.")))
        {
            Config.Order = queue.TakeNext()!;
            Changed();
        }
        DrawSharedPreparation(queue);
        var remove = -1;
        for (var i = 0; i < queue.Pending.Count; i++)
        {
            var next = queue.Pending[i];
            var lines = next.Lines.Count;
            var at = Ui.ListRow(RowLead.Of(FontAwesomeIcon.ListOl, Palette.Accent), $"{i + 1}. {next.Name}",
                lines == 1 ? L("1 item") : L($"{lines} items"), actions: 30 * s);
            var index = i;
            Ui.AtRowEnd(at, () =>
            {
                if (Ui.IconButton("##dequeue" + index, FontAwesomeIcon.Times, L("Remove from the queue"))) remove = index;
            });
        }
        if (remove >= 0)
        {
            queue.Pending.RemoveAt(remove);
            Config.Save();
        }
        Ui.EndCard();
        ImGui.Dummy(new Vector2(0, 8 * s));
    }

    private void DrawOrderHeader()
    {
        var s = Ui.S;
        var name = Config.Order.Name;
        using (Ui.F.Title.Push())
        {
            ImGui.PushStyleColor(ImGuiCol.FrameBg, Vector4.Zero);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(0, 4) * s);
            ImGui.SetNextItemWidth(MathF.Min(ImGui.GetContentRegionAvail().X - 160 * s, 520 * s));
            if (ImGui.InputText("##ordername", ref name, 80)) Config.Order.Name = name;
            if (ImGui.IsItemDeactivatedAfterEdit()) Config.Save();
            ImGui.PopStyleVar();
            ImGui.PopStyleColor();
        }
        Ui.Tooltip(L("Rename the order"));
        if (Config.Stock.CountFinishedItems && !Plans.CountFinishedTargets)
            Ui.Wrapped(L("Combined orders always use Make more. Finished items you already had do not count."), Palette.Warn);
        DrawEstimateLine();

        var actions = ImGui.GetCursorScreenPos();
        var available = ImGui.GetContentRegionAvail().X;
        var saved = DateTime.UtcNow < favouriteSavedUntil;
        var saveLabel = saved ? L("Favourite saved") : L("Save as favourite");
        var saveIcon = saved ? FontAwesomeIcon.Check : FontAwesomeIcon.Star;
        var saveWidth = Ui.ButtonWidth(saveLabel, saveIcon);
        if (Ui.Button(saveLabel, Ui.Kind.Secondary, saveIcon, enabled: !saved, id: "##savePlanFavourite",
                tooltip: L("Save every item, quantity and HQ choice together in Browse → Favourites.")))
        {
            module.BrowsePage.SaveCurrentOrder(focusName: false);
            favouriteSavedUntil = DateTime.UtcNow.AddSeconds(2);
        }

        // The run reads its stages from this order as it goes: cleared under it, it would call an unfinished order done.
        var running = module.Runs.Active;
        var armed = !running && DateTime.UtcNow < clearArmedUntil;
        var label = armed ? L("Click again to clear") : L("Clear order");
        var clearWidth = Ui.ButtonWidth(label, FontAwesomeIcon.TrashAlt);
        var y = saveWidth + 8 * s + clearWidth <= available ? actions.Y : ImGui.GetCursorScreenPos().Y;
        ImGui.SetCursorScreenPos(new Vector2(actions.X + MathF.Max(0, available - clearWidth), y));
        if (Ui.Button(label, armed ? Ui.Kind.Danger : Ui.Kind.Ghost, FontAwesomeIcon.TrashAlt, id: "##clear",
                enabled: !running, tooltip: running ? L("An order run is going; stop it first.") : null))
        {
            if (armed)
            {
                Config.Order.Lines.Clear();
                clearArmedUntil = DateTime.MinValue;
                Changed();
            }
            else clearArmedUntil = DateTime.UtcNow.AddSeconds(3);
        }
    }

    /// <summary>Master books and folklore tomes the order needs, with what the run does about them.</summary>
    private void DrawLearnFirst(Plan plan, GameCatalog catalog)
    {
        if (plan.Learn.Count == 0) return;
        var s = Ui.S;
        var onlyOrdered = plan.Learn.All(l => l.NeededFor.Count == 0);
        Ui.BeginCard(Palette.WithAlpha(Palette.Warn, 0.07f));
        Ui.Icon(FontAwesomeIcon.Book, Palette.Warn);
        ImGui.SameLine(0, 10 * s);
        using (Ui.F.Strong.Push()) Ui.Text(onlyOrdered ? L("Books to learn") : L("Learn first"), Palette.Warn);
        Ui.Wrapped(onlyOrdered
            ? L("The run buys these at an exchange, earning the scrips with collectables when you're short, and reads them.")
            : L("Some recipes or legendary nodes in this order need a book you haven't learned. The run buys it at an exchange when you have the scrips or tokens, and reads it before anything else."));
        ImGui.Dummy(new Vector2(0, 2 * s));
        foreach (var line in plan.Learn)
        {
            Ui.ItemIcon(catalog.ItemIcon(line.ItemId), 28);
            ImGui.SameLine(0, 10 * s);
            ImGui.BeginGroup();
            PlanItemName(catalog.ItemName(line.ItemId));
            ImGui.SameLine(0, 8 * s);
            if (line.Remaining == 0) Ui.Chip(L("in your bags, read first"), Palette.Accent);
            else if (line.WillBuy && Plans.BuyNow(line.ItemId)) Ui.Chip(L("bought first"), Palette.Accent);
            else if (line.WillBuy) Ui.Chip(L("bought once the scrips are in"), Palette.Accent);
            else Ui.Chip(L("get it first"), Palette.Danger);
            var forText = line.NeededFor.Count == 0
                ? L("On the order.")
                : NeededFor(line, catalog);
            if (line.Remaining > 0 && line.Purchase is { } purchase) forText += " " + purchase.Text + ".";
            else if (line.Remaining > 0 && catalog.SoldAt(line.ItemId) is { } shop) forText += " " + L($"Sold at the {shop} exchange.");
            using (Ui.F.Small.Push()) Ui.Muted(forText);
            ImGui.EndGroup();
        }
        Ui.EndCard();
    }

    private static string NeededFor(PlanLine line, GameCatalog catalog)
    {
        var list = string.Join(", ", line.NeededFor.Take(4).Select(catalog.ItemName));
        if (line.NeededFor.Count > 4) list += " " + L($"and {line.NeededFor.Count - 4} more");
        return L($"Needed for {list}.");
    }

    /// <summary>"150 Orange Crafters' Scrips": what the materials from scrip exchanges still cost, per scrip.</summary>
    private string? ScripSpend(Plan plan, GameCatalog catalog)
    {
        var spend = plan.Lines.Where(l => l.Supply == Supply.Exchange && l.Remaining > 0)
            .Select(l => Plans.BookOffer(l.ItemId) is { } o ? (Currency: o.CurrencyItemId, Cost: (long)o.Cost * l.Remaining) : (Currency: 0u, Cost: 0L))
            .Where(x => x.Currency != 0).GroupBy(x => x.Currency).Select(g => $"{g.Sum(x => x.Cost):N0} {catalog.ItemNamePlural(g.Key)}").ToList();
        return spend.Count > 0 ? string.Join(L(" and "), spend) : null;
    }

    /// <summary>Collectables the run makes or gathers for scrips before the order, with what that takes.</summary>
    private void DrawScripsFirst(GameCatalog catalog)
    {
        var pools = Plans.ScripPools;
        if (pools.Count == 0) return;
        var s = Ui.S;
        Ui.BeginCard(Palette.WithAlpha(Palette.Accent, 0.07f));
        Ui.Icon(FontAwesomeIcon.Coins, Palette.Accent);
        ImGui.SameLine(0, 10 * s);
        using (Ui.F.Strong.Push()) Ui.Text(L("Earn scrips first"), Palette.Accent);
        var overCap = pools.Any(p => Plans.OverScripCap(p.Currency));
        Ui.Wrapped(L("What the order buys at scrip exchanges (books, materials) costs more scrips than you have. Before the order, the run makes or gathers these collectables, turns them in at a collectable appraiser and buys it all.")
            + (overCap ? " " + L("Scrips stop at 4,000, so it buys what it can, earns more and buys again until everything is in.") : "")
            + (pools.Any(p => p.CutByBags) ? " " + L("Collectables don't stack and each takes a bag slot, so a round ends when the bags are nearly full: it turns them in, buys what it can and goes on.") : ""));
        ImGui.Dummy(new Vector2(0, 2 * s));
        foreach (var pool in pools)
        {
            if (pool.Kinds.Count > 1)
            {
                // Several kinds: the round gathers whichever it can now and ends once the bags pay what's short.
                Ui.Text(L($"About {pool.Missing:N0} {catalog.ItemNamePlural(pool.Currency)} from any of:"));
                foreach (var t in pool.Kinds) DrawPoolKind(catalog, t);
            }
            else DrawScripTask(catalog, pool.Kinds[0]);
            if (pool.Kinds.All(k => k.Count == 0 && k.Held == 0))
                Ui.Wrapped(L("No room in your bags for collectables: each takes a slot of its own. Free up some slots first."), Palette.Danger);
        }
        // The work of the best kind alone: a round with several kinds gathers whichever it can, not all of them.
        var effort = Plans.ScripEffortPlan;
        var gather = effort.Lines.Where(l => l.Supply is Supply.Gather or Supply.GatherTimed && l.Remaining > 0).Sum(l => l.Remaining);
        var fish = effort.Lines.Where(l => l.Supply == Supply.Fish && l.Remaining > 0).Sum(l => l.Remaining);
        var buy = effort.Lines.Where(l => l.Supply == Supply.Vendor && l.Remaining > 0).Sum(l => l.Remaining);
        var crafts = effort.CraftSteps.Sum(l => l.Crafts);
        var timed = effort.Lines.Count(l => l.Supply == Supply.GatherTimed && l.Remaining > 0);
        var parts = new List<string>();
        if (gather > 0) parts.Add(timed > 0 ? L($"{gather:N0} materials to gather ({timed} from timed nodes)") : L($"{gather:N0} materials to gather"));
        if (fish > 0) parts.Add(L($"{fish:N0} fish to catch"));
        if (buy > 0) parts.Add(L($"{buy:N0} to buy"));
        if (crafts > 0) parts.Add(CraftCount(crafts));
        if (parts.Count > 0)
            using (Ui.F.Small.Push())
                Ui.Muted(pools.Any(p => p.Kinds.Count > 1)
                    ? L($"With the first of them alone, that takes {string.Join(", ", parts)}.")
                    : L($"That takes {string.Join(", ", parts)}."));
        foreach (var line in Plans.ScripPlan.Missing)
        {
            var name = catalog.ItemName(line.ItemId);
            CopyItemName("##copyScripMissing" + line.ItemId, name);
            ImGui.SameLine(0, 8 * s);
            ImGui.BeginGroup();
            using (Ui.F.Small.Push())
            {
                Ui.Text(L($"Get yourself: {ToGet(line)}×"), Palette.Danger);
                ImGui.SameLine(0, 4 * s);
                PlanItemName(name, Palette.Danger, wrapWidth: ImGui.GetContentRegionAvail().X);
                Ui.Wrapped(line.ManualReason + ".", Palette.TextMuted);
            }
            ImGui.EndGroup();
        }
        Ui.EndCard();
    }

    /// <summary>A round of one collectable: how many, and what they pay.</summary>
    private void DrawScripTask(GameCatalog catalog, Core.Logic.Scrips.ScripTask t)
    {
        var s = Ui.S;
        Ui.ItemIcon(catalog.ItemIcon(t.Option.ItemId), 28);
        ImGui.SameLine(0, 10 * s);
        ImGui.BeginGroup();
        Ui.Text($"{(t.Count > 0 ? t.Count : t.Held)}×");
        ImGui.SameLine(0, 4 * s);
        PlanItemName(catalog.ItemName(t.Option.ItemId));
        ImGui.SameLine(0, 8 * s);
        Ui.Chip(Core.Logic.Character.ClassJobs.Abbreviation(t.Option.ClassJobId), Palette.ClassJobColor(t.Option.ClassJobId), job: t.Option.ClassJobId);
        using (Ui.F.Small.Push())
            Ui.Muted(L($"At least {t.Expected:N0} {catalog.ItemNamePlural(t.Option.Currency)} (collectability {t.Option.LowCollectability}+), {t.Expected + Math.Max(t.Option.HighReward - t.Option.LowReward, 0) * t.Count:N0} at {t.Option.HighCollectability}+. Leftover materials become more collectables.")
                     + (t.Held == 0 ? "" : " " + (t.Count == 0
                         ? L("All of them are already in your bags: the run only turns them in.")
                         : L($"Plus the {t.Held} already in your bags, turned in with them (to gather them all instead, untick Inventory and crystals)."))));
        ImGui.EndGroup();
    }

    /// <summary>One kind of a round with several: the most it gathers of it, what each pays, and those already in the bags.</summary>
    private void DrawPoolKind(GameCatalog catalog, Core.Logic.Scrips.ScripTask t)
    {
        var s = Ui.S;
        Ui.ItemIcon(catalog.ItemIcon(t.Option.ItemId), 28);
        ImGui.SameLine(0, 10 * s);
        ImGui.BeginGroup();
        if (t.Count > 0)
        {
            Ui.Text(L($"up to {t.Count}×"));
            ImGui.SameLine(0, 4 * s);
        }
        PlanItemName(catalog.ItemName(t.Option.ItemId));
        ImGui.SameLine(0, 8 * s);
        Ui.Chip(Core.Logic.Character.ClassJobs.Abbreviation(t.Option.ClassJobId), Palette.ClassJobColor(t.Option.ClassJobId), job: t.Option.ClassJobId);
        if (Plans.ScripPlan[t.Option.ItemId]?.Supply == Supply.GatherTimed)
        {
            ImGui.SameLine(0, 6 * s);
            Ui.Chip(L("timed"), Palette.SupplyColor(Supply.GatherTimed));
        }
        var scrips = catalog.ItemNamePlural(t.Option.Currency);
        var pays = t.Option.HighReward > t.Option.LowReward && t.Option.HighCollectability > 0
            ? L($"{t.Option.LowReward} {scrips} each at collectability {t.Option.LowCollectability}+, {t.Option.HighReward} at {t.Option.HighCollectability}+.")
            : L($"{t.Option.LowReward} {scrips} each at collectability {t.Option.LowCollectability}+.");
        var held = t.Held == 0 ? "" : " " + (t.Count == 0
            ? L($"The {t.Held} in your bags are turned in with the round.")
            : L($"Plus the {t.Held} already in your bags."));
        using (Ui.F.Small.Push()) Ui.Muted(pays + held);
        ImGui.EndGroup();
    }

    private void DrawMissing(Plan plan, GameCatalog catalog)
    {
        var missing = plan.Missing.Where(l => l.Supply != Supply.Learn).ToList();
        if (missing.Count == 0) return;
        var s = Ui.S;
        Ui.BeginCard(Palette.WithAlpha(Palette.Danger, 0.08f));
        CardTitle(FontAwesomeIcon.HandPaper, L("Get these yourself before starting"), Palette.Danger,
            missing.SelectMany(l => plan.TargetsNeeding(l.ItemId)).Distinct().ToList(), catalog, "missing");
        // Bait only counts in the main inventory: that's where the game casts it from.
        Ui.Wrapped(missing.Any(IsBait)
            ? L("The run can't get these by itself. Put them in your inventory or saddlebag and this list updates on its own; bait only counts in your inventory, where it can be cast.")
            : L("The run can't get these by itself. Put them in your inventory or saddlebag and this list updates on its own."));
        ImGui.Dummy(new Vector2(0, 6 * s));
        foreach (var line in missing)
        {
            if (line != missing[0]) ImGui.Dummy(new Vector2(0, 4 * s));
            var targets = plan.TargetsNeeding(line.ItemId);
            RemovableRow("missing" + line.ItemId, targets, line.ItemId, catalog, width =>
            {
                var name = catalog.ItemName(line.ItemId);
                CopyItemName("##copyMissing" + line.ItemId, name);
                ImGui.SameLine(0, 8 * s);
                Ui.ItemIcon(catalog.ItemIcon(line.ItemId), 28);
                ImGui.SameLine(0, 10 * s);
                ImGui.BeginGroup();
                PlanItemName(name, wrapWidth: width - 74 * s);
                // Bait says which fish it's for, what of it is elsewhere, and that Versatile Lure could stand in when that's switched off.
                var text = IsBait(line)
                    ? L($"Need {ToGet(line)} more as bait for {Names(line.NeededFor, catalog)}. {line.ManualReason}.") + BaitElsewhere(line) + StandInHint(catalog)
                    : L($"Need {ToGet(line)} more. {line.ManualReason}.");
                using (Ui.F.Small.Push()) Ui.Wrapped(text, Palette.TextMuted, width - 74 * s);
                ImGui.EndGroup();
            });
        }
        Ui.EndCard();
    }

    private bool PlanItemName(string name, Vector4? colour = null, float? wrapWidth = null)
    {
        if (wrapWidth is { } width) Ui.Wrapped(name, colour ?? Palette.Text, Math.Max(1f, width));
        else Ui.Text(name, colour);
        if (!ImGui.IsItemHovered()) return false;
        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) CopyName(name);
        Ui.ShowTooltip(JustCopied(name) ? L("Copied") : L("Double-click to copy the name"));
        return true;
    }

    private bool PlanItemNameAt(string name, Vector2 position, float right, Vector4 colour)
    {
        if (right <= position.X) return false;
        ImGui.SetCursorScreenPos(position);
        ImGui.PushClipRect(position, new Vector2(right, position.Y + ImGui.GetTextLineHeight()), true);
        var hovered = PlanItemName(name, colour);
        ImGui.PopClipRect();
        return hovered;
    }

    private bool JustCopied(string name) => copiedName == name && ImGui.GetTime() < copiedUntil;

    private void CopyName(string name)
    {
        ImGui.SetClipboardText(name);
        copiedName = name;
        copiedUntil = ImGui.GetTime() + 1.5;
    }

    private void CopyItemName(string id, string name)
    {
        if (Ui.IconButton(id, FontAwesomeIcon.Copy, JustCopied(name) ? L("Copied") : L("Copy item name"), size: 28))
            CopyName(name);
    }

    /// <summary>How many to get yourself: what's missing, or for bait the run only crafts after the fishing, the casts it lacks.</summary>
    private static int ToGet(PlanLine line) => line.MissingBait > 0 ? line.MissingBait : line.Remaining;

    /// <summary>" You have 99 more in your saddlebag or with retainers; …" when bait the run needs is there, where it can't be cast.</summary>
    private string BaitElsewhere(PlanLine line)
    {
        var elsewhere = Plans.Owned.GetValueOrDefault(line.ItemId) - GameState.BagCount(line.ItemId);
        return elsewhere > 0 ? " " + L($"You have {elsewhere:N0} more in your saddlebag or with retainers; move them into your inventory to cast them.") : "";
    }

    /// <summary>Crafts and gathering the character can't do with its levels and stats, or should double-check.</summary>
    private void DrawReadiness(GameCatalog catalog)
    {
        var issues = Plans.Readiness;
        if (issues.Count == 0) return;
        var s = Ui.S;
        var plan = Plans.Plan;
        var blocking = issues.Any(i => i.Blocking);
        var color = blocking ? Palette.Danger : Palette.Warn;
        Ui.BeginCard(Palette.WithAlpha(color, blocking ? 0.08f : 0.07f));
        CardTitle(blocking ? FontAwesomeIcon.UserTimes : FontAwesomeIcon.UserCheck, blocking ? L("Your character can't do this yet") : L("Worth a look"), color,
            issues.Where(i => i.Blocking && i.ItemId != 0).SelectMany(i => plan.TargetsNeeding(i.ItemId)).Distinct().ToList(), catalog, "ready");
        Ui.Wrapped(blocking
            ? L("Levels are live; stats come from your best gearset for each job at the last character check, with the food and medicine you picked. The run starts once these are sorted.")
            : L("These won't stop the run, but the numbers might not be the whole story."));

        // When the stats were read, with a quiet way to read them again, on one centred line.
        ImGui.Dummy(new Vector2(0, 2 * s));
        var checkedAt = Plans.Profile?.CheckedAtUtc;
        var label = checkedAt is { } at && at > DateTime.MinValue ? L($"Stats checked {at.ToLocalTime():d MMM, HH:mm}.") : L("Stats not checked yet.");
        var checkAgain = L("Check again");
        var linkH = Ui.LinkButtonSize(checkAgain, FontAwesomeIcon.Sync).Y;
        var lineY = ImGui.GetCursorPosY();
        using (Ui.F.Small.Push())
        {
            ImGui.SetCursorPosY(lineY + (linkH - ImGui.GetTextLineHeight()) / 2);
            Ui.Muted(label);
        }
        ImGui.SameLine(0, 6 * s);
        ImGui.SetCursorPosY(lineY);
        if (Ui.LinkButton(checkAgain, Palette.Accent, FontAwesomeIcon.Sync, L("Reads gearsets, stats, books and tomes again."), "##readycheck")) Plans.CheckCharacter();
        ImGui.Dummy(new Vector2(0, 4 * s));

        var first = true;
        var unlockOffered = new HashSet<uint>();
        foreach (var issue in issues.OrderByDescending(i => i.Blocking))
        {
            if (!first) ImGui.Dummy(new Vector2(0, 4 * s));
            first = false;
            var targets = issue.ItemId != 0 ? plan.TargetsNeeding(issue.ItemId) : Array.Empty<uint>();
            RemovableRow($"ready{issue.ItemId}_{issue.ClassJobId}_{issue.Text.GetHashCode()}", targets, issue.ItemId, catalog, width =>
            {
                if (issue.ItemId != 0)
                {
                    Ui.ItemIcon(catalog.ItemIcon(issue.ItemId), 28);
                    ImGui.SameLine(0, 10 * s);
                }
                ImGui.BeginGroup();
                if (issue.ItemId != 0)
                {
                    PlanItemName(catalog.ItemName(issue.ItemId));
                    if (issue.ClassJobId != 0)
                    {
                        ImGui.SameLine(0, 8 * s);
                        Ui.Chip(Core.Logic.Character.ClassJobs.Abbreviation(issue.ClassJobId), Palette.ClassJobColor(issue.ClassJobId), job: issue.ClassJobId);
                    }
                }
                using (Ui.F.Small.Push()) Ui.Wrapped(issue.Text, issue.Blocking ? Palette.Text : Palette.TextMuted, width - (issue.ItemId != 0 ? 38 * s : 0));
                // A class this character hasn't unlocked: the guild trip can unlock it, on this click only.
                if (issue.ClassJobId != 0 && Context.ClassUnlocker is { } unlocker && unlocker.CanUnlock(issue.ClassJobId) && unlockOffered.Add(issue.ClassJobId)
                    && Ui.LinkButton(L($"Unlock {Core.Logic.Character.ClassJobs.Abbreviation(issue.ClassJobId)}"), Palette.Accent, FontAwesomeIcon.Unlock,
                        L("Does the class's first two guild quests, which unlock it."), $"##unlock{issue.ClassJobId}_{issue.ItemId}")
                    && unlocker.Unlock(issue.ClassJobId) is { } refused)
                    Services.Chat.PrintError("[Provenance] " + refused);
                ImGui.EndGroup();
            });
        }
        Ui.EndCard();
    }

    /// <summary>A card's icon and title, with a quiet "Remove all" on the right when there is anything to remove.</summary>
    private void CardTitle(FontAwesomeIcon icon, string title, Vector4 color, IReadOnlyList<uint> removable, GameCatalog catalog, string id)
    {
        var s = Ui.S;
        // Placed in screen space against the card's own width, like the rows' remove buttons, so both
        // right edges line up (SameLine offsets count from the window and add the card's indent again).
        var start = ImGui.GetCursorScreenPos();
        var avail = Ui.CardInnerWidth;
        Ui.Icon(icon, color);
        ImGui.SameLine(0, 10 * s);
        float titleH;
        using (Ui.F.Strong.Push())
        {
            Ui.Text(title, color);
            titleH = ImGui.GetTextLineHeight();
        }
        if (removable.Count == 0) return;
        var after = ImGui.GetCursorScreenPos();
        var label = removable.Count == 1 ? L("Remove it") : L($"Remove all {removable.Count}");
        var size = Ui.LinkButtonSize(label, FontAwesomeIcon.TrashAlt);
        // The link's text ends 10 px inside its box; the trash icon sits centred in its round button.
        // Line up what the eye sees: the end of the text with the right edge of the trash icons.
        var iconInset = (RemoveButton * s - Ui.IconSize(FontAwesomeIcon.TrashAlt).X) / 2;
        var right = start.X + avail - iconInset + 10 * s;
        ImGui.SetCursorScreenPos(new Vector2(right - size.X, start.Y + (titleH - size.Y) / 2));
        if (Ui.LinkButton(label, Palette.Danger, FontAwesomeIcon.TrashAlt, L($"Takes these out of the order: {Names(removable, catalog)}."), "##removeall" + id))
            RemoveFromOrder(removable, catalog);
        ImGui.SetCursorScreenPos(after);
    }

    /// <summary>Size of the round remove button on each row (before scaling).</summary>
    private const float RemoveButton = 28;

    /// <summary>Last frame's height of each removable row, so the hover highlight can be drawn behind this frame's content.</summary>
    private readonly Dictionary<string, float> rowHeights = new();

    /// <summary>
    /// One list row with a quiet round remove button centred on its right edge. The button stays muted
    /// until hovered (then soft red); hovering the row lightly highlights it so the button reads as
    /// belonging to that row. The content gets the row width minus the button column.
    /// </summary>
    private void RemovableRow(string id, IReadOnlyList<uint> targets, uint itemId, GameCatalog catalog, Action<float> content)
    {
        var s = Ui.S;
        var start = ImGui.GetCursorScreenPos();
        var avail = Ui.CardInnerWidth;
        var button = RemoveButton * s;
        var canRemove = targets.Count > 0;
        rowHeights.TryGetValue(id, out var height);

        // Highlight reaches 10 px into the card's padding on both sides, never past the card.
        var min = start - new Vector2(10 * s, 6 * s);
        var max = start + new Vector2(avail + 10 * s, height + 6 * s);
        if (canRemove && height > 0 && ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows) && ImGui.IsMouseHoveringRect(min, max))
            ImGui.GetWindowDrawList().AddRectFilled(min, max, Palette.U32(Palette.WithAlpha(Palette.Raised, 0.6f)), 10 * s);

        content(canRemove ? avail - button - 12 * s : avail);
        var end = ImGui.GetCursorScreenPos();
        height = end.Y - start.Y - ImGui.GetStyle().ItemSpacing.Y;
        rowHeights[id] = height;
        if (canRemove)
        {
            ImGui.SetCursorScreenPos(new Vector2(start.X + avail - button, start.Y + (height - button) / 2));
            var tip = targets.Count == 1 && targets[0] == itemId
                ? L($"Remove {catalog.ItemName(itemId)} from the order")
                : L($"Remove {Names(targets, catalog)} from the order (they need {catalog.ItemName(itemId)})");
            if (Ui.IconButton("##rm" + id, FontAwesomeIcon.TrashAlt, tip, Ui.Kind.Danger, RemoveButton)) RemoveFromOrder(targets, catalog);
            ImGui.SetCursorScreenPos(end);
        }
    }

    private static string Names(IReadOnlyList<uint> items, GameCatalog catalog)
        => string.Join(", ", items.Take(5).Select(catalog.ItemName)) + (items.Count > 5 ? " " + L($"and {items.Count - 5} more") : "");

    /// <summary>Takes ordered items out of the order and plans again.</summary>
    private void RemoveFromOrder(IReadOnlyList<uint> items, GameCatalog catalog)
    {
        var removed = Config.Order.Lines.RemoveAll(l => items.Contains(l.ItemId));
        if (removed == 0) return;
        Changed();
        Core.Game.Echo.Print(L($"Removed from the order: {Names(items, catalog)}."));
    }

    // ------------------------------------------------------------------ what is being made

    private void DrawTargets(Plan plan, GameCatalog catalog)
    {
        var s = Ui.S;
        Ui.BeginCard();
        SectionHeader(L("Making"), FontAwesomeIcon.Box, Palette.Accent, MakingCount(Config.Order.Lines));
        var inner = Ui.CardInnerWidth;

        EnsureTexts();
        orderBuffer.Clear();
        orderBuffer.AddRange(Config.Order.Lines); // a copy: a click may remove a line while the rows are drawn
        waysDrawn.Clear();
        // The same for every row: worked out once per frame.
        var modeW = Math.Max(Ui.ToggleChipWidth(L("Make more")), Ui.ToggleChipWidth(L("Restock to")));
        var sourceW = SourceChipWidth;
        for (var index = 0; index < orderBuffer.Count; index++)
        {
            var orderLine = orderBuffer[index];
            if (orderLine.Done)
            {
                DrawDoneTarget(orderLine, catalog, index, inner);
                continue;
            }
            var line = plan[orderLine.ItemId];
            var mt = MakingTextsFor(orderLine, line, index);
            var start = ImGui.GetCursorScreenPos();
            var h = 44 * s;
            var dl = ImGui.GetWindowDrawList();

            Ui.DrawItemIcon(dl, catalog.ItemIcon(orderLine.ItemId), start + new Vector2(0, (h - 32 * s) / 2), 32 * s);
            var tx = start.X + 44 * s;
            var qtyW = 104 * s;
            var modeX = start.X + inner - qtyW - 40 * s - modeW - 6 * s;
            var sourceX = modeX - sourceW - 6 * s;
            var controlsX = sourceX;
            if (line?.Recipe is { CanHq: true }) controlsX -= 70 * s;
            var restock = orderLine.Mode == OrderMode.RestockTo;
            using (Ui.F.Strong.Push())
                PlanItemNameAt(catalog.ItemName(orderLine.ItemId), new Vector2(tx, start.Y + 4 * s), controlsX - 6 * s, Palette.Text);
            ImGui.SetCursorScreenPos(new Vector2(tx, start.Y + 24 * s));
            // The chips never run under the controls on the right: what doesn't fit is cut off (the warnings come before the estimate).
            var chipsRight = controlsX - 6 * s;
            if (chipsRight > tx) ImGui.PushClipRect(new Vector2(tx, start.Y + 20 * s), new Vector2(chipsRight, start.Y + h), true);
            var overridden = SourceChoice.Overridden(SourcesOfItem(orderBuffer, orderLine.ItemId, orderLine, out var position), position);
            if (line?.Recipe is { } r)
            {
                Ui.Chip(mt.Level!, Palette.JobColor(r.Job));
                if (line.Crafts == 0) { ImGui.SameLine(0, 6 * s); Ui.Chip(restock ? L("already stocked") : L("covered by what you own"), Palette.Accent); }
                else if (r.Yield > 1) { ImGui.SameLine(0, 6 * s); Ui.Chip(mt.Makes!, Palette.TextMuted); }
                PreferenceChip(line);
                OverriddenChip(overridden);
                ReadyChip(orderLine.ItemId);
            }
            else if (line != null)
            {
                Ui.Chip(Palette.SupplyLabel(line.Supply), Palette.SupplyColor(line.Supply));
                if (restock && line.Remaining == 0) { ImGui.SameLine(0, 6 * s); Ui.Chip(L("already stocked"), Palette.Accent); }
                PreferenceChip(line);
                OverriddenChip(overridden);
                ReadyChip(orderLine.ItemId);
            }
            if (chipsRight > tx) ImGui.PopClipRect();

            if (line?.Recipe is { CanHq: true })
            {
                ImGui.SetCursorScreenPos(new Vector2(controlsX, start.Y + (h - 30 * s) / 2));
                if (Ui.ToggleChip(mt.HqId, "HQ", Palette.Accent, orderLine.Hq)) { orderLine.Hq = !orderLine.Hq; Changed(); }
                Ui.Tooltip(orderLine.Hq ? L("Uses HQ ingredients when available. The order stops if a required item comes out normal quality.") : L("Crafted with the fastest rotation, normal quality."));
            }
            ImGui.SetCursorScreenPos(new Vector2(sourceX, start.Y + (h - 30 * s) / 2));
            var preference = orderLine.Source;
            if (Ui.ToggleChip(mt.SourceId, SourceChipText(preference), Palette.Accent, preference != SourcePreference.Auto))
            {
                orderLine.Source = SourceChoice.Next(preference);
                Changed();
            }
            if (ImGui.IsItemHovered())
                Ui.Tooltip(line?.PreferenceNote is { } unmet ? SourceChipTip(preference) + " " + unmet + "." : SourceChipTip(preference));
            ImGui.SetCursorScreenPos(new Vector2(modeX, start.Y + (h - 30 * s) / 2));
            if (Ui.ToggleChip(mt.ModeId, restock ? L("Restock to") : L("Make more"), Palette.Accent, restock))
            {
                orderLine.Mode = restock ? OrderMode.MakeMore : OrderMode.RestockTo;
                Changed();
            }
            Ui.Tooltip(restock
                ? L("Makes only what is missing so you hold this many in total. Click to make this many on top of what you hold instead.")
                : L("Makes this many on top of what you already hold. Click to restock to this many in total instead."));
            ImGui.SetCursorScreenPos(new Vector2(start.X + inner - qtyW - 40 * s, start.Y + (h - 30 * s) / 2));
            var qty = orderLine.Quantity;
            ImGui.SetNextItemWidth(qtyW);
            if (ImGui.InputInt(mt.QuantityId, ref qty, 1, 10)) { orderLine.Quantity = Math.Clamp(qty, 1, 9999); Changed(); }
            Ui.Tooltip(restock ? L("How many to hold in total") : L("How many to make"));
            ImGui.SetCursorScreenPos(new Vector2(start.X + inner - 30 * s, start.Y + (h - 30 * s) / 2));
            if (Ui.IconButton(mt.RemoveId, FontAwesomeIcon.TrashAlt, L("Remove from the order"), Ui.Kind.Danger))
            {
                Config.Order.Lines.Remove(orderLine);
                Changed();
            }
            ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + h + 4 * s));
            // One list per item, under its first line: the same item's other lines would share its ids and its open state.
            if (waysDrawn.Add(orderLine.ItemId)) DrawWays(plan, catalog, orderLine.ItemId, line);
        }
        DrawCraftPlace(plan);
        Ui.EndCard();
    }

    private static string MakingCount(List<OrderLine> lines)
    {
        var done = lines.Count(l => l.Done);
        return done > 0 ? L($"{done} of {lines.Count} done") : lines.Count == 1 ? L("1 item") : L($"{lines.Count} items");
    }

    /// <summary>An item a run made already: how many, and the way back onto the plan.</summary>
    private void DrawDoneTarget(OrderLine line, GameCatalog catalog, int index, float inner)
    {
        var s = Ui.S;
        var start = ImGui.GetCursorScreenPos();
        var h = 44 * s;
        Ui.DrawItemIcon(ImGui.GetWindowDrawList(), catalog.ItemIcon(line.ItemId), start + new Vector2(0, (h - 32 * s) / 2), 32 * s);
        var tx = start.X + 44 * s;
        var removeX = start.X + inner - 30 * s;
        var againX = removeX - 10 * s - Ui.ButtonWidth(L("Make again"), FontAwesomeIcon.Redo);
        using (Ui.F.Strong.Push())
            PlanItemNameAt(catalog.ItemName(line.ItemId), new Vector2(tx, start.Y + 4 * s), againX - 6 * s, Palette.TextMuted);
        ImGui.SetCursorScreenPos(new Vector2(tx, start.Y + 24 * s));
        Ui.Chip(L($"Done: {line.Quantity:N0}"), Palette.Good, FontAwesomeIcon.Check);
        // The run reads the order as it goes.
        var free = !module.Runs.Active;
        ImGui.SetCursorScreenPos(new Vector2(againX, start.Y + (h - 34 * s) / 2));
        if (Ui.Button(L("Make again"), Ui.Kind.Secondary, FontAwesomeIcon.Redo, enabled: free, id: "##again" + index,
                tooltip: free ? L("Puts this item back on the plan, on top of what you already made.") : L("An order run is going; stop it first.")))
        {
            line.MakeAgain();
            Changed();
        }
        ImGui.SetCursorScreenPos(new Vector2(removeX, start.Y + (h - 30 * s) / 2));
        if (Ui.IconButton("##rmdone" + index, FontAwesomeIcon.TrashAlt, L("Remove from the order"), Ui.Kind.Danger))
        {
            Config.Order.Lines.Remove(line);
            Changed();
        }
        ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + h + 4 * s));
    }

    private static float SourceChipWidth => Math.Max(Math.Max(
        Math.Max(Ui.ToggleChipWidth(L("Auto")), Ui.ToggleChipWidth(L("Gather"))),
        Math.Max(Ui.ToggleChipWidth(L("Buy")), Ui.ToggleChipWidth(L("Craft")))), Ui.ToggleChipWidth(L("Hunt")));

    private static string SourceChipText(SourcePreference preference) => SourceChoice.Label(preference);

    private static string SourceChipTip(SourcePreference preference) => preference switch
    {
        SourcePreference.Gather => L("Gathers this item when a node gives it, even if it could be bought or crafted. Click to change."),
        SourcePreference.Buy => L("Buys this item when a vendor sells it within your price cap, even if it could be crafted. Click to change."),
        SourcePreference.Craft => L("Crafts this item when you can use its recipe, even if it could be bought or gathered. Click to change."),
        SourcePreference.Hunt => L("Farms this item from monsters with the combat job picked in Settings, even if it could be bought, gathered or crafted. Click to change."),
        _ => L("The plan chooses how to get this item. Click to prefer gathering, buying, crafting or hunting it."),
    };

    private readonly HashSet<uint> waysDrawn = new();
    private readonly List<SourcePreference> sourceBuffer = new();

    /// <summary>The source preferences of the lines of one item, in order; <paramref name="position"/> is where <paramref name="own"/> stands among them.</summary>
    private IReadOnlyList<SourcePreference> SourcesOfItem(List<OrderLine> lines, uint itemId, OrderLine own, out int position)
    {
        sourceBuffer.Clear();
        position = 0;
        foreach (var l in lines)
        {
            if (l.ItemId != itemId) continue;
            if (ReferenceEquals(l, own)) position = sourceBuffer.Count;
            sourceBuffer.Add(l.Source);
        }
        return sourceBuffer;
    }

    /// <summary>A line's id texts: the line's place in the order is in them, so two lines of one item never share an id.</summary>
    private MakingTexts MakingTextsFor(OrderLine orderLine, PlanLine? line, int index)
    {
        var key = (orderLine.ItemId, orderLine.RecipeId, index);
        if (makingTexts.TryGetValue(key, out var texts)) return texts;
        var suffix = orderLine.ItemId + "_" + orderLine.RecipeId + "_" + index;
        return makingTexts[key] = new MakingTexts(
            line?.Recipe is { } r ? L($"{r.Job.Abbreviation()} level {r.Level}") : null,
            line?.Recipe is { Yield: > 1 } && line.Crafts > 0 ? L($"{line.Crafts} crafts make {line.Produced}") : null,
            "##hq" + suffix, "##mode" + suffix, "##src" + suffix, "##tq" + suffix, "##rm" + suffix);
    }

    private readonly Dictionary<uint, string> waysIds = new();
    private string WaysId(uint itemId) => waysIds.TryGetValue(itemId, out var id) ? id : waysIds[itemId] = "##ways" + itemId;

    private readonly HashSet<uint> waysOpen = new();
    private readonly Dictionary<uint, IReadOnlyList<SourceOption>> waysCache = new();
    private Plan? waysPlan;
    private Provenance.Core.Logic.Text.UiLanguage waysLanguage;

    /// <summary>A line's "ways to get it" list, shown when opened; worked out once per plan and language and kept.</summary>
    private void DrawWays(Plan plan, GameCatalog catalog, uint itemId, PlanLine? line)
    {
        if (line == null || line.Supply == Supply.Learn) return;
        if (!ReferenceEquals(waysPlan, plan) || waysLanguage != Provenance.Core.Logic.Text.Loc.Current) { waysPlan = plan; waysLanguage = Provenance.Core.Logic.Text.Loc.Current; waysCache.Clear(); }
        var open = waysOpen.Contains(itemId);
        if (Ui.LinkButton(open ? L("Hide ways to get it") : L("Ways to get it"), Palette.TextMuted, open ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight, id: WaysId(itemId)))
        {
            if (!waysOpen.Remove(itemId)) waysOpen.Add(itemId);
            open = !open;
        }
        if (!open) return;
        if (!waysCache.TryGetValue(itemId, out var ways))
            waysCache[itemId] = ways = SourceOptions.For(itemId, catalog, line.Supply, Plans.OptionsFor(catalog), line.Recipe, line.Preference, line.PreferenceWhyNot);
        var s = Ui.S;
        if (line.Preference != SourcePreference.Auto)
        {
            ImGui.Dummy(new Vector2(14 * s, 0));
            ImGui.SameLine(0, 0);
            Ui.Wrapped(L($"Your preference: {SourceChoice.Label(line.Preference)}"), Palette.Accent);
        }
        foreach (var w in ways)
        {
            ImGui.Dummy(new Vector2(14 * s, 0));
            ImGui.SameLine(0, 0);
            Ui.Wrapped(w.Line, w.Chosen ? Palette.Text : Palette.TextMuted);
        }
        ImGui.Dummy(new Vector2(0, 4 * s));
    }

    /// <summary>
    /// Where the crafting happens, when that's somewhere with no crafting place: the zone the character is in when the
    /// run only crafts, or (with gathering first, so the zone isn't known yet) only when no crafting place is set at all.
    /// </summary>
    private void DrawCraftPlace(Plan plan)
    {
        if (plan.CraftSteps.Sum(l => l.Crafts) == 0) return;
        var gathersFirst = plan.Lines.Any(l => l.Remaining > 0 && l.Supply is Supply.Gather or Supply.GatherTimed or Supply.Fish or Supply.Reduce or Supply.Drop);
        var here = Context.PlaceWatch.LastTerritory;
        uint? zone = gathersFirst || here == 0 ? null : here;
        if (Core.Workers.PlaceChooser.CraftNote(Context, zone, cosmic: false) is { } note) PlacesPage.DrawCraftNote(Context, note, "##planplaces");
        if (Core.Workers.PlaceChooser.OldAfterOrder(Config))
            PlacesPage.DrawCraftNote(Context, L("After the order the run stays where it ends: pick \"A saved place\" under After the order to go to one."), "##planafter");
    }

    /// <summary>A chip when the line's preferred way could not be followed; the tooltip says why.</summary>
    private static void PreferenceChip(PlanLine line)
    {
        if (line.PreferenceNote is not { } note) return;
        ImGui.SameLine(0, 6 * Ui.S);
        Ui.Chip(L("Preferred way not possible"), Palette.Warn, FontAwesomeIcon.ExclamationTriangle);
        Ui.Tooltip(note + ".");
    }

    /// <summary>A chip on a line whose own way is not followed: an earlier line of the item asks for another one.</summary>
    private static void OverriddenChip(bool overridden)
    {
        if (!overridden) return;
        ImGui.SameLine(0, 6 * Ui.S);
        Ui.Chip(L("Overridden by the first line"), Palette.Warn, FontAwesomeIcon.ExclamationTriangle);
        Ui.Tooltip(L("Another line of this item comes first and asks for a different way, so the plan follows that one."));
    }

    /// <summary>"ready in about 12 min", counted from the start of the run in the order it works.</summary>
    private void ReadyChip(uint itemId)
    {
        if (!Plans.Estimate.ReadyAfter.TryGetValue(itemId, out var after) || after <= TimeSpan.Zero) return;
        ImGui.SameLine(0, 6 * Ui.S);
        Ui.Chip(L($"ready in {Estimator.Describe(after)}"), Palette.TextMuted, FontAwesomeIcon.Clock);
        Ui.Tooltip(L("From the start of the run: gathering first, then the recipes in order, ingredients before the items that use them."));
    }

    // ------------------------------------------------------------------ material totals

    private static string? CraftSummary(Plan plan)
    {
        var crafts = plan.CraftSteps.Where(l => !l.IsTarget).Sum(l => l.Crafts);
        return crafts > 0 ? CraftCount(crafts) : null;
    }

    private void Section(string title, FontAwesomeIcon icon, Vector4 color, IEnumerable<PlanLine> source, GameCatalog catalog, string? extra)
    {
        var lines = source
            .OrderByDescending(l => l.Remaining > 0)
            .ThenByDescending(l => l.Remaining)
            .ThenBy(l => catalog.ItemName(l.ItemId), StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        if (lines.Count == 0) return;

        var left = lines.Sum(l => l.Remaining);
        var summary = left == 0 ? L("all in your bags")
            : lines.Count == 1 ? L($"1 item, {left:N0} still to get") : L($"{lines.Count} items, {left:N0} still to get");
        if (title == L("To craft first")) summary = left == 0 ? L("all in your bags") : lines.Count == 1 ? L("1 item") : L($"{lines.Count} items");
        if (extra != null) summary += ", " + extra;

        Ui.BeginCard();
        SectionHeader(title, icon, color, summary);
        foreach (var line in lines) MaterialRow(line, catalog);
        Ui.EndCard();
    }

    private static void SectionHeader(string title, FontAwesomeIcon icon, Vector4 color, string summary)
    {
        var s = Ui.S;
        Ui.Icon(icon, color);
        ImGui.SameLine(0, 10 * s);
        using (Ui.F.Strong.Push()) Ui.Text(title);
        ImGui.SameLine(0, 10 * s);
        Ui.Muted(summary);
        ImGui.Dummy(new Vector2(0, 2 * s));
    }

    private void MaterialRow(PlanLine line, GameCatalog catalog)
    {
        var s = Ui.S;
        var width = Ui.CardInnerWidth;
        var h = RowHeight * s;
        var start = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        var hovered = ImGui.IsMouseHoveringRect(start, start + new Vector2(width, h)) && ImGui.IsWindowHovered();
        if (hovered) dl.AddRectFilled(start - new Vector2(6 * s, 0), start + new Vector2(width + 6 * s, h), Palette.U32(Palette.WithAlpha(Palette.Raised, 0.6f)), Ui.InputRadius * s);

        var icon = 26 * s;
        Ui.DrawItemIcon(dl, catalog.ItemIcon(line.ItemId), start + new Vector2(0, (h - icon) / 2), icon);
        var tx = start.X + icon + 12 * s;
        var textY = start.Y + (h - ImGui.GetTextLineHeight()) / 2;
        var name = catalog.ItemName(line.ItemId);
        var chipX = tx + ImGui.CalcTextSize(name).X + 10 * s;

        // Right: still to get, then have/need with a bar. Laid out first, so the chips know how much room they have.
        var have = line.Covered;
        var need = line.Needed;
        var done = line.Remaining == 0;
        var texts = RowTextsFor(line);
        var count = texts.Count;
        var cw = ImGui.CalcTextSize(count).X;
        var right = start.X + width;
        var barW = 110 * s;
        var barX = right - MathF.Max(cw, 52 * s) - 12 * s - barW;
        var leftText = texts.Left;
        float lw;
        using (Ui.F.Strong.Push()) lw = ImGui.CalcTextSize(leftText).X;
        var leftX = barX - 14 * s - lw;
        var nameHovered = PlanItemNameAt(name, new Vector2(tx, textY), leftX - 8 * s, done ? Palette.TextMuted : Palette.Text);

        // Detail chips: how it is obtained when that needs saying, as much of it as fits before the counts.
        FitChips(ChipsFor(line, catalog, texts), chipX, start.Y + (h - 20 * s) / 2, leftX - 12 * s);

        dl.AddText(new Vector2(right - cw, textY), Palette.U32(done ? Palette.Accent : Palette.TextMuted), count);
        var color = line.Supply == Supply.Craft && line.Recipe != null ? Palette.JobColor(line.Recipe.Job) : Palette.SupplyColor(line.Supply);
        ImGui.SetCursorScreenPos(new Vector2(barX, start.Y + (h - 6 * s) / 2));
        Ui.Bar(texts.BarId, need == 0 ? 1f : have / (float)need, done ? Palette.Accent : color, barW);
        using (Ui.F.Strong.Push())
            dl.AddText(new Vector2(leftX, textY), Palette.U32(done ? Palette.Accent : Palette.Text), leftText);

        if (hovered && !nameHovered) Ui.ShowTooltip(RowTooltip(line, catalog));

        ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + h));
        ImGui.Dummy(new Vector2(width, 0));
    }

    /// <summary>A detail chip: its text from the fullest form to the shortest, its colour, and the icon leading it.</summary>
    private readonly record struct ChipText(string[] Forms, Vector4 Color, FontAwesomeIcon? Icon = null);

    /// <summary>What a material row draws that only changes when the plan does: its counts and its chips that stay put.</summary>
    private sealed class RowTexts(string count, string left, string barId)
    {
        public string Count { get; } = count;
        public string Left { get; } = left;
        public string BarId { get; } = barId;
        /// <summary>Chips that don't change with the clock or the stock; null until first drawn (or for a line that has live ones).</summary>
        public List<ChipText>? Chips;
    }

    /// <summary>The "Making" row's texts and control ids, built once per plan and language.</summary>
    private sealed record MakingTexts(string? Level, string? Makes, string HqId, string ModeId, string SourceId, string QuantityId, string RemoveId);

    private readonly Dictionary<uint, RowTexts> rowTexts = new();
    private readonly Dictionary<(uint Item, uint Recipe, int Line), MakingTexts> makingTexts = new();
    private readonly List<OrderLine> orderBuffer = new();
    private Plan? textsPlan;
    private OrderEstimate? textsEstimate;
    private Provenance.Core.Logic.Text.UiLanguage textsLanguage;

    /// <summary>Drops the cached row texts when the plan, the time estimate or the language is not the one they were built for.</summary>
    private void EnsureTexts()
    {
        var plan = Plans.Plan;
        var language = Provenance.Core.Logic.Text.Loc.Current;
        if (ReferenceEquals(textsPlan, plan) && ReferenceEquals(textsEstimate, currentEstimate) && textsLanguage == language) return;
        textsPlan = plan;
        textsEstimate = currentEstimate;
        textsLanguage = language;
        rowTexts.Clear();
        makingTexts.Clear();
    }

    private RowTexts RowTextsFor(PlanLine line)
    {
        EnsureTexts();
        if (rowTexts.TryGetValue(line.ItemId, out var texts)) return texts;
        return rowTexts[line.ItemId] = new RowTexts($"{line.Covered}/{line.Needed}",
            line.Remaining == 0 ? L("done") : L($"{line.Remaining:N0} left"), "##bar" + line.ItemId);
    }

    /// <summary>The row's chips: the ones that depend on the clock or the stock are worked out every frame, the others once per plan.</summary>
    private List<ChipText> ChipsFor(PlanLine line, GameCatalog catalog, RowTexts texts)
    {
        var live = line.Supply is Supply.GatherTimed or Supply.Fish or Supply.Exchange;
        if (live) return Chips(line, catalog);
        return texts.Chips ??= Chips(line, catalog);
    }

    /// <summary>The detail chips of a material row, most important first.</summary>
    private List<ChipText> Chips(PlanLine line, GameCatalog catalog)
    {
        var chips = new List<ChipText>(2);
        switch (line.Supply)
        {
            case Supply.GatherTimed:
                chips.Add(new ChipText(TimedChip(catalog.TimedMask(line.ItemId)), Palette.SupplyColor(Supply.GatherTimed)));
                break;
            case Supply.Fish:
                FishChips(line, catalog, chips);
                break;
            case Supply.Vendor:
                // Bait says what it's for first; its price follows like on any vendor row.
                if (IsBait(line))
                    chips.Add(new ChipText(new[] { L($"bait for {FishList(line.NeededFor, catalog)}"), L("bait") }, Palette.SupplyColor(Supply.Fish), FontAwesomeIcon.Worm));
                var price = L($"{line.VendorUnitPrice:N0} gil each");
                chips.Add(new ChipText(VendorPlace(line.ItemId, catalog) is { Length: > 0 } place ? new[] { price + place, price } : new[] { price },
                    Palette.SupplyColor(Supply.Vendor)));
                break;
            case Supply.Exchange when Plans.BookOffer(line.ItemId) is { } offer:
            {
                // Bait sold for scrips says what it's for first, like bait from a vendor.
                if (IsBait(line))
                    chips.Add(new ChipText(new[] { L($"bait for {FishList(line.NeededFor, catalog)}"), L("bait") }, Palette.SupplyColor(Supply.Fish), FontAwesomeIcon.Worm));
                var each = L($"{offer.Cost:N0} {offer.CurrencyName} each");
                chips.Add(new ChipText(new[] { L($"{each}, {offer.Who} in {offer.PlaceName}"), each, L($"{offer.Cost:N0} each") },
                    Palette.SupplyColor(Supply.Exchange), FontAwesomeIcon.Coins));
                // Bought with the scrips at hand, or once a round of collectables has earned them.
                if (line.WillBuy && line.Remaining > 0)
                    chips.Add(new ChipText(Plans.BuyNowAmount(line.ItemId) >= line.Remaining ? new[] { L("bought first") } : new[] { L("scrips earned first"), L("earned first") }, Palette.Accent));
                break;
            }
            case Supply.Reduce:
            {
                // The collectables the run gathers for it (the gatherer picks the node that suits best).
                var from = Reduction.Sources(catalog, line.ItemId, Config.Fishing.FishForReduction);
                var names = from.Take(2).Select(catalog.ItemName).ToList();
                var either = string.Join(L(" or "), names);
                var full = from.Count > 2 ? L($"from {either} (or {from.Count - 2} more)") : L($"from {either}");
                chips.Add(new ChipText(new[] { full, L($"reduce {names.FirstOrDefault()}"), L("reduce") }, Palette.SupplyColor(Supply.Reduce), FontAwesomeIcon.Magic));
                break;
            }
            case Supply.Drop:
                chips.Add(catalog.Mobs.For(line.ItemId).FirstOrDefault() is { } mob
                    ? new ChipText(new[] { L($"{mob.Name}, {mob.PlaceName} (level {mob.Level})"), mob.Name }, Palette.SupplyColor(Supply.Drop))
                    : new ChipText(new[] { L("no known spawn") }, Palette.SupplyColor(Supply.Drop)));
                break;
            case Supply.Craft when line.Recipe != null && line.Crafts > 0:
                var jobAbbreviation = line.Recipe.Job.Abbreviation();
                var crafts = line.Crafts == 1 ? L($"{jobAbbreviation}, {line.Crafts} craft") : L($"{jobAbbreviation}, {line.Crafts} crafts");
                chips.Add(new ChipText(new[] { crafts + CraftTime(line.Recipe), crafts }, Palette.JobColor(line.Recipe.Job)));
                if (line.Hq && !line.IsTarget) chips.Add(new ChipText(new[] { "HQ" }, Palette.Accent));
                break;
        }
        return chips;
    }

    /// <summary>
    /// A fish's window ("bites 18:00–06:00 ET in Fog, opens in 12 min"), live, and what it is cast with
    /// (spearfishing needs no bait). A fish mooched from one that keeps hours or weather shows that one's window.
    /// </summary>
    private void FishChips(PlanLine line, GameCatalog catalog, List<ChipText> chips)
    {
        if (Plans.Outlook(line.ItemId) is not { } outlook) return;
        var fish = outlook.Fish;
        if (outlook.Restricted)
        {
            var (status, brief) = WindowStatus(outlook, GameState.ScheduleNow);
            var rule = Rule(fish, outlook.Times.Links);
            chips.Add(new ChipText(new[] { L($"bites {rule.Text}, {status}"), brief }, Palette.SupplyColor(Supply.Fish),
                rule.Hours ? FontAwesomeIcon.Clock : FontAwesomeIcon.CloudSun));
        }
        if (fish.Spear) chips.Add(new ChipText(new[] { L("spearfishing") }, Palette.TextMuted, FontAwesomeIcon.Water));
        else if (CastWith(line.ItemId, fish, catalog) is { } bait) chips.Add(new ChipText(new[] { catalog.ItemName(bait) }, Palette.TextMuted, FontAwesomeIcon.Worm));
    }

    /// <summary>"opens in 12 min", "9 min left" (and "biting, 9 min left" for the short chip), "biting now", or not in the forecast.</summary>
    private static (string Status, string Brief) WindowStatus(FishOutlook outlook, DateTimeOffset now)
    {
        if (outlook.OpensIn(now) is not { } wait)
        {
            var none = L($"not in the next {PlanService.FishHorizon.TotalDays:0} days");
            return (none, none);
        }
        if (wait > TimeSpan.Zero)
        {
            var opens = L($"opens in {Short(wait)}");
            return (opens, opens);
        }
        var left = outlook.OpenFor(now);
        return left >= TimeSpan.FromHours(2) ? (L("biting now"), L("biting now")) : (L($"{Short(left)} left"), L($"biting, {Short(left)} left"));
    }

    /// <summary>
    /// The bait a fish is cast with first: its own tackle, or Versatile Lure when that stands in for all of it
    /// (none in the bags and no vendor sells it under the cap). Null when there's no bait to show.
    /// </summary>
    private uint? CastWith(uint fishId, Core.Logic.Fishing.FishInfo fish, GameCatalog catalog)
    {
        if (fish.Bait == 0) return null;
        var plan = Plans.Plan;
        if (fish.Bait != FishAccess.VersatileLure && plan[FishAccess.VersatileLure] is { } lure && lure.NeededFor.Contains(fishId)
            && !CastsOwn(plan[fish.Bait], catalog))
            return FishAccess.VersatileLure;
        return fish.Bait;
    }

    /// <summary>
    /// Some of a fish's own bait gets cast: the plan has it, or for bait crafted only after the fishing (its line
    /// counts the crafts), the bags hold some or the fisher buys it (a gil vendor sells it under the cap).
    /// </summary>
    private bool CastsOwn(PlanLine? bait, GameCatalog catalog)
        => bait is { Supply: Supply.Craft }
            ? GameState.BagCount(bait.ItemId) > 0 || Planner.BuysBait(Plans.Plan, catalog, bait.ItemId, Config.Buying.VendorMaxPrice)
            : bait is { Needed: > 0 };

    /// <summary>
    /// Draws chips left to right from <paramref name="x"/>, each in the fullest form that keeps them all before
    /// <paramref name="maxX"/>: the last chips shorten first, then drop. The row's tooltip carries the rest.
    /// </summary>
    private static void FitChips(IReadOnlyList<ChipText> chips, float x, float y, float maxX)
    {
        var gap = 6 * Ui.S;
        Span<int> forms = stackalloc int[chips.Count];
        for (var count = chips.Count; count > 0; count--)
        {
            forms.Clear();
            while (true)
            {
                var total = -gap;
                for (var i = 0; i < count; i++) total += Ui.ChipWidth(chips[i].Forms[forms[i]], chips[i].Icon) + gap;
                if (x + total <= maxX)
                {
                    for (var i = 0; i < count; i++)
                    {
                        var text = chips[i].Forms[forms[i]];
                        ImGui.SetCursorScreenPos(new Vector2(x, y));
                        Ui.Chip(text, chips[i].Color, chips[i].Icon);
                        x += Ui.ChipWidth(text, chips[i].Icon) + gap;
                    }
                    return;
                }
                // Shorten the last chip that still can; when none can, try one chip fewer.
                var j = count - 1;
                while (j >= 0 && forms[j] >= chips[j].Forms.Length - 1) j--;
                if (j < 0) break;
                forms[j]++;
            }
        }
    }

    /// <summary>The row's tooltip: have and need, then what's worth knowing about how it's got.</summary>
    private string RowTooltip(PlanLine line, GameCatalog catalog)
    {
        var hqMaterial = line.Hq && !line.IsTarget;
        var tip = line.TimedProgress > 0
            ? L($"Gathered {line.TimedProgress:N0} of {line.Needed:N0} for this order.")
            : hqMaterial
            ? L($"The whole order needs {line.Needed:N0} in high quality; you have {line.FromStock:N0} HQ. It goes into an HQ item, and HQ ingredients start that craft with quality, so the run makes these HQ too.")
            : L($"The whole order needs {line.Needed:N0}; you have {line.FromStock:N0}.");
        if (line.Supply == Supply.Craft && line.Recipe != null && line.Crafts > 0)
            tip += " " + (line.Crafts == 1 ? L($"{line.Crafts} craft makes {line.Produced}.") : L($"{line.Crafts} crafts make {line.Produced}."));
        if (line.Supply == Supply.GatherTimed) tip += " " + L("Only on timed nodes; the run crafts while it waits for them.");
        if (line.Supply is Supply.Gather or Supply.GatherTimed && catalog.NodeBonusLines(line.ItemId) is { Count: > 0 } bonus)
            tip += "\n" + L("Node bonuses:") + "\n" + string.Join("\n", bonus);
        if (line.Supply == Supply.Fish) tip += FishTip(line, catalog);
        if (IsBait(line)) tip += BaitTip(line, catalog);
        if (line.Supply == Supply.Vendor && catalog.Vendors.For(line.ItemId).OrderBy(o => o.Price).FirstOrDefault() is { } offer)
            tip += "\n" + L($"Sold by {offer.NpcName}, {offer.PlaceName}.");
        if (line.Supply == Supply.Exchange && line.Remaining > 0 && line.Purchase is { } purchase)
            tip += $"\n{purchase.Text}.";
        return tip;
    }

    /// <summary>
    /// Where and when a fish bites (its mooch chain's window included), its bait and chain, what comes first and when
    /// that bites, and about how long it takes.
    /// </summary>
    private string FishTip(PlanLine line, GameCatalog catalog)
    {
        if (Plans.Outlook(line.ItemId) is not { } outlook) return "";
        var fish = outlook.Fish;
        var now = GameState.ScheduleNow;
        var parts = new List<string>();
        var where = outlook.Spots.FirstOrDefault() is { } spot ? SpotName(spot) : null;
        if (outlook.Restricted)
        {
            // A predator that doesn't come leaves it no window; the predator's line below says so.
            var rule = Rule(fish, outlook.Times.Links);
            var when = outlook.Times.PredatorBeyond != null ? "" : ": " + When(outlook.Windows, now);
            parts.Add((where != null ? L($"Bites {rule.Text} at {where}{when}.") : L($"Bites {rule.Text}{when}.")) + MoochedFrom(rule, catalog));
        }
        else if (where != null)
        {
            var anyTime = outlook.Times.Predators.Count == 0;
            parts.Add(fish.Spear
                ? (anyTime ? L($"Spearfished at {where}, any time.") : L($"Spearfished at {where}."))
                : (anyTime ? L($"Fished at {where}, any time.") : L($"Fished at {where}.")));
        }
        if (!fish.Spear && fish.Bait != 0)
        {
            var mooched = string.Join(L(", then "), fish.Mooch.Select(catalog.ItemName));
            var chain = fish.Mooch.Count > 0 ? " " + L($"Mooch chain: {mooched}, then this fish.") : "";
            parts.Add(L($"Bait: {catalog.ItemName(fish.Bait)}.") + chain);
            if (CastWith(line.ItemId, fish, catalog) == FishAccess.VersatileLure && fish.Bait != FishAccess.VersatileLure)
                parts.Add(L($"{catalog.ItemName(fish.Bait)} can't be bought for gil, so the run casts Versatile Lure instead."));
        }
        // The fish caught first that keep hours or weather of their own, and when they bite.
        if (fish.NeedsIntuition)
        {
            var predators = string.Join(L(" and "), fish.Predators.Select(p => $"{p.Count}× {catalog.ItemName(p.ItemId)}"));
            parts.Add((fish.Spear ? L($"Swimming shadows first: {predators}.") : L($"Fisher's Intuition first: {predators}."))
                      + string.Concat(outlook.Times.Predators.Select(p => " " + L($"{catalog.ItemName(p.Fish.ItemId)} only bites {Rule(p.Fish, p.Links).Text}: {When(p.Windows, now)}."))));
        }
        if (fish.Big) parts.Add(L("A big fish: expect many casts."));
        var seconds = Plans.CatchSeconds(line.ItemId) * line.Remaining;
        if (seconds > 0) parts.Add(L($"About {Short(TimeSpan.FromSeconds(seconds))} of fishing for {line.Remaining:N0}, from its bite time and the casts a catch usually takes."));
        if (outlook.Blocker is { } why) parts.Add(L($"Can't be fished yet: {why}."));
        return parts.Count == 0 ? "" : "\n" + string.Join("\n", parts);
    }

    /// <summary>Which fish the bait is for, how the amount comes about, and what doesn't count.</summary>
    private string BaitTip(PlanLine line, GameCatalog catalog)
    {
        var parts = new List<string>();
        var spare = Math.Max(0, Config.Fishing.SpareBait);
        var fish = Names(line.NeededFor, catalog);
        var they = line.NeededFor.Count == 1 ? L("it usually takes") : L("they usually take");
        var cap = Config.Buying.VendorMaxPrice;
        parts.Add(line.Supply == Supply.Craft
            ? Planner.BuysBait(Plans.Plan, catalog, line.ItemId, cap)
                ? L($"Also bait for {fish}, but the run crafts it only after the fishing, so it casts what's in your bags, then buys more from a vendor when it fishes.")
                : Plans.Plan[FishAccess.VersatileLure] is { } stand && line.NeededFor.Any(f => stand.NeededFor.Contains(f))
                    ? L($"Also bait for {fish}, but the run crafts it only after the fishing, so it casts what's in your bags, then Versatile Lure.")
                    : L($"Also bait for {fish}, but the run crafts it only after the fishing, so it casts what's in your bags.")
            : line.Supply == Supply.Vendor && !line.IsTarget && line.Needed > spare && spare > 0
                ? L($"Bait for {fish}: about {line.Needed - spare:N0} for the casts {they}, plus {spare:N0} spare (Settings).")
                : L($"Bait for {fish}, for the casts {they}."));
        if (line.ItemId == FishAccess.VersatileLure)
        {
            var plan = Plans.Plan;
            var replaced = line.NeededFor.SelectMany(Plans.BaitPerCatch).Select(b => b.Bait)
                .Where(b => b != FishAccess.VersatileLure && !Planner.BuysBait(plan, catalog, b, cap)).Distinct().Select(catalog.ItemName).ToList();
            if (replaced.Count > 0) parts.Add(L($"Stands in for {string.Join(L(" and "), replaced)}, which can't be bought for gil."));
        }
        var elsewhere = Plans.Owned.GetValueOrDefault(line.ItemId) - GameState.BagCount(line.ItemId);
        if (elsewhere > 0) parts.Add(L($"{elsewhere:N0} more in your saddlebag or with retainers don't count: only bait in your bags can be cast."));
        return "\n" + string.Join("\n", parts);
    }

    /// <summary>Bait lines list the fish they are cast for (books and tomes list their users too, but they're Learn lines).</summary>
    private static bool IsBait(PlanLine line) => line.Supply != Supply.Learn && line.NeededFor.Count > 0;

    /// <summary>"Goosefish", "Goosefish and 2 more".</summary>
    private static string FishList(IReadOnlyList<uint> fish, GameCatalog catalog)
        => fish.Count switch
        {
            0 => "fish", // never shown: bait lines always name a fish
            1 => catalog.ItemName(fish[0]),
            _ => L($"{catalog.ItemName(fish[0])} and {fish.Count - 1} more"),
        };

    /// <summary>"Mistbeard Cove, Western La Noscea" (the zone alone when the spot has no name of its own).</summary>
    private static string SpotName(Core.Logic.Fishing.FishingSpotInfo spot)
    {
        var zone = FishAccess.Zone(spot.TerritoryId);
        if (spot.Name.Length == 0 || spot.Name == zone) return zone.Length > 0 ? zone : L("an unnamed spot");
        return zone.Length > 0 ? $"{spot.Name}, {zone}" : spot.Name;
    }

    /// <summary>
    /// When a fish bites, in words, with the hours or weather of the links of its mooch chain it has none of its own
    /// (<see cref="PlanService.Rule"/>); worked out once per fish (weather names come from the game data).
    /// </summary>
    private BiteRuleText Rule(Core.Logic.Fishing.FishInfo fish, IReadOnlyList<Core.Logic.Fishing.FishInfo> links)
    {
        if (biteRules.TryGetValue(fish.ItemId, out var rule)) return rule;
        rule = PlanService.Rule(fish, links);
        biteRules[fish.ItemId] = rule;
        return rule;
    }

    private readonly Dictionary<uint, BiteRuleText> biteRules = new();

    /// <summary>"next in 12 min", "biting now", "biting now, for 9 min", or not in the forecast: when windows (null: any time) are open.</summary>
    private static string When(IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End)>? windows, DateTimeOffset now)
    {
        if (FishSchedule.OpensIn(windows, now) is not { } wait) return L($"not in the next {PlanService.FishHorizon.TotalDays:0} days of the weather forecast");
        if (wait > TimeSpan.Zero) return L($"next in {Short(wait)}");
        var left = FishSchedule.OpenFor(windows, now);
        return left >= TimeSpan.FromHours(2) ? L("biting now") : L($"biting now, for {Short(left)}");
    }

    /// <summary>" Mooched from Fullmoon Sardine, which only bites then." when a rule's hours or weather are a mooch link's; "" otherwise.</summary>
    private static string MoochedFrom(BiteRuleText rule, GameCatalog catalog)
    {
        if (rule.From.Count == 0) return "";
        var from = string.Join(L(" and "), rule.From.Select(l => catalog.ItemName(l.ItemId)));
        return " " + (rule.From.Count == 1 ? L($"Mooched from {from}, which only bites then.") : L($"Mooched from {from}, which only bite then."));
    }

    /// <summary>" Or let the run cast Versatile Lure instead (Settings)." while that stand-in is off and could be bought.</summary>
    private string StandInHint(GameCatalog catalog)
    {
        if (Config.Fishing.VersatileLureFallback || !Config.Fishing.BuyBait) return "";
        var src = catalog.Sources(FishAccess.VersatileLure);
        var cap = Config.Buying.VendorMaxPrice;
        if (!src.Has(Obtain.Vendor) || (cap != 0 && src.VendorPrice > cap)) return "";
        return " " + L("Or let the run cast Versatile Lure instead (turn it on under Fishing in Settings).");
    }

    /// <summary>" at Material Supplier, Limsa Lominsa Lower Decks" for the cheapest reachable vendor.</summary>
    private static string VendorPlace(uint itemId, GameCatalog catalog)
    {
        var offer = catalog.Vendors.For(itemId).OrderBy(o => o.Price).FirstOrDefault();
        return offer == null ? "" : " " + L($"at {offer.NpcName}, {offer.PlaceName}");
    }

    /// <summary>"timed node, up for 12 min" / "timed node, opens in 12 min" (and the same without "timed node"), from the node's Eorzea hours.</summary>
    private static string[] TimedChip(uint mask)
    {
        var now = GameState.ScheduleNow;
        if (mask == 0) return new[] { L("timed node") };
        if (Core.Logic.Timing.Eorzea.IsUp(mask, now))
        {
            var up = L($"up for {Short(Core.Logic.Timing.Eorzea.UpFor(mask, now))}");
            return new[] { L($"timed node, {up}"), up };
        }
        if (Core.Logic.Timing.Eorzea.UntilOpen(mask, now) is not { } wait) return new[] { L("timed node") };
        var opens = L($"opens in {Short(wait)}");
        return new[] { L($"timed node, {opens}"), opens };
    }

    private static void DrawCrystals(Plan plan, GameCatalog catalog)
    {
        var crystals = plan.Lines.Where(l => Items.IsCrystal(l.ItemId) && l.Needed > 0).OrderBy(l => l.ItemId).ToList();
        if (crystals.Count == 0) return;
        var s = Ui.S;
        Ui.BeginCard();
        var left = crystals.Sum(c => c.Remaining);
        SectionHeader(L("Crystals"), FontAwesomeIcon.Gem, Palette.SupplyColor(Supply.Gather), left == 0 ? L("all in your bags") : L($"{left:N0} still to get"));
        var first = true;
        foreach (var c in crystals)
        {
            if (!first) ImGui.SameLine(0, 18 * s);
            first = false;
            Ui.ItemIcon(catalog.ItemIcon(c.ItemId), 24);
            Ui.Tooltip(L($"{catalog.ItemName(c.ItemId)}: need {c.Needed}, have {c.FromStock}"));
            ImGui.SameLine(0, 6 * s);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 3 * s);
            Ui.Text($"{c.FromStock}/{c.Needed}", c.Remaining == 0 ? Palette.Accent : Palette.TextMuted);
        }
        Ui.EndCard();
    }
}
