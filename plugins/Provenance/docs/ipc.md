# IPC for other plugins

Other Dalamud plugins can ask Provenance to do a few things through Dalamud's IPC: move the character with Provenance's own
navigation, read and control the run that is under way, and play a short list of quests. This page lists every call.

## The rules for every call

- **Names and versions.** Every call is named `Provenance.<Group>.<Call>`. A call never changes its arguments or its answer.
  When one has to change, the changed call gets a new name ending in `.v2` (for example `Provenance.Nav.MoveTo.v2`), and the
  old name stays as long as plugins still use it.
- **Check `Provenance.Ready` first.** It answers `true` while Provenance is loaded. Provenance offers it last when it loads and
  withdraws it first when it unloads. While Provenance isn't loaded, every call throws `IpcNotReadyError`
  (`Dalamud.Plugin.Ipc.Exceptions`): catch it and treat it as "Provenance isn't there". A call that the installed build doesn't
  have yet throws the same error while `Provenance.Ready` answers `true`.
- **Any thread.** You may call from any thread. Every answer comes from what Provenance saw on the last frame, and nothing is
  done during your call: what you ask for happens on the next frame.
- **`true` means accepted, not done.** A call that starts, pauses, resumes or stops something answers `true` when the request
  was accepted for the next frame. Read the matching state call afterwards to see what happened (a start can still be refused
  on the next frame, and the state then says why).
- **Words and details.** State texts start with a fixed English word you can compare against. A detail after it (after ": ")
  is in the player's language and is meant for showing, not for comparing.
- **Requester.** Most calls take a `requester`: your plugin's name as the player knows it (for example `"Concord"`). Provenance
  shows it to the player (in the chat and the compact window when it pauses a run) and writes it to its debug log. Never pass a character, retainer, world or
  player name. Provenance trims it, removes control characters and keeps the first 32 characters. Calls that need a requester
  refuse an empty one.
- **The player comes first.** Provenance's own security settings apply to what you ask for as they do to its own runs, and the
  player can stop anything at any time (moving the character, `/prov stop`, the Stop button in the compact window).

## Navigation: `Provenance.Nav`

A trip moves the character with Provenance's own navigation, the way Provenance's runs move it: walking, riding or flying as the
zone and the player's settings allow, with the same handling for getting stuck, and the same teleport, aethernet and zone-line
choices for a trip to another zone. The trip shows in Provenance's compact window as "Moving for &lt;requester&gt;" with a Stop button.

A trip for a plugin never takes a lift, ferry or other link that charges gil, in the zone or on the way to it (Provenance's own runs
may take one when it is quicker). A spot that can only be reached that way can't be walked to: a `MoveTo` trip ends with `failed`,
and a `TravelTo` trip may teleport within the zone instead. When no way leads to the spot from that aetheryte either, it still ends
with `failed`, after the teleport was paid for. A spot with no ground near it, where the trip can't fly, ends with `failed` without
that teleport. Check `Provenance.Nav.AvoidsPaidLinks` before you rely on this: builds before it took paid links (in La Noscea, for example).

Zone lines are used only for a zone no unlocked aetheryte or attuned aethernet shard leads to, or when the aethernet doesn't work; a
free walk across them isn't weighed against the teleport. Every teleport a trip for a plugin makes is held to the gil limit the player set
for a run: one that costs more than the limit still allows isn't made, and a trip that can't go on without it ends with `failed`.
A teleport that an Aetheryte Ticket is sure to pay for, because the player's game uses one without asking or because it asks and the player
has chosen "Use a ticket" in Provenance, costs no gil and isn't held back. With "Ask me" the fee counts, unless the trip can't go on without
the teleport and the player doesn't carry that much gil: only a ticket can pay then.

