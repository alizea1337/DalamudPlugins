# MitReminder

MitReminder is a standalone Dalamud plugin for planning group mitigation and showing your own visual reminders.
It never presses an action or changes a target.

[Add the repository to Dalamud](../../README.md#install), install **MitReminder** from the plugin installer
and open `/mitreminder`. See [what's new](CHANGELOG.md) or [convert a mitigation sheet](#make-a-template-from-a-mitigation-sheet).

## Plan a fight

1. Open `/mitreminder` and choose a duty. Open **Group → Add profile**, enter a unique name for this duty,
   then select **Create profile**. This saves the reference timeline without jobs or assignments. Use the
   profile dropdown to switch groups or choose **New from timeline** to start an unsaved draft.
   The bundled reference timelines cover M9S, M10S, M11S, both parts of M12S, UCOB, UWU, TEA, DSR, TOP, FRU and DMU.
2. Set planned jobs under **Group**. Select an event to edit its phase, time, type, damage or branch.
   A **blue sword** beside a name means physical damage. A **lilac wand** means magic damage.
   Mixed hits show both. A diamond marks untyped damage and a question mark marks an unknown type.
   Cast markers carry no damage icon. Hover the name for its meaning. Search accepts English and German
   damage types and actions, for example `Magic`, `Physisch`, `Tactician` or `Taktiker`. Controls and
   pop-ups are in English. Event names stay as written in the plan.
3. Click a position in the event row to add or edit a use. A negative offset moves the press before the event.
   The warning, press and hit times are shown separately. Use **Also covers** to link later hits to the same press.
   A plus in a later row takes you back to that assignment. **Mine** keeps the group totals intact.
4. Apply the edit, then **Save**. **Save a copy** keeps the original profile separate.
   **Share** copies the group plan as plain JSON, including outstanding questions. Local preferences stay on your machine.

Open **Action** and start typing a name or initials such as `HoC` for Heart of Corundum. Use ↑ and ↓
to move through the results, Enter to choose and Esc to cancel. The × clears the search. This also works
in **Review → Edit details**. The icon on the timing line marks when to press the action.

**My job** shows your job's actions, including role actions, at the lower of your current level and the duty cap.
To plan for someone else, select their position and job in the list or choose **All jobs**. The list returns
to your job when you reopen it or switch jobs. If your job is unavailable, the list uses the planned or
preview job, then all jobs if neither is set. Browsing actions leaves the group's assignments intact.

If two profiles have the same name, the toolbar, role picker and deletion prompt show a local number
for each profile in that duty. Numbers follow the list order and stay out of shared plans.

To remove a saved profile outside combat, select it in the toolbar and choose **Group → Delete profile...**.
Check the duty and saved name, then choose **Delete profile** or **Cancel**. Deleting the active profile stops
reminders until you confirm another one. If you delete the last profile for a duty, its reference timeline remains available.

## Follow the fight

After confirming a role, open the saved profile for the current duty. The editor waits for a matching
boss cast, then displays the phase and elapsed time. The arrows mark all visible events at the next time.
**Follow** keeps those rows in view. Scroll to pause following without changing your selection or
stopping the clock. The footer names the last confirmed signal. A lost or ambiguous signal pauses
reminders until the clock can match the fight again. Losing combat during a pull, including on death, pauses
the clock and keeps previous reminders spent. A confirmed duty wipe or restart followed by a living player
out of combat prepares a fresh clock.

For the revised recorded times use **New from timeline**. Existing group plans keep their saved times.
Check older assignments against the [recorded timing changes](DATA.md#recorded-timing-checks) before use.

### Optional sync with ACT or IINACT

Boss casts work on their own. For extra timing signals, choose **one** local WebSocket server.

1. In ACT, start the server on [OverlayPlugin's WSServer tab](https://overlayplugin.github.io/OverlayPlugin/devs/).
   Alternatively, enable [IINACT](https://www.iinact.com/installation/) in Dalamud and check its server with
   `/iinact`. MitReminder connects directly. You do not need a browser overlay.
2. Out of combat, open **/mitreminder → Group → Sync via ACT or IINACT**. The default address is
   `ws://127.0.0.1:10501/ws`. If your server uses another port, enter it and select **Apply**.
   If both providers are running, give them different ports and enter the one you want to use.
3. Choose **Test**. A reply confirms the server API is reachable. If it fails, check the server is running
   on this PC, the port matches and the server accepts plain WebSocket connections on `/ws`.
   The test requests only the server version. It cannot verify live fight timing.

Sync starts off on new installs. Upgrading keeps your previous ACT setting and switches it to WebSocket.
MitReminder does not read ACT log files. The port stays on this device.

While following the confirmed profile in combat, the footer shows the connection state.
**WebSocket connected** means the connection is open. **Timing data received** means a recent cast
or effect matched an action in this duty. **(WebSocket)** beside a mechanic means the timeline accepted
the event as its last timing signal. The client retries automatically after a disconnect.
Boss casts remain active if the server is unavailable or events arrive late. The live feed may include
chat and names. MitReminder discards unrelated messages and never saves raw WebSocket messages.

## Choose your role

Confirm a saved profile and one of MT, OT, H1, H2, M1, M2, R1 or R2 each time you enter a recognised duty.
The last choice is a suggestion. A wipe keeps the choice for that visit. **Skip** and `/mitreminder off` stop
reminders. Use the role button in the toolbar to confirm again. After saving a new profile during the visit,
choose it there to switch the active plan.

A ranged job can play M1 or M2 as Fake Melee. The job and effective level still decide which actions can appear.
For example, confirming Addle in a copy changes the selected Feint use and the planned job for that position.
Other assignments and the original profile are preserved. Outside a duty, **Preview job** lets you try this locally.

**Frame** is on by default. **Time on button** and **Pop-up** are independent and start off.
The pop-up shows the action icon and name above a countdown. **Press now** appears when the action is due.
The name stays visible while icons load.
Try **Play preview** outside combat. With the pop-up enabled, choose **Move pop-up**, drag it or use the arrow
keys, then choose **Done moving**. Use **Reset position** to bring it back. Live notices are click-through.
A preview can frame a dimmed action on a visible hotbar, cross hotbar or double cross hotbar.
Equip the job, show the set and place the action directly on the bar. Macros are skipped.
For actions that replace another button, such as Accession, use **Pop-up** for the preview.
Planning-only actions such as Sacred Soil can be previewed, but have no combat reminder.
A countdown can continue while you cast. An immediate press prompt waits for the cast to finish and
disappears if the safe window closes. A hidden button cannot block a different visible reminder.
If you change away from the required enemy after a reminder appears, it stops for that use.
Retargeting the boss does not replay the reminder.

## Report a missing reminder

1. Open `/mitreminder` and click the **bug icon** beside the close button, ideally just after the missed action.
   It also works in combat. A tick confirms the copy.
2. Paste with **Ctrl+V**. Include the action and mechanic you expected, for example “FRU, OT, Reprisal on the
   first Burnished Glory”. For a long report you can paste into a text file and attach it.

The report includes the build, duty, job, position, display settings, last confirmed assignments for your
position and recent events from this pull and the previous one. It shows which actions were eligible,
how the clock synced, why reminders stopped or were skipped, and which icons or pop-ups were drawn.
Hotbar counts distinguish normal slots, cross hotbar (XHB) and double cross hotbar (WXHB). A preview is
labelled separately. Opening a different profile in the editor does not change the confirmed assignments.

Only the copy button puts the report on your clipboard. Nothing is sent automatically. Reports and local logs
omit player names, chat, profile names, imported notes, actor IDs and raw ACT or IINACT lines.
Each pull retains the latest 160 events and up to 48 earlier reminder decisions. The report lists up to
96 assigned actions and 96 review items per plan and flags omissions. If you have changed the plan,
the report also shows the first confirmed assignments for each retained pull. Copy before reloading the plugin.
For older events, look in `%APPDATA%\XIVLauncher\pluginConfigs\MitReminder\logs` for `MitReminder.log` and
`MitReminder.previous.log`. Each file holds up to 512 KiB. If writing fails, you can still copy the in-memory report.

## Import a plan

Use **Import** and **Paste** for copied Docs or Sheets text, CSV, TSV, notes or a MitReminder profile.
Choose the duty first. Select the starting phase for notes without a phase. For example, this table gives
M1 a press three seconds before the first hit in M12S.

```csv
Phase,Time,Event,M1,Offset
P1,00:15.200,The Fixer,Feint,-3
```

**Preview** compares the source rows with the proposed uses. **Use as new draft** opens a separate plan.
You can save the draft with open questions and notes. Both stay in the shared profile and remain inactive.
For pasted tables, use a **Condition** column for exceptions. A **Notes** cell with wording such as
“optional”, “no Feint” or “skipped” also sends the assignment to review. The importer recognises common
phrases. Check the original sheet for other conditions or shorthand before saving.

- **Review** or **?** opens a proposed use. Check the recipient and time. Choose **Add for R1** or
  **Add for R2** for a Meteor target, **Add to plan** for an untargeted use, or **Decide later**.
  **Edit details** lets you change the assignment or link a hit to an earlier use with the same target.
- **Notes** or **i** opens fight instructions. Read the rule and choose **Back to plan**.
  An optional cooldown also offers **Plan this use**. **Show source** reveals the original reference,
  any extra context and the option to remove the entry.
- The [LPDU TOP tank profiles](LPDU.md#top) keep Loop 4 and manual LB3 calls as notes. Each tank gets a
  separate Meteor target to check. Planned ranged jobs take precedence over the R1 and R2 defaults.
  The LB3 labels follow your planned tank jobs. Changing jobs leaves the original source and cooldowns
  intact, so choose the matching tank profile when you change the line-up.
- For a full-party TOP plan, import the file for your tank order, healers and ranged jobs. The
  [example](examples/top-party.json) includes all eight positions. **Notes** can include proposed healer
  sets, conditional uses and manual healer LB3 calls. Wait for the Magic Number debuff before using healer LB3.
  Pet commands, setup actions and ground placement are for planning only.
- **Mine** includes your open questions and notes. While reviewing outside combat the selected event
  stays visible even if your search would hide it. Pasted source text is available until you switch plans.
  The shared profile contains the questions and source references, without a copy of the pasted rows.

An explicit press such as `P1 00:12.600 M1 Feint` creates a time marker. Enemy actions need a known damage source
for a live reminder, so use the named hit and offset when available.

Local text needs no network. Only **Fetch** requests a Pastebin link. Pastebin receives your IP address and
the requested key. Accepted links use HTTPS on pastebin.com with a key or a raw key, without parameters or
redirects. The limit is 512 KiB of UTF-8 text and ten seconds. Closing the editor, changing profiles or
entering combat cancels a pending request. Plans and local display settings are saved in `plans-v1.json`
in the plugin configuration directory. If this file is unreadable, **Group** offers to restore the previous
backup while keeping the damaged file.

## Make a template from a mitigation sheet

Give your assistant the sheet link or an export with headers, the fight and your group composition.
MitReminder imports the result locally. It does not send your plan to an AI service.
You can copy this prompt and replace the bracketed parts.

```text
Read https://github.com/alizea1337/DalamudPlugins/blob/main/plugins/MitReminder/AI-IMPORT.md
and follow its linked schema, encounter data and action catalogue.
Convert [sheet or attachment] for [fight and strategy]. Use [jobs by position].
Read every phase tab and include all eight positions. Propose missing press times from
casts and cooldowns. Keep uncertain assignments in review and explain assumptions separately.
Return one importable MitReminder v1 JSON file for each requested line-up.
```

For LPDU TOP you can add “Generate all six tank pairs in both MT/OT orders. Keep the P6 LB3 priority
by job and leave both Meteor targets for confirmation.” Import only the file for your group.

- [Instructions for AI assistants](AI-IMPORT.md) cover Google Docs, Sheets, plain text, Pastebin and existing profiles.
- [JSON Schema](mitreminder-v1.schema.json) defines the accepted fields, units and limits.
- [TOP party excerpt](examples/top-party.json) shows 12 planned presses across all eight positions,
  two Meteor decisions and three notes. It illustrates the format and covers only part of the encounter.
- [Two phases](examples/m12s.json) shows three uses, one of which is intended to cover two hits. [Incomplete sheet](examples/needs-review.json) keeps uncertain assignments out of the action list.
- [Fake melee](examples/fake-melee.json) keeps a Red Mage on M1. Feint stays under review until the group confirms a compatible assignment.

The M12S examples combine [recorded pull checks](DATA.md#recorded-timing-checks) with [M12S timeline references](https://github.com/OverlayPlugin/cactbot/blob/3b179f895b994fdd7c40fb3643b0b7dd1778b68d/ui/raidboss/data/07-dt/raid/r12s.txt#L13-L43) and a [separate phase-two origin](https://github.com/OverlayPlugin/cactbot/blob/3b179f895b994fdd7c40fb3643b0b7dd1778b68d/ui/raidboss/data/07-dt/raid/r12s.txt#L340-L346). The assignments and offsets are illustrative. Check damage sources, hit times and cooldowns with your group before using a plan.

The [action records](https://v2.xivapi.com/api/sheet/Action?version=a6763f1ad063eb10&rows=46295,46294,47545,46376&fields=Name,AttackType.Name,CastType,EffectRange) and [mechanic descriptions](https://www.icy-veins.com/ffxiv/aac-heavyweight-m4-door-boss-savage-raid-guide) inform the example classifications. An AoE tankbuster and a party stack can happen at the same time. The cast marker carries its own ID so it cannot be confused with the hit.

## Reminder limits

The [timing and action references](DATA.md) are starting points for editing. Live timing, button placement
and performance still need in-game checks. Ambiguous casts, expired uses and unresolved branches suppress
reminders. After losing sync, the timeline can catch up across a missed phase when a unique
live cast identifies the new phase. Repeated casts alone leave reminders paused.
Pre-pull notices and expanded controller holds are disabled. Direct normal, cross and double-cross
button matching needs live checks. A hidden or uncertain button never switches on the optional pop-up.
The game adapter only considers supported direct actions. Party-member targeting, conditional resources and
other unverified actions remain available for planning.

## Check locally

From the repository root, with the .NET 10 SDK, local Dalamud API 15 development files and PowerShell 7.5 or later,
run the following checks.

```powershell
dotnet build plugins/MitReminder -c Release -warnaserror
dotnet test plugins/MitReminder.Tests -c Release
pwsh -NoProfile -File plugins/MitReminder/Test-Exchange.ps1
dotnet run --project plugins/MitReminder.Tests/Preview -c Release
```

The Windows preview renders the same ImGui windows offscreen and checks click paths with temporary profiles.
It checks the bug button with a simulated clipboard, including a failed copy during combat.
It checks visible, dimmed, hidden, loading, dragged and macro icons using local copies of the game UI structures.
Screenshots are written to `plugins/MitReminder.Tests/obj/screens`. The tests use simulated casts, fake HTTP
responses and local files. They require no running game.
By default the preview uses test textures. To check the action IDs, names and icons against a local game
installation, set `MITREMINDER_PREVIEW_SQPACK` to its `game/sqpack` directory before running the preview.
The plugin itself requests the icons from Dalamud.
