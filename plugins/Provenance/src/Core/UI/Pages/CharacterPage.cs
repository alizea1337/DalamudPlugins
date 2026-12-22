using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Text;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.UI.Pages;

/// <summary>
/// What the character brings to a run: levels, the gearset each job would use with its stats, and the
/// master books and folklore tomes that unlock recipes and legendary nodes. Read on "Check character".
/// </summary>
internal sealed partial class CharacterPage : Page
{
    private const float TileHeight = 156f;
    private readonly HashSet<uint> expanded = new();
    /// <summary>What the last "add to order" did, per book section, shown under its heading for a while.</summary>
    private readonly Dictionary<string, (string Text, bool Problem, DateTime At)> addNotes = new();
    private static readonly TimeSpan NoteFor = TimeSpan.FromSeconds(30);
    /// <summary>Size of the round add button at the end of each book row (before scaling).</summary>
    private const float AddButton = 28;
    private readonly MateriaHelper materia = new();
    private bool checking;
    private string? error;
    /// <summary>When <see cref="error"/> was given, and for which character: a later check of any kind, or another character, clears it.</summary>
    private DateTime errorAt;
    private ulong errorFor;

    public CharacterPage(CoreContext core) : base(core) { }

    public override string Title => L("Character");
    public override FontAwesomeIcon Icon => FontAwesomeIcon.User;

    public override (string Text, Vector4 Color)? Status
    {
        get
        {
            if (!Services.ClientState.IsLoggedIn) return (L("Log in to check your character"), Palette.TextFaint);
            var p = Plans.Profile;
            return p == null ? (L("Not checked yet"), Palette.Warn) : (L($"Checked {Words.Ago(p.CheckedAtUtc)}"), Palette.Accent);
        }
    }

    public override IEnumerable<FooterAction> Actions
    {
        get
        {
            var ready = Services.ClientState.IsLoggedIn && Plans.Catalog != null && !checking;
            yield return new FooterAction(checking ? L("Checking") : L("Check character"), Ui.Kind.Primary, FontAwesomeIcon.UserCheck, Check,
                Enabled: ready, Tooltip: !Services.ClientState.IsLoggedIn ? L("Log in first") : Plans.Catalog == null ? L("Still reading game data") : null);
        }
    }

    /// <summary>A check is under way (the tour's character step shows it too).</summary>
    internal bool Checking => checking;

    /// <summary>Why the last check didn't work, or null.</summary>
    internal string? CheckError => error;

    /// <summary>Reads the character on the framework thread: gearsets, stats, books.</summary>
    internal void Check()
    {
        checking = true;
        error = null;
        // Game memory is read on the framework thread.
        Services.Framework.RunOnFrameworkThread(() =>
        {
            try
            {
                if (Plans.CheckCharacter() == null) SetError(L("The character isn't fully loaded yet. Try again in a moment."));
            }
            catch (Exception e)
            {
                Services.Log.Error(e, "Character check failed");
                SetError(L($"The check failed: {e.Message}"));
            }
            finally
            {
                checking = false;
            }
        });
    }

    /// <summary>Framework thread (inside <see cref="Check"/>): the reason, with the moment and the character it is about.</summary>
    private void SetError(string text)
    {
        errorAt = DateTime.UtcNow;
        errorFor = Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;
        error = text;
    }

    /// <summary>
    /// A failed check's reason stays only while it is still true: once a later check (the automatic one after a login or a
    /// job change, or a run's) has read the character, or another character is logged in, it goes.
    /// </summary>
    private void DropStaleError(CharacterProfile? p)
    {
        if (error == null) return;
        var who = Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;
        if (who != errorFor || p != null && p.CheckedAtUtc > errorAt) error = null;
    }

    /// <summary>The part the page shows before the character is checked; its settings point the search there meanwhile.</summary>
    internal static Ui.SettingRef NotChecked => new(L("The character isn't checked yet"));