| Call | Signature | What it does |
|---|---|---|
| `Provenance.Nav.MoveTo` | `(Vector3 spot, bool fly, string requester) → bool` | A trip to `spot` in the current zone. It flies only when `fly` is `true` and the zone allows it. It never teleports and never takes a link that charges gil, so it costs no gil. In a town or a housing district it may take the aethernet, and anywhere a free lift or ferry. |
| `Provenance.Nav.TravelTo` | `(uint zone, Vector3 spot, string requester) → bool` | A trip to `spot` in `zone` (a TerritoryType row id): teleport, aethernet or zone lines as needed, then the trip in the zone. It may fly where allowed, and may teleport within the zone when that is quicker, or once when it is stuck or finds no way. Their fees all count towards the gil limit the player set for a run, and none goes over it: without the quicker way within the zone the trip walks on, without the teleport to the zone it ends with `failed`. |
| `Provenance.Nav.Stop` | `() → void` | Ends the trip for a plugin (or a queued one), whichever plugin asked for it: any plugin may stop it. It never stops a run's own movement. The state goes back to `idle`. A teleport still being cast is cancelled; once its loading screen shows, it can't be undone. Prefer `StopMine`. |
| `Provenance.Nav.StopMine` | `(string requester) → bool` | Ends the trip (or a queued one) only when `requester` asked for it (the name as Provenance kept it, see "Requester": pass the name you started the trip with), and answers `true`; the state goes back to `idle`. When no trip is under way or queued, or it is another plugin's, it answers `false` and changes nothing (an `arrived` or `failed` state stays). It never stops a run's own movement. A teleport is cancelled as with `Nav.Stop`. |
| `Provenance.Nav.AvoidsPaidLinks` | `() → bool` | `true`: trips for plugins in this build never take a link that charges gil. Builds before it don't offer the call and throw `IpcNotReadyError` while `Provenance.Ready` answers `true`: treat that as `false`. Ask this, not the version number (a build made from the code between releases keeps the last release's version). |
| `Provenance.Nav.State` | `() → string` | Where the latest trip for a plugin stands, whichever plugin asked for it, see below. Once your own trip has ended it may be another plugin's: check where the character is before you act on `arrived`. |
| `Provenance.Nav.IsRunning` | `() → bool` | `true` while Provenance's navigation moves the character for anything: a run, a chat command or a trip for a plugin. |
| `Provenance.Nav.IsReady` | `() → bool` | `true` when the map round the character is built. A trip asked for before then waits for the map (for a limited time). |

`MoveTo` and `TravelTo` answer `false` (refused) when:

- the spot isn't a real position: a coordinate that is NaN, infinite, or beyond ±5,000;
- `TravelTo` is given zone `0`;
- no requester is named, or no character is logged in;
- one of Provenance's runs is under way (an order run, an expedition, a quest chain, …);
- another plugin's trip is under way or queued. The plugin whose trip it is may call again to give it a new goal.

A new goal carries the same trip on: the gil it has spent since its first goal still counts towards the gil limit, while the 10 minutes it
may take start again. A trip asked for once the last one has ended counts its gil from nothing.

