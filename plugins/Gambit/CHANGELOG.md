# Changelog

## 1.0.0

First release.

- **Advice in Triple Triad matches.** Gambit marks the card to play and the square to play it on. The Match page shows the suggested square and how many cards it captures straight away; **Compact** keeps the suggestion beside the board. Face-down cards are estimated from the game's data, and near the end of a match it looks at every move to the last square.
- **Autoplay**, off by default and off again after every restart. It plays NPC and player matches until you press **Stop autoplay** or type `/gambit stop`. Outside the NPC tour, challenges, decks and rematches are left to you. If a card doesn't land on the square Gambit chose, it turns autoplay off and says why in chat.
- **Deck advice** builds a deck from the cards you have: four strong corner cards and a fifth that fits, within the game's rarity limits. Turn on Reverse, Ascension, Descension, Fallen Ace or Chaos to get a deck for those rules. Your saved decks are never changed.
- **Collection** shows the cards you have and the ones you're missing. Search by card number or by name, in English or German.
- **NPCs** lists every Triple Triad NPC: beaten, open with the rules it plays, or locked with the quest it waits for.
- **NPC tour** (needs Provenance 0.55 or later): Provenance takes you to each open NPC you haven't beaten, nearest first, and Gambit challenges it and lets autoplay play. After a win it moves on; after three matches without a win it skips that NPC. It stops before a match fee would leave you with less MGP than you chose to keep. The tour turns autoplay on, and when it ends autoplay goes back to how you had it.
- **Card farming**: rematches one NPC until you have all its cards, 30 matches at most.
- **Statistics** for each character: matches won, lost and drawn, where you played, MGP and cards won, and how far you are towards the next Triple Team and Triple-decker achievements.
- **Unlock and queue.** While Triple Triad is locked, the window lists the quests that unlock it, and with Provenance 0.54 or later installed it can play them for you; `/gambit stop` stops them again. Once it is unlocked, a button registers you for the Battlehall or the Invitational Parlor in the Duty Finder, and it can register you again after each match.
- An entry in the server info bar (a boxed G) opens and closes the window, and its tooltip says what Gambit is doing.
- English and German, light and dark colours. `/gambit bugreport` copies a bug report to paste into your message.