    public override void Draw()
    {
        var s = Ui.S;
        var p = Plans.Profile;
        var catalog = Plans.Catalog;
        DropStaleError(p);

        if (Ui.Collecting)
        {
            // Read unseen by the search: the food and medicine pickers are this page's settings. Until the character
            // is checked they don't show; picking one then points at the part that says so.
            using (Ui.Reveal(p != null && catalog != null, NotChecked, L("Shows once your character has been checked.")))
            {
                ConsumableRow(Discipline.Hand);
                ConsumableRow(Discipline.Land);
                materia.Draw(p, Plans, Config);
            }
            return;
        }

        if (p == null)
        {
            using var waiting = Ui.Anchor(NotChecked);
            Ui.Heading(L("Your character"), L("Check your character to read its gearsets, crafting and gathering stats, master books and folklore tomes. The plan uses them to tell which recipes and legendary nodes are open to you."));
            ImGui.Dummy(new Vector2(0, 4 * s));
            if (error != null) Ui.Wrapped(error, Palette.Danger);
            if (Services.ClientState.IsLoggedIn && catalog != null && Ui.Button(checking ? L("Checking") : L("Check character"), Ui.Kind.Primary, FontAwesomeIcon.UserCheck, enabled: !checking, id: "##checkinline")) Check();
            return;
        }

        Ui.Heading(p.World.Length > 0 ? L($"{p.Name} of {p.World}") : p.Name, L($"Checked {Words.Ago(p.CheckedAtUtc)}, and again by itself shortly after every job change. Each job shows its highest item level gearset, the one a run would equip."));
        if (error != null) Ui.Wrapped(error, Palette.Danger);
        if (p.Note != null)
        {
            Ui.Icon(FontAwesomeIcon.InfoCircle, Palette.Warn, small: true);
            ImGui.SameLine(0, 8 * s);
            Ui.Wrapped(p.Note, Palette.Warn);
        }
        ImGui.Dummy(new Vector2(0, 4 * s));

        SectionTitle(L("Crafters"));
        ConsumableRow(Discipline.Hand);
        Grid(ClassJobs.Crafters, 4, p);
        SectionTitle(L("Gatherers"));
        ConsumableRow(Discipline.Land);
        Grid(ClassJobs.Gatherers, 3, p);
        materia.Draw(p, Plans, Config);

        if (Context.ClassUnlocker is { Shows: true } unlocker)
        {
            SectionTitle(L("Unlock classes"));
            unlocker.Draw();
        }
        if (catalog == null) return;
        DrawHeldItems(catalog);
        DrawGuildQuests(p, catalog);
        var missingBooks = ClassJobs.Crafters.ToDictionary(job => job, job =>
            catalog.MasterBooks.Where(b => b.Job.HasValue && (uint)b.Job.Value + 8 == job && !p.MasterBooks.Contains(b.Id)).Select(b => (b.ItemId, b.Name)).ToList());
        BookSectionTitle(L("Master books"), "master", missingBooks.Values.SelectMany(l => l.Select(b => b.ItemId)).ToList());
        Ui.Wrapped(L("Master recipes can only be crafted once their book is learned."), Palette.TextMuted);
        AddNote("master");
        foreach (var job in ClassJobs.Crafters)
        {
            var books = catalog.MasterBooks.Where(b => b.Job.HasValue && (uint)b.Job.Value + 8 == job).ToList();
            BookRow(job, books.Select(b => b.Name).ToList(), books.Count - missingBooks[job].Count, missingBooks[job], "master");
        }
        ImGui.Dummy(new Vector2(0, 6 * s));
        var missingTomes = ClassJobs.Gatherers.ToDictionary(job => job, job =>
            catalog.FolkloreTomes.Where(t => t.ClassJobId == job && !p.FolkloreTomes.Contains(t.ItemId)).Select(t => (t.ItemId, t.Name)).ToList());
        BookSectionTitle(L("Folklore tomes"), "folklore", missingTomes.Values.SelectMany(l => l.Select(t => t.ItemId)).ToList());
        Ui.Wrapped(L("Legendary nodes and some fishing holes only appear once their tome is read."), Palette.TextMuted);
        AddNote("folklore");
        foreach (var job in ClassJobs.Gatherers)
        {
            var tomes = catalog.FolkloreTomes.Where(t => t.ClassJobId == job).ToList();
            BookRow(job, tomes.Select(t => t.Name).ToList(), tomes.Count - missingTomes[job].Count, missingTomes[job], "folklore");
        }
    }

    /// <summary>The order lines that are books (by item id), so rows can say what's already on it.</summary>
    private HashSet<uint> Ordered() => Config.Order.Lines.Where(l => l.Quantity > 0).Select(l => l.ItemId).ToHashSet();

    /// <summary>
    /// A book section's heading with a quiet "Add all missing" on the right, lined up with the rows' round add
    /// buttons (the end of the link text against the right edge of their icons).
    /// </summary>
    private void BookSectionTitle(string title, string section, IReadOnlyList<uint> missing)
    {
        var s = Ui.S;
        ImGui.Dummy(new Vector2(0, 2 * s));
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        float titleH;
        using (Ui.F.Strong.Push())
        {
            Ui.Text(title);
            titleH = ImGui.GetTextLineHeight();
        }
        var ordered = Ordered();
        var toAdd = missing.Where(id => !ordered.Contains(id)).ToList();
        if (toAdd.Count == 0) return;
        var after = ImGui.GetCursorScreenPos();
        var label = L("Add all missing");
        var size = Ui.LinkButtonSize(label, FontAwesomeIcon.Plus);
        var iconInset = (AddButton * s - Ui.IconSize(FontAwesomeIcon.Plus).X) / 2;
        // The link's text ends 10 px inside its box: line that end up with the right edge of the rows' plus icons.
        var right = start.X + width - iconInset + 10 * s;
        ImGui.SetCursorScreenPos(new Vector2(right - size.X, start.Y + (titleH - size.Y) / 2));
        if (Ui.LinkButton(label, Palette.Accent, FontAwesomeIcon.Plus,
                section == "master"
                    ? L($"Puts the {toAdd.Count} missing master books on the order. The run earns the scrips with collectables, buys them and reads them.")
                    : L($"Puts the {toAdd.Count} missing folklore tomes on the order. The run earns the scrips with collectables, buys them and reads them."),
                "##addall" + section))
            AddBooks(toAdd, section);
        ImGui.SetCursorScreenPos(after);
    }

