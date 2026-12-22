using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using Tenpai.Logic;
using TableUI;
using TableUI.Logic;

namespace Tenpai.Game;

internal sealed unsafe class EmjReader
{
    private readonly Dictionary<string, Call> labels;
    private readonly string badge;
    private readonly HashSet<string> next = [];
    private readonly string[] winds, rounds;
    private Rivers history = new();
    private readonly Declarations declarations = new();
    private int? round;
    // Far enough in the past that "now minus it" cannot overflow.
    private const long Never = long.MinValue / 2;
    private long roundTried = Never;
    // The sheet's "Time remaining:" text; its number is a payload the plain text leaves out.
    private readonly string clock;
    private (int Seconds, long At)? clockRead;
    private long clockTried = Never;
    private bool clockLaidOut, rootLaidOut;
    private string? clockLayout;

    /// <summary>The digits shown near the timer's label at the last search, with their places: numbers only, for the log.</summary>
    public string ClockDigits { get; private set; } = "";
    // The letters of every text in the Emj sheet, so a counter's word ("Honba") is told in any client language.
    private readonly HashSet<string> sheetWords;

    /// <summary>The call names in the game's data are missing or repeated (a patch changed the sheet): nothing can be read safely.</summary>
    public bool Broken { get; }

    public EmjReader(IDataManager data)
    {
        var rows = data.GetExcelSheet<EmjAddon>();
        // A row a patch removed reads as no text, never as an error at load.
        string Label(uint id) => rows.GetRowOrDefault(id)?.Text.ExtractText().Trim() ?? "";
        badge = Label(13);
        // Rows 16-22 name the seven calls; 88 is another Pass, 25 and 98 the abortive draw.
        var built = CallLabels.Build(Enumerable.Range(16, 7).Select(i => Label((uint)i)).ToArray(),
            [(Label(88), Call.Pass), (Label(25), Call.Abort), (Label(98), Call.Abort)]);
        Broken = built == null;
        labels = built ?? new(StringComparer.OrdinalIgnoreCase);
        foreach (var row in new uint[] { 51, 64 })
            if (Label(row) is { Length: > 0 } word) next.Add(word);
        // The client's own words for East..North and for East 1..South 4, so the winds read in any language.
        winds = Enumerable.Range(3, 4).Select(i => Label((uint)i)).ToArray();
        rounds = Enumerable.Range(156, 8).Select(i => Label((uint)i)).ToArray();
        clock = Label(155);
        sheetWords = Readout.Labels(rows.Select(r => r.Text.ExtractText()));
    }

    /// <summary>
    /// The honba counter from the banner shown when a hand is dealt: text node 2 of component node 48 ("Honba 0" at
    /// path 48/2 in the live probe), one of the sheet's words and a number. Null when the banner is not on screen.
    /// </summary>
    public int? Honba(AtkUnitBase* addon)
    {
        var banner = addon->GetNodeById(48);
        if (Target.Visibility(banner) != true || (int)banner->Type < 1000) return null;
        var component = ((AtkComponentNode*)banner)->Component;
        if (component == null) return null;
        var node = component->UldManager.SearchNodeById(2);
        if (Target.Visibility(node) != true || node->Type != NodeType.Text) return null;
        var text = Plain(((AtkTextNode*)node)->NodeText.AsSpan());
        int cut = text.Length;
        while (cut > 0 && char.IsAsciiDigit(text[cut - 1])) cut--;
        if (cut == text.Length || cut == 0) return null;
        var word = new string(text[..cut].Where(char.IsLetter).ToArray());
        return word.Length > 0 && sheetWords.Contains(word) ? Readout.Number(text[cut..]) : null;
    }

