using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using Provenance.Modules.Tribes.Data;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Tribes.UI;

/// <summary>
/// The compact strip for the allied society run: the society visited (or that it waits for you), and the dailies
/// done. It shows while the run is going, or when it was run last and nothing else is going.
/// </summary>
internal sealed class TribeCompact : ICompactView
{
    private readonly CoreContext core;
    private readonly TribesModule module;

    public TribeCompact(CoreContext core, TribesModule module)
    {
        this.core = core;
        this.module = module;
    }

    public Page? Home => module.Page;

    public CompactClaim Claim => new(module.Loop.Active, Holds: false, LastLoop: "tribes", SetUp: false);

    public CompactState State
    {
        get
        {
            var loop = module.Loop;
            var left = L($"{Game.Tribes.AllowancesLeft} of {Game.Tribes.DailyAllowance} allowances left today");
            if (!loop.Active)
                return new(Palette.TextFaint, L("Tribes"), L("not running"), null, Game.Tribes.Ready ? left : "");
            var detail = loop.Waiting != null ? loop.WaitingForCutscene ? L("paused for a cutscene") : L("waiting for you")
                : loop.Stopping ? L("stopping after this craft") : loop.Paused ? L("paused") : loop.Pausing ? L("pausing after this craft or node") : loop.Visiting is { } t ? t.Name : loop.Status;
            if (loop.Unlocking is { } unlocking)
            {
                var steps = unlocking.Unlock;
                var done = steps.Count(u => Game.Tribes.QuestDone(u.QuestId));
                float? part = steps.Count > 0 ? Math.Clamp(done / (float)steps.Count, 0f, 1f) : null;
                return new(loop.Paused || loop.Pausing || loop.Stopping ? Palette.Warn : Palette.Accent, L("Tribes"), detail, part,
                    L($"Unlocking {unlocking.Name}: {done} of {steps.Count} quests done"));
            }
            var total = loop.Completed + loop.Plan.Count;
            float? fraction = total > 0 ? Math.Clamp(loop.Completed / (float)total, 0f, 1f) : null;
            return new(loop.Paused || loop.Pausing || loop.Stopping ? Palette.Warn : Palette.Accent, L("Tribes"), detail, fraction,
                total == 1 ? L($"{loop.Completed} of {total} daily done, {left}") : L($"{loop.Completed} of {total} dailies done, {left}"));
        }
    }

    /// <summary>The daily worked on (or the society visited), the dailies after it in the plan, and the run's log.</summary>
    public CompactDetails Details
    {
        get
        {
            var loop = module.Loop;
            if (!loop.Active) return CompactDetails.Empty with { Glyph = FontAwesomeIcon.Handshake };
            var catalog = core.Plans.Catalog;
            uint Icon(Logic.Tribe t) => catalog?.ItemIcon(t.CurrencyItem) ?? 0;
            var log = RunFeed.Latest(loop.Lines);
            if (loop.Unlocking is { } unlocking) return UnlockDetails(loop, unlocking, Icon(unlocking), log);
            CompactNow? current = null;
            var planned = loop.Plan.Visits.SelectMany(v => v.Quests.Select(q => (v.Tribe, q))).ToList();
            var doing = loop.Doing;
            if (doing != null)
            {
                var tribe = planned.FirstOrDefault(p => p.q.Quest.RowId == doing.RowId).Tribe ?? loop.Visiting;
                var job = planned.FirstOrDefault(p => p.q.Quest.RowId == doing.RowId).q?.ClassJob ?? 0;
                current = new(doing.Name, loop.Waiting ?? loop.Status, tribe != null ? Icon(tribe) : 0, tribe == null ? job : 0);
            }
            else if (loop.Visiting is { } visiting)
                current = new(visiting.Name, loop.Waiting ?? loop.Status, Icon(visiting));
            var next = CompactText.First(planned.Where(p => doing == null || p.q.Quest.RowId != doing.RowId)
                .Select(p => new CompactStep(p.q.Quest.Name, p.Tribe.Name, 0, p.q.ClassJob)), RunFeed.NextSteps);
            return new(FontAwesomeIcon.Handshake, current, next, log, "");
        }
    }

    /// <summary>
    /// The unlock: the quest under way with its class and what's happening (travelling, accepting, the stepper's step,
    /// waiting for the unlock), then the chain in words (done, now, under way, planned, yours and why) and the goal.
    /// </summary>
    private CompactDetails UnlockDetails(Run.TribeRun loop, Logic.Tribe unlocking, uint icon, IReadOnlyList<CompactLine> log)
    {
        var now = loop.UnlockQuest;
        var current = new CompactNow(now?.Name ?? unlocking.Name, loop.Waiting ?? loop.Status, now == null ? icon : 0, now != null ? loop.UnlockJob : 0);
        var chain = new List<CompactStep>();
        if (core.Plans.Catalog?.Tribes() is { } data)
            foreach (var line in loop.UnlockLines(data, unlocking))
            {
                var state = now != null && line.Step.QuestId == now.RowId ? L("now")
                    : line.State switch
                    {
                        Logic.UnlockQuestState.Done => L("done"),
                        Logic.UnlockQuestState.UnderWay => L("under way"),
                        Logic.UnlockQuestState.Yours => L($"yours: {line.Reason}"),
                        _ => L("planned"),
                    };
                chain.Add(new CompactStep(line.Step.Name, state));
            }
        chain.Add(new CompactStep(L($"Then {unlocking.Name} is unlocked"), "", icon));
        return new(FontAwesomeIcon.Unlock, current, chain, log, "", L("Unlock quests"));
    }

    public IReadOnlyList<FooterAction> Actions
    {
        get
        {
            var loop = module.Loop;
            if (loop.Active) return TribesPage.TribeRunActions(loop).ToList();
            return new List<FooterAction>
            {
                new(L("Start"), Ui.Kind.Primary, FontAwesomeIcon.Play, () =>
                {
                    if (loop.Start() is { } why) Services.Chat.PrintError("[Provenance] " + L($"Can't start the allied society run: {why}"));
                }, Tooltip: L("Accepts today's planned dailies at each society and does them.")),
            };
        }
    }
}
