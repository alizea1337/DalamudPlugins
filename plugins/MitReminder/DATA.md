# MitReminder reference data

The editor starts from selected encounter observations. It has no dependency on a running parser or another plugin.
Do not treat reference times as measured damage snapshots or as coverage of every mechanic.

## Timing

The [encounter files](src/Data) use the [cactbot timelines](https://github.com/OverlayPlugin/cactbot/tree/3b179f895b994fdd7c40fb3643b0b7dd1778b68d/ui/raidboss/data)
and a separate phase clock for each section. See the [licence and attribution](NOTICE.md).
Each file names its source. The rows retain source line numbers. The [encounter modules](https://github.com/awgil/ffxiv_bossmod/tree/dfc735144b0286b8183e76ce44f0b439a7a0a2c4/BossMod/Modules)
helped cross-check numeric actor IDs, cast durations and mechanics.

- The eleven duties have 42 phase clocks and 578 reference hits. A marker is distinct from a hit.
  The editor groups alternative cast IDs for the same marker. The clock still checks each ID separately.
- The 566 cast records include 48 source cast starts, 490 identified by action and duration, and
  28 additional signals from recorded pulls. The evidence field describes how the cast was identified.
  The clock requires an observed actor, action, plausible duration and a unique timing match.
- For example, [M9S](https://github.com/OverlayPlugin/cactbot/blob/3b179f895b994fdd7c40fb3643b0b7dd1778b68d/ui/raidboss/data/07-dt/raid/r9s.txt#L25-L62)
  has separate physical Coffinfiller and magical Half Moon rows at the same time. The template represents
  repeated annotations for a given Coffinfiller time once and marks the attack as conditional on the add.
  The Half Moon hit variants share a damage type. Neither row establishes a safe debuff target.
- The clock accepts up to 500 ms duration drift and a 2.5 s timing difference for matching a known
  point. Prediction ends 35 s after the last accepted signal. The tentative end for a hit is one second
  before the event, less any casting time. A marker expires one second after its planned press. These bounds
  need measurement per encounter. A matching timestamp alone cannot establish synchronisation.

## Recorded timing checks

Revision 2 adjusts 297 existing hit and cast records, counting alternate IDs. It adds 18 M9S cast signals,
one DSR repeat, M10S and M11S repeats and the four later Vamp Stomp and Blast Beat hits. Seven paired
M10S casts are recognised only as the second boss participating in Divers' Dare. They cannot set a target.
At 02:09.6 in DSR P1, Holiest of Holy sets the clock and the enemy source. Faith Unmoving can occur
alongside it. Both casts and both hits remain separate in the editor.
A delayed phase transition cannot disambiguate an opener once its second occurrence is possible. A profile stores its own times.
Old plans stay unchanged. Compare them with a new template before relying on them. A changed hit time can
prevent the plugin from verifying the enemy for Feint or Addle. The updated M12S example keeps the same
offsets. Its P1 Feints are now 82.6 s apart, still too close for a single player.

| Encounter | Recording evidence | What changed |
| --- | --- | --- |
| M9S | 7 selected TensorReactions recordings | Opening and repeated boss casts, helper attacks and paired timings through the last observed Hardcore |
| M10S, M11S | 4 selected recordings each | Stable cast and attack times, including the three separate Shockwaves at 342.7, 344.3 and 345.8 s |
| M12S | 5 P1 and 5 checkpoint recordings | P1 through the second Fixer and P2 through Blood Mana. The first Sobat can use alternate IDs |
| DSR | 3 ACT openings, 18 checkpoint openings | P1 through Execution, P2 intervals relative to the 8.5 s opener. A second Mercy at 44.4 s now prevents a false late join |
| FRU | 7 ACT openings plus 4 comparison recordings | P1 uses ACT combat entry as zero. Revision 3 extends the ACT checks through the second Burn Mark |
| UCOB, UWU, TOP, DMU | 4 selected recordings each | Selected P1 events only. Garuda's first two Slipstreams are at 5.2 and 22.2 s |
| TEA | 2 usable openings | No adjustments |

### FRU P1, revision 3

The [source timeline](https://github.com/OverlayPlugin/cactbot/blob/3b179f895b994fdd7c40fb3643b0b7dd1778b68d/ui/raidboss/data/07-dt/ultimate/futures_rewritten.txt#L22-L58)
lists Fall of Faith separately from its attacks. Five pulls reached both Burnished Glory cast starts.
They were 35.309–35.415 s apart, just beyond the 35 s prediction limit. Fatebreaker's first Fall of
Faith cast at 01:33.3 bridges the gap. Both elements count. The three overlapping casts by images
cannot set the clock. The second Burnished Glory now has its own cast at 01:57.1 and hit at 02:02.1.
The first remains at 01:21.7 and 01:26.7.

The Utopian Sky hit at 00:50.4 covers Sinbound Fire III (light parties) or Sinbound Thunder III (spread).
The four Fall of Faith rows use the first Sinblaze or Sinsmite action in each wave at 01:46.3, 01:49.4,
01:51.9 and 01:54.4 (5, 5, 4 and 5 observations). The area varies with the element. Sinsmite hits one
target before the Bow Shock cones. These helper rows cannot establish a target for an enemy debuff.
For one action covering two waves, assign it to the earlier row and use **Also covers** for the next one.

Four pulls reached the second Powder Mark Trail and towers. Check older plans against the new times for
Powder Mark Trail (02:10.6), Explosion (02:26.3) and Burn Mark (02:26.7). The second Burn Mark uses
the same action reference as the first and a separate recorded time. An enemy reminder on the old
02:09.9 Powder Mark Trail needs the new reference time. Importing JSON preserves its events and times.

### Measurement method

The comparison used the elapsed clock in completed TensorReactions pulls and ACT's
[game combat transitions, cast starts and action lines](https://github.com/OverlayPlugin/cactbot/blob/3b179f895b994fdd7c40fb3643b0b7dd1778b68d/docs/LogGuide.md#line-20-0x14-networkstartscasting).
The clocks can disagree about pull zero. Check the spacing between successive casts as well.
Match by phase, action ID, source type where available and occurrence. Count one observation per recording,
coalesce targets and group simultaneous variants. Use tenths of a second and the median of consistent
observations, normally at least three within a 350 ms range. Keep earlier estimates for sparse or variable
events. The DSR ward transition varies by about a second. Its reference uses the centre of the observed range
and the following cast corrects it. The second P1 Fixer uses three starts and its five-second duration, with
two recorded finishes. Recordings can include replays and pauses. A sample count does not prove independence.

For M9S, the first Half Moon channels started between 70.469 and 70.563 s. The boss action resolved between
74.720 and 74.829 s. The first helper actions were at 75.437–75.485 s and the second at 78.407–78.485 s.
The optional Coffinfiller can stop when the add dies. Its last slot follows the matching Half Moon even if
no Coffinfiller fired. An action can resolve with zero targets. These observations cannot establish damage
snapshots, a guaranteed safe press deadline or live log delivery latency. Only aggregate findings and
anonymous, relative test values are included.

## Optional WebSocket timing

[OverlayPlugin](https://overlayplugin.github.io/OverlayPlugin/devs/) and
[IINACT](https://github.com/marzent/IINACT/blob/5f94185ed68da6327640df8a62bdb51c7e5a31e4/OverlayPlugin.Core/WebSocket/OverlaySession.cs#L24-L37)
share the modern `/ws` endpoint. MitReminder is a client on IPv4 loopback only. The port defaults to 10501.
A custom port stays in `websocket-port.txt` beside the profile archive. The archive and group format are unchanged.
The connection test requests `getVersion` with a sequence number and checks the matching reply.

During a tracked pull, a background worker subscribes only to
[LogLine](https://overlayplugin.github.io/OverlayPlugin/devs/event_types) and reads either `rawLine` or the
split `line` fields. See the event definitions in
[OverlayPlugin](https://github.com/OverlayPlugin/OverlayPlugin/blob/e5b01e22c18f7e9da940f24f34014ec4640e1538/OverlayPlugin.Core/EventSources/FFXIVOptionalEventSource.cs#L163-L171)
and [IINACT](https://github.com/marzent/IINACT/blob/5f94185ed68da6327640df8a62bdb51c7e5a31e4/OverlayPlugin.Core/EventSources/FFXIVOptionalEventSource.cs#L162-L169).
The worker limits messages to 32 KiB and lines to 8 KiB. It discards imports, chat, player actions,
events from before the connection attempt, future timestamps and records over 1.5 s old.

A per-connection queue holds at most 32 numeric events, dropping the oldest first. The framework thread
matches each actor to a live NPC in the current duty and checks the age again. Connection attempts time out
after four seconds. A disconnect or 30 seconds without a complete message triggers a new subscription,
with retry delays from one to eight seconds. Ending the pull cancels the worker and any pending retry.

- A matching line 20 can supply a missed cast start. The action, actor type, duration, phase, pull window and
  uniqueness checks still apply. Direct observation takes precedence. Only a game cast advances an established phase.
- Lines 21 and 22 can adjust an existing phase by at most 750 ms. They must match the source, action and one
  non-conditional event. Repeated targets cannot apply the same correction twice. Selected M9S helper actions
  marked `syncEffect` are eligible for timing only. They never assign a new boss or make a helper a safe target.
- Check delivery latency and NPC visibility on the installed client before relying on this option.
  Boss-cast tracking continues during server outages.

## Actions

The [action catalogue](src/Data/actions.json) contains 90 defensive and support actions with English and German names.
Reference sheets include [Action](https://github.com/xivapi/ffxiv-datamining/blob/5d45773d35a859bf2ea25c20616554cb508bc5ae/csv/en/Action.csv),
[AttackType](https://github.com/xivapi/ffxiv-datamining/blob/5d45773d35a859bf2ea25c20616554cb508bc5ae/csv/en/AttackType.csv)
and [Status](https://github.com/xivapi/ffxiv-datamining/blob/5d45773d35a859bf2ea25c20616554cb508bc5ae/csv/en/Status.csv)
from the 7.58h1 data, with job behaviour checked against the [job guides](https://na.finalfantasyxiv.com/jobguide/battle/).
The planner checks job, level, target category, recast group, charges, duration and known effect conflicts.
M9S and M11S group alternative mechanic orders separately for each decision. Cooldown checks follow
each combination, so spending a charge on the first choice can affect the second. Custom branch labels
remain alternatives within a phase. A single-target shield on MT can coexist with one on OT.
Deployment Tactics spreads a shield across the party, so the planner checks it against both tanks.
An active entry in the plan does not guarantee a live reminder. Action status, charges, the intended target
and the visible direct button are checked again at runtime. A cooldown alone never confirms a successful use.
The [action status check](https://github.com/aers/FFXIVClientStructs/blob/1f97c64bc2a89ffae4b64cb3eb19551c1b2a708e/FFXIVClientStructs/FFXIV/Client/Game/ActionManager.cs#L102)
keeps recast checks on. During an active cast the countdown can continue, but the immediate press prompt
waits for the cast to finish. A missed first prompt or an expired use stays silent.

The TOP party plans include Liturgy of the Bell, Dissipation, Summon Seraph, Aspected Helios, Macrocosmos,
Zoe and Physis II as planning entries. Track setup, healing, pet commands and placement yourself.
At level 96, [Helios Conjunction](https://na.finalfantasyxiv.com/jobguide/astrologian/) replaces Aspected Helios.
Both are planning entries. Their barrier requires Neutral Sect.
Macrocosmos has a 180-second recast and also starts the shared 2.5-second spell recast. The planner checks both.
Adloquium and Deployment Tactics can cover simultaneous hits on the same player if the cast finishes before
Deployment Tactics. For a refreshed barrier, the planner compares when the spell lands with the earlier
hit that may consume the shield. It cannot tell how much of a shield survived a hit.

## In-game verification checklist

These live checks remain open. Simulated casts cover missed pull starts with both native and WebSocket signals.
If the last out-of-combat update was more than 2.5 seconds ago, the clock waits for an unambiguous cast
before trusting the timeline.

1. Recheck the data and the [hotbar layout](https://github.com/aers/FFXIVClientStructs/blob/1f97c64bc2a89ffae4b64cb3eb19551c1b2a708e/FFXIVClientStructs/FFXIV/Client/UI/AddonActionBarBase.cs)
   against the installed client and SDK after a patch.
2. Check each encounter, checkpoint and variant with an authorised live session. Include a late join, death,
   wipe, re-entry and a normal-mode control. Measure press deadlines against actual damage snapshots and confirm
   that a cast discrepancy or expired use cannot replay a cue.
3. Check direct normal, cross and double-cross slots at multiple HUD scales. Include a moved bar, inactive set,
   macro, hidden bar, temporary replacement, target change and a missing button. Test the expanded controller
   mapping separately before enabling it.
4. Measure framework update time and allocations in a busy encounter. Verify action readiness and successful
   use on the intended entity. Keep countdown reminders off until cancellation and remote countdown state
   have been verified. Do not retain player names, raw plans or network links in diagnostic logs.
5. Test ACT with OverlayPlugin and IINACT separately. Check the version reply, an accepted live event,
   server restart during a pull, recovery on the next cast, and cancellation on a wipe and duty exit.