    /// <summary>
    /// How the hand ended, in the game's own words, for the log: the result's heading (node 56, "Called Ron"), its points
    /// (nodes 95/3 and 95/4) and the call shown beside each player from the own seat on ("Ron!", "Tenpai!"). Only the sheet's
    /// words and numbers pass, so the winner's name (node 57) can never be in it. Null while no result shows.
    /// </summary>
    public string? Result(AtkUnitBase* addon)
    {
        if (Text(addon->GetNodeById(56)) is not { } heading) return null;
        var points = string.Join(", ", new[] { 3u, 4u }.Select(id => Text(Inner(addon->GetNodeById(95), id))).Where(t => t != null));
        var calls = Enumerable.Range(0, 4).Select(seat => Text(Inner(Inner(addon->GetNodeById((uint)(38 + 2 * seat)), 2), 3)) ?? "-");
        return $"{heading}{(points.Length > 0 ? $", {points}" : "")}; shown beside Players 1-4: {string.Join(" / ", calls)}";
    }

    // A shown text the log may carry, else null.
    private string? Text(AtkResNode* node) =>
        Target.Visibility(node) == true && node->Type == NodeType.Text && Plain(((AtkTextNode*)node)->NodeText.AsSpan()) is { Length: > 0 } shown
            ? Readout.Safe(shown, sheetWords) : null;

    // A node inside a component node; null when it isn't one or doesn't hold it.
    private static AtkResNode* Inner(AtkResNode* node, uint id)
    {
        if (node == null || (int)node->Type < 1000) return null;
        var component = ((AtkComponentNode*)node)->Component;
        return component == null ? null : component->UldManager.SearchNodeById(id);
    }

    public void Reset()
    {
        history = new();
        declarations.Reset();
        round = null;
        roundTried = Never;
        clockRead = null;
        clockTried = Never;
    }

    /// <summary>
    /// Seconds left on the turn timer, or null when it is not on screen. The timer is the "Time remaining:" label in the
    /// call-list component (node 104) and the number shown beside it. The table is searched at most once a second, or at
    /// once when <paramref name="fresh"/>; in between the last reading counts down.
    /// </summary>
    public int? TimeLeft(AtkUnitBase* addon, long now, bool fresh = false)
    {
        if (fresh || now - clockTried >= 1000)
        {
            clockTried = now;
            clockRead = ReadClock(addon) is { } s ? (s, now) : null;
        }
        return clockRead is { } read ? Math.Max(0, read.Seconds - (int)((now - read.At) / 1000)) : null;
    }

    /// <summary>
    /// Diagnostic, at most twice per session: every node of the call-list component (node 104) the first time it shows and
    /// the first time the timer's label is found there (path, type, shown, digits or a label's words, an image's part), so
    /// the log shows where the seconds are. Null when there is nothing new to log.
    /// </summary>
    public string? TakeClockLayout()
    {
        var layout = clockLayout;
        clockLayout = null;
        return layout;
    }

    private int? ReadClock(AtkUnitBase* addon)
    {
        var root = addon->GetNodeById(104);
        if (Target.Visibility(root) != true) { ClockDigits = "timer hidden"; return null; }
        List<(nint Node, string Path)> nodes = [];
        Collect(root, "104", 0, nodes, []);
        AtkResNode* label = null;
        List<(string Text, float X, float Y)> shown = [];
        foreach (var (pointer, _) in nodes)
        {
            var node = (AtkResNode*)pointer;
            if (Target.Visibility(node) != true || Shown(node) is not { } text) continue;
            if (label == null && node->Type == NodeType.Text && Clock.IsLabel(text, clock)) label = node;
            else shown.Add((text, node->ScreenX, node->ScreenY));
        }
        // Once when the component first shows, and once more when the label is first found there.
        if (label != null ? !clockLaidOut : !rootLaidOut)
        {
            rootLaidOut = true;
            clockLaidOut |= label != null;
            clockLayout = (label != null ? "label found: " : "label not found: ") + Layout(nodes);
        }
        if (label == null) { ClockDigits = "no label"; return null; }
        ClockDigits = string.Join(" ", shown.Where(s => s.Text.Length > 0 && s.Text.All(c => char.IsAsciiDigit(c) || c == ':'))
            .Select(s => $"'{s.Text}'@{s.X - label->ScreenX:0},{s.Y - label->ScreenY:0}"));
        float width = Target.Read(root).Size.X, scale = width > 0 && root->Width > 0 ? width / root->Width : 1;
        return Clock.Seconds(Shown(label) ?? "", clock) ??
            Clock.Nearest(shown, label->ScreenX, label->ScreenY, scale);
    }