    /// <summary>The last add's result under a section's heading, for half a minute.</summary>
    private void AddNote(string section)
    {
        if (!addNotes.TryGetValue(section, out var note)) return;
        if (DateTime.UtcNow - note.At > NoteFor) { addNotes.Remove(section); return; }
        ImGui.Dummy(new Vector2(0, 2 * Ui.S));
        Ui.Wrapped(note.Text, note.Problem ? Palette.Warn : Palette.Accent);
    }

    /// <summary>
    /// Puts books on the order (one each), leaving out those already on it and those a run can't get by itself,
    /// and says which were left out and why.
    /// </summary>
    private void AddBooks(IReadOnlyList<uint> items, string section)
    {
        var catalog = Plans.Catalog;
        if (catalog == null) return;
        var ordered = Ordered();
        var added = new List<uint>();
        var skipped = new List<string>();
        foreach (var id in items.Distinct())
        {
            if (ordered.Contains(id)) continue;
            if (Plans.BookBlocker(id) is { } why) { skipped.Add($"{catalog.ItemName(id)} ({why})"); continue; }
            Config.Order.Add(id, 1, 0, false);
            added.Add(id);
        }
        if (added.Count > 0)
        {
            Config.Save();
            Plans.Invalidate();
        }
        var text = added.Count switch
        {
            0 => L("Nothing added."),
            1 => L($"Added {catalog.ItemName(added[0])} to the order."),
            _ => L($"Added {added.Count} books to the order."),
        };
        if (skipped.Count > 0)
        {
            var list = string.Join("; ", skipped.Take(6));
            text += skipped.Count > 6 ? L($" Left out {skipped.Count}, which a run can't get: {list}; and {skipped.Count - 6} more.") : L($" Left out {skipped.Count}, which a run can't get: {list}.");
        }
        addNotes[section] = (text, added.Count == 0 || skipped.Count > 0, DateTime.UtcNow);
    }

    /// <summary>Narrowest a job tile gets before the grid drops to fewer columns (8 crafters: 4, then 2).</summary>
    private const float MinTileWidth = 190f;

    /// <summary>
    /// Items in the bags reserved for an activity (a levequest's hand-in, a relic's components), one row per activity with
    /// what it holds and a button that lets the others use them again. Shows only while something is held.
    /// </summary>
    private void DrawHeldItems(Data.GameCatalog catalog)
    {
        var book = Context.Reservations.Current;
        if (book.Empty) return;
        var s = Ui.S;
        SectionTitle(L("Held items"));
        Ui.Wrapped(L("Items in your bags kept for one activity: other activities don't craft with them, use, reduce, sell or hand them in."), Palette.TextMuted);
        string? release = null;
        foreach (var owner in book.Owners())
        {
            var name = Context.Reservations.NameOf(owner);
            var entries = book.Entries.Where(e => e.Owner == owner).ToList();
            var label = L("Release");
            var at = Ui.ListRow(RowLead.Of(FontAwesomeIcon.Lock), name, actions: Ui.ButtonWidth(label, FontAwesomeIcon.Unlock));
            Ui.AtRowEnd(at, () =>
            {
                ImGui.SetCursorScreenPos(ImGui.GetCursorScreenPos() - new Vector2(0, 2 * s));
                if (Ui.Button(label, Ui.Kind.Secondary, FontAwesomeIcon.Unlock,
                        tooltip: L($"Lets other activities use these items again. {name} may then be short of them."), id: "##release" + owner))
                    release = owner;
            });
            ImGui.Indent(44 * s);
            foreach (var e in entries)
                Ui.ItemLine(catalog.ItemIcon(e.ItemId),
                    e.Collectable ? L($"{e.Count}× {catalog.ItemName(e.ItemId)} (collectable)")
                    : e.Hq ? L($"{e.Count}× {catalog.ItemName(e.ItemId)} (HQ)")
                    : L($"{e.Count}× {catalog.ItemName(e.ItemId)}"));
            ImGui.Unindent(44 * s);
        }
        if (release != null) Context.Reservations.Release(release);
        ImGui.Dummy(new Vector2(0, 4 * s));
    }

    private static void SectionTitle(string text)
    {
        ImGui.Dummy(new Vector2(0, 2 * Ui.S));
        using (Ui.F.Strong.Push()) Ui.Text(text);
    }

    private void Grid(uint[] jobs, int columns, CharacterProfile p)
    {
        var s = Ui.S;
        var gap = 12 * s;
        var avail = ImGui.GetContentRegionAvail().X;
        while (columns > 1 && (avail - gap * (columns - 1)) / columns < MinTileWidth * s)
            columns = columns % 2 == 0 && columns > 2 ? columns / 2 : columns - 1;
        var w = (avail - gap * (columns - 1)) / columns;
        var h = TileHeight * s;
        var origin = ImGui.GetCursorScreenPos();
        for (var i = 0; i < jobs.Length; i++)
        {
            var pos = origin + new Vector2((i % columns) * (w + gap), (i / columns) * (h + gap));
            var js = p.Job(jobs[i]);
            Tile(jobs[i], js, pos, w, h, js == null ? null : ConsumableBonus(ClassJobs.Of(jobs[i]), js.Stats));
        }
        var rows = (jobs.Length + columns - 1) / columns;
        ImGui.SetCursorScreenPos(origin);
        ImGui.Dummy(new Vector2(avail, rows * h + (rows - 1) * gap + 10 * s));
    }

