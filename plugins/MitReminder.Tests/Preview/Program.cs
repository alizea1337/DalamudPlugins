using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Component.GUI;
using MitReminder.Game;
using MitReminder.Logic;
using MitReminder.Preview;
using MitReminder.Tests;
using MitReminder.UI;

CheckHotbarIcon();
foreach (var action in Actions.All.Where(a => !a.Direct))
{
    var hint = Window.MissingButtonHint(action, action.Jobs[..3], action.MinLevel);
    if (!hint.Contains("Pop-up", StringComparison.Ordinal))
        throw new InvalidOperationException($"{action.Name} replaces another button. Its preview needs the pop-up.");
}
var folder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../obj/screens"));
Directory.CreateDirectory(folder);
var temp = Path.Combine(folder, Guid.NewGuid().ToString("N"));
var profiles = new Profiles(temp);
var plan = EncounterData.For("M9S").Template() with
{
    Profile = "R2 · Practice",
    Jobs = new() { ["MT"] = "DRK", ["OT"] = "GNB", ["H1"] = "SCH", ["H2"] = "WHM",
        ["M1"] = "SAM", ["M2"] = "DRG", ["R1"] = "RDM", ["R2"] = "MCH" },
    Uses = [new("p1-b384-1", "MT", "Reprisal", -3000), new("p1-b384-1", "M1", "Feint", -3000),
        new("p1-b37f-1", "R2", "Tactician", -2000), new("p1-b374-1", "H2", "Temperance", -3000)]
};
var id = profiles.Add(plan);
profiles.Remember("M9S", id, "R2", false);
var sample = Exchange.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "m12s.json")));
profiles.Add(sample with { Profile = "Static A" });
try
{
    var offTank = EncounterData.For("FRU").Template() with
    {
        Profile = "Private static",
        Jobs = new() { ["OT"] = "GNB" },
        Uses = [new("p1-9cea-1", "OT", "Reprisal", -3000)]
    };
    profiles.Remember("FRU", profiles.Add(offTank), "OT", false);
    Show("FRU", 1402, 705, 1, Scenario.BugReport);
    Show("FRU", 1280, 720, 1.25f, Scenario.BugReport);
    Show("FRU", 920, 510, 1, Scenario.BugReport);
    var top = EncounterData.For("TOP").Template() with
    {
        Profile = "TOP LPDU · MT PLD / OT GNB",
        Jobs = new() { ["MT"] = "PLD", ["OT"] = "GNB" },
        TimelineVersion = "7.58h1 · 2 / LPDU TOP · Tank timings v1",
        Review = [
            new("P1/P2!C3", "The target changes every pull.", "p1-7b04-4", "OT", "Heart of Corundum", -2400),
            new("P6!C10", "Manual tank LB3.", "p6-7bb6-2", "OT", "Gunmetal Soul", -4600),
            new("P6!B7", "Short to ranged.", "p6-7fbb-1", "MT", "Intervention", -3100),
            new("P6!C7", "Short to ranged.", "p6-7fbb-1", "OT", "Heart of Corundum", -3100)
        ]
    };
    foreach (var (eventId, name) in new Dictionary<string, string> {
        ["p1-7b04-4"] = "Loop 4 · Storage Violation", ["p6-7fbb-1"] = "Meteors · hit 1",
        ["p6-7bb6-2"] = "Magic Number 2 · OT GNB LB3" })
    {
        int i = top.Events.FindIndex(e => e.Id == eventId);
        top.Events[i] = top.Events[i] with { Name = name };
    }
    var topId = profiles.Add(top);
    profiles.Remember("TOP", topId, "OT", false);
    Show("TOP", 1402, 705, 1);
    profiles.Replace(topId, top);
    Show("TOP", 1280, 720, 1.25f);
    profiles.Replace(topId, top);
    Show("TOP", 985, 510, 1);
    profiles.Replace(topId, top with { Review = [new("Row 6", "Confirm who receives this cooldown.",
        "p1-7b04-4", "OT", "heart of corundum", -2400)] });
    Show("TOP", 1402, 705, 1, Scenario.MissingTarget);
    profiles.Replace(topId, top);
    Show("M9S", 1402, 550, 1, Scenario.ChangeDuringPick);
    Show("M9S", 1402, 550, 1, Scenario.PreviewJob);
    Show("M9S", 1402, 550, 1, Scenario.Picker);
    Show("M9S", 1402, 550, 1, Scenario.Picker, keyboard: true);
    var unknown = profiles.Copy(id);
    unknown.Uses[2] = unknown.Uses[2] with { Action = "Unrecognised mitigation" };
    profiles.Replace(id, unknown);
    Show("M9S", 1402, 550, 1, Scenario.UnknownAction);
    profiles.Replace(id, plan);
    CheckNotice(1);
    CheckNotice(1.25f);
    Show("M9S", 1402, 550, 1);
    var beforePreview = Exchange.Write(profiles.Copy(id));
    Show("M9S", 1402, 550, 1, Scenario.Sync);
    Show("M9S", 1280, 720, 1.25f, Scenario.Sync);
    if (Exchange.Write(profiles.Copy(id)) != beforePreview)
        throw new InvalidOperationException("Previewing the timeline altered the saved profile.");
    Show("M12S", 1350, 705, 1);
    Show("M9S", 920, 510, 1);
    Show("M9S", 985, 554, 1);
    Show("M9S", 1280, 720, 1.25f);
    Show("M9S", 1440, 900, 1.25f);
    Show("M9S", 1402, 550, 1, Scenario.WebSocket);
    Show("M9S", 1280, 720, 1.25f, Scenario.WebSocket);
    Show("M9S", 1402, 550, 1, Scenario.NewProfile);
    Show("M9S", 1280, 720, 1.25f, Scenario.NewProfile);
    Show("TOP", 1402, 705, 1, Scenario.DeleteProfile);
    var fru = EncounterData.For("FRU").Template() with
    {
        Profile = "FRU · Scholar preview",
        Jobs = new() { ["H2"] = "SCH" },
        Uses = [new("p1-9cce-1", "H2", "Sacred Soil", -3000, Covers: ["p1-9cce-2"])]
    };
    profiles.Remember("FRU", profiles.Add(fru), "H2", false);
    Show("FRU", 1402, 705, 1);
    Show("FRU", 1280, 720, 1.25f);
}
finally
{
    File.Delete(Path.Combine(temp, "plans-v1.json"));
    File.Delete(Path.Combine(temp, "plans-v1.json.bak"));
    File.Delete(Path.Combine(temp, "websocket-port.txt"));
    Directory.Delete(temp);
}
Console.WriteLine("Previews in " + folder);