    /// <summary>
    /// How a river tile is drawn besides its face: every shown node of its slot by its path, with an image's part and the colours
    /// it is multiplied by, has added and is faded with. The face's own part is left out: it may differ by the tile.
    /// </summary>
    public static string Look(AtkUnitBase* addon, int seat, int slot)
    {
        List<(nint Node, string Path)> nodes = [];
        Collect(addon->GetNodeById(Faces.Clone(River(seat), slot)), "", 0, nodes, []);
        List<string> look = [];
        foreach (var (pointer, path) in nodes)
        {
            var node = (AtkResNode*)pointer;
            if (!node->IsVisible()) continue;
            look.Add($"{path}{(node->Type == NodeType.Image && Target.Icon(node) == 0 ? $" part {((AtkImageNode*)node)->PartId}" : "")} x{node->MultiplyRed},{node->MultiplyGreen},{node->MultiplyBlue}"
                + $" +{node->AddRed},{node->AddGreen},{node->AddBlue} a{node->Color.A}");
        }
        return string.Join(" ", look);
    }

    // The node and every node of the components under it, each once, with its path of node ids.
    private static void Collect(AtkResNode* node, string path, int depth, List<(nint, string)> into, HashSet<nint> seen)
    {
        if (node == null || into.Count >= 200 || !seen.Add((nint)node)) return;
        into.Add(((nint)node, path));
        if ((int)node->Type < 1000 || depth >= 4) return;
        var component = ((AtkComponentNode*)node)->Component;
        if (component == null || component->UldManager.NodeList == null) return;
        for (int i = 0; i < Math.Min(256, (int)component->UldManager.NodeListCount); i++)
        {
            var child = component->UldManager.NodeList[i];
            if (child != null) Collect(child, $"{path}/{child->NodeId}", depth + 1, into, seen);
        }
    }

    // What a text or counter node shows, without the game's formatting codes; null for any other node.
    private static string? Shown(AtkResNode* node) => node->Type switch
    {
        NodeType.Text => Plain(((AtkTextNode*)node)->NodeText.AsSpan()),
        NodeType.Counter => ((AtkCounterNode*)node)->NodeText.ToString().Trim(),
        _ => null,
    };

    private string Layout(List<(nint Node, string Path)> nodes)
    {
        var text = new System.Text.StringBuilder();
        foreach (var (pointer, path) in nodes)
        {
            var node = (AtkResNode*)pointer;
            text.Append($"#{path} {node->Type} {(Target.Visibility(node) == true ? "shown" : "hidden")}");
            if (Shown(node) is { } value) text.Append($" '{Loggable(value)}'");
            else if (node->Type == NodeType.Image) text.Append($" part {((AtkImageNode*)node)->PartId}");
            text.Append($" @{node->ScreenX:0},{node->ScreenY:0}; ");
        }
        return text.ToString();
    }

    // Only digits and marks, or one of the game's own labels; anything else by its length, so no name is ever logged.
    private string Loggable(string value) =>
        !value.Any(char.IsLetter) || Clock.IsLabel(value, clock) || labels.ContainsKey(value) ? value : $"(text, {value.Length} chars)";

    // The round label sits somewhere on the table; search for it at most every two seconds until found.
    private int RoundWind(AtkUnitBase* addon, long now)
    {
        if (round == null && now - roundTried >= 2000)
        {
            roundTried = now;
            int found = Faces.Find(addon->RootNode, rounds, 2000);
            if (found >= 0) round = found / 4;
        }
        return round ?? 0;
    }

