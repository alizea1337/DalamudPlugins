using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Logic.Appearance;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Crafting;
using Provenance.Core.Logic.Estimating;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.UI;
using Provenance.Modules.Workbench.Game;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Workbench.UI;

/// <summary>The selected log entry is pinned at open. Only the framework tick takes new game snapshots.</summary>
internal sealed partial class SimulatorWindow
{
    private readonly CoreContext core;
    private SimulationSelection selection;
    private bool showPicker, refresh, replan;
    private string? issue, message;
    private int trials = SimulationCommand.Maximum;
    private int queued;
    private (LogButtons Logs, LogButtonTarget? Target, int Count)? pendingCommand;
    private bool cancelled;
    private ISimulationRun? run;
    private bool Running => queued > 0 || run?.State is SimulationState.Preparing or SimulationState.Running;

    private CraftForecastSnapshot? craft;
    private RaphaelRequest? request;
    private Task<RaphaelSolution>? solving;
    private DateTime timeout;
    private RaphaelSolution? solution;
    private CraftForecast? forecast;
    private bool react, useHq, showHints;
    private CraftAdviceWatch? hints;
    private CraftAdvice advice;
    private string? suggestion;
    private GatherForecastInput? node;
    private string itemSearch = "";
    private string? lastSearch;
    private readonly List<BrowseEntry> matches = [];

    public void OpenRecipe(uint recipe) => Open(false, recipe);
    public void OpenGathering(uint item) => Open(true, item);

    public void Command(string argument, LogButtons logs)
    {
        if (SimulationCommand.Parse(argument) is not { } command)
        {
            Services.Chat.Print("[Provenance] " + L("Use /prov simulate, /prov simulate 5000 or /prov simulate cancel."));
            return;
        }
        if (command.Cancel)
        {
            if (Running) Cancel();
            else if (pendingCommand != null) pendingCommand = null;
            else Services.Chat.Print("[Provenance] " + L("There is no simulation running."));
            return;
        }
        // A command may arrive just after the selected row changed. Pin only its intended
        // target here. The next framework update verifies it before replacing any results.
        if (Running || pendingCommand != null)
        {
            Services.Chat.Print("[Provenance] " + L("Cancel the current simulation before starting another."));
            return;
        }
        pendingCommand = (logs, logs.CommandTarget, command.Count);
    }

    private void OpenCommand()
    {
        if (pendingCommand is not { } command) return;
        pendingCommand = null;
        if (command.Target is { } target && command.Logs.CommandTarget == target)
        {
            Open(target.Log == LogButtonKind.Gathering, target.Selection, command.Count);
            return;
        }
        var choose = L("Choose Simulate on the log you want to use.");
        if (Running || run is { State: SimulationState.Cancelled, Completed: > 0 })
        {
            Services.Chat.Print("[Provenance] " + choose);
            return;
        }
        Open(false, 0);
        refresh = false;
        message = choose;
    }

    private void Open(bool fromGathering, uint id, int count = 0)
    {
        pendingCommand = null;
        IsOpen = true;
        BringToFront();
        message = null;
        var next = new SimulationSelection(fromGathering, id);
        if (Running)
        {
            if (count != 0 || selection != next)
                message = L("Cancel the current simulation before starting another.");
            return;
        }
        // A cancelled run belongs to this input. Reopen its partial results until a refresh or new run.
        // Completed and failed runs must read the selection again, even for the same item or recipe.
        if (selection.KeepsPartial(next, count) && run is { State: SimulationState.Cancelled, Completed: > 0 })
        {
            // An unreadable gathering row opens search. Never run the previous item on its behalf.
            showPicker = id == 0;
            if (count > 0) trials = count;
            return;
        }
        selection = next;
        if (count > 0) trials = count;
        itemSearch = "";
        Refresh(count);
    }

    private void Refresh(int count = 0)
    {
        ClearResults();
        issue = message = null;
        craft = null;
        node = null;
        lastSearch = null;
        matches.Clear();
        replan = false;
        showHints = false;
        ClearRotation();
        refresh = true;
        if (selection.Id != 0) queued = count;
    }

    private void ClearRotation()
    {
        // The shared Raphael cache can still finish an old request. Only poll the newest task.
        request = null;
        solving = null;
        solution = null;
        forecast = null;
        hints = null;
        advice = default;
        suggestion = null;
    }

