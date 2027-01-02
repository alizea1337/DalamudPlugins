# Provenance

Turns a Teamcraft list into finished items. Provenance works out every material down to the
crystals, shows where each one comes from, and then gets it all and crafts it for you: retainers,
books, vendors, monster drops, gathering, fishing and crafting in one run.

Open it with `/provenance` (or `/prov`). The pages are in a sidebar: Browse and Plan on top, then
Run under Status, Cosmic Exploration, Tribes, Custom Deliveries, Grand Company, Logbook, The Diadem, Ocean Fishing, Levequests and Relics under Expeditions, Character and Places under Tools, and the settings, one page each for General, Interface, Crafting,
Gathering, Fishing, Monster drops, After the order, Navigation and Security. The *Places* page lists where a run
crafts and where it goes when it ends: inn rooms, houses and apartments from your teleport list, and spots
saved where you stand (with a name and how close the run has to get). Each place has two ticks, *Craft here*
and *Go here when a run ends*, plus *Go* (make the trip now, to watch it) and *Remove*; a place the
character can't reach right now is greyed out with the reason. The Interface page sets how
the window looks: *Interface scale* (75% to 150%) sizes the spacing, buttons, icons and the window,
*Text size* (75% to 150%) sizes all its text, *Tooltip size* sets how big the hover texts are,
*Colours* picks the accent, background, cards and text (colour wheel or hex code), and *Reduce motion*
keeps it from sliding things around. The first time a new user opens the window, a short tour covers it
until it's finished or skipped, walking through the plugins a run needs, the character, where the run crafts,
supplies, safety and the interface with the real settings; *Take the tour again* under Settings › General replays it.

## What it does


- **Import** a Teamcraft list (*Import list* on the Browse page) in any of three forms:
  - a list link (`ffxivteamcraft.com/list/…`), downloaded from Teamcraft's public database,
    with item and recipe ids, so it works in any client language;
  - an import string (`ffxivteamcraft.com/import/…` or the bare string);
  - the text from Teamcraft's *Copy as text*. Pasting the whole list is fine: materials are
    recognised and dropped, and only the final items stay.

  By default only the amounts still left to make are imported; *Ignore Teamcraft progress*
  takes the full amounts.
- **Browse** every recipe and gatherable (mining, botany, fishing) and the monster drops a run can farm, with a name search,
  job filter (*Monster drops* has a chip of its own) and level range, and add them to the order. The search takes filters too, such as `job:fsh is:reduction level:50-70` or `is:ready cat:metal`:
  see [Searching in Browse](docs/search.md), or the *?* next to the search.
- **Order queue** (Plan): add favourites to run after the current order. A stop or failure keeps the remaining orders for later.
  *Preview shared materials* checks the next favourite against the current order. *Combine orders* groups compatible
  *Make more* requests into one plan and tracks each share. *Split orders* restores the originals before starting.
  Restock targets and orders with saved timed gathering progress stay separate.