// Local nodes only. No running client, native calls or game memory.
static unsafe void CheckHotbarIcon()
{
    var root = new AtkResNode { NodeFlags = NodeFlags.Visible, ScaleX = 1, ScaleY = 1 };
    root.Color.A = 255;
    var image = new AtkImageNode { AtkResNode = root };
    image.AtkResNode.ParentNode = &root;
    image.AtkResNode.Width = image.AtkResNode.Height = 42;
    var icon = new AtkComponentIcon { IconImage = &image, Flags = IconComponentFlags.IsDisabled };
    if (!HotbarIcon.TryBounds(&icon, &root, true, out var rect) || rect.Max != new Vector2(42) ||
        HotbarIcon.TryBounds(&icon, &root, false, out _))
        throw new InvalidOperationException("A dimmed button must be visible only in an out-of-combat preview.");
    foreach (var flag in new[] { IconComponentFlags.IsMacro, IconComponentFlags.IsBeingDragged, IconComponentFlags.IsIconLoading })
    {
        icon.Flags = IconComponentFlags.IsDisabled | flag;
        if (HotbarIcon.TryBounds(&icon, &root, true, out _))
            throw new InvalidOperationException($"A preview must reject {flag}.");
    }

    icon.Flags = IconComponentFlags.None;
    if (!HotbarIcon.TryBounds(&icon, &root, false, out _))
        throw new InvalidOperationException("A visible action lost its live frame.");
    root.Color.A = 0;
    if (HotbarIcon.TryBounds(&icon, &root, true, out _))
        throw new InvalidOperationException("A hidden bar cannot supply a preview button.");
}

void CheckNotice(float scale)
{
    using var renderer = new Renderer(580, 186, scale);
    var skill = Actions.Find("Heart of Corundum", 90)!;
    var notice = new Notice(new Planned(plan.Uses[0] with { Action = skill.Name }, plan.Events[0], skill, "GNB"), 1, 1500);
    var overlay = new Overlay(new ActionArt(renderer.Icon));
    var display = new Display(Popup: true, Y: .5f);
    void Draw(Overlay view, Display settings)
    {
        ImGui.GetIO().AddMousePosEvent(290, 93);
        ImGui.NewFrame();
        Kit.BeginStyle(scale);
        view.Draw(settings, notice, []);
        Kit.EndStyle();
        ImGui.Render();
    }

    Draw(overlay, display);
    Draw(overlay, display);
    if (!Renderer.HasIcon(skill.Name) || ImGui.GetIO().WantCaptureMouse || ImGui.GetIO().WantCaptureKeyboard)
        throw new InvalidOperationException("The live reminder must show the icon without taking mouse or keyboard input.");
    renderer.Save(Path.Combine(folder, $"Notice-{(int)(100 * scale)}.png"));
    var origin = Renderer.IconPosition(skill.Name);
    foreach (int seconds in new[] { 10, 1, 0 })
    {
        notice = notice with { RemainingMs = seconds * 1000 };
        Draw(overlay, display);
        if (Renderer.IconPosition(skill.Name) != origin || Renderer.HasColour(Kit.Ink, 0, 580) != (seconds == 0))
            throw new InvalidOperationException("The notice shifted during its countdown or lost its press cue.");
        renderer.Save(Path.Combine(folder, $"Notice-{seconds}s-{(int)(100 * scale)}.png"));
    }
    Draw(overlay, display with { Popup = false });
    if (Renderer.HasIcon(skill.Name))
        throw new InvalidOperationException("The icon must disappear when pop-ups are disabled.");
    Draw(new Overlay(default), display);
    if (Renderer.HasIcon(skill.Name) || !Renderer.HasColour(Kit.Text, 150, 500))
        throw new InvalidOperationException("A missing icon must leave the reminder readable.");
    renderer.Save(Path.Combine(folder, $"Notice-fallback-{(int)(100 * scale)}.png"));
    overlay.Play(Actions.Find("Dismantle", 100)!, display, false);
    Draw(overlay, display);
    if (!Renderer.HasIcon("Dismantle") || Renderer.HasIcon(skill.Name))
        throw new InvalidOperationException("The pop-up preview must use the selected action's icon.");
    renderer.Save(Path.Combine(folder, $"Notice-preview-{(int)(100 * scale)}.png"));
    overlay.Play(Actions.All.MaxBy(a => a.Name.Length)!, display, true);
    Draw(overlay, display);
    renderer.Save(Path.Combine(folder, $"Notice-long-{(int)(100 * scale)}.png"));
}

