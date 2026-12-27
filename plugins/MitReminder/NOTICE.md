# MitReminder data notices

The encounter files in `src/Data` adapt selected timing references from
[cactbot by the cactbot contributors](https://github.com/OverlayPlugin/cactbot/tree/3b179f895b994fdd7c40fb3643b0b7dd1778b68d/ui/raidboss/data),
under the [Apache License 2.0](LICENSE-cactbot.txt). Each file's `source` points to the exact input revision.
`sourceLine` refers to that file. The corresponding trigger files have the same path with a .ts extension.

MitReminder selects a subset of mechanics, separates casts from hits, replaces the original jump coordinates
with phase-local milliseconds, adds actor and action checks, classifies damage and area, and supplies its own
identifiers and review flags. Times marked `StartsUsing` refer to cast starts. Other cast
times are estimates from an action reference and cast length. Multiple records for a variant are alternatives.
Uncertain rows include helpers, annotations and variable mechanics. They must be checked in the encounter.

The upstream licence lists separate third-party software and assets. This plugin includes none of that software,
artwork, sound or trigger code.
