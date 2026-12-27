# MitReminder reference data

The editor starts from selected encounter observations. It has no dependency on a running parser or another plugin.
Do not treat reference times as measured damage snapshots or as coverage of every mechanic.

## Timing

The [encounter files](src/Data) use the [cactbot timelines](https://github.com/OverlayPlugin/cactbot/tree/3b179f895b994fdd7c40fb3643b0b7dd1778b68d/ui/raidboss/data)
and a separate phase clock for each section. See the [licence and attribution](NOTICE.md).
Each file names its source. The rows retain source line numbers. The [encounter modules](https://github.com/awgil/ffxiv_bossmod/tree/dfc735144b0286b8183e76ce44f0b439a7a0a2c4/BossMod/Modules)
helped cross-check numeric actor IDs, cast durations and mechanics.

- The eleven duties have 42 phase clocks and 564 reference hits. A marker is distinct from a hit.
  The editor groups alternative cast IDs for the same marker. The clock still checks each ID separately.
- Of 535 candidate cast anchors, 48 use a cast-start reference. The other 487 are estimates from an action
  and a duration. Live acceptance needs an observed actor, action, plausible duration and a unique timing match.
- For example, [M9S](https://github.com/OverlayPlugin/cactbot/blob/3b179f895b994fdd7c40fb3643b0b7dd1778b68d/ui/raidboss/data/07-dt/raid/r9s.txt#L25-L62)
  has separate physical Coffinfiller and magical Half Moon rows at the same time. The template represents
  repeated annotations for a given Coffinfiller time once and marks the attack as conditional on the add.
  The Half Moon hit variants share a damage type. Neither row establishes a safe debuff target.
- The development clock accepts up to 500 ms duration drift and a 2.5 s timing difference for matching a known
  point. Prediction ends 35 s after the last accepted cast start. The tentative end for a hit is one second
  before the event, less any casting time. A marker expires one second after its planned press. These bounds
  need measurement per encounter. A matching timestamp alone cannot establish synchronisation.

## Actions

The [action catalogue](src/Data/actions.json) contains 82 defensive actions and English and German names.
Reference sheets include [Action](https://github.com/xivapi/ffxiv-datamining/blob/5d45773d35a859bf2ea25c20616554cb508bc5ae/csv/en/Action.csv),
[AttackType](https://github.com/xivapi/ffxiv-datamining/blob/5d45773d35a859bf2ea25c20616554cb508bc5ae/csv/en/AttackType.csv)
and [Status](https://github.com/xivapi/ffxiv-datamining/blob/5d45773d35a859bf2ea25c20616554cb508bc5ae/csv/en/Status.csv)
from the 7.58h1 data, with job behaviour checked against the [job guides](https://na.finalfantasyxiv.com/jobguide/battle/).
The planner checks job, level, target category, recast group, charges, duration and known effect conflicts.
An active entry in the plan does not guarantee a live reminder. Action status, charges, the intended target
and the visible direct button are checked again at runtime. A cooldown alone never confirms a successful use.

## Checks before release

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
