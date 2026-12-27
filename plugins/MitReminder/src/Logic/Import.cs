using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;

namespace MitReminder.Logic;

internal sealed record ImportLine(string Ref, string Original, string Result);
internal sealed record ImportPreview(Plan Plan, List<ImportLine> Lines);

internal sealed class Import
{
    private readonly Plan plan;
    private readonly List<ImportLine> lines = [];
    private readonly List<ImportLine> assignments = [];
    private readonly Dictionary<string, string> aliases = new(StringComparer.OrdinalIgnoreCase);
    private string phase;
    private string[] header = [];
    private bool duplicateHeaders;

    private Import(Plan source, string phase)
    {
        plan = source;
        this.phase = phase;
    }

    public static ImportPreview Read(string text, string fight, string phase, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        Exchange.CheckSize(text);
        text = text.TrimStart('\uFEFF');
        if (string.IsNullOrWhiteSpace(text) || text.Count(c => c == '\n') > 4096 || text.Contains('\0'))
            throw new InvalidDataException("Paste a plan with up to 4,096 lines.");
        bool json = text.AsSpan().TrimStart()[0] is '{' or '[';
        var source = json ? Exchange.Read(text) : EncounterData.For(fight).Template() with { Profile = fight + " · Imported" };
        if (source.Fight != fight)
            throw new InvalidDataException($"This profile is for {source.Fight}. Choose that duty first.");
        var sheet = new Import(source, phase);
        if (json)
        {
            foreach (var use in source.Uses)
            {
                token.ThrowIfCancellationRequested();
                var line = new ImportLine($"Use {sheet.assignments.Count + 1}", use.Event, $"{use.Slot} · {use.Action}");
                sheet.lines.Add(line);
                sheet.assignments.Add(line);
            }
            foreach (var q in source.Review)
                sheet.lines.Add(new(q.Ref, q.Action ?? q.Event ?? "Question", q.Reason));
        }
        else
        {
            sheet.Parse(text, token);
            if (source.Uses.Count == 0 && source.Review.Count == 0)
                throw new InvalidDataException("No assignments found. Paste the table and include its headings.");
        }

        sheet.ReviewConflicts(token);
        token.ThrowIfCancellationRequested();
        Exchange.Write(source);
        return new(source, sheet.lines);
    }

    private void ReviewConflicts(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var checkedRows = Planner.Check(plan);
        for (int i = checkedRows.Length - 1; i >= 0; i--)
        {
            token.ThrowIfCancellationRequested();
            var row = checkedRows[i];
            if (row.Problem == null || row.Use.Enabled == false)
                continue;
            var line = assignments[i];
            var use = row.Use;
            lines[lines.IndexOf(line)] = line with { Result = row.Problem };
            plan.Review.Add(new Question(line.Ref, row.Problem, use.Event, use.Slot, use.Action, use.OffsetMs, use.Target, use.Covers));
            plan.Uses.RemoveAt(i);
        }
    }

    private void Parse(string text, CancellationToken token)
    {
        var delimiter = FindDelimiter(text, token);
        using var parser = new TextFieldParser(new StringReader(text)) { HasFieldsEnclosedInQuotes = true };
        parser.SetDelimiters(delimiter);
        try
        {
            while (!parser.EndOfData)
            {
                token.ThrowIfCancellationRequested();
                long line = parser.LineNumber;
                var cells = parser.ReadFields();
                if (cells == null)
                    break;
                if (line > 4096 || cells.Length > 128 || lines.Count > 4096)
                    throw new InvalidDataException("Paste a smaller section of the table.");
                var original = string.Join(delimiter, cells);
                if (header.Length == 0 && Ignore(original))
                    continue;
                if (ReadHeader(cells, original))
                    continue;
                if (header.Length == 0)
                    ReadNote(original, line);
                else
                    ReadRow(cells, original, line);
            }
        }
        catch (MalformedLineException)
        {
            throw new InvalidDataException($"Check the quotation marks near row {parser.ErrorLineNumber}.");
        }
    }