On the next frame the trip may still be refused, and `Nav.State` then answers `failed: <why>`: another plugin that
Provenance has to stand aside for is busy (Questionable's quests, GatherBuddy Reborn's auto-gather, Artisan's lists), a trip
from Provenance's Places page or a chat command is already moving the character, or Provenance's movement isn't available after
a game update.

The trip arrives within 1 yalm of the spot. It ends with `failed` when:

- it takes longer than 10 minutes from its start or its last new goal (checked whenever the character is in the world, so a loading screen can run a little over);
- the zone changes during a `MoveTo` trip;
- the character is attacked, knocked out, enters a duty, logs out or another character logs in;
- no way is found, or no aetheryte, aethernet shard or zone line leads into the zone;
- the teleport to the zone costs more than the player's gil limit still allows;
- the way ends short of the spot because there is no ground to stand on within reach of it: give a spot on the ground, not an NPC's or an
  object's own position behind a counter or on a table;
- the player moves the character, or stops the trip, or a security check stops it.

`Provenance.Nav.State` answers one of:

| Text | Meaning |
|---|---|
| `idle` | No trip yet, or the last one was stopped with `Nav.Stop` or `Nav.StopMine`. |
| `planning` | Waiting for the zone's map, or working out the way. |
| `moving` | On the way: teleporting, taking the aethernet, walking, riding or flying. |
| `arrived` | The last trip got there. Stays until the next trip or `Nav.Stop` (not `Nav.StopMine`). |
| `failed: <why>` | The last trip stopped short or never started. Stays until the next trip or `Nav.Stop` (not `Nav.StopMine`). |

### Example

```csharp
using System.Numerics;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc.Exceptions;

public sealed class ProvenanceNav(IDalamudPluginInterface pi)
{
    private const string Me = "Concord";

    private bool Ready()
    {
        try { return pi.GetIpcSubscriber<bool>("Provenance.Ready").InvokeFunc(); }
        catch (IpcNotReadyError) { return false; }
    }

    /// <summary>Starts the trip; false when Provenance isn't loaded or refused it.</summary>
    public bool GoTo(uint zone, Vector3 spot)
    {
        if (!Ready()) return false;
        try { return pi.GetIpcSubscriber<uint, Vector3, string, bool>("Provenance.Nav.TravelTo").InvokeFunc(zone, spot, Me); }
        catch (IpcNotReadyError) { return false; }
    }

    /// <summary>"idle", "planning", "moving", "arrived" or "failed: …"; null when Provenance isn't loaded.</summary>
    public string? State()
    {
        try { return pi.GetIpcSubscriber<string>("Provenance.Nav.State").InvokeFunc(); }
        catch (IpcNotReadyError) { return null; }
    }

    /// <summary>Stops this plugin's own trip. On a build without StopMine it ends the trip whichever plugin asked for it.</summary>
    public void Stop()
    {
        try { pi.GetIpcSubscriber<string, bool>("Provenance.Nav.StopMine").InvokeFunc(Me); }
        catch (IpcNotReadyError)
        {
            try { pi.GetIpcSubscriber<object>("Provenance.Nav.Stop").InvokeAction(); }
            catch (IpcNotReadyError) { }
        }
    }

    /// <summary>Trips never take a link that charges gil; false on builds before that.</summary>
    public bool AvoidsPaidLinks()
    {
        try { return pi.GetIpcSubscriber<bool>("Provenance.Nav.AvoidsPaidLinks").InvokeFunc(); }
        catch (IpcNotReadyError) { return false; }
    }
}
```

Poll `State()` once a frame or less after `GoTo` answers `true`: it moves from `planning` to `moving`, then to `arrived` or
`failed: …`. Compare only the first word.

## Run state: `Provenance.Run`

These calls read and control whatever Provenance is doing on its own right now (its "activity"): an order run, an expedition
(Cosmic Exploration, custom deliveries, allied societies, the Logbook and more), a quest chain or a trip for a plugin.

| Call | Signature | What it does |
|---|---|---|
| `Provenance.Run.IsBusy` | `() → bool` | `true` while an activity is under way, paused ones included. |
| `Provenance.Run.Current` | `() → string` | `idle`, or `<running\|paused> <name>` and, when the activity has a status line, ": " and that line in the player's language. For example `running cosmic: Gathering`, `paused tribes: Paused` or `paused run`. |
| `Provenance.Run.Pause` | `(string requester) → bool` | Pauses the activity as its own Pause button does. The player sees "&lt;requester&gt; paused Provenance." in the chat, and "Paused by &lt;requester&gt;." in the compact window and the log. |
| `Provenance.Run.Resume` | `(string requester) → bool` | Resumes a pause that the same requester made, as the Resume button does. |
| `Provenance.Run.Stop` | `(string requester) → bool` | Stops the activity as its own Stop button does, with "Stopped by &lt;requester&gt;." |

The `<name>` in `Run.Current` is a fixed short word: `run` (an order run), `cosmic`, `deliveries`, `tribes`, `gc-supply`,
`logbook`, `diadem`, `ocean`, `sightseeing`, `guilds`, `levequests`, `relics`, `workbench`, `quests` (a quest chain for a plugin)
or `nav` (a trip for a plugin). New activities may add names.

They answer `false` (refused) when no requester is named or nothing is under way, and also:

- **Pause:** the activity is already paused or being paused (by anyone), it isn't working on its own right now (an
  order run waiting out a duty or a knock-out, for example), it is stopping already (once the item being crafted is
  done, for example), or it has no Pause of its own. Only the order run, Cosmic Exploration, custom deliveries, allied
  societies, Grand Company supply, the Logbook and the Crafter page can be paused. An activity that can't pause is
  left running: it is never stopped instead. Some activities finish what they are doing first (the item being
  crafted), so `Run.Current` can still say `running` for a moment.
