using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.SavedPlaces;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using Provenance.Modules.Orders.Logic;
using Provenance.Modules.Orders.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.UI;

/// <summary>
/// The run: what it is doing now, how far along it is, and what happened so far. While another module's activity is
/// under way (an expedition, a delivery round) the page shows that one instead, from its compact view
/// (<see cref="RunFocus.Pick"/>), with its buttons in the action bar.
/// </summary>
internal sealed class RunPage : Page, IFrameObserver
{
    private readonly OrdersModule module;
    private readonly RunActivity activity = new();
    private int focusFrame = -1;
    private (RunFocus Focus, ICompactView? View) focusSeen;
    private bool observeFailed;
    private (OrderCheckpoint Saved, OrderReplacement Current, DateTime Until)? replace;
    private DateTime forgetUntil;

    public RunPage(CoreContext core, OrdersModule module) : base(core) => this.module = module;

    public override string Title => L("Run");
    public override FontAwesomeIcon Icon => FontAwesomeIcon.Running;

    /// <summary>No settings here: the search finds the page by its title only.</summary>
    public override bool InSearch => false;

    // An activity's dot pulses while it works; its warning colour (paused, a problem) stays still, as the order run's does.
    public override (Vector4 Color, bool Pulse)? Live => Activity() is { } other ? (other.State.Dot, other.State.Dot != Palette.Warn) : Runs.Phase switch
    {
        RunPhase.Running => (Palette.Accent, true),
        RunPhase.Pausing or RunPhase.Paused or RunPhase.Stopping => (Palette.Warn, false),
        _ => null,
    };

    private RunEngine Runs => module.Runs;

    private bool OrderBusy => Runs.Phase is RunPhase.Running or RunPhase.Pausing or RunPhase.Paused or RunPhase.Stopping;

    /// <summary>An interrupted order run to review: only while nothing else runs.</summary>
    private bool Review => !Context.Activities.AnyActive && (Context.Recovery.Pending != null || Runs.Checkpoint != null);

    /// <summary>What the page shows, and the other module's view when that is an activity under way. Worked out once a drawn frame.</summary>
    private (RunFocus Focus, ICompactView? View) Focus()
    {
        var frame = ImGui.GetFrameCount();
        if (frame != focusFrame)
        {
            focusSeen = PickFocus();
            focusFrame = frame;
        }
        return focusSeen;
    }

    private (RunFocus Focus, ICompactView? View) PickFocus()
    {
        var views = Context.CompactViews;
        var claims = new CompactClaim[views.Count];
        var order = -1;
        for (var i = 0; i < views.Count; i++)
        {
            claims[i] = views[i].Claim;
            if (ReferenceEquals(views[i], module.CompactView)) order = i;
        }
        var focus = RunFocus.Pick(claims, order, OrderBusy, Runs.Phase != RunPhase.Idle || Review);
        return (focus, focus.Shows == RunShows.Activity ? views[focus.View] : null);
    }

    private ICompactView? Activity() => Focus().View;

    /// <summary>Follows the activity under way every frame, so its end can still be shown when the page opens later.</summary>
    public void Observe()
    {
        // A module's view that throws here must not end the tick for the observers after this one.
        try
        {
            if (OrderBusy) activity.Forget();
            activity.Track(PickFocus().View);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (observeFailed) return;
            observeFailed = true;
            DebugLog.Write("run page", $"Following the activity stopped: {error.GetType().Name}: {error.Message}");
        }
    }

    public override (int Count, Vector4 Color)? Badge => Review ? (1, Palette.Warn) : null;

    public override (string Text, Vector4 Color)? Status => Activity() is { } other
        ? (other.State.Detail.Length > 0 ? other.State.Detail : other.State.Headline, other.State.Dot)
        : OrderStatus;

    private (string Text, Vector4 Color) OrderStatus => Runs.Phase switch
    {
        RunPhase.Running => (Runs.Headline, Palette.Accent),
        RunPhase.Pausing => (Runs.Headline, Palette.Warn),
        RunPhase.Stopping => (L("Stopping after this craft"), Palette.Warn),
        RunPhase.Paused => (L("Paused"), Palette.Warn),
        RunPhase.Finished => (L($"Finished {Ago(Runs.EndedAt)}"), Palette.Accent),
        RunPhase.Stopped => (L($"Stopped {Ago(Runs.EndedAt)}"), Palette.Danger),
        _ => (L("Not running"), Palette.TextFaint),
    };

    public override IEnumerable<FooterAction> Actions
    {
        get
        {
            if (Activity() is { } other)
            {
                foreach (var action in other.Actions) yield return action;
                yield break;
            }
            switch (Runs.Phase)
            {
                case RunPhase.Running:
                    yield return new FooterAction(L("Stop"), Ui.Kind.Danger, FontAwesomeIcon.Stop, () => Runs.Stop(),
                        Tooltip: Runs.Crafting ? L("Stops once the item being crafted is finished, so no materials are lost.")
                            : Runs.FishingNow && Runs.Fish.View is not { Spear: true } ? L("Reels in and stops.") : null);
                    yield return new FooterAction(L("Pause"), Ui.Kind.Secondary, FontAwesomeIcon.Pause, Runs.Pause, Tooltip: PauseTooltip());
                    break;
                case RunPhase.Stopping:
                    yield return new FooterAction(L("Stop now"), Ui.Kind.Danger, FontAwesomeIcon.Stop, () => Runs.Stop(now: true),
                        Tooltip: L("Stops immediately. If a synthesis is under way you can quit it yourself, which loses its materials."));
                    break;
                case RunPhase.Pausing:
                    yield return new FooterAction(L("Stop"), Ui.Kind.Danger, FontAwesomeIcon.Stop, () => Runs.Stop());
                    yield return new FooterAction(L("Keep going"), Ui.Kind.Secondary, FontAwesomeIcon.Play, Runs.Resume);
                    break;
                case RunPhase.Paused:
                    yield return new FooterAction(L("Stop"), Ui.Kind.Danger, FontAwesomeIcon.Stop, () => Runs.Stop());
                    yield return new FooterAction(L("Resume"), Ui.Kind.Primary, FontAwesomeIcon.Play, Runs.Resume);
                    break;
                default:
                    var why = Runs.StartBlocker();
                    yield return new FooterAction(L("Start"), Ui.Kind.Primary, FontAwesomeIcon.Play, Runs.Start, Enabled: why == null, Tooltip: why);
                    break;
            }
        }
    }