    private static string FindDelimiter(string text, CancellationToken token)
    {
        // Quoted notes can contain any of these. Prefer the separator that splits a real heading.
        var candidates = new[] { '\t', '|', ';', ',' }.Where(text.Contains).ToArray();
        if (candidates.Length > 1)
        {
            using var reader = new StringReader(text);
            while (reader.ReadLine() is { } line)
            {
                token.ThrowIfCancellationRequested();
                foreach (char delimiter in candidates)
                {
                    if (!line.Contains(delimiter))
                        continue;
                    var fields = line.Split(delimiter, 129).Select(c => c.Trim().Trim('"').Trim().ToUpperInvariant()).ToArray();
                    if (fields.Length <= 128 && IsHeader(fields))
                        return delimiter.ToString();
                }
            }
        }
        return candidates.Length == 0 ? "," : candidates[0].ToString();
    }

    private static bool IsHeader(string[] fields, bool allowPhaseSpacers = true) =>
        (fields.Any(c => c is "EVENT" or "MECHANIC" or "ZEIT" or "TIME" or "PHASE" or "EREIGNIS" or "PRESS") ||
         IsPhase(fields[0]) && fields.Skip(1).All(c => IsPosition(c) || allowPhaseSpacers && c.Length == 0)) &&
        fields.Any(c => IsPosition(c) || c is "SLOT" or "ROLE" or "ACTION" or "SKILL");

    private static bool Ignore(string cell)
    {
        var text = cell.Trim();
        return text.Length == 0 || text[0] is '/' or '=' or '@' or '<' ||
            text.Contains("://", StringComparison.Ordinal) ||
            Regex.IsMatch(text, @"(?i)\b(?:not needed|do not use|nicht nötig|nicht benutzen)\s*[.!]?\z");
    }

    private bool ReadHeader(string[] cells, string original)
    {
        var alias = Regex.Match(original.Trim(), @"(?i)\A(D[1-4]|ST)\s*=\s*(MT|OT|[HMR][12])\z");
        if (alias.Success)
        {
            aliases[alias.Groups[1].Value] = alias.Groups[2].Value.ToUpperInvariant();
            lines.Add(new("Legend", original, "Position confirmed by the sheet"));
            return true;
        }

        var fields = cells.Select(c => c.Trim().ToUpperInvariant()).ToArray();
        if (IsPhase(fields[0]) && fields.Skip(1).All(c => c.Length == 0))
        {
            phase = fields[0];
            // A padded section label inside a rectangular sheet keeps its column headings.
            if (cells.Length == 1)
                header = [];
            return true;
        }

        // In a table with a Phase column, a row like P2||M1|| can simply lack an action.
        if (!IsHeader(fields, allowPhaseSpacers: !header.Contains("PHASE")))
            return false;
        header = fields;
        if (IsPhase(fields[0]))
        {
            phase = fields[0];
            header[0] = "EVENT";
        }
        duplicateHeaders = header.Where(c => c.Length > 0).GroupBy(c => c).Any(g => g.Count() > 1);
        return true;
    }

    private static bool IsPhase(string key) => Regex.IsMatch(key, @"\AP[1-9][0-9]?\z");
    private static bool IsPosition(string key) => Visit.Slots.Contains(key) || PlanRules.Jobs.Contains(key) ||
        key == "ST" || Regex.IsMatch(key, @"\A(?:[DMHRTP]|DPS)[0-9]{1,2}\z");

    private string? Position(string label)
    {
        var key = label.ToUpperInvariant();
        return Visit.Slots.Contains(key) ? key : aliases.GetValueOrDefault(key);
    }

