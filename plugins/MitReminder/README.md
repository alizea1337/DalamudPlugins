# MitReminder

MitReminder is a proposed standalone Dalamud plugin. These files define the **draft v1 exchange format** for group mitigation plans. The game plugin and importer have yet to be built. An example passing the schema proves its structure only.

## Make a template from a mitigation sheet

Give an assistant the source, the fight and this folder. For example, “Convert the M12S P1 and P2 tabs in this Google Sheet to a MitReminder profile. Put uncertain assignments in review.”

- [Instructions for AI assistants](AI-IMPORT.md) cover Google Docs, Sheets, plain text, Pastebin and existing profiles.
- [JSON Schema](mitreminder-v1.schema.json) defines the accepted fields, units and limits.
- [Two phases](examples/m12s.json) shows three uses, one of which is intended to cover two hits. [Incomplete sheet](examples/needs-review.json) keeps uncertain assignments out of the action list.
- [Fake melee](examples/fake-melee.json) keeps a Red Mage on M1. Feint stays under review until the group confirms a compatible assignment.

The shared profile contains group positions and assignments. A ranged job can occupy M1 or M2. Each profile stands alone. The format excludes the player's local position, confirmation and reminder settings. MitReminder is designed to ask for a position on every entry into a supported duty, including re-entry. A wipe during the same visit keeps that choice.

The examples illustrate the format. The timings use [M12S timeline references](https://github.com/OverlayPlugin/cactbot/blob/3b179f895b994fdd7c40fb3643b0b7dd1778b68d/ui/raidboss/data/07-dt/raid/r12s.txt#L13-L43) and a [separate phase-two origin](https://github.com/OverlayPlugin/cactbot/blob/3b179f895b994fdd7c40fb3643b0b7dd1778b68d/ui/raidboss/data/07-dt/raid/r12s.txt#L340-L346). The assignments and offsets are illustrative. Check damage sources, hit times and cooldowns with your group before using a plan.

The [action records](https://v2.xivapi.com/api/sheet/Action?version=a6763f1ad063eb10&rows=46295,46294,47545,46376&fields=Name,AttackType.Name,CastType,EffectRange) and [mechanic descriptions](https://www.icy-veins.com/ffxiv/aac-heavyweight-m4-door-boss-savage-raid-guide) inform the example classifications. An AoE tankbuster and a party stack can happen at the same time. The cast marker carries its own ID so it cannot be confused with the hit.

## Check the format

Run `pwsh -NoProfile -File ./Test-Exchange.ps1` from this folder with PowerShell 7.5 or later. These offline tests check the three examples, all fight and position labels and malformed profiles. They do not start a build or talk to the game. The importer will also need to match every phase to its own origin and verify game rules as described in the [guide](AI-IMPORT.md).
