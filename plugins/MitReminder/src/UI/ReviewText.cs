using MitReminder.Logic;

namespace MitReminder.UI;

internal sealed partial class Window
{
    // These instructions apply only to the source rows recognised by ReviewItem.
    // The full wording and numbers from the imported sheet remain available under Show source.
    private static string Instructions(ReviewItem item)
    {
        var q = item.Question;
        switch (item.Kind)
        {
            case ReviewKind.Loop:
                var self = q.Action switch
                {
                    "Intervention" => "Holy Sheltron",
                    "Nascent Flash" => "Bloodwhetting",
                    _ => q.Action!
                };
                var order = q.Slot == "MT" ? "first" : "second";
                return $"Read the party list from the top. {q.Slot} protects the {order} player marked 4. If that's you, use {self} on yourself.";
            case ReviewKind.Meteors:
                return (q.Slot == "MT" ? "MT protects the physical ranged DPS." :
                    "OT protects the caster.") +
                    " Check the slot for your group and the cooldown after Dive 2.";
            case ReviewKind.LimitBreak:
                if (item.Draft.Slot.Length == 0)
                    return "Check both tank jobs under Group. Agree the LB3 order in the cutscene. WAR > DRK > PLD > GNB.";
                string cast = TopLimitBreak.EventName(q.Event);
                return $"{item.Draft.Slot} uses tank LB3 just after the {cast} cast starts. No hotbar reminder. " +
                    "Check the order in the cutscene. WAR > DRK > PLD > GNB.";
            case ReviewKind.Optional:
                return q.Event switch
                {
                    "p2-f-autos" or "p4-7b7f-2" => q.Reason,
                    "p2-7b34-1" => "Use only if the 120s cooldown from P1 is ready. This timing needs at least 128.7s between the starts of P1 and P2. Otherwise arrange help.",
                    "p5-blind-check" => "Before Blind Faith, use party mitigation only if it is ready after Omega. Check the transition manually.",
                    _ => $"Protect {q.Target} during Living Dead if you have spare resources. Keep 3,000 MP for TBN and save charges for your own hits."
                };
            default:
                return FightNote(q).Text;
        }
    }

    private static (string? Name, string Text) FightNote(Question q) => q.Ref switch
    {
        "LPDU TOP · Timing check" =>
            ("Phase timings", "Press times are estimates for each phase. Check tank swaps, resources and cooldowns at transitions. Edit existing uses in the timeline."),
        "TOP · sync gaps" =>
            ("Early cooldowns before sync", "Track early cooldowns yourself until the timeline syncs, especially before Solar Rays in P5. See the source for timings by job."),
        "General tank D2" =>
            ("Opening auto-attacks", "The opening tank should plan protection for the first auto-attacks. Check the countdown yourself."),
        "General tank · PLD image" =>
            ("Tank swap with PLD", "P1 split busters use PLD northeast and partner northwest. The other tank takes aggro before P2, provokes F and uses invulnerability for both hits. Then MT takes F and OT takes M."),
        "General tank!B3" or "General tank!C3" =>
            (null, "Use Rampart as P1 ends so it still covers Solar Ray. Watch the actual phase change."),
        "General tank!D5:D6" =>
            (null, "After Party Synergy, agree who covers auto-attacks. Reprisal and Dark Mind are optional."),
        "General tank!B6:B9" =>
            (null, "Check the MT cooldown from Limitless before Latent 2. This timing needs at least 119.6s between the starts of P2 and P3."),
        "General tank!D8:D11" =>
            (null, "Give short cooldowns to the MT holding the boss for all four Latent sets. If you swap, protect the tank with aggro."),
        "P3!B8" =>
            (null, "Use Shake It Off at the end of P3 only if it is ready for the first Protean in P4. Latent 4 can prevent this."),
        "P4!B2/C4 → P5!B2" =>
            ("Reprisal after short phases", "Check Reprisal on fast kills. OT needs 173s of P3 for Critical Error, MT needs 56s of P4 for Solar Ray 1. Arrange cover if short."),
        "GNB/PLD!D5:D8" =>
            (null, "Use Rampart early for Solar Ray 3. Save 100 Oath for Sheltron and Intervention. Arrange healer support for PLD on Ray 3 and GNB on Ray 4."),
        "P6 · Oblation charges" =>
            (null, "The fourth charge at 03:30.6 needs the first Oblation at 01:30.6. Prioritise your own hits if late."),
        "P6!C6/C9" =>
            (null, "Keep Reprisal early on Cosmo Dive 2. Only 60.7s separate it from the next use on Magic Number 1."),
        _ when q.Ref.EndsWith("!B2:C8", StringComparison.Ordinal) =>
            ("Solar Ray · tank swaps", "For split Solar Rays, MT takes the first hit and OT provokes for the second. A planned solo invulnerability covers both hits."),
        _ when q.Ref.EndsWith("!D2:D7", StringComparison.Ordinal) =>
            ("Solar Ray · Hallowed Ground fallback", "If Hallowed Ground is unavailable, split Solar Ray 1 with full cooldowns. Check the alternate sequence in the source before changing the plan."),
        _ => (null, q.Reason)
    };
}