    private void ReadRow(string[] cells, string original, long line)
    {
        bool conflicting = false;
        string Field(params string[] labels)
        {
            string value = "";
            for (int i = 0; i < Math.Min(header.Length, cells.Length); i++)
            {
                if (!labels.Contains(header[i]) || string.IsNullOrWhiteSpace(cells[i]))
                    continue;
                var cell = cells[i].Trim();
                conflicting |= value.Length > 0 && value != cell;
                value = cell;
            }
            return value;
        }

        var section = Field("PHASE");
        if (section.Length != 0)
            phase = section.ToUpperInvariant();
        var name = Field("EVENT", "MECHANIC", "EREIGNIS");
        var time = Field("TIME", "ZEIT", "HIT");
        var press = Field("PRESS");
        var offset = Field("OFFSET", "OFFSET (S)");
        var target = Field("TARGET", "ZIEL");
        var notes = Field("NOTES", "NOTE", "COMMENT", "COMMENTS", "NOTIZ", "NOTIZEN", "KOMMENTAR");
        var role = Field("SLOT", "ROLE");
        var condition = Field("CONDITION", "BEDINGUNG", "BRANCH", "VARIANT", "VARIANTE");
        var instruction = CheckNote(notes, condition);
        bool unlabelled = cells.Where((cell, i) => i >= header.Length || header[i].Length == 0)
            .Any(cell => !string.IsNullOrWhiteSpace(cell));
        bool ambiguous = conflicting || duplicateHeaders || unlabelled ||
            (press.Length != 0 && (time.Length != 0 || offset.Length != 0));
        for (int i = 0; i < Math.Min(header.Length, cells.Length); i++)
        {
            var key = header[i];
            bool actionColumn = key is "ACTION" or "SKILL";
            if (!actionColumn && !IsPosition(key))
                continue;
            var value = cells[i].Trim();
            if (Ignore(value) || value is "-" or "—")
                continue;
            var slot = Position(actionColumn ? role : key);
            var skill = Actions.Find(Regex.Replace(value, @"\A(?:[→➔↓↳⇒]|->)\s*", ""), 100);
            var reference = $"Row {line}, column {i + 1}";
            var hit = Resolve(name, time);
            int? delta = TryOffset(offset, out var ms) ? ms : null;
            if (press.Length != 0 && time.Length == 0 && offset.Length == 0 && TryTime(press, out var at))
            {
                hit = Marker(line, at);
                delta = 0;
            }
            var reason = (ambiguous, slot, skill, hit, delta) switch
            {
                _ when value.IndexOfAny(['→', '➔', '↓', '↳', '⇒']) >= 0 || value.Contains("->") =>
                    "Possible continuation. Link this hit to the original use, or leave it out.",
                _ when instruction != null => instruction,
                (true, _, _, _, _) => "Confirm the columns and time source.",
                (_, null, _, _, _) => "Confirm the position. A job or an alias alone is ambiguous.",
                (_, _, null, _, _) => "Choose one action and check any conditions.",
                (_, _, _, null, _) => "Confirm the phase, time and occurrence of this event.",
                (_, _, _, _, null) => "Choose the offset from this hit.",
                _ when target != "" && Position(target) == null => "Confirm the target position.",
                _ => null
            };
            Record(reference, original, reason, hit, slot, skill, delta, Position(target));
        }
    }

    private static string? CheckNote(string notes, string condition)
    {
        const string negative = @"(?ix)\b(
            no|none|never|not|cannot|without|unable|unavailable|unneeded|unnecessary|
            forbidden|prohibited|disabled|cancelled|canceled|excluded|unused|
            skip(ped|ping)?|avoid(ed|ing)?|omit(ted|ting)?|
            (do|does|did|is|was|were|are|should|would|must|wo|ca|could|need)n['’]?t|
            nicht|nie|kein(e|en|em|er|es)?|ohne|auslassen|überspringen
        )\b";
        if (Regex.IsMatch(notes, negative, RegexOptions.CultureInvariant))
            return "The sheet may say to skip this use. Check the original note before adding it.";
        if (Regex.IsMatch(notes, @"(?i)\b(optional(?:ly|e)?|maybe|suggested|eventuell)\b", RegexOptions.CultureInvariant))
            return "This use is optional. Does the group want to include it?";
        if (condition.Length > 0 || Regex.IsMatch(notes, @"(?i)\b(if|when|unless|only|except|wenn|nur|falls|außer)\b"))
            return "Check the condition in the sheet. Does it apply to your group?";
        return null;
    }