    /// <summary>What a pause waits for, in the words of the step under way.</summary>
    private string PauseTooltip() => Runs.Crafting ? L("Finishes the item being crafted, then pauses.")
        : Runs.FishingNow ? Runs.Fish.View is { Spear: true } ? L("Finishes this spearfishing node, then pauses.") : L("Finishes the catch under way and reels in, then pauses.")
        : Runs.Stage switch
        {
            RunStage.Vendors => L("Finishes buying from this vendor, then pauses."),
            RunStage.Retainers => L("Finishes with this retainer, then pauses."),
            RunStage.Hunt => L("Finishes this fight, then pauses."),
            _ => L("Finishes the node being gathered, then pauses."),
        };

    public override void Draw()
    {
        if (Activity() is { } other)
        {
            activity.Draw(Context, other, 0);
            return;
        }
        var review = Review;
        if (!review || replace?.Until <= DateTime.UtcNow) replace = null;
        if (!OrderBusy && Runs.Phase != RunPhase.Idle) activity.DrawLast(Context, 0);
        if (Runs.Phase != RunPhase.Idle) DrawRun(review);
        else if (review) DrawRecovery();
        else DrawPreview();
    }

    private void DrawRecovery()
    {
        Ui.Heading(L("Interrupted run"), L("Check the current counts before continuing. Nothing starts on its own."));
        var width = MathF.Min(Ui.RemainingWidth(), 760 * Ui.S);
        if (Context.Recovery.Pending is { } pending)
        {
            Ui.BeginCard(Palette.WithAlpha(Palette.Warn, 0.07f), width: width);
            Ui.Icon(FontAwesomeIcon.ExclamationTriangle, Palette.Warn, small: true);
            ImGui.SameLine(0, 8 * Ui.S);
            using (Ui.F.Strong.Push()) Ui.Text(pending.Kind switch
            {
                ActionKind.Purchase => L("Unconfirmed purchase"),
                ActionKind.Exchange => L("Unconfirmed exchange"),
                ActionKind.Appraisal => L("Unconfirmed collectable hand-in"),
                ActionKind.Company => L("Unconfirmed Grand Company hand-in"),
                _ => L("Unconfirmed custom delivery"),
            });
            if (Context.Recovery.Evidence is { } evidence && ReferenceEquals(evidence.Action, pending))
                DrawAction(evidence);
            else Ui.Wrapped(L("Wait for your character and bags to load."), Palette.TextMuted);
            Ui.EndCard();
        }
        if (Runs.Checkpoint is not { } saved) return;
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(Ui.Fit(saved.Original.Name, Ui.CardInnerWidth * 0.55f));
        ImGui.SameLine(0, 10 * Ui.S);
        Ui.Muted(L($"started {saved.StartedUtc.ToLocalTime():g} as {JobNames.Of(saved.Job)}"));
        if (!saved.Matches(Plans.Order))
            DrawLoadOrder(saved);
        else if (!Config.Recovery.Enabled)
            Ui.Wrapped(L("Turn on Keep progress for review in Security to resume this order."), Palette.Warn);
        else if (Runs.Review is not { } review || !ReferenceEquals(saved, review.Saved))
            Ui.Wrapped(L("Waiting for your bags. If you used the saddlebag, open it once to refresh its contents."), Palette.TextMuted);
        else
        {
            if (review.Job != saved.Job)
                Ui.Wrapped(L($"You are now on {JobNames.Of(review.Job)}."), Palette.Warn);
            ImGui.Dummy(new Vector2(0, 2 * Ui.S));
            foreach (var item in review.Items)
            {
                var name = Plans.Catalog?.ItemName(item.Item) ?? L($"item {item.Item}");
                var held = item.High > 0 ? L($"{item.Held:N0} held, {item.High:N0} of them HQ") : L($"{item.Held:N0} held");
                var gained = item.HighGain > 0 ? L($"{item.Gain:N0} gained, {item.HighGain:N0} of them HQ") : L($"{item.Gain:N0} gained");
                Ui.ListRow(RowLead.Item(Plans.Catalog?.ItemIcon(item.Item) ?? 0), $"{item.Requested:N0} × {name}", $"{held} · {gained}",
                    item.MixedQuality ? new RowChip(L("HQ and normal"), Palette.Warn) : null,
                    item.Gain > 0 ? L($"+{item.Gain:N0}") : null, Palette.Good);
            }
            ImGui.Dummy(new Vector2(0, 4 * Ui.S));
            if (!review.Settings.StockInventory)
                Ui.Wrapped(L("Turn on Inventory and crystals in General before resuming."), Palette.Warn);
            else if (!review.TimedVerified)
                Ui.Wrapped(L("Timed gathering progress no longer matches this order. Check your items before starting a new order."), Palette.Warn);
            else if (review.Items.Any(i => i.MixedQuality))
                Ui.Wrapped(L("The same item has both HQ and ordinary lines. Check each amount before starting a new order."), Palette.Warn);
            else if (!review.CanResume)
                Ui.Wrapped(L("Some gains are outside the stock you count. Move them to your bags or check your settings in General."), Palette.Warn);
            if (review.Settings.CountFinishedItems) Ui.Wrapped(L("Your settings count finished items you already had."), Palette.Warn);
            using (Ui.F.Small.Push())
                Ui.Wrapped(L("Gains include any stock added since the start. Resuming checks the plan again with your current settings and leaves the queue untouched."), Palette.TextMuted);
            ImGui.Dummy(new Vector2(0, 2 * Ui.S));
            Ui.Icon(FontAwesomeIcon.Coins, Palette.Warn, small: true);
            ImGui.SameLine(0, 8 * Ui.S);
            Ui.Wrapped(review.Budget > 0
                ? L($"Approval starts a fresh vendor limit of {review.Budget:N0} gil, in addition to earlier purchases.")
                : L("Approval allows new vendor purchases without a gil limit."), Palette.Warn);
            ImGui.Dummy(new Vector2(0, 4 * Ui.S));
            var blocked = Context.Recovery.Pending != null ? L("Check the unconfirmed action above first.") : null;
            if (Ui.Button(L("Approve and resume"), Ui.Kind.Primary, FontAwesomeIcon.Play, enabled: review.CanResume && Context.Recovery.Pending == null,
                    tooltip: blocked))
                Services.Framework.RunOnFrameworkThread(() => Runs.Recover(review));
            ImGui.SameLine(0, 10 * Ui.S);
        }
        var forgetArmed = forgetUntil > DateTime.UtcNow;
        if (Ui.Button(forgetArmed ? L("Click again to forget") : L("Forget saved progress"), forgetArmed ? Ui.Kind.Danger : Ui.Kind.Ghost,
                FontAwesomeIcon.Trash, id: "##forgetSaved", tooltip: L("Delete the saved progress. Nothing in the game changes.")))
        {
            if (!forgetArmed) forgetUntil = DateTime.UtcNow.AddSeconds(3);
            else
            {
                forgetUntil = default;
                Services.Framework.RunOnFrameworkThread(() => Runs.Forget(saved));
            }
        }
        Ui.EndCard();
    }