- **Resume:** your plugin didn't make the pause. A pause the player made, one Provenance made itself, or one another plugin made
  is never resumed by your call. Once the player resumes the activity themselves, your pause is forgotten. Some activities
  (Grand Company supply, the Logbook) resume only once the pause is complete: a Resume while they are still finishing
  answers `true` but does nothing, so ask again once `Run.Current` says `paused`.
- Only one pause or stop at a time: a second request that would do the same thing before the next frame is refused.

### Example

```csharp
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc.Exceptions;

public sealed class ProvenanceRun(IDalamudPluginInterface pi)
{
    private const string Me = "Vanguard";

    private bool Ready()
    {
        try { return pi.GetIpcSubscriber<bool>("Provenance.Ready").InvokeFunc(); }
        catch (IpcNotReadyError) { return false; }
    }

    /// <summary>Pauses Provenance's activity before a duty; false when there was nothing to pause or it can't pause.</summary>
    public bool PauseForDuty()
    {
        if (!Ready()) return false;
        try
        {
            if (!pi.GetIpcSubscriber<bool>("Provenance.Run.IsBusy").InvokeFunc()) return false;
            return pi.GetIpcSubscriber<string, bool>("Provenance.Run.Pause").InvokeFunc(Me);
        }
        catch (IpcNotReadyError) { return false; }
    }

    /// <summary>Resumes it afterwards (only works for the pause this plugin made).</summary>
    public bool ResumeAfterDuty()
    {
        try { return pi.GetIpcSubscriber<string, bool>("Provenance.Run.Resume").InvokeFunc(Me); }
        catch (IpcNotReadyError) { return false; }
    }

    public string? Current()
    {
        try { return pi.GetIpcSubscriber<string>("Provenance.Run.Current").InvokeFunc(); }
        catch (IpcNotReadyError) { return null; }
    }
}
```

## Quests: `Provenance.Quests`

Provenance plays a short chain of quests for a plugin: it travels to each giver, takes the quest on, plays its steps and hands it
in. Only these quests are offered (short quest ids): 434 "It Could Happen to You" (the Gold Saucer), 437 "Triple Triad Trial",
3201 "Every Little Thing She Does Is Mahjong" and 4030 "Open and Inviting".

| Call | Signature | What it does |
|---|---|---|
| `Provenance.Quests.Play` | `(uint[] shortIds, string requester) → bool` | Queues the chain, at most 8 quests, played in the order their prerequisites allow. |
| `Provenance.Quests.Status` | `() → string` | `idle`, `running: …`, `waiting: …` (a step only the player can do), `done` or `failed: …`. `done` and `failed` stay until the next `Play` or `Stop`. |
| `Provenance.Quests.Stop` | `() → void` | Stops the chain; the status goes back to `idle`. |

`Play` answers `false` when the list is empty, too long or names a quest that isn't offered, or while a run of Provenance's or
another chain is under way. A chain that can't be played (a quest before it is missing) still answers `true` and then fails in
the status, with the reason.

## Other

`Provenance.Ready` `() → bool`: `true` while Provenance is loaded. See "The rules for every call".
