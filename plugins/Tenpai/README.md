# Tenpai

A Dalamud plugin for Doman Mahjong: tile advice at the table, optional autoplay (off by default) and statistics. Use `/tenpai` to open the window. Settings include English and German, light and dark colours and an option to hide the in-game highlights.

[Square Enix prohibits third-party tools](https://na.finalfantasyxiv.com/lodestone/topics/detail/36c4d699763603fadd2e61482b0c5d56cb2e4547). Using them risks account action. Tenpai is a new plugin. If something goes wrong, type `/tenpai bugreport` (or press **Copy bug report** in Settings) right after it happens and paste the report into an [issue on GitHub](https://github.com/alizea1337/DalamudPlugins/issues).

## Installing

Add this custom repository in Dalamud Settings → Experimental → Custom Plugin Repositories:

```
https://raw.githubusercontent.com/alizea1337/DalamudPlugins/main/repo.json
```

Tenpai then appears in the plugin installer like any other plugin.

## Playing Doman Mahjong

Join a table yourself. Tenpai starts in advice mode. The blue outline marks the suggested discard. The table view explains how close the hand is to ready, how many useful tiles remain unseen, and which alternatives you could discard. Use **Compact** to keep the suggestion visible alongside the game. If you want bonus tiles to influence advice, match **Dora display** to your in-game setting.

**Start autoplay** applies to all tables, including ranked player matches. It stays on across matches and when the window closes. Use **Stop autoplay** or `/tenpai stop` to turn it off.

Tenpai considers ordinary hands, seven pairs and thirteen orphans. It ranks discards by how close they bring the hand to ready and then by value: the points a ready hand pays, or useful tiles, bonus tiles, red fives and pairs of value tiles further away. It protects red fives, declares riichi on a live ready hand and takes offered wins (a ron only when your own river holds none of your waits). Pon, chi and kan are taken only when they bring the hand closer or make it worth more and keep a yaku; for chi it picks the best sequence. It estimates how likely each opponent is ready and how dangerous each tile is, and folds to the safest tile when the risk outweighs the hand. The seat and round wind are read from the game's own words for the winds.

On top of that, the **Look-ahead** compares the engine's best few choices (discards, riichi or staying quiet, and every worthwhile call or pass) by playing each one to the end of the hand many times. It deals the tiles nobody can see in ways that fit the table: what is in the rivers, called sets and bonus indicators, and ready hands for opponents as often as their riichi and calls suggest. It never reads another player's hidden tiles. The window shows the top three with how often each won, how often it dealt in and the points it averaged. It thinks for up to the chosen time per decision (10 seconds by default, set in the settings). It stops early when one choice is clearly ahead, and it always leaves about five seconds of the game's turn clock, or more, when it can read the clock. The engine's choice stands unless another is clearly better, and nothing is played until the look-ahead has finished.

Tenpai leaves the first six seconds at a table to the player. It can advance recognised result buttons. If a hand cannot be read or a move stalls, play that turn yourself: the window says which check failed, with a short code, and the advice keeps following the table. A turn autoplay has not finished goes to you with about two and a half seconds left. While you hold another tile up, autoplay waits.

## Building locally

Use .NET 10 and the Dalamud API 15 development files. From the repository root run `dotnet test plugins/Tenpai.Tests -c Release` and `dotnet build plugins/Tenpai -c Release`. The package is `plugins/Tenpai/bin/Release/Tenpai/latest.zip`. To compare policies by self-play, run `dotnet run --project plugins/Tenpai.Sim -c Release -- 100 7` (matches, seed); add `search rounds=128` to put the look-ahead in seat 0. Each build includes its own copy of the shared UI and the Nunito fonts.