    public static int State(AtkUnitBase* addon)
    {
        if (addon->AtkValues == null || addon->AtkValuesCount < 1) return -1;
        var state = addon->AtkValues[0];
        return state.Type is AtkValueType.Int or AtkValueType.UInt ? state.Int : -1;
    }

    // Text without the game's formatting codes, so a styled label still matches the sheet.
    private static string Plain(ReadOnlySpan<byte> bytes) => new ReadOnlySeStringSpan(bytes).ExtractText().Trim();

    private Call Label(ReadOnlySpan<byte> bytes) => labels.GetValueOrDefault(Plain(bytes));

    // The buttons of a prompt are consecutive strings from value 7; the position in that run is the option number.
    private Call[] Options(AtkUnitBase* addon)
    {
        List<Call> result = [];
        for (int i = 7; i < addon->AtkValuesCount && i < 15; i++)
        {
            var value = addon->AtkValues[i];
            if (value.Type is not (AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString) ||
                value.String.Value == null) break;
            var bytes = value.String.AsSpan();
            if (Plain(bytes).Length == 0) break;
            result.Add(Label(bytes));
        }
        return result.ToArray();
    }

    private static AtkComponentList* ActionList(AtkUnitBase* addon)
    {
        var node = addon->GetNodeById(104);
        if (Target.Visibility(node) != true || (int)node->Type < 1000) return null;
        var component = ((AtkComponentNode*)node)->Component;
        if (component == null) return null;
        var listNode = component->UldManager.SearchNodeById(3);
        if (Target.Visibility(listNode) != true || (int)listNode->Type < 1000) return null;
        var list = listNode->GetAsAtkComponentList();
        return list != null && list->GetItemCount() is > 0 and <= 8 && !list->IsUpdatePending ? list : null;
    }

    private Call[] ListOptions(AtkComponentList* list)
    {
        var result = new Call[list->GetItemCount()];
        for (int i = 0; i < result.Length; i++) result[i] = Label(list->GetItemLabel(i).AsSpan());
        return result;
    }

    // The first tile of a seat's river.
    private static uint River(int seat) => (uint)(118 + 3 * seat);

    private static int[][] Slots(AtkUnitBase* addon, uint first, int count)
    {
        List<int[]> result = [];
        for (int i = 0; i < count; i++)
        {
            var node = addon->GetNodeById(Faces.Clone(first, i));
            if (node == null || !node->IsVisible()) break;
            result.Add(Faces.Tiles(node));
        }
        return result.ToArray();
    }

    /// <summary>Copies everything the advice needs from the addon. Call on the framework thread only.</summary>
    public Reading Gather(AtkUnitBase* addon, int state, long now)
    {
        var rivers = new int[4][][];
        for (int seat = 0; seat < 4; seat++) rivers[seat] = Slots(addon, River(seat), 25);
        var list = ActionList(addon);
        int offered = history.Update(rivers.Select(Board.River).ToArray(), now, asking: list != null);

        var melds = new int[4][][];
        var riichi = new bool[4];
        for (int seat = 0; seat < 4; seat++)
        {
            melds[seat] = Enumerable.Range(0, 4)
                .Select(i => Faces.Tiles(addon->GetNodeById(Faces.Clone((uint)(112 + seat), i))))
                .Where(m => m.Length > 0).ToArray();
            riichi[seat] = Faces.Riichi(addon->GetNodeById((uint)(38 + seat * 2)), badge);
        }

        var declared = declarations.Update(rivers, riichi);

        var options = Options(addon);
        var listed = list != null ? ListOptions(list) : [];
        if (list != null) options = Board.OnOffer(options, listed);
        var slots = Faces.Hand(addon, out int[] raised, out string raise);
        return new Reading
        {
            State = state,
            // The chi and kan variant pickers. Only a picker that is positively on screen stops the reading.
            Picker = Target.Visibility(addon->GetNodeById(52)) == true || Target.Visibility(addon->GetNodeById(53)) == true,
            Popup = list != null,
            Slots = slots,
            Options = options,
            Listed = listed,
            Rivers = rivers,
            Melds = melds,
            Riichi = riichi,
            Declared = declared,
            Dora = Faces.Tiles(addon->GetNodeById(21)),
            Offered = offered,
            Raised = raised,
            Raise = raise,
            SeatWind = Faces.Find(addon->GetNodeById(38), winds),
            RoundWind = RoundWind(addon, now),
        };
    }