    private static void Tile(uint job, JobStats? js, Vector2 pos, float w, float h, int[]? bonus)
    {
        var s = Ui.S;
        var dl = ImGui.GetWindowDrawList();
        var color = Palette.ClassJobColor(job);
        dl.AddRectFilled(pos, pos + new Vector2(w, h), Palette.U32(Palette.Surface), Ui.CardRadius * s);
        // A short stripe in the job's colour marks the tile without tinting the whole card.
        dl.AddRectFilled(pos + new Vector2(14 * s, 0), pos + new Vector2(54 * s, 3 * s), Palette.U32(color), 2 * s);

        var pad = 14 * s;
        var x = pos.X + pad;
        var y = pos.Y + 14 * s;
        using (Ui.F.Strong.Push())
        {
            JobIcons.Draw(dl, job, new Vector2(x + 10 * s, y + ImGui.GetTextLineHeight() / 2), 20 * s);
            dl.AddText(new Vector2(x + 26 * s, y), Palette.U32(color), ClassJobs.Abbreviation(job));
        }
        var level = js?.Level ?? 0;
        var levelText = level > 0 ? L($"level {level}") : L("not unlocked");
        float lw;
        using (Ui.F.Small.Push())
        {
            lw = ImGui.CalcTextSize(levelText).X;
            dl.AddText(new Vector2(pos.X + w - pad - lw, y + 2 * s), Palette.U32(level > 0 ? Palette.TextMuted : Palette.TextFaint), levelText);
        }

        y += 24 * s;
        if (js == null || js.Source == StatSource.None)
        {
            using (Ui.F.Small.Push())
                dl.AddText(ImGui.GetFont(), ImGui.GetFontSize(), new Vector2(x, y), Palette.U32(Palette.TextFaint), level > 0 ? L("No gearset saved for this job.") : "", w - pad * 2);
            return;
        }

        using (Ui.F.Small.Push())
        {
            var set = js.GearsetName.Length > 0 ? js.GearsetName : L($"Gearset {js.GearsetNumber}");
            var label = L($"{set}, item level {js.ItemLevel}");
            while (label.Length > 4 && ImGui.CalcTextSize(label).X > w - pad * 2) label = label[..^2] + "…";
            dl.AddText(new Vector2(x, y), Palette.U32(Palette.TextMuted), label);
        }

        y += 22 * s;
        var d = ClassJobs.Of(job);
        for (var i = 0; i < 3; i++)
        {
            var name = ClassJobs.StatName(d, i);
            var value = js.Stats.Length > i ? js.Stats[i].ToString("N0") : "–";
            dl.AddText(new Vector2(x, y), Palette.U32(Palette.TextMuted), name);
            // What the chosen food and medicine add, in brackets after the value.
            var extra = bonus != null && bonus[i] > 0 ? $" (+{bonus[i]:N0})" : "";
            var ew = extra.Length > 0 ? ImGui.CalcTextSize(extra).X : 0;
            if (extra.Length > 0)
                dl.AddText(new Vector2(pos.X + w - pad - ew, y), Palette.U32(Palette.Accent), extra);
            using (Ui.F.Strong.Push())
            {
                var vw = ImGui.CalcTextSize(value).X;
                dl.AddText(new Vector2(pos.X + w - pad - ew - vw, y), Palette.U32(Palette.Text), value);
            }
            y += 20 * s;
        }

        // Footer: how the numbers were found, plus specialist / Manipulation.
        var (srcText, srcColor, srcTip) = js.Source switch
        {
            StatSource.Measured => (L("measured"), Palette.Accent, L("Read from the game while on this job in this gearset.")),
            StatSource.GearAndBase => (L("from gearset"), Palette.TextMuted, L("Gearset items and materia plus base stats measured on another job at the same level.")),
            _ => (L("gear only"), Palette.Warn, L("Gear and materia only. Check again while on any job of this kind at this level to add base stats.")),
        };
        ImGui.SetCursorScreenPos(new Vector2(x, pos.Y + h - 30 * s));
        Ui.Chip(srcText, srcColor);
        Ui.Tooltip(srcTip);
        if (js.Specialist) { ImGui.SameLine(0, 6 * s); Ui.Chip(L("specialist"), Palette.Accent); }
        if (ClassJobs.IsCrafter(job) && !js.Manipulation && level > 0)
        {
            ImGui.SameLine(0, 6 * s);
            Ui.Chip(L("no Manipulation"), Palette.Warn);
            Ui.Tooltip(L("Manipulation isn't learned on this crafter yet; it comes from a class quest."));
        }
    }