    private void DrawLoadOrder(OrderCheckpoint saved)
    {
        if (saved.MadeAgain(Plans.Order))
        {
            Ui.Wrapped(L("You chose Make again for an item this run had finished. Take that back to finish the run first, or forget the saved progress and start the order as it is now."), Palette.TextMuted);
            if (Ui.Button(L("Take back Make again"), Ui.Kind.Secondary, FontAwesomeIcon.Undo, id: "##takeBackMakeAgain"))
                Services.Framework.RunOnFrameworkThread(() => Runs.TakeBackMakeAgain(saved));
            return;
        }
        if (!saved.CanLoadOrder)
        {
            Ui.Wrapped(L("The order on Plan has changed. Only the original order with its timed gathering progress can resume."), Palette.Warn);
            return;
        }
        var current = Plans.Order;
        var armed = replace is { } ask && ReferenceEquals(saved, ask.Saved) && ask.Current.Matches(current);
        if (!current.IsEmpty)
            Ui.Wrapped(L($"Loading this order replaces \"{current.Name}\" on Plan, including any timed gathering progress."), Palette.Warn);
        if (!Ui.Button(armed ? L("Replace the order?") : L("Load the saved order"),
                armed ? Ui.Kind.Danger : Ui.Kind.Secondary, FontAwesomeIcon.FolderOpen, id: "##loadSavedOrder")) return;
        var replacing = new OrderReplacement(current);
        if (!current.IsEmpty && !armed)
        {
            replace = (saved, replacing, DateTime.UtcNow.AddSeconds(3));
            return;
        }
        replace = null;
        Services.Framework.RunOnFrameworkThread(() =>
        {
            try { Runs.LoadOrder(saved, replacing); }
            catch (Exception e) { Services.Log.Error(e, "Could not load the saved order"); }
        });
    }

    private void DrawAction(ActionEvidence evidence)
    {
        var action = evidence.Action;
        var item = Plans.Catalog?.ItemName(action.Item) ?? L($"item {action.Item}");
        var check = evidence.Request switch
        {
            RequestEvidence.Open => L("The request is still on the list."),
            RequestEvidence.Changed => L("The request changed or is no longer listed."),
            RequestEvidence.Counted => L("The client has counted another delivery."),
            RequestEvidence.Reset => L("The allowance has reset since this hand-in."),
            _ when action.Kind == ActionKind.Purchase => L($"Check whether you paid {action.Gil:N0} gil."),
            _ when action.Kind == ActionKind.Exchange => L("Check the purchase and your currency balance."),
            _ when action.Kind == ActionKind.Appraisal => L("Check the collectable and your scrip balance."),
            _ when action.Kind == ActionKind.Company => L("Open the officer's list to check the request."),
            _ => L("Open Custom Deliveries in Timers to check the request."),
        };
        ImGui.Dummy(new Vector2(0, 2 * Ui.S));
        Ui.ListRow(RowLead.Item(Plans.Catalog?.ItemIcon(action.Item) ?? 0, action.HighQuality), $"{action.Quantity} × {item}", check,
            action.HighQuality ? new RowChip(L("HQ"), Palette.Gold) : null,
            L($"{action.Before} before, {evidence.Held} now"), action.MatchesCount(evidence.Held) ? Palette.Text : Palette.Warn);
        if (action.Job != evidence.Job)
            Ui.Wrapped(L($"You were on {JobNames.Of(action.Job)} then and are on {JobNames.Of(evidence.Job)} now."), Palette.Warn);
        using (Ui.F.Small.Push())
            Ui.Wrapped(L("Check the result in game. Clearing this notice does not repeat the action."), Palette.TextMuted);
        ImGui.Dummy(new Vector2(0, 2 * Ui.S));
        if (Ui.Button(L("I checked the result"), Ui.Kind.Secondary, FontAwesomeIcon.Check))
            Services.Framework.RunOnFrameworkThread(() => Context.Recovery.Acknowledge(evidence));
    }

    // ------------------------------------------------------------------ live run