    private Mechanic? Resolve(string name, string time)
    {
        int at = 0;
        if ((time.Length > 0 && !TryTime(time, out at)) || (time.Length == 0 && name.Length == 0))
            return null;
        Mechanic? found = null;
        foreach (var hit in plan.Events)
        {
            if (hit.Phase != phase || (time.Length > 0 && hit.AtMs != at) ||
                (name.Length > 0 && !name.Equals(hit.Name, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (found != null)
                return null;
            found = hit;
        }
        return found;
    }

    private Mechanic? Marker(long line, int at)
    {
        if (plan.PhaseStarts?.ContainsKey(phase) != true)
            return null;
        string id = $"press-{line}";
        var hit = plan.Events.Find(e => e.Id == id);
        if (hit != null)
            return hit;
        hit = new Mechanic(id, phase, at, "Planned press", "custom", "none", "none");
        plan.Events.Add(hit);
        return hit;
    }

    private void ReadNote(string text, long line)
    {
        var note = Regex.Match(text.Trim(),
            @"(?i)\A(?:(P[1-9][0-9]?)\s+)?([0-9]{1,2}:[0-9]{2}(?:[.,][0-9]{1,3})?)\s+([A-Z0-9]{2})\s+(.+)\z");
        if (!note.Success || !TryTime(note.Groups[2].Value, out var at))
        {
            Record($"Row {line}", text, "Confirm the action, position, conditions and exact timing.", null, null, null, null, null);
            return;
        }
        if (note.Groups[1].Success)
            phase = note.Groups[1].Value.ToUpperInvariant();
        var skill = Actions.Find(note.Groups[4].Value, 100);
        var slot = Position(note.Groups[3].Value);
        var marker = Marker(line, at);
        string? reason = marker == null || slot == null || skill == null ? "Confirm the phase, position and action." : null;
        Record($"Row {line}", text, reason, marker, slot, skill, 0, null);
    }

    private void Record(string reference, string original, string? reason, Mechanic? hit, string? slot,
        Skill? skill, int? offset, string? target)
    {
        if (plan.Review.Count >= 1024 || plan.Uses.Count >= 2048 || plan.Events.Count > 1024)
            throw new InvalidDataException("Paste a smaller section of the plan.");
        if (reason != null)
        {
            plan.Review.Add(new(reference, reason, hit?.Id, slot, skill?.Name, offset, target));
            lines.Add(new(reference, original, reason));
            return;
        }

        var row = new ImportLine(reference, original, $"{slot} · {skill!.Name} · {offset} ms");
        lines.Add(row);
        assignments.Add(row);
        plan.Uses.Add(new Assignment(hit!.Id, slot!, skill.Name, offset!.Value, target));
    }

    public static bool TryTime(string text, out int ms)
    {
        ms = 0;
        var match = Regex.Match(text, @"\A(?:([0-9]{1,2}):)?([0-9]{1,4})(?:[.,]([0-9]{1,3}))?\z");
        if (!match.Success)
            return false;
        int.TryParse(match.Groups[1].Value, out var minutes);
        int seconds = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        if (match.Groups[1].Success && seconds >= 60)
            return false;
        ms = (minutes * 60 + seconds) * 1000 + int.Parse(match.Groups[3].Value.PadRight(3, '0'), CultureInfo.InvariantCulture);
        return ms <= 3600000;
    }

    public static bool TryOffset(string text, out int ms)
    {
        ms = 0;
        text = text.Trim().Replace('−', '-');
        if (text.EndsWith('s'))
            text = text[..^1].TrimEnd();
        if (text == "0")
            return true;
        if (!text.StartsWith('-') || text.Contains(':') || !TryTime(text[1..], out var value) || value > 60000)
            return false;
        ms = -value;
        return true;
    }
}