    /// <summary>
    /// One job's line: glyph, "3 of 14", a bar, a chevron link that shows the missing books, and a round add button.
    /// Open, the missing books follow as chips under the books' shared name ("Master Blacksmith": "I", "Glamours" …).
    /// </summary>
    private void BookRow(uint job, IReadOnlyList<string> allNames, int have, List<(uint ItemId, string Name)> missing, string section)
    {
        var total = allNames.Count;
        if (total == 0) return;
        var s = Ui.S;
        var start = ImGui.GetCursorScreenPos();
        var fullWidth = ImGui.GetContentRegionAvail().X;
        // A column at the right end for the round add button; the row's own click (show the missing names)
        // stops short of it, so the two never overlap.
        var buttonCol = (AddButton + 10) * s;
        var width = fullWidth - buttonCol;
        var h = 32 * s;
        var isOpen = expanded.Contains(job);
        var canOpen = missing.Count > 0;
        var ordered = Ordered();
        var toAdd = missing.Where(b => !ordered.Contains(b.ItemId)).Select(b => b.ItemId).ToList();
        var onOrder = toAdd.Count == 0;

        // The chevron link that opens and closes the list sits at the row's right end; the rest of the row opens it too.
        var hint = isOpen ? L("Hide") : onOrder ? L($"{missing.Count} missing, on the order") : L($"{missing.Count} missing");
        var chevron = isOpen ? FontAwesomeIcon.ChevronUp : FontAwesomeIcon.ChevronDown;
        var linkSize = canOpen ? Ui.LinkButtonSize(hint, chevron) : Vector2.Zero;
        var rowWidth = canOpen ? width - linkSize.X - 4 * s : width;

        if (ImGui.InvisibleButton("##books" + job, new Vector2(rowWidth, h)) && canOpen)
        {
            if (!expanded.Remove(job)) expanded.Add(job);
        }
        var hovered = ImGui.IsItemHovered() && canOpen;
        var dl = ImGui.GetWindowDrawList();
        if (hovered) dl.AddRectFilled(start, start + new Vector2(width, h), Palette.U32(Palette.Surface), Ui.InputRadius * s);

        var color = Palette.ClassJobColor(job);
        var textY = start.Y + (h - ImGui.GetTextLineHeight()) / 2;
        using (Ui.F.Strong.Push())
        {
            JobIcons.Draw(dl, job, new Vector2(start.X + 19 * s, start.Y + h / 2), 18 * s);
            dl.AddText(new Vector2(start.X + 34 * s, textY), Palette.U32(color), ClassJobs.Abbreviation(job));
        }
        var count = have == total ? L($"all {total}") : L($"{have} of {total}");
        dl.AddText(new Vector2(start.X + 88 * s, textY), Palette.U32(have == total ? Palette.Accent : Palette.Text), count);
        // The bar takes what's left between the count and the chevron link, up to 260; without 40 to spare it stays out,
        // so it never runs under the link at narrow widths.
        var barRoom = MathF.Min(260 * s, width - 174 * s - MathF.Max(linkSize.X, 150 * s) - 16 * s);
        if (barRoom >= 40 * s)
        {
            ImGui.SetCursorScreenPos(new Vector2(start.X + 174 * s, start.Y + (h - 6 * s) / 2));
            Ui.Bar("##bookbar" + job, have / (float)total, have == total ? Palette.Accent : color, barRoom);
        }
        if (canOpen)
        {
            ImGui.SetCursorScreenPos(new Vector2(start.X + width - linkSize.X, start.Y + (h - linkSize.Y) / 2));
            if (Ui.LinkButton(hint, onOrder && !isOpen ? Palette.Accent : Palette.TextMuted, chevron, null, "##booklist" + job))
            {
                if (!expanded.Remove(job)) expanded.Add(job);
            }
        }
        if (toAdd.Count > 0)
        {
            ImGui.SetCursorScreenPos(new Vector2(start.X + fullWidth - AddButton * s, start.Y + (h - AddButton * s) / 2));
            var abbreviation = ClassJobs.Abbreviation(job);
            var tip = section == "master"
                ? toAdd.Count == 1 ? L($"Put the {toAdd.Count} missing {abbreviation} master book on the order: the run earns the scrips, buys them and reads them.")
                    : L($"Put the {toAdd.Count} missing {abbreviation} master books on the order: the run earns the scrips, buys them and reads them.")
                : toAdd.Count == 1 ? L($"Put the {toAdd.Count} missing {abbreviation} folklore tome on the order: the run earns the scrips, buys them and reads them.")
                    : L($"Put the {toAdd.Count} missing {abbreviation} folklore tomes on the order: the run earns the scrips, buys them and reads them.");
            if (Ui.IconButton("##addbooks" + job, FontAwesomeIcon.Plus, tip, Ui.Kind.Ghost, AddButton))
                AddBooks(toAdd, section);
        }
        ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + h + 2 * s));
        if (isOpen && canOpen) BookChips(allNames, missing, ordered, section, start.X + 88 * s, start.X + width);
    }

    /// <summary>
    /// The missing books as a wrapping row of chips under their shared name, in the game's order. A chip shows
    /// the book's icon and what's left of its name; one on the order shows a tick in the accent, one in the bags
    /// (bought, not read) in green. Clicking a chip puts just that book on the order.
    /// </summary>
    private void BookChips(IReadOnlyList<string> allNames, List<(uint ItemId, string Name)> missing, HashSet<uint> ordered, string section, float left, float right)
    {
        var catalog = Plans.Catalog;
        if (catalog == null) return;
        var s = Ui.S;
        var (prefix, _) = BookNames.Split(allNames);
        var y = ImGui.GetCursorScreenPos().Y;
        var dl = ImGui.GetWindowDrawList();
        float lineH;
        using (Ui.F.Small.Push())
        {
            lineH = ImGui.GetTextLineHeight();
            if (prefix.Length > 0)
            {
                dl.AddText(new Vector2(left, y), Palette.U32(Palette.TextMuted), prefix);
                y += lineH + 6 * s;
            }
        }
        var h = 24 * s;
        var gap = 6 * s;
        var icon = 16 * s;
        var x = left;
        foreach (var (id, name) in missing)
        {
            var label = BookNames.Shorten(name, prefix);
            var on = ordered.Contains(id);
            var inBags = !on && Game.GameState.BagCount(id) > 0;
            var lead = on ? Ui.IconSize(FontAwesomeIcon.Check, small: true).X : icon;
            // A label wider than the row is cut with "…" (the tooltip has the full name), so the chip stays inside.
            var chrome = 6 * s + lead + 6 * s + 10 * s;
            float tw;
            using (Ui.F.Small.Push())
            {
                label = Ui.Fit(label, MathF.Max(1, right - left - chrome));
                tw = ImGui.CalcTextSize(label).X;
            }
            var w = chrome + tw;
            if (x > left && x + w > right) { x = left; y += h + gap; }
            var pos = new Vector2(x, y);
            ImGui.SetCursorScreenPos(pos);
            var clicked = ImGui.InvisibleButton("##book" + id, new Vector2(w, h));
            var hover = ImGui.IsItemHovered();
            var tint = on ? Palette.Accent : inBags ? Palette.Good : Palette.Text;
            var fill = on || inBags ? Palette.WithAlpha(tint, hover ? 0.24f : 0.16f) : hover ? Palette.RaisedHover : Palette.Raised;
            dl.AddRectFilled(pos, pos + new Vector2(w, h), Palette.U32(fill), h / 2);
            if (on)
                using (Ui.F.IconSmall.Push())
                    dl.AddText(new Vector2(x + 8 * s, y + (h - Ui.IconSize(FontAwesomeIcon.Check, small: true).Y) / 2), Palette.U32(tint), FontAwesomeIcon.Check.ToIconString());
            else
                Ui.DrawItemIcon(dl, catalog.ItemIcon(id), new Vector2(x + 5 * s, y + (h - icon) / 2), icon);
            using (Ui.F.Small.Push())
                dl.AddText(new Vector2(x + 6 * s + lead + 6 * s, y + (h - lineH) / 2), Palette.U32(tint), label);
            if (hover)
            {
                if (!on) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                Ui.Tooltip(BookTip(id, name, on, inBags));
            }
            if (clicked && !on) AddBooks(new[] { id }, section);
            x += w + gap;
        }
        ImGui.SetCursorScreenPos(new Vector2(left, y + h + 2 * s));
        ImGui.Dummy(new Vector2(0, 2 * s));
    }

    /// <summary>A book chip's tooltip: its full name, where it's sold, and what clicking it does.</summary>
    private string BookTip(uint id, string name, bool on, bool inBags)
    {
        var lines = new List<string> { name };
        if ((Plans.BookOffer(id) ?? Plans.Catalog?.Exchanges.For(id).OrderBy(o => o.Cost).FirstOrDefault()) is { } o)
            lines.Add(L($"Sold for {o.Cost:N0} {o.CurrencyName} by {o.Who} in {o.PlaceName}."));
        if (on) lines.Add(L("On the order."));
        else
        {
            if (inBags) lines.Add(L("In your bags, not read yet."));
            lines.Add(Plans.BookBlocker(id) is { } why ? L($"A run can't get it by itself: {why}.") : L("Click to put it on the order."));
        }
        return string.Join("\n", lines);
    }

    // ------------------------------------------------------------------ food and medicine

    private int[]? ConsumableBonus(Discipline d, int[] stats)
    {
        var catalog = Plans.Catalog;
        if (catalog == null || stats.Length < 3) return null;
        var (food, medicine) = Config.Consumables.For(d);
        var total = new int[3];
        foreach (var choice in new[] { food, medicine })
        {
            if (catalog.Consumable(choice.ItemId) is not { } c) continue;
            var b = c.Bonus(stats, choice.Hq);
            for (var i = 0; i < 3; i++) total[i] += b[i];
        }
        return total.Any(v => v > 0) ? total : null;
    }

    /// <summary>The food and medicine pickers for crafters or gatherers; the tour's supplies step shows them with "Recommended" tags.</summary>
    internal void FoodRow(Discipline d, bool tour) => ConsumableRow(d, tour);

    /// <summary>The food or medicine that adds the most at the character's stats (the pickers' "Best"); null before a check.</summary>
    internal ConsumableInfo? Best(ConsumableKind kind, Discipline d) => Ranked(kind, d).Select(r => r.C).FirstOrDefault();

    /// <summary>Widest a food or medicine cell gets, and how narrow before the two stack.</summary>
    private const float CellMax = 340f;
    private const float CellMin = 210f;
    private const float CellGap = 16f;

    /// <summary>
    /// Food and medicine side by side in two cells of the same width (stacked when there's no room for two): each is the
    /// picker at the cell's full width, with a line under it for HQ and, in the tour, the recommendation.
    /// </summary>
    private void ConsumableRow(Discipline d, bool tour = false)
    {
        var s = Ui.S;
        var (food, medicine) = Config.Consumables.For(d);
        var avail = Ui.RemainingWidth();
        var gap = CellGap * s;
        var stacked = (avail - gap) / 2 < CellMin * s;
        var cell = MathF.Min(stacked ? avail : (avail - gap) / 2, CellMax * s);
        var start = ImGui.GetCursorScreenPos();
        Picker("##food" + d, L("Food"), ConsumableKind.Food, d, food, cell, tour);
        var bottom = ImGui.GetCursorScreenPos().Y;
        if (!stacked) ImGui.SetCursorScreenPos(new Vector2(start.X + cell + gap, start.Y));
        Picker("##med" + d, L("Medicine"), ConsumableKind.Medicine, d, medicine, cell, tour);
        ImGui.SetCursorScreenPos(new Vector2(start.X, MathF.Max(bottom, ImGui.GetCursorScreenPos().Y)));
        ImGui.Dummy(Vector2.Zero);
    }

    private readonly Dictionary<string, List<ConsumableInfo>> pickerOptions = new();
    private readonly Dictionary<string, List<DropdownItem>> pickerItems = new();

    /// <summary>
    /// A field <paramref name="width"/> wide showing the current choice; it opens a searchable list of matching consumables.
    /// Under it, one line: the HQ toggle when it comes HQ, and in the tour the recommendation ("Recommended" when it's
    /// the pick, or the best one at your stats to click and pick; once the character is checked).
    /// </summary>
    private void Picker(string id, string label, ConsumableKind kind, Discipline d, ConsumableChoice choice, float width, bool tour = false)
    {
        var s = Ui.S;
        var catalog = Plans.Catalog;
        // The search reads the picker's name before the game data is there too.
        if (catalog == null && !Ui.Collecting) return;
        var group = d == Discipline.Hand ? L("crafters") : L("gatherers");
        var food = kind == ConsumableKind.Food;
        using var setting = food
            ? Ui.Setting(L($"Food for {group}"), L($"The food picked for your {group}. The list ranks each food by what it adds at your stats and marks the best three."))
            : Ui.Setting(L($"Medicine for {group}"), L($"The medicine picked for your {group}. The list ranks each medicine by what it adds at your stats and marks the best three."));
        if (catalog == null) return;
        var current = catalog.Consumable(choice.ItemId);
        var start = ImGui.GetCursorScreenPos();
        if (Ui.DropdownField(id, current?.Name, L("None"), width, prefix: label, gameIcon: current?.Icon ?? 0, hq: choice.Hq && current is { CanBeHq: true }))
        {
            var options = catalog.Consumables.Where(c => c.Kind == kind && c.Discipline == d).ToList();
            var items = new List<DropdownItem> { new(L("None"), Sub: food ? L("No food") : L("No medicine")) };
            var best = Ranked(kind, d).Select(r => r.C.ItemId).ToList();
            foreach (var c in options)
            {
                var owned = Plans.Owned.GetValueOrDefault(c.ItemId);
                // The three that add the most at your stats wear a gold, silver or bronze pill (word and medal, not just colour).
                (string, Vector4, FontAwesomeIcon)? pill = best.IndexOf(c.ItemId) switch
                {
                    0 => (L("Best"), Palette.Gold, FontAwesomeIcon.Medal),
                    1 => (L("2nd best"), Palette.Silver, FontAwesomeIcon.Medal),
                    2 => (L("3rd best"), Palette.Bronze, FontAwesomeIcon.Medal),
                    _ => null,
                };
                items.Add(new DropdownItem(c.Name, Sub: Describe(c, choice.Hq, d), Badge: owned > 0 ? L($"{owned} in your bags") : null,
                    GameIcon: c.Icon, Hq: choice.Hq && c.CanBeHq, Pill: pill,
                    Tooltip: pill == null ? null : L($"{pill.Value.Item1} at your stats: ranked by what it adds, {ClassJobs.StatName(d, 2)} counting double.")));
            }
            pickerOptions[id] = options;
            pickerItems[id] = items;
        }
        // Ranking every consumable for the text: only while it shows.
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            Ui.ShowTooltip((current == null
                ? food ? L("No food is used.") : L("No medicine is used.")
                : L($"Picked: {current.Name}: {Describe(current, choice.Hq, d)}.")) + BestText(kind, d));

        // Read unseen by the search: the field's name is all it needs.
        if (Ui.Collecting) return;

        // The line under the field, kept the same height in every cell so the row lines up.
        var lineY = start.Y + 34 * s + 8 * s;
        var x = start.X + 6 * s;
        var right = start.X + width;
        if (current is { CanBeHq: true })
        {
            if (Ui.TagToggle(id + "hq", new Vector2(x, lineY), "HQ", choice.Hq, L("Use the high-quality version, which adds more.")))
            {
                choice.Hq = !choice.Hq;
                Config.Save();
            }
            x = ImGui.GetItemRectMax().X + 6 * s;
        }
        if (tour && Best(kind, d) is { } top)
        {
            var picked = top.ItemId == choice.ItemId;
            var tag = new Ui.Recommend(picked ? L("Recommended") : L($"Recommended: {top.Name}"), picked);
            if (Ui.TagButton(id + "best", new Vector2(x, lineY), tag, right - x,
                    top.CanBeHq ? L($"Picks {top.Name} (HQ): it adds the most at your stats.") : L($"Picks {top.Name}: it adds the most at your stats.")))
            {
                choice.ItemId = top.ItemId;
                choice.Hq = top.CanBeHq;
                Config.Save();
            }
        }
        ImGui.SetCursorScreenPos(new Vector2(start.X, lineY));
        ImGui.Dummy(new Vector2(width, Ui.TagHitHeight * s));

        var listed = pickerOptions.GetValueOrDefault(id);
        var at = listed?.FindIndex(c => c.ItemId == choice.ItemId) ?? -1;
        var selected = choice.ItemId == 0 ? 0 : at >= 0 ? at + 1 : -1;
        var pick = Ui.DropdownList(id, pickerItems.GetValueOrDefault(id), selected, L("Nothing of this kind in the game data."), 460 * s);
        if (pick == 0) { choice.ItemId = 0; Config.Save(); }
        else if (pick > 0 && listed != null) { choice.ItemId = listed[pick - 1].ItemId; Config.Save(); }
    }

    /// <summary>
    /// The three foods (or medicines) that add the most at the strongest crafter's (or gatherer's) gearset stats, HQ where
    /// they come HQ: the primary and secondary stats as they are, CP (or GP) counting double, as it's what runs out first.
    /// </summary>
    private List<(ConsumableInfo C, int[] Bonus, int[] Stats)> Ranked(ConsumableKind kind, Discipline d)
    {
        var catalog = Plans.Catalog;
        var jobs = Plans.Profile?.Jobs.Where(j => d == Discipline.Hand ? ClassJobs.IsCrafter(j.ClassJobId) : !ClassJobs.IsCrafter(j.ClassJobId) && j.ClassJobId is >= 16 and <= 18)
            .Where(j => j.Stats.Length >= 3 && j.Stats[0] > 0).ToList();
        if (catalog == null || jobs is not { Count: > 0 }) return new();
        var stats = jobs.MaxBy(j => j.Stats[0] + j.Stats[1] + j.Stats[2])!.Stats;
        return catalog.Consumables.Where(c => c.Kind == kind && c.Discipline == d)
            .Select(c => (C: c, Bonus: c.Bonus(stats, true), Stats: stats))
            .OrderByDescending(r => r.Bonus[0] + r.Bonus[1] + 2 * r.Bonus[2])
            .ThenByDescending(r => r.C.ItemLevel)
            .Take(3).ToList();
    }

    /// <summary>"Best at your stats: 1. …, 2. …, 3. …" for the picker's tooltip.</summary>
    private string BestText(ConsumableKind kind, Discipline d)
    {
        var ranked = Ranked(kind, d);
        var nl = Environment.NewLine;
        if (ranked.Count == 0) return nl + nl + L("Check your character to see which add the most at your stats.");
        var stats = ranked[0].Stats;
        var lines = ranked.Select((r, i) =>
        {
            var gains = Enumerable.Range(0, 3).Where(k => r.Bonus[k] > 0).Select(k => $"{ClassJobs.StatName(d, k)} +{r.Bonus[k]}");
            return $"{i + 1}. {r.C.Name}{(r.C.CanBeHq ? " (HQ)" : "")}: {string.Join(", ", gains)}";
        });
        var points = ClassJobs.StatName(d, 2);
        return nl + nl + L($"Best at your stats ({ClassJobs.StatName(d, 0)} {stats[0]:N0}, {ClassJobs.StatName(d, 1)} {stats[1]:N0}, {points} {stats[2]:N0}):")
               + nl + string.Join(nl, lines)
               + nl + nl + L($"Ranked by what each adds at those stats, {points} counting double (it's what runs out first).");
    }

    private static string Describe(ConsumableInfo c, bool hq, Discipline d)
    {
        var useHq = hq && c.CanBeHq;
        var parts = c.Params.Select(p =>
        {
            var value = useHq ? p.ValueHq : p.Value;
            var max = useHq ? p.MaxHq : p.Max;
            var stat = ClassJobs.StatName(d, p.StatIndex);
            return p.Relative ? L($"{stat} +{value}% (max {max})") : $"{stat} +{value}";
        });
        return string.Join(", ", parts) + (useHq ? ", HQ" : "");
    }

}
