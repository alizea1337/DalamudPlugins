using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Provenance.Core.Logic.Diagnostics;

/// <summary>
/// The bug report as it is written: plain lines under section headings. The core writes its own sections and each
/// module writes its own (<see cref="IReportSection"/>) with the same three things.
/// </summary>
public sealed class ReportWriter
{
    private readonly StringBuilder text = new();

    public void Line(string text = "") => this.text.AppendLine(text);

    /// <summary>A heading, with an empty line before it.</summary>
    public void Section(string title)
    {
        Line();
        Line("## " + title);
    }

    /// <summary>Each part is written on its own: one that fails says so, and the rest of the report still comes.</summary>
    /// <param name="what">The part in words, as the start of "… couldn't be written".</param>
    public void Part(string what, Action body)
    {
        try { body(); }
        catch (Exception e) { Line($"({what} couldn't be written: {e.GetType().Name}: {e.Message})"); }
    }

    /// <summary>
    /// A module's part of the report. What it writes outside a <see cref="Part"/> of its own can fail too: that is
    /// said the same way, and the rest of the report still comes.
    /// </summary>
    public void Write(IReportSection section) => Part(section.What, () => section.Write(this));

    /// <summary>The report so far.</summary>
    public override string ToString() => text.ToString();
}

/// <summary>
/// A module's own part of the bug report: what its activity is doing, its log, what it reads from the game. Like
/// the rest of the report, it names no character, world or retainer.
/// </summary>
public interface IReportSection
{
    /// <summary>
    /// Where it stands among the modules' parts, lowest first (they all come after the plan and before the debug
    /// log): the order run 10, the custom deliveries 20, the allied societies 30, Cosmic Exploration 40, the Logbook 45, the navigation 50.
    /// </summary>
    int Order { get; }

    /// <summary>The part in words, as the start of "… couldn't be written" should it fail as a whole: "The order run's part".</summary>
    string What { get; }

    /// <summary>Writes its sections, each in a <see cref="ReportWriter.Part"/> of its own.</summary>
    void Write(ReportWriter report);

    /// <summary>
    /// Lines it adds at the end of the core's own section about the order, within that section's part (how many
    /// orders are saved as favourites). Nothing by default.
    /// </summary>
    void WriteWithOrder(ReportWriter report) { }
}

public static class ReportOrder
{
    /// <summary>The modules' parts as the report has them: by <see cref="IReportSection.Order"/>; with the same number, as they were given.</summary>
    public static IReadOnlyList<IReportSection> Of(IEnumerable<IReportSection> sections) => sections.OrderBy(s => s.Order).ToList();
}
