# Changelog

## 1.0.1

**Autoplay**

- Autoplay no longer gives your turn back because of the tile you have just drawn. The game shows that tile raised, and Tenpai took it for you choosing a tile, so it handed the turn to you whenever it wanted to discard any other one.
- If you pick up a different tile from the one it chose and hold it, autoplay waits, and it goes on when you put the tile down.
- It now answers each call you are offered, also when a second one comes up before your next turn.
- Before it discards, it gives the game's list of calls a moment to come up, so that it doesn't discard past a riichi or a kan. When the tile you have just drawn completes your hand, it waits for the win to be offered.
- A ron that you or Tenpai passed on no longer makes it hand your next turn over to you.
- If it can't finish a turn, it hands it to you when about two and a half seconds are left at the latest.

**Look-ahead**

- The look-ahead now gets its time to think, so the Table page can show its win and deal-in percentages. Tenpai read the turn clock wrongly (15 seconds as 1), so in 1.0.0 it never had any.
- Autoplay takes longer over a move now, because it waits for the look-ahead: up to about half of the turn clock, or less if you set a shorter time in the settings.

**Bug reports**

- The log that goes into a bug report now follows the game: each hand from the deal to the result, the discards and calls Tenpai could read, and how it chose each move it played or suggested. Players appear as Player 1 to 4, never by name.

## 1.0.0

First release.

- **Advice at the Doman Mahjong table.** A blue outline marks the tile to discard. The Table page shows how close your hand is to ready, how many useful tiles are still unseen, and the other discards you could make.
- It plays for ordinary hands, seven pairs and thirteen orphans. It keeps red fives, declares riichi on a ready hand that can still win, takes the wins on offer, and calls pon, chi or kan only when that brings the hand closer or makes it worth more. It watches how likely each opponent is to be ready and folds to the safest tile when the risk is too high.
- **Look-ahead.** The best few choices are each played to the end of the hand many times; the window shows the top three with how often each won, how often it dealt in and the points it averaged. You choose how long it may think (10 seconds by default). It never looks at anyone's hidden tiles.
- **Autoplay**, off by default and off again after every restart. It plays every table, ranked matches included, until you press **Stop autoplay** or type `/tenpai stop`. If a discard isn't the tile Tenpai chose, it turns autoplay off and says why in chat.
- **Compact** keeps the suggestion beside the game. **Reading a hand** explains the advice with an example hand.
- **Statistics** for each character: matches, average place, placements, rating, hands won, hands dealt into and riichi, for the last 7, 14 or 30 days or all of them. Only numbers are saved, on your PC.
- **Unlock and queue.** While Doman Mahjong is locked, the window lists the quests that unlock it, and with Provenance 0.54 or later installed it can play them for you; `/tenpai stop` stops them again. Once it is unlocked, a button registers you for a match in the Duty Finder, and it can register you again after each match.
- An entry in the server info bar (a boxed T) opens and closes the window, and its tooltip says what Tenpai is doing.
- English and German, light and dark colours. `/tenpai bugreport` copies a bug report to paste into your message.