    private void DrawRun(bool review)
    {
        var s = Ui.S;
        var crafting = Runs.Crafting;
        var (color, icon) = Runs.Phase switch
        {
            RunPhase.Running => (Palette.Accent, crafting ? FontAwesomeIcon.Hammer : Runs.FishingNow ? FontAwesomeIcon.Fish : FontAwesomeIcon.Leaf),
            RunPhase.Pausing or RunPhase.Paused or RunPhase.Stopping => (Palette.Warn, FontAwesomeIcon.Pause),
            RunPhase.Finished => (Palette.Accent, FontAwesomeIcon.CheckCircle),
            _ => (Palette.Danger, FontAwesomeIcon.StopCircle),
        };

        // Now: what the run is doing
        Ui.BeginCard(Palette.WithAlpha(color, 0.07f));
        Ui.Icon(icon, color);
        ImGui.SameLine(0, 10 * s);
        using (Ui.F.Title.Push()) Ui.Text(Runs.Headline);
        if (Runs.Detail.Length > 0) Ui.Wrapped(Runs.Detail, Palette.TextMuted);
        ImGui.Dummy(new Vector2(0, 2 * s));
        var barW = MathF.Min(Ui.CardInnerWidth, 420 * s);
        var targets = Runs.Targets;
        if (Runs.ScripRoundProgress() is { } scrips)
        {
            // A scrip round ends when the bags pay what was short, whichever kinds it took: counted in scrips.
            Ui.Bar("##scripprogress", scrips.Fraction, Palette.SupplyColor(Supply.Gather), barW, 8);
            Ui.Wrapped(scrips.Main, Palette.TextMuted);
            if (scrips.Detail.Length > 0) using (Ui.F.Small.Push()) Ui.Wrapped(scrips.Detail, Palette.TextMuted);
        }
        else if (targets.Count > 0)
        {
            // Counted in items, not kinds: "6 of 10 gathered" (or caught), plus how many kinds are complete when there are several.
            var p = GatherTargets.Progress(targets, Runs.Left);
            var onlyFish = targets.All(t => t.Supply == Supply.Fish);
            Ui.Bar("##gatherprogress", p.Fraction, Palette.SupplyColor(onlyFish ? Supply.Fish : Supply.Gather), barW, 8);
            var gotWord = RunEngine.GotWord(targets);
            Ui.Muted(targets.Count > 1 ? L($"{p.Got:N0} of {p.Total:N0} {gotWord}, {p.KindsDone} of {p.Kinds} materials complete") : L($"{p.Got:N0} of {p.Total:N0} {gotWord}"));
        }
        var c = Runs.Crafter;
        if (Runs.Stage != RunStage.Learn && c.CraftsTotal > 0)
        {
            Ui.Bar("##craftprogress", c.CraftsDone / (float)c.CraftsTotal, Palette.Accent, barW, 8);
            Ui.Muted(L($"{c.CraftsDone} of {c.CraftsTotal} crafts done"));
        }
        var left = Runs.TimeLeft();
        Ui.Muted(Elapsed() + (left is { } l && l > TimeSpan.Zero ? ", " + L($"{Core.Logic.Estimating.Estimator.Describe(l)} left") : ""));
        Ui.EndCard();
        if (review) DrawRecovery();
        OtherPluginsNotice.Draw(Context);

        if (Runs.Stage == RunStage.Gather)
        {
            if (Runs.FishingNow) DrawFishing();
            DrawGathering();
            if (c.Current != null || c.Upcoming.Count > 0 || c.History.Count > 0) DrawCrafting();
        }
        else if (Runs.Stage == RunStage.Craft) DrawCrafting();
        DrawLog();
    }

    private const int LowBait = 10;