- **Favourite orders** (Browse, the *Favourites* chip, or the star on an item to keep just that item): save the order as it is to make it again
  later. On the Plan page, *Save as favourite* keeps all the items together, with their quantities, recipes and HQ choices. Each favourite loads with one click (replacing the order, or added to it), renames in
  place, takes the current order over it, and copies out as Teamcraft text (one "10x Item" per
  line, which Teamcraft and Provenance's own import read back).
- **Plan** lists what you're making, then every material once with its total for the whole
  order, grouped by how it is obtained: to gather (timed nodes marked), to fish, to buy (with the bait the fish need), monster
  drops, and intermediates to craft first, plus the crystals. Each row shows how many are still
  to get and how many you have against how many the order needs. Owned items count from your inventory, crystals and
  saddlebag; the Armoury Chest never counts for materials. The plan lists anything the run can't get on its
  own, and the order can't start until you have those. Double-click an item name on the plan to copy that name. Items you need to get yourself also have a copy button.
- **Character**: *Check character* reads every crafter's and gatherer's level, the gearset a run
  would use (highest item level) with its Craftsmanship/Control/CP or Gathering/Perception/GP,
  specialist and Manipulation, and which master books and folklore tomes you have. The job you
  are on is measured live; other jobs are worked out from their gearset's items and materia plus
  the base stats measured on a job of the same kind. The plan uses levels, master books and
  folklore tomes live: a recipe you can't craft yet or a legendary node you can't see becomes
  *get it yourself*, with the reason. Food and medicine for crafting and for gathering are picked here
  too; every stat shows what they add in brackets, for example `5,844 (+92)`.
  *Plan materia melds* compares the current and suggested totals for each job. Choose a piece to see
  which materia to keep or retrieve and what to meld in each slot, including advanced slots.
  *Edit stat targets* lets you set the unbuffed totals the plan should aim for.

- **Run (gathering)** uses the game clock for gathering and fishing windows. Until the first reading it uses
  your computer's clock. During a loading screen it keeps the last known time difference.
  Provenance picks the next node (timed nodes while
  they are up, then the current zone, then the cheapest teleport), changes into the gatherer's
  best gearset, travels and flies there, finds the node among its known spawn spots, and works the
  gathering window with a rotation solver (ported from GatherBuddy Reborn) or the collectable
  rotation, always to the end of the node. Items that only come from aetherial reduction are gathered
  or fished as collectables (Collector's Glove on for those fish, rod or spearfishing, with their bait;
  *Fish for aetherial reduction* in Settings, Fishing is off by default, because a catch can take hours of bad luck) and reduced
  between nodes and catches. Between nodes it extracts materia (never filling the bags to the free-slot limit) and reduces spare
  collectables. Node positions it sees are remembered on your PC (never uploaded). *Pause*
  finishes the current node (or catch) first. When space runs low, an order can craft a batch to free
  slots, then carry on gathering. The run still stops at the free-slot limit or after too many knock-outs.
  A duty pauses it until the duty ends.
  Every stop shows a notification and a chat line.
- **Run (fishing)**: Provenance fishes by itself too, rod fishing and spearfishing, with logic ported
  from AutoHook and GatherBuddy Reborn (neither plugin is needed). It picks the fishing hole by the
  fish's time and weather window, your Fisher level and where you can teleport, changes into your
  Fisher gearset, goes to a recorded place to stand and faces the water. Only the fish the order
  needs are hooked, with the right hookset, plus whatever leads to them: mooch chains, and the fish
  for Fisher's Intuition timed to the window. Patience, Chum, Surface Slap, Identical Cast and the
  lures are used when the catch calls for them, with cordials for GP. When the fish turn wary it moves
  to another stand; when they sense something amiss it tries another spot. Spearfishing goes from
  node to node and gigs only the wanted fish. Fish come in as normal items (Collect stays off), and
  fish caught on the side are thrown away once gathering is done (a setting; Release is never used).
  Gathering and fishing share the run: a fish whose window is open comes first, then nodes, then fish
  that always bite, and a switch waits for the node or catch under way. Places to stand that work are
  remembered on your PC (never uploaded).
- **Run (crafting)**: after gathering, every recipe is crafted, intermediates first, on the job's
  best gearset, with repairs, your food and medicine, and a Raphael rotation for your live stats.
  For HQ orders, Provenance uses HQ ingredients first and aims for HQ on the parts too. If your crafter
  is level 80 or above and at least ten levels above a recipe, its ingredients can be normal quality.
  Expert recipes and recipes with a minimum quality keep their HQ ingredients.
  With *Extract materia* on, Provenance extracts materia from gear at 100% spiritbond when the recipe
  changes, before waiting for materials or when crafting ends.
  After gathering or fishing, it checks the next crafting job's gear when crafting resumes.
  *Repair gear below* also covers gathering and fishing gear, between gathering points and fishing holes.
  With *Adapt to crafting conditions*
  on by default, the Crafter checks every step of supported recipes. Raphael can plan the remaining
  actions again when conditions change the outcome or the game refuses a supported action. If Raphael
  takes more than six seconds on a condition change, the Crafter checks for a smaller edit that improves
  quality and still finishes the item. Pause and Stop wait for the item
  being crafted. Recipes whose materials aren't in your bags are skipped and listed.
- **Simulate** on the game's Crafting Log or Gathering Log opens a larger window for the selected recipe or
  item. Run up to 5,000 trials without spending materials or GP. Compare completion, maximum quality and
  expected HQ chance, or check yield and GP for one supported mining or botany node. *Cancel* keeps completed
  trials. You can also use `/prov simulate`, `/prov simulate 5000` and `/prov simulate cancel`.
  [How the estimates work](docs/faq.md#how-do-i-try-a-recipe-or-gathering-node-without-using-supplies)
- **Expert recipes** can use actions that sometimes miss when a rotation falls short. This can cost materials.
  *Allow risky actions on expert recipes* starts on under *Settings → Crafting → Adapt to crafting conditions*.
  Turn it off to keep guaranteed actions only. If the game cannot confirm a step, finish the craft manually
  and check your bags before starting again.
- **Crafter** (under *Run*): crafts the recipe open in the game's crafting log, a number of times or as many
  times as your bags allow, from what's in your bags only: parts the recipe needs are crafted first from bag
  materials, and nothing is gathered, bought or fetched from retainers. The page shows the recipe, what Raphael's
  rotation reaches (its steps, the quality and how often it comes out HQ), the time it takes, and each material
  with how many a craft takes, how many are in your bags and how many are crafted first. *Aim for high quality*
  asks for quality on the recipe and its parts. With it off, the Crafter still aims for any compulsory minimum.
  Crafting is the same as an order's (gearset,
  repair, materia extraction, food and medicine), crafts where you stand, and Pause and Stop wait for the item
  being crafted. It stops when you log out, a duty starts, you are knocked out, the bags reach the free-slot limit
  or the run's time limit is up.
- **Scrips**: master books and folklore tomes the order needs are bought at a scrip or token
  exchange and read before anything else. Materials only sold for scrips (white, purple or orange,
  such as Flint Corn for orange crafters' scrips) are bought there too. With *Earn scrips when short*
  (Settings), a run that is short of scrips first makes or gathers collectables your jobs can handle,
  turns them in at a collectable appraiser, then buys what the order needs; past the 4,000 cap it
  earns and buys in rounds. Gathered scrips are earned with up to four kinds of collectable at once
  (with one from a normal node when the quickest is a timed one and your jobs can gather one): the run
  gathers whichever it can now and ends the round as soon as the collectables in your bags pay what is
  short. Collectables don't stack, so a round ends early when the bags are nearly full, and the next
  round earns the rest. Crafted scrips still use one recipe. Open-water and spearfishing catches can also earn gathering scrips. Only catches meeting the appraiser's minimum count.
- **Monster drops**: items only monsters drop are farmed with a basic combo on the combat job picked
  in Settings (an item added from a monster drop row in Browse is farmed even when it could also be bought, gathered
  or crafted), in its highest item level gearset, one monster at a time. With Gysahl Greens in your
  bags the chocobo is called and put in the stance you pick (attacker by default). Spawn areas
  come from Teamcraft's crowd-sourced data, so not every drop is covered. When one eligible spawn can supply
  several drops without raising the highest monster level in the original selection, the run can group
  those targets first. It checks each item separately before moving on.
- **Where it crafts**. By default an order uses the nearest reachable place marked *Craft here* in
  the current zone, choosing randomly between places with similar travel times. Turn on *Choose a
  random crafting place for each order* on the Places page to include farther spots. During a stretch of
  crafting, the order keeps its random choice for as long as that place remains eligible.
  If none are reachable in this zone, *Go to the nearest place*
  applies the same choice across other zones. With *Craft where it's safe*, or with no reachable
  place anywhere, the run stays where it is if it's safe or the zone has no aetheryte. Otherwise it
  goes to the nearest aetheryte. The plan shows when it expects to use this fallback.
  Cosmic Exploration never leaves the planet to craft: it walks to a crafting
  place on that planet before taking a crafting mission, otherwise it crafts where the character stands.
- **After the order**: stay, go back to where the run started, or go to the nearest place ticked
  *Go here when a run ends* in Settings. If you're already at one, you stay there.
  If the game asks whether to use a teleport ticket during a trip or on the way home, choose in the game window, or set
  *Aetheryte Tickets* (Settings, Navigation) to answer it for you. Both answers teleport. If you stop or pause the trip
  while the question is open, or it ends after a minute without an answer, choose either one: Provenance then cancels the
  teleport. If you resume before you answer and the trip still needs that teleport to reach another zone, it waits for your
  answer again and goes ahead with it. A Logbook trip to sell to a merchant doesn't: answer before you resume it. A
  teleport within the zone that would only save time is given up after a minute without an answer, and the trip goes on
  without it.
  Close any open Yes/No question and let a pending teleport finish before starting another teleport.
- **Security**: advanced unstuck, refusing trade requests, staying active (not marked Away) while a run
  works, and limits for a run (gil, time, knock-outs, free inventory slots). Pending vendor orders count against
  the gil limit. Receiving gil elsewhere does not refill the vendor allowance.
  *Keep progress for review* in Security lets you check an interrupted order on Run before approving a fresh start.
- **Logbook** under *Expeditions* shows the Crafting Log, the combined Miner and Botanist Gathering Log,
  the Fish Guide and the Hunting Log. On the first three tabs choose *Start missing entries*.
  Provenance uses your character's in-game records. It makes each missing recipe on its own class,
  gathers nearby discoveries, and uses the target fish's bait, time and weather.
  On the Gathering Log tab, choose **Miner**, **Botanist** or **Both**.
  The Gathering Log can pick nearby entries across levels and use remaining attempts at the same
  point for several ordinary discoveries. It gives priority to reachable points that close within
  ten minutes and can come back to a missing point while working on other entries.
  The Fish Guide can catch several ordinary fish at one spot with the same bait.
  The Crafting Log groups up to ten missing recipes at a time, favouring
  shared materials and gathering points. It checks the combined ingredient list against your bags and any
  retainer withdrawals. Move saddlebag ingredients into your bags first. If you tick *Craft here* on the
  Places page, the Crafting Log uses one of those places for the whole batch, including intermediate items.
  It checks the spot before it starts crafting and when it resumes. Between timed nodes, it allows for
  the return trip and, if you're elsewhere, the trip to the crafting place.
  When a timed node stays closed for a while and nothing else is left to do for the batch, it works on other recipes meanwhile.
  The Crafting Log and Fish Guide work in groups of ten levels. They sell spare items after each group.
  The Gathering Log can finish the available route before selling. All three can sell with fewer than
  10 bag slots free. Before selling, the Crafting Log can make room with a recipe that is ready to craft.
  *Sell spare Logbook items* is on by default for crafting, gathering and fishing. *Start a Fish Guide voyage* chooses a
  sailing where you can catch a missing fish. The fourth tab, *Hunting Log*, groups remaining targets by area
  for each class and your Grand Company. Pick a target to travel there or hunt it with the displayed job.
  *Hunt every target* compares estimated travel times for the open-world targets your job can handle.
  The hunter deals with
  other monsters that attack you or your chocobo and waits for stuns to wear off. Dungeon and FATE
  monsters stay with you. The Hunting Log never sells your drops.
- **Ocean Fishing** registers with Dryskthota for the Indigo or Ruby route, fishes all three grounds and changes
  tackle during spectral currents. It aims for voyage points by default. Switch on *Focus on voyage missions*
  to favour unfinished objectives. The page shows the sailing schedule, rewards and voyage achievements.
- **The Diadem** gathers a selected material as Miner, Botanist or Fisher. Clouded gathering points and umbral
  fish follow the duty’s weather. Choose *Return for inspection* for Flotpassant to inspect full batches of what the run gathers.
  At level 80, Miners and Botanists can use the Aetheromatic Auger on creatures that drop the selected material.
  The shopping list earns missing Skybuilders’ Scrips and spends them at Enie. *Kupo of Fortune* lets you earn
  a voucher with eligible crafted deliveries to Potkin and choose which side Lizbeth should scratch, or keep it to play yourself.
- **Cosmic Exploration** (*Expeditions*): a loop of stellar missions with your crafters, Miner, Botanist and
  Fisher. Pick a Cosmocredit amount, a shopping list, a tool stage, a class score or a class level.
  You can also keep running until stopped or pick *Selected missions*. Unfinished missions start ticked. The run takes a
  ticked mission when the board offers one and the best other mission meanwhile. Gold clears the tick on ordinary missions.
  On Auxesia, crafters, miners, botanists and fishers can select their three Tool Mastery missions. The class needs its
  final cosmic tool to take them. Reaching both score targets clears the tick. A crafter makes one item at a time and
  reports a partial score if there is only time or material for the first target. The *Master missions (Auxesia)* extra
  gives available Master missions priority when they contribute to the goal. The Plan page shows the next mission for each selected class
  and how it contributes to your goal. The shopping list supports Cosmocredits, dronebits and each planet’s exploration tokens.
  - *Red alerts and critical missions* is enabled by default. The run finishes its current mission, then helps at the active collection site. Switch it off to skip alerts.
    *Mech ops* joins as ground support. *Apply as a pilot* lets the expedition spend a licence on the pilot lottery.
    A separate setting allows it to buy a missing licence for up to 1,000 planetary credits.
  - *Artifact Search* uses a drone module on Oizys or Auxesia and returns the recovered record to Kaede for appraisal.
    Two-class missions on Sinus Ardorum and Cosmic Fortunes are also available under *Extras*.
  - Miner and Botanist missions: limited gathering points, item counts, time attack, chains, Gatherer's Boon
    and collectables. The loop flies round the mission area's gathering points in the shortest order,
    skipping the used-up ones, and picks the actions for the mission: Solid Reason and Wise to the World for
    chains, the Gifts for boons, the yield planner for item counts, the collectable rotation with Collector's
    Stellar Standard for collectables, and Greater Reach when it lights up. Before a chain or boon mission it
    waits for full GP (two minutes at most; cordials when they're on). It reports as soon as the mission is
    gold (a time attack as soon as the items are in), reports whatever medal it has when time is nearly up,
    and abandons it only below bronze. Chain and boon missions are judged from your GP and Perception; the
    others are tried once, then judged by what your runs scored. Stellar Reduction uses items in the mission pouch.
  - Fisher missions: a variety of fish, the fish asked for or so many fish as quickly as possible, a variety
    of fish with limited bait, the largest fish (with limited bait or within the time limit), collectables
    (with limited bait or within the time limit), size, and number and size. The loop flies to the mission's
    fishing hole, steps onto one of its recorded places to stand (the one that worked last time first),
    faces the water and fishes with the mission's bait. It hooks only bites that could be a fish that still
    counts, by the tug and how long the bite took (on a variety mission, kinds not caught yet; on "so many
    fish", whatever bites), so now and then something else comes in. Collect is on for collectables, and
    Stellar Hookset and Multihook go on the mission's fish when the mission lends them. On the size missions
    it uses Patience when *Use fishing buffs* is on and the right hookset is known for every fish that counts. Wary fish, or a place the line can't be cast from, move it to another place to stand.
    It reports as soon as the mission is gold (a quick one as soon as its fish are in), reports whatever
    medal it has when time is nearly up or the limited bait runs out, and abandons it only below bronze.
    Fisher missions are tried once, then judged by what your runs scored. Missions whose fish aren't in
    Provenance's fish data show a reason on the Plan page.
  - *Cosmic tools*: raises the ticked classes' cosmic tools to the stage you pick. Each class gets a weight:
    the highest goes first, classes of the same weight take turns. Missions are picked by the research they
    pay that the next tool still needs (silver ones too, when they pay more of it), and the loop flies to
    whichever open planet's missions pay it most. As soon as a tool has the research, the loop upgrades it at
    Researchingway; the new tool only goes on when it beats the main hand in the class's gearset (research
    comes in either way). Miner, Botanist and Fisher work through their own missions. With the Tools goal selected,
    the Classes card on the Cosmic Exploration page shows each character's last confirmed tool stage and research
    amounts for each class, with the time they were read.
  - *Class score*: raises the ticked classes' cosmic class score to a target (500,000 earns a class its
    title), on the missions that bring the most score an hour.
  - For Cosmocredits, missions of class A and up that keep the gold count going count with its bonus.
  - *Class levels* works on the selected classes, in priority order, until each reaches your target level.
    The planetary shopping list supports Cosmocredits, dronebits and Exploration Tokens. An ordinary order
    can also buy an item at an unlocked planetary exchange when you have its currency.
  - Material Miracle is used on crafts whose rotation alone doesn't reach full quality; each of its
    conditions is then re-planned on from the game's numbers.
- **Grand Company** (*Expeditions*) visits your personnel officer for daily Supply and Provisioning missions.
  Select jobs, starred requests or just jobs that can earn EXP. The last officer list shows likely rewards
  until the daily reset. The expedition checks the officer again, hands in eligible stacks from your bags,
  then prepares missing items. It pauses before a reward would exceed the seal cap.
  With *Hand in what fits*, it first hands in other ready items whose rewards still fit.
- **Sightseeing Log** (the last tab of *Logbook*) shows missing and recorded vistas and forecasts time and weather.
  Travel takes you to the vista, and dives to the ones in open water where you can fly. With *Use the emote at the vista* on, Provenance steps or lands inside
  its area and uses the emote when the time and weather fit; jump puzzles stay with you.
- **Custom Deliveries** (*Expeditions*): the week's custom deliveries for crafted and gathered requests,
  planned, made and handed in. The page shows the deliveries left of the 12 a week and when they reset, the
  bonus requests, and each client's level, this week's requests and what the next level brings; a locked
  client names the quest that unlocks it (the run doesn't do quests). Start plans the week for the goal:
  *Rank up* (the clients below the top level first, the lowest first, up to their next level each round, at
  the lowest collectability, since every tier gives the same satisfaction; deliveries left over go to the
  clients at the top level, bonus requests first), *Scrips* or *Gil* (bonus requests first; crafted requests
  at the best tier your gear reliably reaches, gathered ones at the top tier), or *Achievement* for the
  twelve client titles. Each client awards a title at 150 deliveries. Use *Include in the run* for the clients
  whose titles you want. The closest known title comes first, and a client at 149 gets one hand-in.
  Each client row shows the title and your lifetime progress. The last confirmed count is saved for each character and client, including across weekly resets.
  Until you pick a goal, it is
  Rank up while any client you've unlocked is below the top level, otherwise Scrips. The run takes what's in
  your bags first, buys the other components from the vendor next to the client (crystals are never bought:
  they come from your bags), crafts with a Raphael rotation or gathers the collectables, and hands everything
  in on one tour, the Firmament included (through Foundation's aetheryte and the Firmament's own aethernet; on
  your home world only). At a rank-up the rewards are accepted and the cutscene skipped (*Pause for rank-up
  cutscenes* pauses for it instead). A rank-up changes the client's requests, so after the tour the run plans
  again while deliveries are left. The *Achievement* goal can continue through the week's allowances. The
  run can also try another included title if a visit fails. The other goals run up to three rounds after successful hand-ins. A
  delivery whose scrips would go over the 4,000 cap is normally left out. Turn on *Hand in even when scrips
  would be lost* to allow it for every goal. With this on, the *Scrips* goal favours requests that still pay
  when any scrip balance would hit the cap. For clients below the top level under *Rank up*, you can use
  *Deliver anyway while ranking up* on its own. Only the scrips above the cap are lost. Open a client's
  row to find *Include in the run*. With *Achievement* you can choose a client before unlocking them.
  The week's plan (what goes to whom, made by
  which class, at which collectability, and who gets nothing this time and why) shows on the page, and on the
  Plan page when no order is on it and there's something to deliver; Pause, Resume and Stop are in the action
  bar and the compact strip (`/prov compact`). Fish and spearfishing requests come later.
- **Tribes** (*Expeditions*): the daily allied society quests.
  - The page: all 20 allied societies; whether each is unlocked and, if not, what's missing, with
    *Unlock <society>* to play its unlock quests (greyed with the reason when a quest outside the chain, a class
    level or a step Provenance doesn't do keeps the next quest from being played); rank and reputation, with the dailies and days to the next rank and to the society's
    top rank (Bloodsworn for most, Sworn for the Ixal); a notice when a rank quest is ready; today's quests
    from each giver, worked out in advance and checked against the game when you talk to the giver, each
    with what it asks and as which class, and marked "the run does it", "do it yourself" (with the reason) or
    "needs …" (crystals, a class level, a saved gearset, a combat job, or an item to wear, such as the Ixal's
    Ehcatl Wristgloves); the combat job the fights are done on; the allowances left and the countdown to the
    daily reset (15:00 UTC, shown in your local time); what each rank opens in the society's shop and what
    you already own; and the achievements and titles.
  - The run, for all 20 societies. The crafter and gatherer societies (the Moogles, Dwarves, Loporrits, Yok
    Huy, Namazu, Qitari, Omicrons and Mamool Ja, and the Ixal's crafting dailies) have been done since 0.22.
    The dailies of the 11 battle societies (the Amalj'aa, Sylphs, Kobolds, Sahagin, Vanu Vanu, Vath, Kojin,
    Ananta, Pixies, Arkasodara and Pelupelu) and the Ixal's dailies with a fight or a password are new. The
    run takes them too, apart from the ones listed below as "do it yourself", and they're still being tested:
    please send a bug report when one goes wrong. If you used Tribes before they were added: the battle
    societies are ticked from the start, so with a *Monster drops* job set the day's 12 allowances now also go
    to them (under *Rank up* the lowest ranks first), and battle dailies already in your journal are picked up
    and fought. Untick a society on the Tribes page to leave it out.
    The run takes today's quests within the 12 daily
    allowances: up to 3 from each giver (the Ixal and the four ARR battle societies have one giver for each
    rank, so more than 3 a day there), and on the day you rank up the 3 more the giver offers when the new
    rank has dailies of its own (reaching Sworn gives none for most societies, reaching Bloodsworn none for
    any). Dailies already in your journal come first, and one accepted before the reset first of all, since
    the game gives no new dailies until it's handed in. The run does the errands too: talking, handing items
    over, emotes, `/say`, key items, quest mounts and so on. A `/say` is the quest's own phrase, said once;
    if the game doesn't take it, the run hands that step to you. An emote gets one more try after 15 seconds
    when nothing changed.
    Crafting quests are crafted with a Raphael rotation: the fastest one, or one for full quality when the
    quest only counts its item made high quality (the page says "high quality only"; a normal-quality one
    doesn't count, so after two tries without one the run asks you). Crystals come from
    your bags, then retainers, then gathering; otherwise the quest is left out, with the reason. The crystal
    check assumes up to 4 crafts a quest, since the game only says how many once it's accepted. Gathering
    quests are done as Miner or Botanist at the society's own nodes. Today's plan shows on the page, and on
    the Plan page when no order is on it and there are dailies to do; Pause, Resume and Stop are in the
    action bar and the compact strip.
  - Fights (new, and still being tested like all battle dailies):
    - The job: a battle society's daily is accepted and fought on the job picked under *Monster drops*
      (Settings) when it qualifies: Provenance has a combo for it, it's at the quest's level, and it has a
      saved gearset (the job you're on needs none). When it doesn't qualify, the daily goes to the combat job
      you're on, if that one qualifies. A job that was on earlier in the same run also counts. Otherwise the
      quest shows "needs …" and isn't accepted. Fights use the basic combo and the chocobo as set under
      *Monster drops*.
    - What it fights: on a combat job, the quest's own enemies and whatever attacks you or your chocobo.
      Other monsters, FATE monsters and enemies someone else is fighting are left alone. As a crafter or
      gatherer the run doesn't fight; it carries on with its step. Riding its own mount on the way, it rides
      on past things that attack unless they're the quest's, and fights when it's still attacked on arrival.
      On a quest mount with an action, that action is used on the quest's enemies, and the run rides on past
      anything else.
    - Key items: where a quest has an item for a weakened enemy, the run stops attacking and uses it. An item
      that can be thrown from 10 yalms or more is thrown first, and where the quest wants nothing else of the
      enemy only the item is used.
    - Health: before going after the next of the quest's enemies, or a step close by that can call some up,
      the run waits for health to come back to 70% (at most 40 seconds). At level 100 it doesn't wait before
      enemies below level 85. Whatever attacks is fought at once.
    - When a fight goes badly: an enemy that isn't attacking and can't be reached or hurt is left after a
      time (45 seconds without reaching it, 30 seconds without hurting it, 3 minutes in all). Something that
      attacks is fought for as long as it takes, with a notification after 3 minutes; one that can't be
      reached or hurt is left for 30 seconds while the run carries on with its step, then tried again. After
      two enemies left, or 15 defeats that didn't move the quest on, the run pauses and asks you once the
      fighting is over (at the latest after 3 minutes, saying you're still in combat). A paused run doesn't
      fight back.
    - Knock-outs count against the *Knock-outs* limit (Settings, Security). The run returns, leaves the quest
      it happened in to you for today, waits for Weakness to wear off before the next fight, and plans the day
      again. When the game doesn't offer the return within 90 seconds, the run stops and tells you.
    - Ixal dailies with a fight are accepted as a crafter like the Ixal's others. For the part of the quest
      with the fight the run changes to the *Monster drops* job, and back to the crafter at the NPC for talks
      and hand-overs, always out of combat. That job needs level 50 and a saved gearset; without it the quest shows "needs …" and isn't
      accepted.
  - *Pause for rank quests* is optional under *Rank up*. When a report fills the bar and more reports for
    that society are ready, you can travel to the rank quest if its giver is known. Complete it yourself
    or resume for the other rewards.
  - Goals: *Rank up* first takes the dailies that fill each society's bar, the lowest rank first;
    allowances still left after that go to more dailies, since they still pay currency, gil, crystals and
    EXP. A society whose bar is full waits for its rank quest: it gets
    a notice, and its allowances go elsewhere. *Currency* (for the society shops) takes as many dailies as
    the day allows; the givers whose dailies pay none of the society's currency come last: the Ixal's below
    Respected (no Oaknots) and the ARR battle societies' Neutral and Recognized ones (a Venture, no tokens).
    *Levelling* takes each daily on your lowest class that qualifies; a battle quest only on a combat job at
    least 5 levels above the quest's level, the lowest such job, since the basic combo has little healing and
    ARR society quests aren't level-synced (when no job is that far above, the job it's fought on under the
    other goals). Between classes of the same level the *Monster drops* job comes first, then the better-geared
    one. Currency and Levelling keep doing the dailies of a society whose bar is full. Until you pick one, the
    goal is Rank up while a ticked society is below its top rank, then Currency; a society counts for that
    only when the run can take one of its dailies today (a battle society doesn't while no combat job
    qualifies for its dailies). Under Rank up and Currency a crafter's or gatherer's quest is accepted on your
    current class when it qualifies, otherwise on your best-geared one, and a battle quest on the *Monster
    drops* job or, when that one doesn't qualify, on the combat job you're on (see Fights).
  - Options: *Include in the run* in each society's opened row; *Pause for cutscenes* (otherwise they're
    skipped); *Leave out quests that /say in public* (off to start), which skips those quests altogether;
    *Hand in even when tomestones would be lost* (off to start), for characters at the tomestone cap: when the
    game warns that a hand-in would lose only Allagan Tomestones or reputation, the run answers Yes (a warning
    about reputation alone is always answered); *Hand in at full reputation even when Company Seals would
    be lost* (off to start), which only covers warnings listing Reputation at the daily's report. A
    warning listing both Company Seals and Tomestones needs both settings. Unrecognised rewards still
    need the player's decision; and
    *Note what the run would do while I do society quests myself (for bug reports)* (on to start, and only
    active once you've opened the Tribes page). While you do a society quest by hand and no Provenance run is
    going, it notes in the debug log what the run would do, with no player names. Bug reports carry it, which
    helps check the run before it acts.
  - Never done by the run: these are marked "do it yourself", with the reason, and not accepted.
    - Shooting and bow minigames (the Namazu's bow; the Kojin, Ananta and Pixies snipes): the only known way
      to automate them fakes the minigame's result to the game, and Provenance doesn't fake results.
    - The nine ARR FATE dailies: they wait on a named FATE spawning, sometimes only after other FATEs, which
      can take a long time.
    - The Ixal's "Deliverance": it has a quota system of its own.
    - Fisher for the gatherer dailies: the game data has no fishing spot or bait for those quest fish, so
      gatherer dailies are taken as Miner or Botanist.
  - Not yet done by the run, and "do it yourself" for now, with the reason:
    - The Dwarves' cannon dailies, "Demolition Demo" and "Substitute Tester": the cannon has to be aimed.
    - Dailies whose emote goes to people or things the quest doesn't name (it only points at an area or an
      object), since the run only emotes at someone it's sure of: the Moogles' "The Moogle Motivator", the
      Yok Huy's "Romanced by the Stone", the Kobolds' "Hells Have No Fury", the Vanu Vanu's "Dance
      Commander", "Electric Gunduloo" and "Wildwort and Sundrop", the Kojin's "You Have the Rite", the
      Ananta's "When Feathers Fly" and the Arkasodara's "Blood from a Stonemason".
    - The Sylphs' three stealth dailies, "Now You See Me", "Waterbringer" and "Mist Opportunities": they're
      done while a spell keeps you unseen, before it runs out.
    - The nine Ixal dailies with a step for a Miner, Botanist or Fisher partway through: the run doesn't
      change to a gatherer inside a quest yet.
  - Planned for later releases:
    - Rank quests, started with *Do the rank quest*, escort and follow steps included, and with them the
      intersocietal quests for the "Allied" rank. Three rank quests hold a
      solo duty (the Kojin's "A Test of Courage", the Ananta's "Schism between Sisters", the Pixies' "As the
      Heart Bids"): the run warns you beforehand and pauses at the duty for you to do it, then Resume
      carries on. Two contain a minigame and stay "do it yourself": the Kojin's "Under Wraps" and the
      Namazu's "Out of the Frypan". Until then rank quests are yours to do.
    - A shopping list for the society shops.
- **Navigation**: Provenance moves your character with its own navigation. It walks, rides
  and flies, and takes lifts, ferries, aethernet shards and cosmoliners on the way. Each zone you enter is
  mapped in the background and the map is kept on your PC for next time; *Map building speed* sets how much
  of the PC that may take. A bar at the top of the screen shows progress while the map loads or builds.
  Once the map is ready, the bar disappears. Click *Map: Ready* in the server info bar to open the
  *Navigation* page under Settings. *Show the path and map* draws
  the trip's path and the mapped ground into the game world. A trip it can't make stops with the reason. When
  another plugin steers your character at the same time, the run pauses with that reason, or stops where it can't
  be paused. *Preferred city for shopping* sends runs to Limsa Lominsa,
  Gridania or Ul'dah when that city sells what they need for gil. After a game update that changed the game's movement, a run
  that moves the character doesn't start until a Provenance update; it says so.
- **Travel tools**: `/prov tp <aetheryte>` teleports with Provenance's own teleport (no other
  plugin), `/prov flag` walks or flies to the map flag in the zone you are in (not while a run is working). To a flag in another
  zone it travels as a run does, says each teleport's aetheryte and price in the chat before the cast, takes no ferry with a fare
  and stops when you are attacked; not while a run is paused, and not to a housing district or a duty. A flag has no height: where
  floors lie over each other it says so. `/prov selfcheck` checks,
  only by reading, what a game update can break under Provenance and says what it found.

Something going wrong? *Copy bug report* (Settings, General) or `/prov bugreport` copies what Provenance knows
right now (settings, order, plan, what the run is doing and its log, nearby nodes, your zone and position, but
no character name) to paste into a report. It's compressed into one block of letters, about seven times
shorter, with nothing left out: paste all of it. *Open on GitHub* next to it copies it too and opens a new
[bug report](https://github.com/alizea1337/DalamudPlugins/issues/new/choose) with the plugin and version filled in.

Commands: `/prov`, `/prov start`, `/prov pause` (again to resume), `/prov stop`, `/prov bugreport`, `/prov tp <name>`,
`/prov flag`, `/prov selfcheck`, `/prov plan | browse | character | settings` to open a page (settings opens General),
`/prov import` to open the Teamcraft import on the Browse page, and `/prov landing` to save where trips to the
targeted NPC or object end (`/prov landing remove` forgets it, `/prov landing list` shows them).

## Planned

| Milestone | Scope |
|---|---|
| M2 | Gathering, movement, own teleport (done; own gathering engine since 0.7, own navigation since 0.30) |
| M3 | Crafting: a port of GatherBuddy Reborn's Vulcan with the Raphael solver (done) |
| M4 | The run: craft while waiting for timed nodes, pause and stop rules (done) |
| M5 | Retainer withdrawal at a summoning bell, vendor buying (done) |
| M6 | Monster drops with a basic combo on a job you choose, chocobo companion (done) |
| Scrips | Buying books and materials at scrip exchanges, earning scrips with collectables (done) |
| Fishing | Rod fishing and spearfishing of its own, ported from AutoHook and GatherBuddy Reborn (done; since 0.8) |
| Cosmic Exploration | Stellar missions, cosmic tools, class score and levels, planetary shopping and Cosmic Fortunes. See the expedition above for its optional activities. |
| Custom Deliveries | Crafted and gathered requests, including the Achievement goal for client titles. Planned additions include fishing and spearfishing requests, scrip shopping, a trip after the run, preparing items ahead and a Levelling goal. |
| Tribes | The page and the run for the crafter and gatherer societies' dailies (done; since 0.22), the battle societies' dailies and the Ixal's dailies with a fight or a password (new; still being tested), then rank quests and the intersocietal quests by button, then a shopping list for the society shops |

### To do

Tracked in [Issues](https://github.com/alizea1337/DalamudPlugins/issues), where bugs and suggestions go too.


## Requirements for a run

No other plugin: Provenance moves with its own navigation and teleports by itself. GatherBuddy Reborn and
AutoHook are no longer needed.

Other automation plugins can get in a run's way. Provenance pauses YesAlready and TextAdvance by itself
while a run is going (*Pause YesAlready and TextAdvance while a run is going*, Settings, Security) and
lets them carry on when the run pauses, finishes or stops. AutoHook is switched off while a run fishes and
back on afterwards, and AutoRetainer is held back while a run is going. Questionable, GatherBuddy Reborn's
auto-gather and Artisan's lists can't be paused from outside, so a run won't start while one of them is at
work, and a run under way stops when one starts. Anything else that acts by itself is yours to turn off for
the run: the
[FAQ](docs/faq.md#which-plugins-get-in-provenances-way) lists what to look for.

Orders with fish also need:

- a gearset saved for Fisher, and the Fisher level the fishing holes ask for (the plan says what's
  missing);
- the actions a fish needs: Mooch for mooch chains, Snagging, Ambitious or Modest Lure, and Gig
  for spearfishing;
- bait: the run buys bait sold for gil, under the price cap in Settings, and bait sold for scrips at
  a scrip exchange. Crafted bait has to be in your bags, unless *Versatile Lure when the bait can't
  be bought* is on (Settings), which buys Versatile Lure in Limsa Lominsa Lower Decks instead.

Fish that only live in a housing district need a house or apartment there in your teleport list
(yours, your free company's or a shared one); Provenance doesn't travel between wards. Open Ocean Fishing
or The Diadem under Expeditions for fish that live there.

## Questions

Why no market board? Why does it craft at a crafting place and not out in the field? Why are some
allied society quests "do it yourself"? These and other common questions are answered in the
[FAQ](docs/faq.md).

Plugin developers: what other plugins can ask Provenance to do (navigation, run state, quests) is in [IPC for other plugins](docs/ipc.md).

## License

MIT. Parts are adapted from GatherBuddy Reborn (Apache 2.0) and AutoHook (BSD 3-Clause); Nunito is
under the SIL Open Font License. See [NOTICE.md](NOTICE.md).