    public bool ActionReady(AtkUnitBase* addon, Situation turn, Decision plan)
    {
        var list = ActionList(addon);
        if (list == null || list->GetItemCount() != turn.Options.Length ||
            list->IsUpdatePending || list->IsScrollRefreshPending) return false;
        Span<Call> displayed = stackalloc Call[turn.Options.Length];
        for (int i = 0; i < displayed.Length; i++)
        {
            if (!list->IsItemVisible(i, false)) return false;
            displayed[i] = Label(list->GetItemLabel(i).AsSpan());
        }
        return plan.Matches(turn, displayed) && !list->GetItemDisabledState(plan.Option);
    }

    /// <summary>The on-screen line of call <paramref name="index"/> in the call list; not valid when it is not drawn.</summary>
    public static Target OptionTarget(AtkUnitBase* addon, int index)
    {
        var list = ActionList(addon);
        if (list == null || index < 0 || index >= list->GetItemCount() || !list->IsItemVisible(index, false) ||
            list->VirtualTable == null || list->VirtualTable->GetItemRenderer == null) return default;
        var renderer = list->GetItemRenderer(index);
        // A recycled line may still show another call.
        if (renderer == null || renderer->ListItemIndex != index || renderer->OwnerNode == null) return default;
        return Target.Read((AtkResNode*)renderer->OwnerNode);
    }

    public bool NextButton(AtkUnitBase* addon)
    {
        var node = addon->GetNodeById(97);
        if (!Target.Read(node).Valid) return false;
        var button = node->GetAsAtkComponentButton();
        return button != null && button->ButtonTextNode != null &&
            next.Contains(button->ButtonTextNode->NodeText.ToString().Trim()) && Click(addon, node);
    }

    /// <summary>
    /// In the chi picker (node 52), clicks the one button showing exactly the chosen sequence (or its two hand tiles).
    /// Fails when no button or more than one matches.
    /// </summary>
    public bool PickSequence(AtkUnitBase* addon, int low, int offered)
    {
        var picker = addon->GetNodeById(52);
        if (Target.Visibility(picker) != true) return false;
        int[] sequence = [low, low + 1, low + 2];
        int[] held = sequence.Where(t => t != offered).ToArray();
        List<nint> matches = [];
        var child = picker->ChildNode;
        for (int i = 0; child != null && i < 32; i++, child = child->PrevSiblingNode)
        {
            if ((int)child->Type < 1000 || !Target.Read(child).Valid || child->GetAsAtkComponentButton() == null) continue;
            var tiles = Faces.Tiles(child).Order().ToArray();
            if (tiles.SequenceEqual(sequence) || tiles.SequenceEqual(held)) matches.Add((nint)child);
        }
        return matches.Count == 1 && Click(addon, (AtkResNode*)matches[0]);
    }

    // A real click on an enabled button of this addon, through the event it registered.
    private static bool Click(AtkUnitBase* addon, AtkResNode* node)
    {
        var button = node->GetAsAtkComponentButton();
        if (button == null || button->OwnerNode == null || !button->IsEnabled) return false;
        var evt = node->AtkEventManager.Event;
        for (int i = 0; i < 32 && evt != null; i++, evt = evt->NextEvent)
        {
            if (evt->State.EventType != AtkEventType.ButtonClick || evt->Listener != &addon->AtkEventListener) continue;
            var data = stackalloc AtkEventData[1];
            data[0] = default;
            evt->Listener->ReceiveEvent(AtkEventType.ButtonClick, (int)evt->Param, evt, data);
            return true;
        }
        return false;
    }
}
