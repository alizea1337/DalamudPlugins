using System;
using Provenance.Core.Logic.Nav.Links;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Logbook.Logic;

/// <summary>Waits for a readable stock check before handing the first eligible stack to the merchant visit.</summary>
internal sealed class LogSaleStart
{
    // Navigation owns the lift's menu until it finishes or hands an unknown question to the player.
    public static bool UnexpectedWindow(LinkEventState transport, bool menu, bool other, bool question = false, bool ticket = false)
        => other || question && !ticket || menu && transport != LinkEventState.Taking;

    private DateTimeOffset deadline;
    public bool Finished { get; private set; } = true;
    public string? Failure { get; private set; }

    public void Begin(DateTimeOffset now)
    {
        Finished = false;
        Failure = null;
        deadline = now.AddSeconds(30);
    }

    public void Tick(DateTimeOffset now, Func<LogSaleSelection> select, Action<LogSaleSlot> visit)
    {
        if (Finished) return;
        if (now >= deadline) { Failure = L("Logbook could not check your bags and crafting materials. Check them before resuming."); Finished = true; return; }
        var selection = select();
        if (!selection.Readable) return;
        Finished = true;
        if (selection.Stack is { } first) visit(first);
    }

    public void Cancel() => Finished = true;
}