void Show(string name, int width, int height, float scale, Scenario scenario = Scenario.Normal, bool keyboard = false)
{
    using var renderer = new Renderer(width, height, scale);
    if (keyboard)
        ImGui.GetIO().ConfigFlags |= ImGuiConfigFlags.NavEnableKeyboard;
    var raid = new Raid();
    var reports = new List<string>();
    bool CopyReport(string report)
    {
        reports.Add(report);
        if (reports.Count == 3)
            throw new InvalidOperationException("Simulated clipboard contention.");
        return reports.Count == 1;
    }
    using var window = new Window(profiles, raid, new ActionArt(renderer.Icon), CopyReport) { Open = true };

    bool inCombat = false;
    string? playerJob = null;
    int playerLevel = 0;
    void Frame()
    {
        window.OnFrame(inCombat, playerJob ?? raid.Job, playerLevel == 0 ? raid.Level : playerLevel);
        ImGui.NewFrame();
        if (window.Open)
        {
            ImGui.SetNextWindowPos(Vector2.Zero);
            ImGui.SetNextWindowSize(new Vector2(width, height));
        }
        window.Draw(scale, null, []);
        ImGui.Render();
    }

    void Capture(string file)
    {
        for (int i = 0; i < 4; i++)
            Frame();
        renderer.Save(Path.Combine(folder, file + "-" + width + ".png"));
        if (width is 1402 or 1350 && file == name)
            File.Copy(Path.Combine(folder, file + "-" + width + ".png"), Path.Combine(folder, name + ".png"), true);
    }

    void Click(float x, float y)
    {
        var io = ImGui.GetIO();
        io.AddMousePosEvent(x, y);
        Frame();
        io.AddMouseButtonEvent(0, true);
        Frame();
        io.AddMouseButtonEvent(0, false);
        Frame();
        io.AddMousePosEvent(-1, -1);
        Frame();
    }

    void TypeText(string value)
    {
        foreach (var letter in value)
            ImGui.GetIO().AddInputCharacter(letter);
        Frame();
    }

    void Key(ImGuiKey key)
    {
        ImGui.GetIO().AddKeyEvent(key, true);
        Frame();
        ImGui.GetIO().AddKeyEvent(key, false);
        Frame();
    }

    var encounter = Encounter.Find(name)!;
    var (initialJob, expectedSlot) = name switch
    {
        "FRU" when scenario == Scenario.BugReport => ("GNB", "OT"),
        "M9S" => ("MCH", "R2"),
        "TOP" => ("GNB", "OT"),
        "FRU" => ("SCH", "H2"),
        _ => ("RDM", "M1")
    };
    raid.Observe(encounter.Territory, encounter.Duty, initialJob, 100);
    window.Open = false;
    Capture(name + "-entry");
    if (scenario == Scenario.Picker)
    {
        Click(710, 248);
        Key(ImGuiKey.Escape);
        if (!raid.Visit.AwaitingRole)
            throw new InvalidOperationException("Closing the profile dropdown also skipped the role prompt.");
    }
    if (scenario == Scenario.ChangeDuringPick)
    {
        // The editor can save a replacement while the floating picker is still open.
        var changed = profiles.Copy(id);
        changed.Uses[2] = changed.Uses[2] with { Enabled = false };
        profiles.Replace(id, changed);
    }
    Click(width / 2f + 64, height / 2f + (expectedSlot is "M1" or "M2" ? 178 : 160) * scale);
    if (raid.Visit.Slot != expectedSlot)
        throw new InvalidOperationException($"Role confirmation failed for {name} at {width}.");
    if (scenario == Scenario.ChangeDuringPick)
    {
        if (raid.ProfileId != id || raid.Tracking)
            throw new InvalidOperationException("The role picker armed a disabled assignment from a superseded profile.");
        profiles.Replace(id, plan);
        return;
    }
    if (scenario == Scenario.BugReport)
    {
        window.Open = true;
        inCombat = true;
        raid.Update(-1, false, true, []);
        raid.Update(0, true, true, []);
        raid.Update(7500, true, true, [new BossCast(0x9CD0, 17819, 928611, 0, 6500)]);
        raid.Update(81700, true, true, [new BossCast(0x9CEA, 17819, 928611, 0, 5000)], check: _ => new(Gate.NoButton));
        raid.Update(83700, true, true, [], check: _ => new(Gate.NoButton));
        Capture("Report");
        var savedId = raid.ProfileId;
        var x = width - 70 * scale;
        var y = 26 * scale;
        ImGui.GetIO().AddMousePosEvent(x, y);
        Capture("Report-hover");
        if (reports.Count != 0)
            throw new InvalidOperationException("Hovering the bug icon must not copy anything.");
        Click(x, y);
        Capture("Report-copied");
        if (reports.Count != 1 || !reports[0].Contains("FRU OT GNB") || !reports[0].Contains("Reprisal") ||
            !reports[0].Contains("skipped | no matching visible direct button") || !reports[0].Contains("editor=Confirmed") ||
            reports[0].Contains("Private static") || reports[0].Contains("928611") ||
            !Renderer.HasColour(Kit.Accent, 100, 750, height - 46, height))
            throw new InvalidOperationException($"Could not copy the safe report in combat at width {width}.");
        File.WriteAllText(Path.Combine(folder, "Example-report.txt"), reports[0]);
        Click(x, y);
        Capture("Report-error");
        if (reports.Count != 2 || !Renderer.HasColour(Kit.Danger, 100, 750, height - 46, height) ||
            !window.Open || !raid.Tracking || raid.ProfileId != savedId)
            throw new InvalidOperationException("A clipboard error should leave reminders and the editor running.");
        Click(x, y);
        if (reports.Count != 3 || !window.Open || !raid.Tracking || raid.ProfileId != savedId)
            throw new InvalidOperationException("An exception copying the report escaped into the editor.");
        return;
    }
    if (name == "FRU" && raid.Tracking)
        throw new InvalidOperationException("Confirming Sacred Soil alone must not arm a combat reminder.");
    window.Open = true;
    if (name == "FRU")
    {
        Frame();
        Frame();
        ImGui.GetIO().AddMousePosEvent(312, 212);
        Frame();
        ImGui.GetIO().AddMouseWheelEvent(0, -2);
        Frame();
        ImGui.GetIO().AddMousePosEvent(-1, -1);
        Capture("FRU");
        if (!Renderer.HasIcon("Sacred Soil", 2))
            throw new InvalidOperationException("Sacred Soil should still be available to preview.");
        if (width == 1402)
        {
            Click(1018, 499);
            Capture("FRU-preview");
            if (window.Preview?.Name != "Sacred Soil")
                throw new InvalidOperationException("Previewing a planning-only action failed.");
            inCombat = true;
            Frame();
            if (window.Preview != null)
                throw new InvalidOperationException("A button preview crossed into combat.");
        }
        return;
    }
    if (scenario == Scenario.MissingTarget)
    {
        Frame();
        Frame();
        Click(45, 675);
        Capture("Choose-target");
        if (!Renderer.HasColour(Kit.Warning, 880, 1380, 170, 530))
            throw new InvalidOperationException("A target is required before confirming a targeted cooldown.");
        Click(920, 391);
        Click(917, 424);
        Capture("Review-edit");
        Click(1010, 303);
        Capture("Review-actions");
        TypeText("nebula");
        Frame();
        if (!Renderer.HasIcon("Nebula", 2) || Renderer.HasIcon("Great Nebula"))
            throw new InvalidOperationException("The Review picker must respect the encounter's level cap.");
        Key(ImGuiKey.Escape);
        Click(1010, 303);
        Frame();
        TypeText("HoC");
        Key(ImGuiKey.Enter);
        Frame();
        if (!Renderer.HasIcon("Heart of Corundum") || !Renderer.HasColour(Kit.Warning, 880, 1380, 170, 530))
            throw new InvalidOperationException("Review lost the question or its required target after a search.");
        Click(920, 452);
        Click(1240, 27);
        if (profiles.Copy(raid.ProfileId!.Value) is not { Uses.Count: 0, Review.Count: 1 } ||
            Renderer.HasColour(Kit.Danger, 85, 800, height - 49, height))
            throw new InvalidOperationException("Saving a question without a target should leave it open.");
        Click(45, 675);
        Click(917, 424);
        Click(1270, 340);
        Click(1270, 373);
        Capture("Review-target");
        if (Renderer.HasColour(Kit.Warning, 14, 180, 662, 700))
            throw new InvalidOperationException("Reselecting an imported action must not prompt to discard an edit.");
        if (Renderer.HasColour(Kit.Warning, 880, 1380, 402, 492) || !Renderer.HasIcon("Heart of Corundum", 2))
            throw new InvalidOperationException("Choosing a recipient must resolve the warning and keep the press icon.");
        Click(1010, 303);
        Capture("Review-reselect");
        if (!Renderer.HasIcon("Heart of Corundum", 4))
            throw new InvalidOperationException("A differently capitalised action must still be highlighted.");
        Key(ImGuiKey.Enter);
        Frame();
        if (Renderer.HasColour(Kit.Warning, 880, 1380, 402, 492))
            throw new InvalidOperationException("Reselecting the same imported action must keep its target.");
        return;
    }
    if (scenario == Scenario.DeleteProfile)
    {
        Frame();
        Frame();
        Click(730, 26);
        Capture("Delete-group");
        Click(1304, 185);
        Capture("Delete-active");
        if (!Renderer.HasColour(Kit.Danger, 881, 1112, 63, 103))
            throw new InvalidOperationException("The selected saved profile needs an explicit delete confirmation.");
        if (raid.ProfileId == null || !profiles.For(name).Any())
            throw new InvalidOperationException("Opening the confirmation affected the active plan.");
        var active = raid.ProfileId.Value;
        Click(910, 190);
        if (raid.ProfileId != active || profiles.Last(name)?.ProfileId != active)
            throw new InvalidOperationException("Cancelling a deletion changed the selected profile.");
        Click(1304, 185);
        inCombat = true;
        Click(989, 190);
        inCombat = false;
        Frame();
        if (Renderer.HasColour(Kit.Danger, 881, 1112, 63, 103) || raid.ProfileId != active ||
            new Profiles(temp).Last(name)?.ProfileId != active)
            throw new InvalidOperationException("Combat must cancel an open deletion.");
        Click(1110, 144);
        TypeText(" draft");
        Click(1304, 185);
        Capture("Delete-edits");
        if (!Renderer.HasColour(Kit.Warning, 880, 1190, 177, 194))
            throw new InvalidOperationException("The delete confirmation must warn about the pending rename.");
        Click(989, 214);
        Capture("Deleted-last");
        var reloaded = new Profiles(temp);
        if (reloaded.ReadOnly || reloaded.For(name).Any() || reloaded.Last(name) != null ||
            raid.ProfileId != null || raid.Tracking || raid.Visit.Slot != null || reloaded.Last("M9S")?.ProfileId != id)
            throw new InvalidOperationException("Deleting an active profile should stop only that profile's reminders.");
        Click(730, 26);
        Click(1304, 185);
        if (Renderer.HasColour(Kit.Danger, 881, 1112, 63, 103))
            throw new InvalidOperationException("An unsaved timeline cannot be deleted.");
        return;
    }
    if (name == "TOP")
    {
        Frame();
        Frame();
        Click(136 * scale, height - 28 * scale);
        Capture("Loop");
        if (width == 1402 && (!Renderer.HasColour(Kit.Accent, 887, 972, 307, 326) || !Renderer.HasIcon("Heart of Corundum")))
            throw new InvalidOperationException("The Loop note is missing its return button.");
        Click(925, 435);
        if (width == 1402)
        {
            Click(1340, 89);
            Capture("Manual-LB");
            if (!Renderer.HasColour(Kit.Accent, 14, 78, 616, 642))
                throw new InvalidOperationException("Navigating notes did not focus the second Magic Number.");
        }
        if (Renderer.HasColour(Kit.Danger, 85, 800, height - 49, height))
            throw new InvalidOperationException("A changing tower target offered an invalid fixed assignment.");
        Click(45 * scale, height - 28 * scale);
        Capture("Meteor");
        var profile = raid.ProfileId!.Value;
        if (width == 1402)
        {
            Click(1000, 359);
            Click(1242, 26);
            if (profiles.Copy(profile) is not { Uses.Count: 0, Review.Count: 4 })
                throw new InvalidOperationException("Reading notes or deferring a question changed the plan.");
            Click(462, 331);
            Capture("Meteor-row");
            Click(932, 359);
            Capture("Meteor-next");
            Click(932, 378);
            Click(1242, 26);
            var saved = new Profiles(temp).Copy(profile);
            if (saved.Uses.Count != 2 || saved.Uses.Any(u => u.Target != (u.Slot == "OT" ? "R2" : "R1")) ||
                saved.Review.Count != 2 || saved.Review.Any(q => q.Event == "p6-7fbb-1"))
                throw new InvalidOperationException("Saving Meteor targets changed a note or missed a decision.");
        }
        return;
    }
    if (scenario == Scenario.WebSocket)
    {
        bool scaled = scale > 1;
        string original = Exchange.Write(profiles.Copy(id));
        Frame();
        Frame();
        Click(scaled ? 610 : 731, scaled ? 32 : 26);
        Click(scaled ? 832 : 902, scaled ? 538 : 440);
        Capture("WebSocket");
        if (!profiles.Display.UseAct || profiles.ActPort != 10501)
            throw new InvalidOperationException("The default endpoint must be available after opting in.");
        int inputX = scaled ? 1106 : 1255, buttonX = scaled ? 1196 : 1334, rowY = scaled ? 538 : 436;
        bool HasFeedback(int colour) => scaled ? Renderer.HasColour(colour, 812, 1225, 561, 604) :
            Renderer.HasColour(colour, 885, 1355, 454, 492);
        Click(inputX, rowY);
        TypeText("65536");
        Capture("Invalid-port");
        if (!HasFeedback(Kit.Warning) || profiles.ActPort != 10501)
            throw new InvalidOperationException("An invalid server port needs an inline warning.");
        Click(buttonX, rowY);
        Click(inputX, rowY);
        using var server = new OverlayServer();
        TypeText(server.Port.ToString());
        Capture("Apply-port");
        if (Renderer.HasColour(Kit.Accent, buttonX - 32, buttonX + 32, rowY - 19, rowY + 19))
            throw new InvalidOperationException("Apply must stay secondary to the main profile action.");
        inCombat = true;
        Click(buttonX, rowY);
        if (profiles.ActPort != 10501)
            throw new InvalidOperationException("The active endpoint changed in combat.");
        inCombat = false;
        Click(buttonX, rowY);
        if (new Profiles(temp).ActPort != server.Port)
            throw new InvalidOperationException("The custom server port did not persist.");
        foreach (bool success in new[] { true, false })
        {
            Click(buttonX, rowY);
            using var socket = server.Accept().GetAwaiter().GetResult();
            var request = server.Request(socket).GetAwaiter().GetResult();
            if (request.GetProperty("call").GetString() != "getVersion" || request.TryGetProperty("events", out _))
                throw new InvalidOperationException("The test button must only check the server version.");
            server.Send(socket, new { rseq = request.GetProperty("rseq"), version = success ? "1.0" : "" })
                .AsTask().GetAwaiter().GetResult();
            if (!SpinWait.SpinUntil(() =>
                {
                    Frame();
                    return HasFeedback(success ? Kit.Accent : Kit.Warning);
                }, 2500))
                throw new InvalidOperationException("The server test result was not shown.");
            Capture(success ? "Server-ok" : "Server-error");
        }
        inCombat = true;
        raid.ActStatus = ActState.Connected;
        Capture("Server-open");
        raid.ActStatus = ActState.Received;
        Capture("Server-live");
        if (!HasFeedback(Kit.Accent))
            throw new InvalidOperationException("The live server status should replace setup instructions during combat.");
        inCombat = false;
        raid.ActStatus = ActState.Off;
        profiles.SetActPort(10501);
        Click(scaled ? 832 : 902, scaled ? 538 : 440);
        if (profiles.Display.UseAct || raid.ProfileId != id || Exchange.Write(profiles.Copy(id)) != original)
            throw new InvalidOperationException("Server settings must leave the active profile intact.");
        return;
    }
    if (scenario == Scenario.NewProfile)
    {
        int count = profiles.For(name).Count();
        string original = Exchange.Write(profiles.Copy(id));
        bool scaled = scale > 1;
        string group = scaled ? "Sunday" : "Weekend";
        Frame();
        Frame();
        Click(scaled ? 610 : 731, scaled ? 32 : 26);
        Capture("Profiles");
        Click(scaled ? 1170 : 1320, scaled ? 106 : 84);
        Capture("New-profile");
        if (!scaled)
        {
            TypeText(plan.Profile);
            Capture("Duplicate");
            if (!Renderer.HasColour(Kit.Warning, 885, 1250, 217, 260))
                throw new InvalidOperationException("An existing name should show a warning.");
            Click(940, 200);
            Click(1015, 200);
            Click(1320, 84);
            Frame();
            Frame();
        }
        TypeText(group);
        inCombat = true;
        Click(scaled ? 860 : 940, scaled ? 270 : 200);
        if (profiles.For(name).Count() != count)
            throw new InvalidOperationException("A duplicate or combat click saved a profile.");
        inCombat = false;
        Click(scaled ? 860 : 940, scaled ? 270 : 200);
        Capture("Created");
        var saved = new Profiles(temp);
        if (saved.For(name).Count() != count + 1 ||
            saved.For(name).Single(p => p.Plan.Profile == group).Plan is not { Uses.Count: 0, Jobs: null, Review.Count: 0 } ||
            raid.ProfileId != id || saved.Last(name)?.ProfileId != id || Exchange.Write(saved.Copy(id)) != original)
            throw new InvalidOperationException("Creating a group should preserve the confirmed profile and start a blank plan.");
        if (!scaled)
        {
            Click(1100, 147);
            TypeText(" team");
            Click(1320, 84);
            Click(1100, 165);
            TypeText(" B");
            Click(940, 200);
            if (!Renderer.HasColour(Kit.Warning, 14, 180, 504, 545) || profiles.For(name).Count() != count + 1)
                throw new InvalidOperationException("Creating a different group lost a pending rename.");
            Click(294, 522);
            if (profiles.For(name).Count() != count + 2 || raid.ProfileId != id)
                throw new InvalidOperationException("Confirming the discard should create a separate profile.");
            Click(1304, 185);
            Capture("Delete-inactive");
            if (!Renderer.HasColour(Kit.Danger, 881, 1112, 63, 103))
                throw new InvalidOperationException("Missing profile delete confirmation.");
            Click(989, 163);
            var remaining = new Profiles(temp);
            if (remaining.ReadOnly || remaining.For(name).Count() != count + 1 ||
                !remaining.NameTaken(name, group) || remaining.Last(name)?.ProfileId != id ||
                raid.ProfileId != id || Exchange.Write(remaining.Copy(id)) != original)
                throw new InvalidOperationException("Deleting a different profile altered the active one.");
        }
        return;
    }
    if (scenario == Scenario.Sync)
    {
        Frame();
        raid.Update(0, false, true, []);
        inCombat = true;
        raid.Update(1000, true, true, []);
        Capture("Waiting");
        raid.Update(6187, true, true, [new BossCast(45956, 19167, 45, 0, 4700)]);
        raid.Update(16328, true, true, [new BossCast(45914, 19167, 45, 0, 2700)]);
        raid.Update(26485, true, true, [new BossCast(45898, 19167, 45, 0, 3800)]);
        raid.Update(42735, true, true, [new BossCast(45917, 19167, 45, 0, 3500)]);
        raid.Update(56094, true, true, [new BossCast(45875, 19167, 45, 0, 4700)]);
        raid.Update(71469, true, true, [new BossCast(45904, 19167, 45, 0, 4000)]);
        raid.Update(75969, true, true, []);
        Capture("Synced");
        if (raid.Position?.TimeMs != 75000 ||
            !Renderer.HasColour(Kit.Accent, 65 * scale, 86 * scale, 148 * scale, 328 * scale) ||
            !Renderer.HasColour(0x59BFFF, 0, width * .4f, 148 * scale, 328 * scale))
            throw new InvalidOperationException("The live timeline did not follow the observed cast.");
        raid.ActStatus = ActState.Received;
        raid.Update(77200, true, true, [], [new ActSignal(45947, 9020, 98, 700)]);
        Capture("ACT");
        if (!raid.FromAct || raid.Position is not { ActorId: 45, TimeMs: 76200 })
            throw new InvalidOperationException("The corroborating ACT signal changed the boss or lost sync.");
        raid.Update(113000, true, true, []);
        Capture("Paused");
        if (raid.Position != null)
            throw new InvalidOperationException("Unconfirmed clock did not pause.");
        return;
    }
    if (name == "M9S" && width == 1402)
    {
        Frame();
        Frame();
        Click(501, 177);
        Click(820, 240);
    }
    if (scenario == Scenario.PreviewJob)
    {
        raid.Leave();
        playerJob = "GNB";
        playerLevel = 90;
        Frame();
        Click(1320, 359);
        Click(1280, 229); // Preview DRK on R2. The plan still has MCH and the player is on GNB.
        Click(1010, 250);
        Capture("Preview-scope");
        if (!Renderer.HasIcon("Heart of Corundum") || Renderer.HasIcon("Dismantle"))
            throw new InvalidOperationException("The equipped job must take priority over a simulated job.");
        Click(1090, 246);
        Capture("Preview-position");
        Frame();
        if (!Renderer.HasIcon("Dismantle") || Renderer.HasIcon("Nebula"))
            throw new InvalidOperationException("Previewing a different job must leave the saved slot available.");
        playerJob = null;
        playerLevel = 0;
        Frame();
        TypeText("shadowed");
        Capture("Preview-fallback");
        if (!Renderer.HasIcon("Shadowed Vigil", 2) || Renderer.HasIcon("Dismantle"))
            throw new InvalidOperationException("Missing player data must fall back to the simulated job first.");
        if (profiles.Copy(id).Jobs?["R2"] != "MCH")
            throw new InvalidOperationException("Preview replaced the planned R2 job.");
        return;
    }
    if (scenario == Scenario.UnknownAction)
    {
        Capture("Action-unknown");
        if (Renderer.HasIcon("Tactician") || !Renderer.HasColour(Kit.Warning, 880, 1370, 178, 410))
            throw new InvalidOperationException("Unknown actions should show a warning and no unrelated icon.");
        return;
    }
    if (scenario == Scenario.Picker)
    {
        var original = Exchange.Write(profiles.Copy(id));
        Click(901, 319);
        Capture("Action-disabled");
        Click(901, 319);
        Click(1010, 225);
        Capture("Action-picker");
        if (!Renderer.HasIcon("Tactician", 3) || !Renderer.HasIcon("Dismantle") || Renderer.HasIcon("Feint"))
            throw new InvalidOperationException("The selected action, search and results must show the current job's icons.");
        if (!Renderer.HasColour(Kit.Ink, 973, 987, 255, 269))
            throw new InvalidOperationException("The active job needs a visible selection mark.");
        playerLevel = 50;
        Frame();
        Frame();
        Click(1090, 262);
        if (!Renderer.HasIcon("Dismantle"))
            throw new InvalidOperationException("The higher-level position must remain available for group planning.");
        playerLevel = 100;
        Frame();
        Frame();
        if (!Renderer.HasColour(Kit.Ink, 973, 987, 255, 269))
            throw new InvalidOperationException("The job lock must be visible when the two scopes coincide.");
        playerLevel = 50;
        Frame();
        if (Renderer.HasIcon("Dismantle"))
            throw new InvalidOperationException("Lowering the level again must keep My job active.");
        playerLevel = 100;
        Frame();
        TypeText("Feint");
        Key(ImGuiKey.Enter);
        Capture("Action-empty");
        if (Renderer.HasIcon("Feint") || Renderer.HasIcon("Dismantle") || !Renderer.HasIcon("Tactician"))
            throw new InvalidOperationException("An empty result must preserve the previous action.");
        Click(1285, 294);
        Frame();
        if (!Renderer.HasIcon("Dismantle"))
            throw new InvalidOperationException("Clearing an empty search must bring back the matching actions.");
        TypeText("Feint");
        if (Renderer.HasIcon("Dismantle"))
            throw new InvalidOperationException("Clearing the query must put focus back in search.");
        Key(ImGuiKey.Escape);
        Click(1010, 225);
        TypeText("dIsM");
        Capture("Action-search");
        if (!Renderer.HasIcon("Dismantle", 2))
            throw new InvalidOperationException("The active result and search field should both show Dismantle.");
        Key(ImGuiKey.Enter);
        Capture("Action-picked");
        if (!Renderer.HasIcon("Dismantle", 2) || Renderer.HasIcon("Tactician"))
            throw new InvalidOperationException("The new action icon must appear on the field and the inline preview.");
        Click(1018, 475);
        if (window.Preview?.Name != "Dismantle")
            throw new InvalidOperationException("The job-locked picker failed to search and select Dismantle.");
        Click(1018, 475);
        Click(1010, 225);
        Frame();
        Key(ImGuiKey.DownArrow);
        Capture("Action-nav-down");
        Key(ImGuiKey.Enter);
        if (!Renderer.HasIcon("Tactician", 2) || Renderer.HasIcon("Dismantle"))
            throw new InvalidOperationException("Down and Enter must select the next matching action.");
        Click(1010, 225);
        playerJob = "GNB";
        playerLevel = 90;
        Capture("Action-switch");
        Click(1090, 246);
        Capture("Action-party");
        if (!Renderer.HasIcon("Dismantle") || Renderer.HasIcon("Nebula"))
            throw new InvalidOperationException("Choosing the assigned position should show the party member's actions.");
        if (!Renderer.HasColour(Kit.Ink, 1070, 1095, 253, 270))
            throw new InvalidOperationException("The selected scope mark must follow the position.");
        Click(1150, 250);
        Frame();
        for (int i = 0; i < 10; i++)
            Key(ImGuiKey.DownArrow);
        Frame();
        var scrolled = new ActionFilter(null, 100).Search("");
        if (!Renderer.HasIcon(scrolled[10].Name, 2))
            throw new InvalidOperationException("Keyboard focus and the visible results must scroll together.");
        TypeText("Feint");
        Capture("Action-all");
        if (!Renderer.HasIcon("Feint", 2))
            throw new InvalidOperationException("The explicit group override must make other jobs searchable.");
        playerJob = "DRK";
        Frame();
        Frame();
        if (Renderer.HasIcon("Feint"))
            throw new InvalidOperationException("Changing jobs must restore the lock even after a group override.");
        playerJob = "GNB";
        Key(ImGuiKey.Escape);
        Click(1010, 225);
        Frame();
        TypeText("nebula");
        Capture("Action-upgrade");
        if (!Renderer.HasIcon("Nebula") || Renderer.HasIcon("Great Nebula"))
            throw new InvalidOperationException("A class change must refresh the visible actions at the synced level.");
        playerLevel = 100;
        Frame();
        Frame();
        if (!Renderer.HasIcon("Great Nebula") || Renderer.HasIcon("Nebula"))
            throw new InvalidOperationException("Level changes must refresh the filtered results while the list is open.");
        Key(ImGuiKey.Escape);
        Click(1010, 225);
        Frame();
        TypeText("HoC");
        Capture("Action-initials");
        if (!Renderer.HasIcon("Heart of Corundum", 2))
            throw new InvalidOperationException("Initials must find the right action in the open picker.");
        Click(1070, 327);
        Frame();
        if (!Renderer.HasIcon("Heart of Corundum") || Renderer.HasIcon("Tactician"))
            throw new InvalidOperationException("Clicking a search result must update the unsaved action.");
        Click(1010, 225);
        Frame();
        Key(ImGuiKey.DownArrow);
        ImGui.GetIO().AddMousePosEvent(1067, 443);
        Capture("Action-focus");
        Key(ImGuiKey.Escape);
        if (original != Exchange.Write(profiles.Copy(id)) || raid.ProfileId != id)
            throw new InvalidOperationException("Searching or previewing an action changed a saved plan or active profile.");
        return;
    }
    Capture(name);
    if (name == "M9S")
    {
        if (!Renderer.HasColour(0xDE8DFF, 0, width * .4f) || !Renderer.HasColour(0x59BFFF, 0, width * .4f))
            throw new InvalidOperationException("The event names are missing the lilac wand or the blue sword.");
        if (width != 1402)
        {
            if (width == 920)
            {
                Click(152, 144);
                Click(526, 241);
                if (!Renderer.HasIcon("Tactician", 2))
                    throw new InvalidOperationException("The R2 chip must be clickable without scrolling at the minimum width.");
            }
            raid.Leave();
            playerJob = "GNB";
            playerLevel = 90;
            Frame();
            Frame();
            float field = width * .8f;
            Click(field, 224 * scale);
            Capture("Action-narrow");
            TypeText("nebula");
            Frame();
            if (!Renderer.HasIcon("Nebula", 2) || Renderer.HasIcon("Great Nebula"))
                throw new InvalidOperationException($"Job filtering outside a duty failed at {width}px and {scale} scale.");
            Key(ImGuiKey.Escape);
            playerJob = null;
            playerLevel = 0;
            Click(field, 224 * scale);
            Frame();
            TypeText("dismantle");
            Frame();
            if (!Renderer.HasIcon("Dismantle", 2))
                throw new InvalidOperationException("Missing player data should fall back to the planned job.");
            return;
        }
        var io = ImGui.GetIO();
        io.AddMousePosEvent(312, 212);
        Frame();
        io.AddMouseWheelEvent(0, -5);
        Frame();
        io.AddMousePosEvent(-1, -1);
        Click(1018, 475);
        if (window.Preview?.Name != "Tactician")
            throw new InvalidOperationException("The R2 chip did not open Tactician.");
        Click(1018, 475);
        Click(1115, 253);
        Click(1235, 28);
        Capture("Pending");
        Click(155, 217);
        Capture("Discard");
        if (!Renderer.HasColour(Kit.Warning, 14, 180, 504, 545))
            throw new InvalidOperationException("Row navigation discarded unapplied changes.");
        Click(202, 522);
        Click(1000, 317);
        Click(1235, 28);
        if (profiles.For(name).Single().Plan.Uses[2].OffsetMs != -2100)
            throw new InvalidOperationException("Applying and saving the offset failed.");
        Click(974, 388);
        Click(1105, 388);
        if (profiles.Display is not { Frame: true, ButtonTime: true, Popup: true })
            throw new InvalidOperationException("The time and pop-up options must be independent of the frame.");
        Capture("Settings");
        Click(1344, 317);
        Capture("Remove");
        if (!Renderer.HasColour(Kit.Warning, 14, 180, 504, 545))
            throw new InvalidOperationException("Removing a use needs confirmation.");
        Click(202, 522);
        Click(1344, 317);
        Click(273, 522);
        Capture("Removed");
        if (Renderer.HasColour(Kit.Warning, 14, 180, 504, 545))
            throw new InvalidOperationException("Removal confirmation did not close.");
        if (profiles.For(name).Single().Plan.Uses.Count != 4)
            throw new InvalidOperationException("A draft edit changed the active profile.");
        Click(155, 217);
        Capture("Half-Moon");
        Click(731, 26);
        Capture("Group");
        Click(902, 440);
        if (!profiles.Display.UseAct || raid.ProfileId != id)
            throw new InvalidOperationException("ACT opt-in should leave the confirmed profile intact.");
        Capture("ACT-Settings");
        Click(902, 440);
        if (profiles.Display.UseAct)
            throw new InvalidOperationException("ACT could not be turned off.");
        Click(1320, 84);
        Frame();
        Frame();
        TypeText("Friday");
        Click(940, 200);
        if (!Renderer.HasColour(Kit.Warning, 14, 180, 504, 545) || profiles.For(name).Count() != 1)
            throw new InvalidOperationException("Creating a profile bypassed the draft discard prompt.");
        Click(202, 522);
        Click(1015, 200);
        Click(995, 26);
        Capture("Import");
        Click(66, 197);
        TypeText("P1 00:12.600 M1 Feint");
        Click(269, 128);
        if (!SpinWait.SpinUntil(() =>
            {
                Frame();
                return Renderer.HasColour(0x76E0C8, 720, 875);
            }, 2000))
            throw new InvalidOperationException("Import preview did not finish in time.");
        Capture("Text");
        Click(785, 157);
        Frame();
        if (!Renderer.HasColour(Kit.Warning, 14, 180, 504, 545))
            throw new InvalidOperationException("Replacing the edited draft needs confirmation.");
        Click(294, 522);
        Capture("Draft");
        Click(1235, 28);
        if (profiles.For(name).Count() != 2 || profiles.For(name).Last().Plan.Uses.Single().Action != "Feint" ||
            raid.ProfileId != id)
            throw new InvalidOperationException("The draft must save separately without changing the active visit.");
        profiles.SetDisplay(new());
    }
    else
    {
        var active = raid.ProfileId;
        Click(920, 275);
        if (profiles.For(name).Count() != 2 || profiles.For(name).Last().Plan.Uses[0].Action != "Addle" ||
            profiles.For(name).First().Plan.Uses[0].Action != "Feint" || raid.ProfileId != active)
            throw new InvalidOperationException("Confirming Addle must keep the original and the current visit unchanged.");
        Capture("Copy");
    }
}

internal enum Scenario { Normal, Sync, WebSocket, ChangeDuringPick, NewProfile, DeleteProfile, MissingTarget, Picker, UnknownAction, PreviewJob, BugReport }