    /// <summary>
    /// The fishing under way: the fish, its fishing hole, how many came in and how many casts (or
    /// spearfishing nodes) it took; when it bites and Fisher's Intuition; the bait and how much is left.
    /// </summary>
    private void DrawFishing()
    {
        var catalog = Plans.Catalog;
        if (catalog == null || Runs.Fish.View is not { } v) return;
        var s = Ui.S;
        var water = Palette.SupplyColor(Supply.Fish);
        Ui.BeginCard();
        Ui.Icon(FontAwesomeIcon.Fish, water);
        ImGui.SameLine(0, 10 * s);
        using (Ui.F.Strong.Push()) Ui.Text(v.Spear ? L("Spearfishing") : L("Fishing"));
        if (Runs.Fish.Status.Length > 0)
        {
            ImGui.SameLine(0, 10 * s);
            Ui.Muted(Runs.Fish.Status);
        }
        ImGui.Dummy(new Vector2(0, 2 * s));

        var dl = ImGui.GetWindowDrawList();
        var width = Ui.CardInnerWidth;
        var origin = ImGui.GetCursorScreenPos();
        var right = origin.X + width;
        var icon = 40 * s;
        var gap = 8 * s;
        // The fish's icon on the left; everything about it in one column beside it.
        var col = v.Fish != 0 ? origin.X + icon + 14 * s : origin.X;
        var y = origin.Y;
        var above = false;
        if (v.Fish != 0)
        {
            Ui.DrawItemIcon(dl, catalog.ItemIcon(v.Fish), origin, icon);
            float nameH, spotH;
            using (Ui.F.Strong.Push()) nameH = ImGui.GetTextLineHeight();
            using (Ui.F.Small.Push()) spotH = ImGui.GetTextLineHeight();
            // Name over spot, the pair centred on the icon; catches and casts mirror them on the right.
            y = origin.Y + MathF.Max(0, (icon - nameH - 2 * s - spotH) / 2);
            using (Ui.F.Strong.Push())
            {
                dl.AddText(new Vector2(col, y), Palette.U32(Palette.Text), catalog.ItemName(v.Fish));
                var caught = L($"{v.Caught:N0} caught");
                dl.AddText(new Vector2(right - ImGui.CalcTextSize(caught).X, y), Palette.U32(v.Caught > 0 ? Palette.Accent : Palette.TextMuted), caught);
            }
            y += nameH + 2 * s;
            using (Ui.F.Small.Push())
            {
                if (v.Spot.Length > 0) dl.AddText(new Vector2(col, y), Palette.U32(Palette.TextMuted), v.Spot);
                var tries = v.Spear
                    ? (v.Casts == 1 ? L($"{v.Casts:N0} node") : L($"{v.Casts:N0} nodes"))
                    : (v.Casts == 1 ? L($"{v.Casts:N0} cast") : L($"{v.Casts:N0} casts"));
                dl.AddText(new Vector2(right - ImGui.CalcTextSize(tries).X, y), Palette.U32(Palette.TextMuted), tries);
            }
            y = MathF.Max(y + spotH, origin.Y + icon);
            above = true;
        }

        // When it bites, and Fisher's Intuition while it's up.
        var intuition = v.IntuitionLeft is { } up && up > TimeSpan.Zero ? up : (TimeSpan?)null;
        if (v.Window.Length > 0 || intuition != null)
        {
            if (above) y += gap;
            ImGui.SetCursorScreenPos(new Vector2(col, y));
            if (v.Window.Length > 0)
                Ui.Chip(v.Window, Runs.FishWait(v.Fish) == TimeSpan.Zero ? Palette.Accent : water, FontAwesomeIcon.Clock);
            if (intuition is { } left)
            {
                if (v.Window.Length > 0) ImGui.SameLine(0, 6 * s);
                Ui.Chip(L($"Fisher's Intuition, {Clock(left)} left"), Palette.SupplyColor(Supply.GatherTimed), FontAwesomeIcon.Eye);
            }
            y += 20 * s;
            above = true;
        }

        // The bait cast with, and how much of it is left in the bags.
        if (!v.Spear && v.Bait != 0)
        {
            if (above) y += gap;
            var h = 24 * s;
            float labelW;
            var baitLabel = L("Bait");
            using (Ui.F.Small.Push())
            {
                labelW = ImGui.CalcTextSize(baitLabel).X;
                dl.AddText(new Vector2(col, y + (h - ImGui.GetTextLineHeight()) / 2), Palette.U32(Palette.TextMuted), baitLabel);
            }
            var bx = col + labelW + 10 * s;
            var bi = 20 * s;
            Ui.DrawItemIcon(dl, catalog.ItemIcon(v.Bait), new Vector2(bx, y + (h - bi) / 2), bi);
            var ty = y + (h - ImGui.GetTextLineHeight()) / 2;
            dl.AddText(new Vector2(bx + bi + 8 * s, ty), Palette.U32(Palette.Text), catalog.ItemName(v.Bait));
            var left = v.BaitInBags <= 0 ? L("none left") : L($"{v.BaitInBags:N0} left");
            var color = v.BaitInBags <= 0 ? Palette.Danger : v.BaitInBags < LowBait ? Palette.Warn : Palette.TextMuted;
            using (Ui.F.Strong.Push()) dl.AddText(new Vector2(right - ImGui.CalcTextSize(left).X, ty), Palette.U32(color), left);
            if (ImGui.IsMouseHoveringRect(new Vector2(col, y), new Vector2(right, y + h)) && ImGui.IsWindowHovered())
                Ui.ShowTooltip(Config.Fishing.BuyBait
                    ? L("The bait the run casts with, counted in your main bags. More is bought from a gil vendor when it runs out.")
                    : L("The bait the run casts with, counted in your main bags. Buying bait is off in Settings."));
            y += h;
        }

        ImGui.SetCursorScreenPos(new Vector2(origin.X, y));
        ImGui.Dummy(new Vector2(width, 0));
        Ui.EndCard();
    }

    /// <summary>"1:23", or "1:02:03" past an hour.</summary>
    private static string Clock(TimeSpan t)
        => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    /// <summary>
    /// "fish", "fish, bites in 12 min", "spearfish, biting now", "fish, can't be caught now": what the run knows
    /// about when a fish target bites, or that the fisher gave it up (the run log says why).
    /// </summary>
    private string FishChip(uint itemId, int remaining)
    {
        var fish = Plans.Catalog?.Gather.Fish(itemId);
        var label = fish?.Spear == true ? L("spearfish") : L("fish");
        if (remaining == 0) return label;
        if (Runs.Fish.Unreachable.Contains(itemId)) return L($"{label}, can't be caught now");
        return Runs.FishWait(itemId) switch
        {
            null => label,
            { } w when w == TimeSpan.Zero => L($"{label}, biting now"),
            // No window to count down to yet (its spot is resting, say): weather only when the fish has a weather rule.
            { } w when w == TimeSpan.MaxValue => fish is { } f && (f.Weather.Count > 0 || f.PreviousWeather.Count > 0)
                ? L($"{label}, waiting for its weather") : L($"{label}, waiting for its window"),
            { } w => L($"{label}, bites in {Core.Logic.Estimating.Estimator.Describe(w).Replace("about ", "")}"),
        };
    }

