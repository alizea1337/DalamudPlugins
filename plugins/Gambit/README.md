# Gambit

A Dalamud plugin for Triple Triad: match advice, optional autoplay (off by default), deck advice, your card collection, an NPC tour and statistics. Use `/gambit` to open the window. Settings include English and German, light and dark colours and an option to hide the in-game highlights.

[Square Enix prohibits third-party tools](https://na.finalfantasyxiv.com/lodestone/topics/detail/36c4d699763603fadd2e61482b0c5d56cb2e4547). Using them risks account action. Gambit is a new plugin. If something goes wrong, type `/gambit bugreport` (or press **Copy bug report** in Settings) right after it happens and paste the report into an [issue on GitHub](https://github.com/alizea1337/DalamudPlugins/issues).

## Installing

Add this custom repository in Dalamud Settings → Experimental → Custom Plugin Repositories:

```
https://raw.githubusercontent.com/alizea1337/DalamudPlugins/main/repo.json
```

Gambit then appears in the plugin installer like any other plugin.

## Playing Triple Triad

Choose your opponent and deck. Gambit starts in advice mode and marks the card and the square to play it on. The match view shows immediate captures and the suggested square. **Compact** keeps the suggestion beside the board.

**Start autoplay** applies to NPC and player matches. It stays on across matches and when the window closes. Use **Stop autoplay** or `/gambit stop` to turn it off. Outside the NPC tour, challenges, deck selection and rematches stay with you.

The search considers replies and combinations. Early positions use a limited lookahead and face-down cards are estimated from game data. With five or fewer empty squares it follows the available moves to the end of the board for each estimated hand. If the board, rules or forced slot are unclear, play the turn yourself.

**Deck advice** suggests four corner cards and a flexible fifth from your registered cards, respecting the normal rarity limits. It favours sides that are hard to beat, such as two adjacent 8s or better. Turn on Reverse, Ascension, Descension, Fallen Ace or Chaos to adjust the suggestion. Your saved decks stay unchanged. **Collection** shows registered and missing cards. Search by card ID or by name in either language.

## NPCs and achievements

**NPCs** lists every Triple Triad NPC from the game data: beaten or open with its own rules, or locked with the quest it waits for. **Start tour** needs Provenance 0.55 or later: Provenance walks you to each open NPC you haven't beaten, nearest first, and Gambit talks to it, picks the Triple Triad entry, accepts the challenge and lets autoplay play. After a win it moves on; after three matches without a win it skips the NPC. The farm button beside an NPC stays for rematches until you have all its cards, at most 30 matches. You choose the deck in the game's window each match. The tour stops when a window doesn't react, when the game asks something it doesn't answer, or when you stop it or autoplay. When it ends, autoplay goes back to how you had it before the tour. Cards no NPC gives are listed only.

**Statistics** also shows NPCs beaten and cards registered against the next Triple Team and Triple-decker step from the game's achievement data.

## Building locally

Use .NET 10 and the Dalamud API 15 development files. From the repository root run `dotnet test plugins/Gambit.Tests -c Release` and `dotnet build plugins/Gambit -c Release`. The package is `plugins/Gambit/bin/Release/Gambit/latest.zip`. Each build includes its own copy of the shared UI and the Nunito fonts.