    public void Tick()
    {
        if (!Services.ClientState.IsLoggedIn)
        {
            pendingCommand = null;
            if (IsOpen || selection.Id != 0 || run != null)
            {
                IsOpen = false;
                selection = default;
                Refresh();
            }
            return;
        }
        OpenCommand();
        if (!IsOpen) return;
        if (refresh)
        {
            refresh = false;
            if (selection.Gathering)
            {
                if (selection.Id != 0 && !GatherForecastSnapshot.TryRead(core, selection.Id, out node, out var reason))
                    issue = GatherProblem(reason);
            }
            else
            {
                craft = CraftForecastSnapshot.Read(core, selection.Id, out issue);
                useHq = craft?.Request.AnyHqIngredients == true;
                react = core.Config.Crafting.ReactToConditions;
                replan = craft != null;
            }
        }
        if (selection.Gathering && (node == null || showPicker) && lastSearch != itemSearch) FindItems();
        if (replan && craft != null)
        {
            replan = false;
            request = useHq ? craft.Request : craft.Request with { HqIngredients = null };
            solving = core.Raphael.Solve(request);
            timeout = DateTime.UtcNow.AddMinutes(3);
        }
        if (solving is { } task && (task.IsCompleted || DateTime.UtcNow >= timeout))
        {
            solving = null;
            if (task.IsCompletedSuccessfully)
            {
                solution = task.Result;
                SetForecast();
                if (forecast != null && craft is { Cosmic: false })
                    hints = new(selection.Id, solution, craft.Mask, request!);
            }
            else
            {
                _ = task.Exception;
                issue = task.IsCompleted ? L("Couldn’t plan this recipe with these stats.")
                    : L("Planning took too long. Refresh to try again.");
            }
        }
        if (issue != null) queued = 0;
        if (queued > 0 && (forecast != null || node != null)) Start();
        if (hints != null)
        {
            advice = hints.Update(core, showHints);
            suggestion = advice.Reason == CraftAdviceReason.Ready ? CraftActions.Name(advice.RaphaelId) : null;
        }
    }

    private void SetForecast()
    {
        if (craft == null || solution == null) return;
        forecast = CraftForecast.Prepare(craft.Recipe, solution, craft.Mask, react,
            core.Config.Crafting.AllowExpertRisk, craft.EnhancedGood, craft.Miracle, craft.Cosmic);
        issue = forecast == null ? L("The simulator couldn’t verify the rotation for this recipe.") : null;
    }

    private void FindItems()
    {
        matches.Clear();
        lastSearch = itemSearch;
        var query = itemSearch.Trim();
        if (query.Length == 0 || core.Plans.Catalog is not { } catalog) return;
        foreach (var item in catalog.Browse)
        {
            if (item.Kind != BrowseKind.Gather || !item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || matches.Any(m => m.ItemId == item.ItemId) || !GatherForecastSnapshot.Supports(catalog, item)) continue;
            matches.Add(item);
            if (matches.Count == 8) break;
        }
    }

    private void Start()
    {
        var count = queued == 0 ? trials : queued;
        ClearResults();
        message = null;
        if (solution != null) SetForecast(); // The expert risk switch may have changed since opening.
        var seed = Random.Shared.Next();
        if (node is { } input)
            run = new SimulationRun<GatherForecastSample>(count, async token =>
            {
                var visit = await GatherForecast.Prepare(input, token).ConfigureAwait(false);
                return visit.Sample;
            }, seed);
        else if (forecast is { } ready)
            run = new SimulationRun<CraftSample>(count, ready.Sample, seed);
        else if (solving != null || refresh || replan)
            queued = count;
    }

    private void ClearResults()
    {
        pendingCommand = null;
        run?.Dispose();
        run = null;
        queued = 0;
        showPicker = false;
        cancelled = false;
    }

    private void Cancel()
    {
        pendingCommand = null;
        queued = 0;
        cancelled = true;
        run?.Cancel();
        message = null;
    }

    public void Unavailable()
    {
        if (Running || pendingCommand != null) Cancel();
        showHints = false;
        ClearRotation();
        node = null;
        refresh = replan = false;
        issue = L("Couldn’t read this selection. Refresh to try again.");
    }

    public override void OnClose()
    {
        if (Running || pendingCommand != null) Cancel();
        showHints = false;
        hints?.Update(core, false);
        advice = default;
        suggestion = null;
    }

    public void Dispose()
    {
        ClearResults();
        ClearRotation();
    }
}