    private void DrawGathering()
    {
        var s = Ui.S;
        var catalog = Plans.Catalog;
        var targets = Runs.Targets;
        if (targets.Count == 0 || catalog == null) return;
        var fish = targets.Count(t => t.Supply == Supply.Fish);
        var onlyFish = fish == targets.Count;
        Ui.BeginCard();
        Ui.Icon(onlyFish ? FontAwesomeIcon.Fish : FontAwesomeIcon.Leaf, Palette.SupplyColor(onlyFish ? Supply.Fish : Supply.Gather));
        ImGui.SameLine(0, 10 * s);
        using (Ui.F.Strong.Push()) Ui.Text(onlyFish ? L("Fish to catch") : fish > 0 ? L("Gathering and fishing") : L("Gathering"));
        // The fisher's own status is on the Fishing card.
        if (!onlyFish && !Runs.FishingNow)
        {
            ImGui.SameLine(0, 10 * s);
            Ui.Muted(Runs.Gather.Status);
        }
        ImGui.Dummy(new Vector2(0, 2 * s));
        foreach (var t in targets.OrderBy(t => Runs.Left(t) == 0))
        {
            var remaining = Runs.Left(t);
            var start = ImGui.GetCursorScreenPos();
            var width = Ui.CardInnerWidth;
            var h = 34 * s;
            var dl = ImGui.GetWindowDrawList();
            Ui.DrawItemIcon(dl, catalog.ItemIcon(t.ItemId), start + new Vector2(0, (h - 24 * s) / 2), 24 * s);
            var name = catalog.ItemName(t.ItemId);
            var ty = start.Y + (h - ImGui.GetTextLineHeight()) / 2;
            dl.AddText(new Vector2(start.X + 34 * s, ty), Palette.U32(remaining == 0 ? Palette.TextMuted : Palette.Text), name);
            if (t.Supply != Supply.Gather)
            {
                ImGui.SetCursorScreenPos(new Vector2(start.X + 44 * s + ImGui.CalcTextSize(name).X, start.Y + (h - 20 * s) / 2));
                // A fish the fisher gave up on reads as a problem, like its line in the log.
                var givenUp = t.Supply == Supply.Fish && remaining > 0 && Runs.Fish.Unreachable.Contains(t.ItemId);
                Ui.Chip(t.Supply == Supply.Fish ? FishChip(t.ItemId, remaining) : Palette.SupplyLabel(t.Supply), givenUp ? Palette.Warn : Palette.SupplyColor(t.Supply));
            }
            var label = remaining == 0 ? L("done") : L($"{remaining:N0} left");
            using (Ui.F.Strong.Push())
            {
                var lw = ImGui.CalcTextSize(label).X;
                dl.AddText(new Vector2(start.X + width - lw, ty), Palette.U32(remaining == 0 ? Palette.Accent : Palette.Text), label);
            }
            var got = Math.Max(0, t.Remaining - remaining);
            ImGui.SetCursorScreenPos(new Vector2(start.X + width - 110 * s - 80 * s, start.Y + (h - 6 * s) / 2));
            Ui.Bar("##rb" + t.ItemId, t.Remaining == 0 ? 1 : got / (float)t.Remaining, remaining == 0 ? Palette.Accent : Palette.SupplyColor(t.Supply), 110 * s);
            ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + h));
            ImGui.Dummy(new Vector2(width, 0));
            if (t.Supply == Supply.Reduce && remaining > 0) DrawSources(t, width);
        }
        Ui.EndCard();
    }

    /// <summary>
    /// Under an item from aetherial reduction: each collectable it comes from, the job and zone, what's going on with
    /// it now (node up, opens in, bites, or why it can't be had), and how many wait in the bags to be reduced.
    /// </summary>
    private void DrawSources(Core.Logic.Run.GatherTarget t, float width)
    {
        var s = Ui.S;
        var catalog = Plans.Catalog!;
        var dl = ImGui.GetWindowDrawList();
        using var small = Ui.F.Small.Push();
        foreach (var src in Runs.SourcesOf(t))
        {
            var start = ImGui.GetCursorScreenPos();
            var h = 24 * s;
            var x = start.X + 34 * s;
            var ty = start.Y + (h - ImGui.GetTextLineHeight()) / 2;
            // A thin guide from the item down to its collectables.
            dl.AddLine(new Vector2(start.X + 12 * s, start.Y - 2 * s), new Vector2(start.X + 12 * s, start.Y + h / 2), Palette.U32(Palette.Line), 1 * s);
            dl.AddLine(new Vector2(start.X + 12 * s, start.Y + h / 2), new Vector2(x - 6 * s, start.Y + h / 2), Palette.U32(Palette.Line), 1 * s);
            Ui.DrawItemIcon(dl, catalog.ItemIcon(src.ItemId), new Vector2(x, start.Y + (h - 18 * s) / 2), 18 * s);
            x += 24 * s;
            var name = catalog.ItemName(src.ItemId);
            dl.AddText(new Vector2(x, ty), Palette.U32(Palette.Text), name);
            x += ImGui.CalcTextSize(name).X + 10 * s;
            var job = Core.Logic.Character.ClassJobs.Abbreviation(src.ClassJobId);
            dl.AddText(new Vector2(x, ty), Palette.U32(Palette.ClassJobColor(src.ClassJobId)), job);
            x += ImGui.CalcTextSize(job).X + 8 * s;
            var right = start.X + width;
            if (src.Waiting > 0)
            {
                var wait = L($"{src.Waiting} to reduce");
                var ww = ImGui.CalcTextSize(wait).X;
                dl.AddText(new Vector2(right - ww, ty), Palette.U32(Palette.SupplyColor(Supply.Reduce)), wait);
                right -= ww + 14 * s;
            }
            var state = (src.Zone.Length > 0 ? src.Zone + ", " : "") + src.State;
            while (state.Length > 4 && x + ImGui.CalcTextSize(state).X > right) state = state[..^2].TrimEnd() + "…";
            var live = src.State.StartsWith(L("node up now")) || src.State.StartsWith(L("bites now"));
            dl.AddText(new Vector2(x, ty), Palette.U32(src.Problem ? Palette.Warn : live ? Palette.Accent : Palette.TextMuted), state);
            if (ImGui.IsMouseHoveringRect(start, new Vector2(start.X + width, start.Y + h)))
            {
                var zoneBit = src.Zone.Length > 0 ? ", " + src.Zone : "";
                Ui.ShowTooltip(L($"{name} ({job}{zoneBit}): {src.State}.")
                               + (src.Waiting > 0 ? " " + L($"{src.Waiting} in the bags, reduced before the run gathers or fishes more.") : ""));
            }
            ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + h));
            ImGui.Dummy(new Vector2(width, 0));
        }
        ImGui.Dummy(new Vector2(0, 4 * s));
    }

    private void DrawCrafting()
    {
        var s = Ui.S;
        var catalog = Plans.Catalog;
        if (catalog == null) return;
        var c = Runs.Crafter;
        Ui.BeginCard();
        Ui.Icon(FontAwesomeIcon.Hammer, Palette.Accent);
        ImGui.SameLine(0, 10 * s);
        using (Ui.F.Strong.Push()) Ui.Text(L("Crafting"));
        ImGui.Dummy(new Vector2(0, 2 * s));

        if (c.Current is { } cur)
        {
            Ui.ItemIcon(catalog.ItemIcon(cur.Recipe.ItemId), 40);
            ImGui.SameLine(0, 12 * s);
            ImGui.BeginGroup();
            using (Ui.F.Strong.Push()) Ui.Text(catalog.ItemName(cur.Recipe.ItemId));
            var jobAbbreviation = cur.Recipe.Job.Abbreviation();
            var craftNumber = Math.Min(c.DoneThisRecipe + 1, cur.Crafts);
            Ui.Chip(L($"{jobAbbreviation}, craft {craftNumber} of {cur.Crafts}"), Palette.JobColor(cur.Recipe.Job));
            if (c.CurrentAction.Length > 0)
            {
                ImGui.SameLine(0, 6 * s);
                Ui.Chip(L($"{c.CurrentAction}, step {c.ActionNumber} of {c.ActionCount}"), Palette.TextMuted);
            }
            ImGui.EndGroup();
            ImGui.Dummy(new Vector2(0, 4 * s));
        }

        foreach (var (job, done, skipped) in c.History)
            RecipeRow(job, done, skipped, catalog, null);
        foreach (var job in c.Upcoming)
            RecipeRow(job, 0, null, catalog, Plans.PerCraft(job.Recipe, job.Hq) * job.Crafts);
        Ui.EndCard();
    }

    private static void RecipeRow(Core.Workers.CraftJob job, int done, string? skipped, Core.Data.GameCatalog catalog, TimeSpan? duration)
    {
        var s = Ui.S;
        var start = ImGui.GetCursorScreenPos();
        var width = Ui.CardInnerWidth;
        var h = 30 * s;
        var dl = ImGui.GetWindowDrawList();
        Ui.DrawItemIcon(dl, catalog.ItemIcon(job.Recipe.ItemId), start + new Vector2(0, (h - 22 * s) / 2), 22 * s);
        var ty = start.Y + (h - ImGui.GetTextLineHeight()) / 2;
        var finished = skipped == null && done >= job.Crafts;
        dl.AddText(new Vector2(start.X + 32 * s, ty), Palette.U32(finished ? Palette.TextMuted : Palette.Text), catalog.ItemName(job.Recipe.ItemId));
        var label = skipped != null ? L($"skipped: {skipped}") : finished ? L($"{done} crafted") : L($"{done} of {job.Crafts}");
        if (duration is { } d && !finished && skipped == null) label += ", " + Core.Logic.Estimating.Estimator.Describe(d);
        var col = skipped != null ? Palette.Warn : finished ? Palette.Accent : Palette.TextMuted;
        using (Ui.F.Small.Push())
        {
            var lw = ImGui.CalcTextSize(label).X;
            dl.AddText(new Vector2(start.X + width - lw, start.Y + (h - ImGui.GetTextLineHeight()) / 2), Palette.U32(col), label);
        }
        ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + h));
        ImGui.Dummy(new Vector2(width, 0));
    }

    private void DrawLog()
    {
        if (Runs.Log.Count == 0) return;
        var s = Ui.S;
        Ui.BeginCard();
        using (Ui.F.Strong.Push()) Ui.Text(L("What happened"));
        ImGui.Dummy(new Vector2(0, 2 * s));
        foreach (var e in Runs.Log.Take(25))
        {
            using (Ui.F.Small.Push()) Ui.Muted(e.Time.ToString("HH:mm"));
            ImGui.SameLine(56 * s);
            Ui.Wrapped(e.Text, e.Problem ? Palette.Warn : Palette.Text);
        }
        Ui.EndCard();
    }

    private string Elapsed()
    {
        if (Runs.StartedAt is not { } start) return "";
        var span = (Runs.EndedAt ?? DateTime.Now) - start;
        var minutes = span.TotalMinutes < 1 ? L("under a minute") : L($"{(int)span.TotalMinutes} min");
        return Runs.EndedAt != null ? L($"took {minutes}") : L($"{minutes} so far");
    }

    private static string Ago(DateTime? at)
    {
        if (at is not { } t) return "";
        var span = DateTime.Now - t;
        return span.TotalMinutes < 1 ? L("just now") : span.TotalHours < 1 ? L($"{(int)span.TotalMinutes} min ago") : t.ToString("HH:mm");
    }

    // ------------------------------------------------------------------ preview

    private void DrawPreview()
    {
        var s = Ui.S;
        Ui.Heading(L("Run"), L("A run takes the order from start to finish in these steps and stops on its own when the order is done."));
        Ui.Wrapped(L("Expeditions and other activities show here too while they run: what they are doing, what comes next and what happened. Start one from its page under Expeditions."),
            Palette.TextMuted, MathF.Min(ImGui.GetContentRegionAvail().X, 560 * s));
        ImGui.Dummy(new Vector2(0, 4 * s));
        activity.DrawLast(Context, 0);
        OtherPluginsNotice.Draw(Context, startBlockerShown: true);

        var why = Runs.StartBlocker();
        Ui.BeginCard(Palette.WithAlpha(why == null ? Palette.Accent : Palette.Warn, 0.07f));
        Ui.Icon(why == null ? FontAwesomeIcon.InfoCircle : FontAwesomeIcon.ExclamationTriangle, why == null ? Palette.Accent : Palette.Warn);
        ImGui.SameLine(0, 10 * s);
        Ui.Wrapped(why == null
            ? L("A run takes items from your retainers, reads any books, buys from vendors, gathers and fishes (crafting while timed nodes and fish windows are closed) and crafts the rest. Monster drops are farmed with the combat job from Settings.")
            : why, Palette.Text);
        Ui.EndCard();

        var plan = Plans.Plan;
        var land = plan.Count(Supply.Gather) + plan.Count(Supply.GatherTimed);
        var fish = plan.Count(Supply.Fish);
        var gatherParts = new List<string>();
        if (land > 0) gatherParts.Add(land == 1 ? L("1 material to gather") : L($"{land} materials to gather"));
        if (fish > 0) gatherParts.Add(fish == 1 ? L("1 kind of fish to catch") : L($"{fish} kinds of fish to catch"));
        var reduce = plan.Count(Supply.Reduce);
        if (reduce > 0) gatherParts.Add(reduce == 1 ? L("1 material from aetherial reduction") : L($"{reduce} materials from aetherial reduction"));
        var gatherDetail = gatherParts.Count == 0 ? L("Nothing to gather.") : string.Join(L(" and "), gatherParts) + ".";
        if (fish > 0) gatherDetail += " " + L("Fish are caught with your Fisher gearset and the bait from the plan.");
        var crafts = plan.CraftSteps.Sum(l => l.Crafts);
        var learnCount = plan.Learn.Count;
        var learnBought = plan.Learn.Count(l => l.WillBuy);
        var learnDetail = learnCount == 0 ? L("No books needed.")
            : learnBought > 0 ? L($"{learnCount} master books or folklore tomes to read first, {learnBought} bought at an exchange first.")
            : L($"{learnCount} master books or folklore tomes to read first.");
        var scripItems = plan.Count(Supply.Exchange);
        var earnsScrips = Plans.ScripTasks.Count > 0;
        var scripDetail = scripItems == 0 ? L("Nothing to buy with scrips.")
            : scripItems == 1 ? earnsScrips ? L("1 item from scrip exchanges, with scrips earned from collectables first.") : L("1 item from scrip exchanges.")
            : earnsScrips ? L($"{scripItems} items from scrip exchanges, with scrips earned from collectables first.") : L($"{scripItems} items from scrip exchanges.");
        var vendorItems = plan.Count(Supply.Vendor);
        var vendorDetail = vendorItems > 0 ? L($"{vendorItems} items for about {plan.VendorGil:N0} gil.") : L("Nothing to buy for this order.");
        var dropItems = plan.Count(Supply.Drop);
        var combatJob = Config.Combat.ClassJob == 0 ? L("the combat job picked in Settings") : Core.Logic.Character.ClassJobs.Abbreviation(Config.Combat.ClassJob);
        var dropDetail = dropItems > 0 ? L($"{dropItems} items from monsters, fought as {combatJob}.") : L("No monster drops needed.");
        var craftDetail = crafts > 0
            ? L($"{crafts} crafts, ingredients first.")
              + (Config.Places.List.Any(p => p.CraftHere) ? " " + PlaceChoice.OrderCraftRule(Config.Places.WhenNoPlace, Config.Places.RandomOrderCraftingPlace) : "")
            : L("Nothing to craft.");
        var steps = new (FontAwesomeIcon Icon, string Title, string Detail, bool Active, bool Available)[]
        {
            (FontAwesomeIcon.Box, L("Take items from retainers"), Config.Stock.Retainers ? L("Opens your retainers at a summoning bell and takes out what the order can use.") : L("Off in Settings."), Config.Stock.Retainers, true),
            (FontAwesomeIcon.Book, L("Learn books"), learnDetail, learnCount > 0, true),
            (FontAwesomeIcon.Coins, L("Buy with scrips"), scripDetail, scripItems > 0, true),
            (FontAwesomeIcon.Store, L("Buy from vendors"), vendorDetail, vendorItems > 0, true),
            (FontAwesomeIcon.Paw, L("Farm monster drops"), dropDetail, dropItems > 0, true),
            (fish > 0 && land == 0 ? FontAwesomeIcon.Fish : FontAwesomeIcon.Leaf, fish == 0 ? L("Gather") : land == 0 ? L("Fish") : L("Gather and fish"),
                gatherDetail, land + fish > 0, true),
            (FontAwesomeIcon.Hammer, L("Craft"), craftDetail, crafts > 0, true),
        };

        for (var i = 0; i < steps.Length; i++)
        {
            var st = steps[i];
            var pos = ImGui.GetCursorScreenPos();
            var dl = ImGui.GetWindowDrawList();
            var c = pos + new Vector2(16 * s, 18 * s);
            if (i < steps.Length - 1)
                dl.AddLine(c + new Vector2(0, 16 * s), c + new Vector2(0, 58 * s), Palette.U32(Palette.Line), 1.5f * s);
            dl.AddCircleFilled(c, 16 * s, Palette.U32(st.Active ? Palette.Raised : Palette.Surface));
            using (Ui.F.Strong.Push())
            {
                var n = (i + 1).ToString();
                var ns = ImGui.CalcTextSize(n);
                dl.AddText(c - ns / 2, Palette.U32(st.Active ? Palette.Text : Palette.TextFaint), n);
            }
            ImGui.SetCursorScreenPos(pos + new Vector2(46 * s, 4 * s));
            ImGui.BeginGroup();
            using (Ui.F.Strong.Push()) Ui.Text(st.Title, st.Active ? Palette.Text : Palette.TextFaint);
            if (!st.Available && st.Active) { ImGui.SameLine(0, 8 * s); Ui.Chip(L("coming later"), Palette.TextMuted); }
            Ui.Wrapped(st.Detail, Palette.TextMuted, 520 * s);
            ImGui.EndGroup();
            ImGui.SetCursorScreenPos(new Vector2(pos.X, ImGui.GetItemRectMax().Y + 14 * s));
        }

        // Travel tools, so movement and teleport can be tried before they are used in a run.
        ImGui.Dummy(new Vector2(0, 4 * s));
        using (Ui.F.Strong.Push()) Ui.Text(L("Travel tools"));
        Ui.Wrapped(L("Type /prov tp followed by an aetheryte name to teleport with Provenance's own teleport, or place a map flag, in any zone, and type /prov flag to go there."), Palette.TextMuted);
        // This zone's map, as the server info bar shows it: ready once the ground round the character is built.
        Ui.Chip(Context.Maps.Progress.BarText, Navigator.Ready ? Palette.Accent : Palette.Warn);
        ImGui.SameLine(0, 6 * s);
        var tp = Teleporter.Blocked();
        Ui.Chip(tp == null ? L("teleport available") : L($"teleport blocked: {tp}"), tp == null ? Palette.Accent : Palette.Warn);
    }
}
