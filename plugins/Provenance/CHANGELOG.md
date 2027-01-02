# Changelog

## 0.63.0

**New**

- Added trips to a map flag in another zone to `/prov flag`, except housing districts and duties. It says what each teleport costs before the cast.
- Added a second way into a zone: through a town's gate where that is plainly quicker than the zone's own aetheryte.
- Added a choice of Miner, Botanist or both to the Gathering Log.
- Added a card at the top of the screen that shows progress while a zone's map loads or builds. The map entry in the server info bar now appears once the map is ready.
- Added shared trips to the Fish Guide: while fishing for one missing fish, it also hooks up to seven other ordinary ones at the same spot on the same bait.
- Added a list of the Diadem materials a Skysteel tool still needs, on Relics. For the last stage of Miner and Botanist, a run can now fetch them too.

**Changed**

- Changed flying: your mount flies through most corners at speed instead of stopping in the air to turn. It takes off while riding in more places, keeps a straighter line and lands straight ahead. When it sees from the air that a gathering spot is empty, it flies on to the next one.
- Changed the flight map: it is finer near trees, walls, roofs and arches, so your mount can start and land in more places. Each zone's flight map is made anew on your next visit; a trip waits a little longer for it and says so.
- Changed walking: your character takes straighter ways with fewer turns, and no longer sways or takes random bows.
- Changed what happens after a missed jump or ledge: your character stands still first, then takes a new way, and doesn't try that jump the same way again on that trip.
- Changed what happens when something else moves your character: when another plugin does, the run pauses, or stops where it can't pause. When you teleport away or are summoned during a trip, the run stops instead of paying to go back.
- Changed trips to start sooner: the next zone's map is read while you are still gathering, and housing wards, inn rooms and town menus need less waiting.
- Changed the Gathering Log: points that close within ten minutes go first, nearby entries of any level share a trip, and it leaves for other work while a point isn't up. It uses attempts left at a point for other missing items, and sells once it has what it can get.
- Changed *Hunt every target* to go by travel time.
- Changed the Crafting Log to plan up to ten recipes by what your bags hold at their fullest moment. With few slots left, it first crafts a missing recipe that frees space, when one is ready.
- Changed the reason for a zone you can't reach yet: it names what to attune to.
- Changed orders to craft parts job by job where their order allows it.
- Changed Grand Company supply: equipment bought for a request is moved from the Armoury Chest to your bags. Your own pieces stay where they are.
- Changed sightseeing: your mount dives to vistas under water and can land anywhere inside a vista's area. A tour names the vistas at the top of a jump puzzle.
- Changed how bags, saddlebag and retainers are read: a run no longer counts them half loaded, and checks again before it buys, withdraws or hands in. This is also meant to protect against a crash while the saddlebag loads.

**Bugs Fixed**

- Fixed a bug that could lead a trip through a zone exit it wasn't meant to cross.
- Fixed a bug that ended trips at a zone line that didn't open and could pay to go there again. They now try another way in.
- Fixed a bug that could stop a Diadem run or a relic's Diadem trip while the zone was still loading.
- Fixed a bug that could stop a levequest at the hand-over window.
- Fixed a bug that sent your character to outdated places for 17 gathering points.
- Fixed a bug that forgot finished items when a run ended while your bags couldn't be read, and made them again.
- Fixed a bug that crafted a Grand Company piece again when the first one lay in your Armoury Chest.
- Fixed a bug that closed a retainer list you had opened yourself.

## 0.62.1

**New**

- Added **Simulate** to the Crafting Log and Gathering Log. Try the selected recipe or a supported mining or botany item up to 5,000 times without using materials or GP. Cancelling keeps the trials that finished.
- Added `/prov simulate` to open the simulator, `/prov simulate 5000` to run a batch and `/prov simulate cancel` to stop it.
- Added optional hints for manual crafting. They suggest the next action without pressing it.

**Changed**

- Changed how the Crafter handles difficult level 100 expert recipes. It saves CP for the last synthesis and checks for a guaranteed finish before taking another chance. When the planned rotation falls short, it can use actions that may fail. **You can lose materials.** To switch this off, go to Settings → Crafting → Adapt to crafting conditions and turn off **Allow risky actions on expert recipes**. It starts on.
- Changed the crafting preview to show when a recipe needs a minimum quality. The Crafter checks the parts as well as the finished item, even with HQ turned off.
- Changed Cosmic Exploration to share charges between parts and final crafts, and to allow more time for difficult expert recipes.

**Bugs Fixed**

- Fixed a bug that could change the next crafting action after you switched off **Adapt to crafting conditions** while Provenance was planning.
- Fixed a bug that could make Cosmic Exploration expect gold from a past Material Miracle result with condition adjustments switched off.
- Fixed a bug that could let a run carry on after the game failed to confirm a crafting action. If Provenance hands control back, finish the craft yourself and check your bags before restarting.

## 0.62.0

**New**

- Added more details to the debug log about flights that stood still, slow planning of a way and gathering nodes that didn't open.

**Changed**

- Changed the start of a flight: once your mount is in the air, it sets off towards its goal while it is still turning, instead of turning on the spot first. After climbing straight up it flies on in the same way.
- Changed flights that get a new way in the air: your mount no longer stops when the new way leads on as before or levels out.
- Changed gathering in another zone: your character picks the spot to start with where it comes out, before its first step. Timed nodes keep their own order.
- Changed trips to a gathering node: your character stays with the open node it is heading for, unless it is gone or another one is about three seconds nearer. When the node comes into view where it was expected, the way isn't worked out again.
- Changed the pauses between crafts: the next recipe of the same class no longer waits for your stats to settle when they haven't changed, and after a change of class the run goes on as soon as the new gearset is on.
- Changed `/prov flag`: with the map flag in another zone, it now says so.

**Bugs Fixed**

- Fixed a bug that ended a trip when no new way to a goal was found, although the way your character was on already led close enough to it.
- Fixed a bug that made your character walk on along its old way after it stepped off a ledge and came down in the wrong place. It now works out a new way from there, and stops the trip after three misses.
- Fixed a bug that pressed a greyed out Yes at the door of a house or apartment. The trip now waits until it can be pressed, and says why if it can't go in.

## 0.61.0

**New**

- Added a way to bring back a gathering node that ran out before there was enough: your character uses up as many as four other nodes near it, then looks at the first place again. Until now the material was given up, and every recipe that needs it with it.
- Added a Logbook section to the bug report.

**Changed**

- Changed what the Logbook does while a timed node is closed: it works on other recipes and comes back a few minutes before the node opens, with a *Craft here* place selected too, and also for a second timed node of the same recipe. With no other recipe left, it gets the other materials for recipes that need that node.
- Changed the order within ten levels: an item or fish whose time is over in ten minutes, or that it is time to set off for, goes before the others.
- Changed what happens when a node or fishing spot is no use right now: the Logbook does other entries and tries again later, three times at most.
- Changed how many Crafting Log recipes are planned together: finished gear that goes to the Armoury Chest no longer counts as a bag slot, so nearly full bags don't shrink the plan to one or two recipes.
- Changed trips and job changes in the Logbook to fewer of them: parts of one job are made together, monster drops from one zone are hunted in one visit, and Hunting Log targets in the zone you are in go first.
- Changed the Gathering Log: it now reaches places in zones without an aetheryte.

**Bugs Fixed**

- Fixed a bug that left your character standing next to a closed timed node, or in the house, for up to half an hour with other recipes still to make.
- Fixed a bug that let the Logbook sell the last of an item you already had after a craft had used some of it.
- Fixed a bug that made one failed fish or material leave out recipes that don't need it.
- Fixed a bug that kept your character at a gathering node that no longer reacts, for example with full bags.
- Fixed a bug that could walk away in the middle of a purchase when a run was stopped, and one that went on after a purchase the game never confirmed.
- Fixed a bug that made the Logbook gather or buy materials again that it already had, or craft with your own, with *Inventory and crystals* off.
- Fixed a bug that could make the Logbook craft a recipe twice when the game took a moment to record it.
- Fixed a bug that could stop a teleport you started yourself.
- Fixed a bug that made the Fish Guide wait for Resume after a fishing hole had to rest, and one that let no order set out in time for a fish that bites for about a minute and a half.
- Fixed a bug that sent your character from node to node for a crystal you can't carry any more of.

## 0.60.0

**New**

- Added *Preferred city for shopping* to the *Navigation* page: pick Limsa Lominsa, Gridania or Ul'dah, and a run buys there whenever that city sells what it needs for gil. A vendor the run visits anyway, or one where your character already is outside the three cities, comes first. *Automatic* takes the nearest vendor, as before.
- Added repairs while gathering and fishing: when your gear falls below *Repair gear below*, your character repairs it between gathering points and fishing holes, in the Logbook too. It needs Dark Matter of a high enough grade in your bags. If a repair fails in the Logbook, the run log says why.

**Changed**

- Changed how the Logbook makes gear that a later Crafting Log recipe needs as an ingredient: that gear and its parts are now made in normal quality.

**Bugs Fixed**

- Fixed a bug that made the Logbook skip Crafting Log entries such as the Toothed Goathorn Staff: it had made the gear they need in high quality and then waited for you to choose it. High-quality gear you already have in your bags still has to be chosen by hand.

## 0.59.0

**Changed**

- Changed the order in which the Logbook works through the Crafting Log, the Gathering Log and the Fish Guide: ten levels at a time, first levels 1 to 10, then 11 to 20 and so on. The Crafting Log does them for all the jobs you picked together. What waits for a timed node, a time or a weather doesn't hold up the next levels, unless you picked a *Craft here* place for the Crafting Log.
- Changed when the Logbook sells: after every ten levels, not only with fewer than 10 bag slots free. It sells what is left of the things it made, gathered, caught or bought from a vendor for gil. What you already had stays. *Sell spare Logbook items* still turns all selling off.
- Changed what the Logbook keeps when it sells: materials for your order on Plan and, in the Crafting Log, for the levels it is working on and for recipes waiting for a timed node. Materials only later levels need are sold too, and gathered or bought again when their turn comes. The Gathering Log and the Fish Guide no longer keep materials for the Crafting Log. After an Ocean Fishing voyage it sells as before.

**Bugs Fixed**

- Fixed a bug that stopped the Logbook's fishing with the rod out when it used Chum before the first cast.
- Fixed a bug that filled your bags during the Crafting Log: materials it had gathered, caught or bought were never sold.
- Fixed a bug that kept the rest of a stack from being sold once the Logbook had used part of it.
- Fixed a bug that left the rod out in Cosmic Exploration when you stopped between Chum and the first cast.

## 0.58.6

**New**

- Added a list to the Logbook's *Crafting* tab: the ingredients a run can't get by itself, how many you are short of and how many entries need them. You see it before you start.
- Added a *Make again* button to finished items on Plan.

**Changed**

- Changed what happens to an order's items once they are made: they stay on Plan as done and aren't made again by the next run. With *Count ordered items I already have* on, a run tops them up as before, and now counts ordered gear in your Armoury Chest too.
- Changed the end of an order when something had to be left out: it now names it and says "Order not finished" instead of "Order done".
- Changed the Logbook's sales: they now include spare gear from the Armoury Chest, and the Logbook still knows which gear it made after a pause or a stop, until you log out.
- Changed the way home for runs that start near your own house: up to 60 yalms away, or in its ward with no door in sight, your character walks there instead of teleporting.
- Changed trips that start in a cave, a hall or under a dome: they ride out to the open and fly from there when that is quicker.
- Changed fights in quests and hunts: at level 100 your character no longer waits for health before enemies below level 85.
- Changed the text while a run waits for timed nodes: it names the item that comes up first and when.
- Changed what a run does when a retainer can't be called: it asks your other retainers that hold the item, and stops counting on the one it skipped.

**Bugs Fixed**

- Fixed a bug that made a run wait for gear it had just bought or made, because the game had put it in the Armoury Chest. Such gear could also be made or bought a second time.
- Fixed a bug that ended the Logbook's whole sale when one stack couldn't be sold.
- Fixed a bug that left out Crafting Log entries whose materials or folklore tomes can be bought with scrips. The Logbook now makes them after the others and earns missing scrips first when *Earn scrips when short* is on. Scrips the order on Plan is about to spend are kept for it.
- Fixed a bug in the Sahagin dailies on Moonshade Isle and the ships: when something there did nothing, the run no longer passes over what has come back, and the reason it gives for stopping is the right one.

## 0.58.5

**Changed**

- Changed the text while an expedition waits for a timed node or fish: it now says what it is waiting for and when it opens, instead of "Waiting here with the expedition."
- Changed how Provenance leaves Moonshade Isle and the ships in the Sahagin dailies: it takes the free way back to Novv's Nursery there instead of a flight or a paid teleport to Aleport. The teleport is only used when that way back doesn't work.

**Bugs Fixed**

- Fixed a bug that stopped the Sahagin dailies on Moonshade Isle and the ships. When one began while you were still on another ship, Provenance went straight for a crate or enemy it could see there but not reach. It now takes the ride from the elbst tamer first.
- Fixed a bug that could send you back to the elbst tamer when everything the quest needs on the isle or ship was gone for the moment. Provenance now waits there for it to come back, and asks you after five minutes without progress.
- Fixed a bug that made a trip fly back and forth over a zone border. It now teleports back once, or stops and says why.
- Fixed a bug that set off the Tripwire when Provenance itself flew across a zone border.
- Fixed a bug that broke off a Logbook visit to a merchant after the first stack was sold. If the shop closes after a sale, Provenance now opens it again and goes on selling.

## 0.58.4

**Changed**

- Changed the debug log for Logbook sales: it now says why a visit to a merchant was broken off, so a bug report shows the cause.

**Bugs Fixed**

- Fixed a bug that left cutscenes after a quest's hand-in unskipped in allied society quests, class unlocks at the guilds and sightseeing unlock quests: the run had already moved on or ended by then. Stop or `/prov stop` ends the skipping. In allied society quests Pause does too, and with *Pause for cutscenes* on nothing is skipped there, as before.
- Fixed a bug that could pause Logbook with "Check your bags and the merchant's shop" moments after it sold an item. It now gives the sale up to 12 seconds to show in your bags and gil, and waits a moment when the shop's window is updating. A sale is still never sent twice.

## 0.58.3

**Changed**

- Changed the "Skipped …'s cutscene" message in custom deliveries: it now comes once the game's skip menu has closed, not before.

**Bugs Fixed**

- Fixed a bug that left the game's "Skip cutscene?" question unanswered until the cutscene was over, in custom deliveries and in quests Provenance plays. It is now answered while the cutscene plays. With "pause for cutscenes" on, nothing is skipped, as before.

## 0.58.2

**Changed**

- Changed the flight map: each zone's map is made once more on your next visit, which takes a moment the first time.

**Bugs Fixed**

- Fixed a bug that left gathering points on some lake beds and parts of the sea floor off the flight map, so trips there ended with no way found. Provenance now treats the water there as somewhere to dive.
- Fixed a bug that kept trips from diving to gathering points in shallow lakes: only the air above the water was tried.
- Fixed a bug that ended a dive too high above a gathering point between rocks or on a steep bed to open it.
- Fixed a bug that stopped the last part of a dive to a spearfishing node from counting as close enough.

## 0.58.1

**Changed**

- Changed the Run page and the compact card for custom deliveries: they now list everything the round still has to do (buying, crafting, gathering and hand-ins), not only the clients once the hand-ins begin.
- Changed the message at the end of a Diadem skyward score run in which no class reached the target: it now says so and gives the reason, instead of calling the run finished.

**Bugs Fixed**

- Fixed a bug that made a Diadem run leave again right after going in when a scene played on entry. The run now waits for the scene, up to a minute.
- Fixed a bug that stopped a run at an open gathering point when the only materials left were out of reach. The Crafting log then paused there with "Leave the gathering point before starting an entry." The gathering point is now finished first.
- Fixed a bug that sent the Crafting log to the same unreachable material again for every entry it tried one at a time.
- Fixed a bug that treated some gathering points on a lake bed or the sea floor as if your character were stuck on a roof, so each one cost a round of getting unstuck and often a teleport. Some of these points still can't be reached; the run now gives up on them sooner.

## 0.58.0

**Aetheryte Tickets**

- The setting works now: with Use a ticket or Pay gil, Provenance answers the game's question for its own teleports and for `/prov tp`. With Ask me, a trip waits up to a minute for your answer; without one, a teleport that would only save time is left out.
- When a ticket is sure to pay, the teleport's gil price no longer holds a run or a Logbook trip back.
- If you stop or pause a trip while the game asks, or the trip ends after a minute without an answer, the teleport after your answer is cancelled and the chat says so, unless a trip still needs it by then.

**Walking and travel**

- On cliff paths, piers and bridges the character goes over the edge less often: it steps away when something pushes it there, a step aside stops short of the edge, and at 60 frames a second or more a mount cuts tight bends over the edge less often.
- When something pushes the character towards the edge of a path and there is no way past, the trip says so instead of naming a closed gate or door, and with Advanced unstuck on the next try backs away first.
- When a crate or cart blocks one side of a lane, the character tries the other side before giving up.
- Trips to a vendor, scrip exchange, appraiser or innkeeper head for the floor they stand on (Eulmore, the Crystarium, Foundation), and places only a transporter, lift or door leads to are now found.
- Spots under a deep rock shelf or in a sea cave can now be dived to. Each zone's flight map is made again once, on your next visit there.
- If an NPC, a summoning bell or a door can't be used from the mount, the character gets off and tries on foot. An NPC who isn't in view yet is waited for, up to five seconds.
- A stuck trip no longer teleports to start over when that would go over your gil limit or the gil you carry. When no way is found, it no longer teleports to the aetheryte the character already stands at.

**Vendors**

- When you stop a run at a vendor, the conversation and menu are now closed along with the shop (not at a relic's vendor). Stop during a pause leaves a shop you opened yourself alone.
- When a vendor can't be reached, found or talked to, Grand Company, levequest and relic runs and trips for bait (not Ocean Fishing) now go to another one that sells the same, as orders already did. Orders, Grand Company supplies and Logbook fishing also switch to another scrip exchange with the same price.
- Grand Company: a second Stop at a vendor now ends the run at once, as in levequests. Both first wait for an order that isn't bought or declined yet.
- Where a vendor sells an item only after one of two quests, both are named, and the item isn't planned from that vendor until you have done one.

**Runs**

- On the way to monsters (Hunting Log, monster drops), a mounted character rides on past attackers for up to 20 seconds instead of getting off to fight each one.
- Hunting Log: when the monster isn't at the log's place, its other known areas in that zone are searched once each before the hunt gives up. A fight under way is finished before the hunt gives up for lack of progress. Monsters above the listed level are fought too, if they are at least two levels below you.
- An order run you pause while the character sits stays paused instead of ending.
- A craft that Basic Synthesis no longer moves on also stops after half a minute with a message, and is left to you.
- Custom deliveries in the Firmament walk straight to the vendor who sells the components, and deliveries go on sooner after a rank-up.
- Cosmic Fortunes: a fortune is paid for only when the menu is the price question or Orbitingway's own, and drawing with credits works on a Japanese client.

**For other plugins**

- Trips for other plugins keep every teleport within your gil limit, and when one can't start, the chat gives the same reason at most once in ten seconds.

## 0.57.0

**Stop and pause**

- In levequest and Grand Company runs, Stop at a vendor (also while buying bait) now answers an open purchase question with No, buys nothing more, closes the vendor's windows and ends the run within a minute.
- A pause now also holds the throwing away of extras and the trip to another appraiser. A paused crafting order stays paused when everything is already gathered, during a duty, after a knock-out and with full bags.
- Only what the run itself gathered beyond the order's amount is thrown away. Items you bought, picked yourself or took from a retainer in the meantime stay in your bags.
- `/prov flag` and `/prov nav go` no longer take the character away from a run; they say what is running instead.

**Walking and travel**

- When something is in the way, the character now looks at the ground before stepping aside: the step is shorter in narrow streets and no longer goes off the edge of a pier or cliff. It can also step aside up to three times on one trip instead of once.
- When the aethernet to another part of a city doesn't work, the character now walks there through the area exits, if a way leads there.
- If you keep breaking off a teleport by moving, the trip ends after three tries and no longer looks for another way that would cast one more.
- Quest trips no longer go back and forth between two zones, and pay for at most one teleport within a zone.
- When several aetherytes lead to a place, one you have the gil for comes before one you don't, and a trip no longer plans on a ferry whose fare you can't pay.
- Entering a big zone for the first time is smoother while its map is built, and when one of the game's files for a zone can't be read, the rest of the zone is still mapped.

**Vendors and planning**

- A vendor or exchange that a quest or an achievement still closes to you is left out, and the Plan page names what it needs.
- A vendor in the same city now comes before one that needs a teleport.
- When an appraiser can't be reached, your collectables go to another one instead.
- While something is running, a favourite you load or a list you import with "Replace the order" goes to the order queue instead of replacing the order. Clear order is switched off while an order runs.
- If the game refuses a crafting action for 30 seconds, the run stops and leaves that craft to you.

**Hunting**

- Before it starts a fight, the hunt waits a short while for your health to come back to 70% and for the weakness after a knock-out to wear off. When farming monster drops, it leaves monsters more than two levels above you alone.
- A long monster-drop order goes on while its areas give the item.
- When another plugin moves your character, the hunt stops and says so.

**Logbook**

- If Logbook can't get to a merchant or talk to them, it now tries up to two others before it pauses for you.

**Ocean Fishing**

- Before boarding, the run now also tops up a bait you have fewer than 20 of. If that fails, it sails with what is in your bags, as long as you have at least one of each bait it needs.
- If you walk away from Dryskthota while the run waits for registration, it now walks back to her when registration opens. If you have left the area by then, the run ends and says so.

**Cosmic Exploration**

- A Yes/No question that comes up at Researchingway's or Orbitingway's counter and isn't theirs is left for you to answer; at Researchingway's the run stops there.
- Stop during a craft now also ends the run when you had asked for a pause before it, or when the craft fails.

**Custom Deliveries and allied societies**

- Both now keep to the time limit set under Security. A deliveries run also ends when you log out, change character or the weekly reset comes.

**For other plugins**

- Trips for other plugins never take a lift or ferry that charges gil. New calls: `Nav.StopMine` ends only the caller's own trip, and `Nav.AvoidsPaidLinks` tells whether a build keeps to that. See [docs/ipc.md](docs/ipc.md).

## 0.56.0

**Ocean Fishing**

- A new Statistics card on the Ocean Fishing page: voyages, average and best points, points by route, fish per voyage and how often a spectral current showed, with your last 10 voyages next to your average. Every voyage you finish is saved, whether Provenance fished it or you did, and the records can be cleared.

**Logbook**

- A trip to sell Logbook items at a merchant now walks straight there and never takes an aethernet shard, also after a replan or a retry. Lifts on the way (Kugane's airship landing, for example) are still taken.
- Selling several stacks in a row now waits for the shop to catch up between sales, instead of stopping when the merchant's lists update late. A stack that should no longer be sold is kept, and a sale whose payment can't be confirmed still pauses for you instead of being sent twice.
- A teleport ticket question on the way no longer stops the merchant visit.

**Hunting**

- A monster that belongs to a FATE is never picked, neither when farming monster drops nor for the Hunting Log. If one attacks you, Provenance still defends you.

## 0.55.0

**For other plugins**

- Other plugins can now move your character with Provenance's own navigation, in the zone or to another zone, and read, pause, resume or stop the run that is under way. A trip for another plugin shows in the compact window as "Moving for …" with a Stop button, and `/prov stop` ends it.
- When another plugin pauses or resumes a run, the chat says which plugin did it. A plugin can only resume a pause it made itself.
- Developers: every call is described in [docs/ipc.md](docs/ipc.md).

## 0.54.0

**Quests**

- While flying to a quest's marker, a target that comes into view is now taken on the way: the mount turns towards it instead of stopping in mid-air and setting off again.
- A quest's own role-play questions when you accept it (allied societies, guilds, levequests, sightseeing) are now answered instead of waiting for you.
- After resuming, a quest step no longer talks to the quest giver when the step is about someone else (Ixal unlock), and a step that names the quest's ender first now talks to them (Omicron unlock stopped beside N-7000).
- Provenance can now play the Gold Saucer quests ("It Could Happen to You", "Triple Triad Trial", "Every Little Thing She Does Is Mahjong", "Open and Inviting") when another plugin asks for them. It shows the run in its compact window, and says which quest is missing first if the main scenario isn't far enough.

**Scrip runs and collectables**

- Collectables you already had are kept safe: the appraiser only takes spare copies, a copy with a rating you saved is never handed in, and an item that would put one at risk is left in your bags with the reason, and isn't made again that run.
- Items you put in a retainer during a pause still count towards the order, if the run already knew that retainer.
- Scrips, purchases and progress are counted only after the game confirms them, and survive a pause, a deposit or a reload.
- A fishing or spearfishing target is checked again before the run goes back to it.

**Navigation**

- A new goal while walking to a take-off point now starts a fresh trip instead of walking to the old take-off point first.

## 0.53.0

**Allied societies**

- A locked society's card now has an **Unlock** button. It plays the society's unlock quests one after another: it travels to each giver, puts on a class that qualifies, accepts the quest and plays it to the hand-in, until the society is unlocked. The Run page lists the quests and what's happening.
- The button is greyed, with the reason, when the next quest can't be played yet: a main scenario or side quest outside the chain isn't done (it names the quest, who gives it, where, and the class and level it needs), or none of your classes qualifies. Provenance never plays those quests for you.
- Anything it doesn't know pauses the run with the reason; Resume tries the quest again, and after Stop the button starts from the first quest not done.

**Browse**

- Monster drops a run can farm now have rows of their own, with a "Monster drops" filter and `is:drop` in the search. Added from there, the item is farmed even when it could also be bought, gathered or crafted.
- On the Plan page an item's way to get it can now also be set to **Hunt**.

**Levequests**

- The two allowance settings have a little space between them again, and the number no longer jumps when you click into it to type.

## 0.52.5

**Fights**

- Hunting Log and hunt runs now mount up and ride or fly to enemies far away, instead of walking there and giving up on the way.
- Quest fights fly to the enemy again, as before 0.52.4.

**Several characters**

- The "After the order" choice and the places ticked "Craft here" and "Go here when a run ends" are now kept per character.
- Settings changed on the title screen now stick to the character you last played, instead of being lost at the next login.

**Ocean Fishing and the Diadem**

- Both now enter through the same queue handling. Ocean Fishing takes over the Diadem's safer rules: a late duty pop is no longer clicked a third time, and Stop only withdraws a queue the run itself joined.

## 0.52.4

**Several characters**

- Settings that differ between characters now switch when you log in: the Levequests class, the combat class, the summoning bell's aetheryte, and the Tribes and Deliveries goals and left-out lists. Each character keeps its own.

**Levequests**

- A new setting lets a single-leve run take more leves of the same counter along in one visit (off by default).

**Crafting**

- New setting, off by default: Quick Synthesis for crafts that need no quality, when your crafter is at least 10 levels above a recipe it has made before and meets its recommended Craftsmanship. Only NQ materials go in.

**Tribes and fights**

- When a daily is left to you, the tour stays at that society and does its other dailies first. Before it moves on, it pauses and tells you.
- Ranged jobs ride to nearby enemies on the ground and start the fight from range, instead of landing next to them.
- Fights cope better when actions are refused: the run waits, turns to face the enemy, then walks closer, and gives up instead of standing still. Hunting Log fights do the same.

**Diadem**

- Entering through Aurvael is sturdier: only the Diadem's own queue is taken, and a pop from another duty stops the entry.
- Fewer detours: the run flies between islands even when it can't mount at once, switches node as soon as the right one is in view, and waits for a fight to end before setting off.
- Each crafter on the score card has a list of deliveries to tick; the run only crafts the ones you leave ticked.

**Run page**

- Cosmic Exploration shows its next steps; Relics, Grand Company, Sightseeing and Guilds runs show what they are doing and what happened.

**Travel**

- A map marker over a hidden floor under the ground (such as Rubbish for Refuse) is now reached on the ground, whether you start flying or on foot.

## 0.52.3

**Ocean Fishing high score**

- Double and Triple Hook now go on the fish you're after: bites are told apart by the bite times measured for the bait on your line, using the Ocean Fishing community's data (credited in NOTICE).
- Each stop and time of day aims for the fish the community guide recommends, with backup fish when the main one is slow to bite.
- On the Ruby Sea routes the run uses Prize Catch, lets other bites go and Triple Hooks the target.
- With enough GP it plays Double Hook, Identical Cast, Prize Catch, then Triple Hook.
- Without Double Hook it uses Patience or Patience II with the right hookset.
- A cast still out when a spectral current ends is now landed instead of reeled in.
- GP recovery follows your level when planning gathering and Cosmic Exploration.

**Run page**

- The Run page now shows whatever is running, not just orders: what it is doing, what comes next and what has happened, with a link to its page and a card for the last run once it ends.
- Relics runs also show in the compact view.

**Travel**

- When no aetheryte you've unlocked leads to a zone, travel teleports next door and walks in across the zone line (for example from the Steps of Nald into the Steps of Thal). Leve counters are only marked as out of reach when there's really no way there.

**Stopping**

- Stop now ends a run at once when nothing needs finishing, even while the game is busy.
- In Levequests, pressing Stop a second time stops straight away; if that cuts off a craft, the run asks you to check your bags.

## 0.52.2

**Fish timer (new)**

- A fish timer window opens while you fish, by hand or in a run: the spot, the fish there, each fish's bite window on a seconds bar with a marker since your cast, its hookset and when it's next up. It covers line fishing, spearfishing and Ocean Fishing. Switch it off in Settings.

**Diadem**

- Grinding score or scrips now gathers for several crafts in one Diadem visit (and can mix recipes), then crafts and hands them in one by one, instead of one trip per item.
- The score card shows an estimate of what and how many each class still needs, and during a run what this visit gathers for.
- Leaving the Diadem and handing in items are steadier, with clearer reasons when something doesn't work.
- "Score to stop at" is wide enough for large numbers.

**Ocean Fishing**

- After registering, the run now waits for the voyage, however long that takes, instead of handing it to you after 15 seconds.
- The end-of-voyage score is only shown when it can be trusted (it could show an impossible number).
- Finding a spot on the deck and carrying on after the boat moves to the next fishing ground are more reliable.

**Crafting and Orders**

- In Orders, the parts of a high-quality item are made normal quality when your crafter is level 80 or higher and at least 10 levels above the recipe; the final craft still reaches high quality. Expert recipes and recipes with a quality requirement are unchanged.
- Parts that go into a later recipe's equipment slot are crafted without adding quality, and a high-quality piece the run itself crafted can be picked for the next recipe without asking you. Your own high-quality pieces stay protected.

**Logbook**

- The compact view counts the class being worked on, not the whole log.
- The fishing log can leave out Ocean Fishing catches.

**Levequests**

- The compact view shows the current leve, its step, progress, allowances, what's next and the run log.
- A band run can accept several leves at one counter, then craft and hand in each one.
- A leve item the run crafted is recognised at hand-in in more cases.
- Leves at a counter that no aetheryte you've unlocked leads to are no longer offered as ready, with a note saying why.

**Tribes and quests**

- A daily already under way is finished before another society's untouched ones.
- Ranged jobs no longer walk into melee when the game refuses an action from where they stand; they face the target or close in only as far as needed.
- The two 13th Order workshop dailies Provenance can't follow yet are left to you instead of getting stuck at the alchemist.
- A quest spot on ground the map places slightly below the terrain no longer fails as "0 yalms short".

**Relics**

- Trips to a place with no aetheryte of its own (Old Gridania) now use the aethernet instead of stopping the run.
- The stop message no longer repeats its reason.

**Characters**

- Switching character clears the Character page's old error message and the materia helper's picked job.

## 0.52.1

- Unticked boxes now have a visible outline, so they're easier to find on the cards.
- The Diadem's "Items to gather" label now sits above its number, so longer translations no longer run into it.
- Relics no longer shows the "Allow buy-back" tick for lines without buy-back. It did nothing. The Lucis buy-back option stays.

## 0.52.0

**Logbook**

- Batches go class by class, lowest level first. The compact view shows what comes next and what is still missing.
- An entry whose equipment pick fails or whose materials can't be reached is left out on its own, and every left-out entry says why.
- A group of gathering points Provenance can't reach is dropped with the reason instead of holding up the batch.
- A craft that ends with the crafting log or a synthesis still open now waits for it before moving on, and says which step didn't close.

**Gathering**

- Miner and Botanist each use their own actions (Bountiful Yield II, collectable actions and the rest are looked up for the class you're on).
- Gathering food counts only while its effect is on.

**Levequests**

- A full journal is caught before anything is made or bought, with the reason.
- A high-quality craft the run made can fill a normal slot; your own high-quality items stay protected.
- The allowance settings line up at every text size.

**Cosmic Exploration**

- A crafting mission that is still below bronze after its crafts is abandoned rather than reported, and left out for the rest of the run.
- A mission that missed gold at silver or bronze is tried again an hour after the last miss, so better gear gets a chance.
- When the rotation solver fails (rather than finding no rotation), the mission says so and "Work it out again" tries once more.

**Relics**

- The Purple Scrip limit is checked again after buying back a tool.

**The Diadem**

- After entering, Provenance waits for the scene to end instead of stopping.

**Crafting**

- An equipment row the game filled in counts as chosen, and a picker left open after a pick no longer stalls the craft.

**Orders and scrips**

- With "Inventory and crystals" off, collectables you already had stay in your bags when a dropped round's leftovers are turned in.

**Travel and navigation**

- Aethernet lists that stay empty or never get ready are given up on after a bounded wait instead of waiting on.
- A walk off a roof is taken when no flight lands at the goal.
- A walking route followed while the mount is flying is planned again from the air.
- "Clear saved maps" says when some maps couldn't be deleted.

**Fixes**

- Many waits that could run without end now have a limit and a reason (delivery and levequest menus, dismounting, spearfishing), and quest portal menus are no longer pressed twice.
- Older quests no longer craft up an ordinary ingredient you keep a stock of.
- Allied society runs no longer copy a game question's text (which can name another player) into the debug log or bug report.

## 0.51.0

**Levequests (new page under Expeditions)**

- Shows delivery leves for every crafting class and Fisher: what each class can take, at which counter, and what is still missing, band by band. The Character page lists every way a class can earn experience, with the next leve to take.
- Take one leve: Provenance makes what your bags are short of (craft, gather, fish or buy within a gil limit), takes the leve at its counter, hands in every set and collects the reward.
- Run a whole band: every leve of the band you can do, journal leves of the class first, then the most experience per allowance, until the run's allowance limit or the class's target level.
- Allowances to keep and allowances per run are set on the page. High quality goes into normal slots only when you allow it. Large-scale leves stay off unless you turn them on.
- Unlock opens the next counter: it travels, takes the quest on and plays its talking and travelling. Fights and scenes stay yours. For counters whose quest needs a battle class, "Go to the quest giver" takes you to the quest giver and stops there.
- A stopped run can be continued or forgotten. It checks your journal and bags first and never spends an allowance twice.

**Relics (new page under Expeditions, all spending off by default)**

- Splendorous (level 90), Skysteel (level 80), Lucis (level 50) and Resplendent (level 80) tools for crafters and gatherers: each ticked class shows its next stage and what it still needs.
- With exchanges turned on, Provenance can do the stages class after class, up to a stage count per run. Before it starts, it asks you to approve the tools, materials and costs. Gil, Purple Scrips and company seals each have their own limit per run, and the lower limits in Security still apply.
- It can make a stage's missing collectables and materials, buy a starting tool, open the starting coffer on the right class and fetch Skysteel's Diadem items. It updates your gearset only through the game's own update.
- Tools kept with retainers or in the saddlebag are found before anything is bought or made.
- An optional list shows your progress towards the achievement tools.

**Items held for an activity**

- Items a levequest or relic stage needs are kept for it. Other activities don't craft with them, use, reduce, sell or hand them in. The Character page lists what is held, and Release frees the items again.

**The Diadem**

- New goal "Skyward score": works each ticked class towards a score target (500,000 by default) through Flotpassant inspections or Potkin deliveries, choosing the best estimated score per hour. It can play Kupo of Fortune with the vouchers it earns.

**Cosmic Exploration**

- After a tool upgrade, Cosmic saves the gearset only when the tool is the only change. Otherwise it tells you to save it yourself.

**Logbook**

- Ten recipes are planned together, and a smaller batch says why.
- The chosen crafting place is kept for the whole batch and after a resume.
- The crafting log is closed before travelling to the next batch, after the open craft finishes.
- Timed nodes leave time for the way back.

**Allied society quests**

- Sahagin quests go to the sentries and Moonshade spots instead of underwater markers. They check that you really arrived and retry only a blocked spot. When swimming at the island, Provenance goes ashore.

**Look of the pages**

- Relics, Levequests, the Diadem's Skyward score and the held items show one row per class, band, counter or activity, with a state chip and the details folded underneath.

## 0.50.1

- Updated the ECommons library Provenance uses to 3.2.1.28. Nothing changes in how Provenance works.

## 0.50.0

**Crafting**

- Recipes that take a piece of equipment as an ingredient, such as Vintage Scale Mail, no longer stop at the start of the craft. When every matching piece in your bags is a plain, unused NQ piece, Provenance picks one in the crafting log by itself.
- If a matching piece is HQ, melded, dyed, glamoured, worn, in a gearset, in the Armoury Chest or otherwise special, you choose the piece yourself in the crafting log within a minute. Cancelling stops the craft without starting it, and a piece the craft can't use is pointed out.
- Your choice is kept when food, medicine or a new rotation comes up before the craft, as long as the bags haven't changed.

## 0.49.0

**Orders**

- A large order no longer gathers until the bags are full. When space runs low, it crafts a batch from what it has gathered at a safe spot, then goes back to gathering. This works even with crafting during timed waits turned off.
- A timed node or fish that opens soon still comes first when it fits, with a slot kept spare for high-quality results and other fish.
- After two trips in a row that craft nothing, the order stops trying and keeps to your free-slot limit as before. Materia waits until the batch is done.
- High-quality ingredients that count towards the order are no longer gathered again.

## 0.48.0

**Hunting Log**

- More targets can be hunted: missing area levels for all nine classes and the three Grand Companies are filled in, and monsters seen only in FATEs are no longer mistaken for ordinary spawns.
- Other monsters that attack you or your chocobo are fought off first, between entries and on the way too, then the trip carries on where it stopped.
- If a monster is still attacking when the hunt gives up on it, the run stops for you to take over instead of moving to the next target.
- Stuns, sleep and petrification are waited out; the fight carries on with the same target and the short time limits pause meanwhile. A knock-out ends the run.
- Walks to a monster reach the right floor in caves, mines and on cliffs, and stay clear of water and ledges.
- When a target is out of range or sight, the hunter closes in instead of standing still.

## 0.47.0

**Talking to NPCs**

- When the game says you are "unable to do that from this location" although the NPC is in reach, Provenance clicks once more before stepping round (NPCs and aetherytes only, never gathering points). It steps to open floor that can see the NPC, such as a stall's open corner, never onto a counter.
- No teleport or gearset change while a shop or a conversation is still closing; this ended in "Unable to execute command while occupied" after buying. A teleport within the zone waits a few seconds for it instead of walking the whole way.

**Walking and flying**

- Walks no longer curve round the far side of a pillar when the straight way past it is clear (the personnel officer in Ul'dah).
- Flights glide over a tight weave (between two lamp posts at Costa del Sol) instead of stopping to turn.
- Walking out from under a roof to a target whose height isn't known yet heads for the floor near it.
- Following an NPC that moves is steadier: lifts, pads and walk-offs already under way are finished, a ride waits for the new route, and only a target that really moved counts as being followed.

**Grand Company**

- With today's supply list saved from an earlier visit, a run prepares the missing items first and visits the officer once to hand them in. If your company seals changed since (a hand-in made by hand, for example), it reads the officer's list first.
- Stop ends the run at once unless a craft, catch or fight is under way.

**Buying**

- The shop's "unable to equip" warning has its box ticked and is confirmed.
- Vendors that only stand during seasonal events are no longer chosen.

**Logbook**

- A batch that runs short of a shared material keeps the entries it can still make and leaves out only those that need the missing item, with the reason.
- The items in your bags when a batch starts stay untouched for the whole batch. Items delivered by your retainers are counted as they arrive, and a short delivery is settled within the same batch.
- After the retainer visit the batch waits a few seconds for your bags to load instead of stopping.

**Guilds**

- Missing crafting and gathering classes can be unlocked from the Character page: Provenance travels to each guild and plays the class quest, answering its questions.

## 0.46.1

**Following moving targets**

- If you get stuck on a shortcut, Provenance avoids shortcuts for the rest of that trip. Other trips by the same character in that zone avoid them for one minute from the moment you got stuck.
- When a target moves, Provenance can pick up the route further along while riding. It waits before using a door, taking a lift or mounting for an old destination.
- If the target comes within reach during a detour, you can finish there. If the route is lost at the old destination, Provenance tries again from where you are.

**Sightseeing**

- A vista on a roof you can only reach by air (Falcon's Nest) is flown to and landed on, instead of being looked for on the ground below.
- When you can't take off where you stand (under tents, for example), Provenance walks round to open ground first and takes off from there.
- A tour that can't set out from where you stand stops after two tries and tells you to move to open ground, instead of skipping every vista that follows.
- A vista on a narrow plank or awning (Loth ast Gnath, The Jewel of the Desert) gets a second try that lands right on its spot. If that doesn't work, you're told to get onto it yourself.

## 0.46.0

**Vista emotes and tours, unlock quests, materia helper and shorter walks**

- **Sightseeing.** Provenance steps into the vista's spot, waits for its time and weather and uses the emote, with one more try if the log misses it. Visit every vista in one tour: ready ones first, this area before others, then the soonest to open. A failed vista is skipped; moving yourself or danger stops the tour. Jump puzzles stay manual.
- **Unlock quests.** A locked vista shows under the quest that unlocks it. Do the quest travels to the giver, changes class by gearset if yours is too low, plays the quest and changes back afterwards.
- **Tribal rank quests.** When a run pauses for a rank quest, Play the rank quest plays the quests you checked, on your click only.
- **Hunting Log.** Hunt every eligible target of a rank in one run.
- **Materia helper.** The Character page plans materia for your crafting and gathering gear: totals against your targets, the pieces to change with numbered melding steps and advanced melding chances, and a shopping list.
- **Achievements.** Tribes, Deliveries and Ocean Fishing list their achievements with a Done or Not yet mark.
- **Master books and folklore tomes.** Missing books open under their shared name, and each one can be added on its own.
- **Orders.** Queue any item or favourite from Browse as an order of its own.
- **Walking.** Walks cut corners where the straight line is clear, for example past lamp posts. If the character gets stuck there, the walk is planned again without the shortcut.

## 0.45.0

**Hunting and Sightseeing Logs, Grand Company choices, safer spending and interrupted orders**

- **Spending.** Purchases stay within the gil limit you approved for the run, even when gil arrives from elsewhere. A purchase you already confirmed keeps its cost if the run is cancelled.
- **Interrupted orders.** With Keep progress for review (Security) on, an interrupted order is saved for this character. Review what it bought, handed in and gained before you start it again with a fresh gil limit.
- **Combined orders.** On Plan you can preview shared materials and combine compatible Make more requests from the order queue, then split them again. Each request keeps its own progress.
- **Grand Company.** Choose which jobs to supply, starred requests and jobs that still earn EXP. The preview shows seal room and rewards that fit. Each delivery is confirmed once. Jobs that reach maximum level during preparation are listed and their items stay in your bags.
- **Tribal quests.** Pause for rank quests stops between reports so you can take a rank quest. The quest itself stays manual.
- **Hunting Log.** Track your Hunting Log, travel to a target, or hunt one eligible field target at a time. Dungeon and FATE targets stay manual.
- **Sightseeing Log.** Track vistas with their time and weather windows and travel to them. Emotes and jumps stay manual.
- **Timed nodes and fish.** Gathering and fishing windows use the game's server clock.
- **Monster drops.** When one monster drops several items you need, Provenance hunts it instead of travelling to separate spots, if it is no harder than the original choice.
- **Teleports.** When the game asks whether to pay with an Aetheryte Ticket, you choose. Provenance waits and does not start a second teleport while the question or a teleport is pending.
- **Crafting.** A recipe finished before the run fails is always kept in History.

## 0.44.1

**Pausing after the last craft no longer waits**

- **Crafting.** Pausing or stopping after the last item, with no repair due, now pauses straight away instead of waiting on an open crafting window. Stopping while the run was about to hand over to gathering no longer keeps that handover.

## 0.44.0

**Repairs after the last craft, materia at recipe changes, smoother lines along walls**

- **Repairs.** Automatic repairs wait for normal or quick synthesis to finish. Provenance checks gear between crafts and after the last item. A pause or gathering window requested during that last craft waits for any repair due.
- If the final repair fails, the finished recipe still counts. Resuming the run no longer repeats that repair warning.
- **Repeat crafts.** If the selected ingredients run out, Provenance switches between normal and HQ ingredients in the open recipe. If the game keeps rejecting the replacement, the run stops with a message.
- **Materia.** Provenance checks for materia when the recipe changes, before waiting for materials and when crafting ends. After gathering or fishing, it checks the gear of the crafting job it equips next. If crafting is finished, it stays on the gathering job.
- **Walking.** Keeping off walls no longer turns gentle bends into short zigzags, for example riding past the market board in the Lavender Beds.

## 0.43.0

**Smoother walking and flying, fewer wrong turns**

- **Walking.** Routes no longer double back at close corners or when the spot you stop at varies. The first steps and slow turns now follow the route, and arrival at the target is checked more strictly.
- **Flying.** Landings and re-joins during a flight are checked for clear space. If you change the target mid-flight, the plan is re-made without cutting through corners.
- **Water, lifts and crystals.** Surfacing next to an opening is timed only beside it. Lift boarding and crystal approaches are judged by the spot you actually board from, and side ledges that cannot be reached on foot are rejected.
- **Route display.** Walking and flying legs are drawn as separate lines, with no line across a lift or ferry. A late route search no longer replaces the route on screen.
- **Waiting.** Casting and talking during travel are limited to the usual one minute.

## 0.42.2

**Fishing for scrips, as an option**

- **Fishing.** When scrips are short, the run can now fish for collectable fish and hand them in at the appraiser. It is off by default: turn on "Fish for collectable scrips" under Settings, Fishing. It is untested and can take a long time.

## 0.42.1

**Cosmic progress now belongs to each character**

- **Cosmic.** Mastery and progress for Cosmic exploration are now kept per character. The first character that loads after this update takes over what Provenance had saved before; a second character starts empty and loses nothing. If you play an alt first, the alt gets the old data and your main starts fresh. The old shared Master ticks are removed, so going back to an older version loses them.
- **For developers.** NavLab can time the ground-map build and list routes between zones. This does not change the plugin.

## 0.42.0

**Gathering that skips empty spots, GP kept for timed nodes, per-line order choices, and many navigation and crafting fixes**

- **Navigation.** The first visit to each area after this update may take longer while Provenance rebuilds its map.
- **Gathering.**
  - Provenance checks for the node while it is still on its way to a spot and moves on at once when the spot is empty, instead of landing first. *Check nodes from the air* in the gathering settings switches this off.
  - Before a timed node opens, other nodes only spend the GP the timed node's rotation doesn't need, and the status line says how much is kept. *Keep GP for timed nodes* switches it off. If the timed node needs more GP than you have, nothing is kept.
  - *Gather at once with the GP you have* skips the wait for a full collectable rotation. The three GP choices for collectables are now one setting.
  - Node bonuses (extra yield, boon chance, integrity) show in the plan row's tooltip.
  - Fishing for aetherial reduction is off by default, because a catch can't be planned. Turn it on in the settings if you want it.
  - Crafting Log gathering groups recipes by gathering point, and a failed retry no longer drags the whole batch down.
- **Orders and scrips.**
  - Each order line can now *Restock to* a total instead of *Make more*, and can prefer gathering, buying or crafting the item. Lines that disagree on the preference say which one wins.
  - Under each making row, *Ways to get it* lists every way the item can be obtained, with the reason each dropped way was dropped.
  - Scrip rounds pick what to earn by scrips per minute of making or gathering time.
  - Only the shop the appraiser actually opens is used for collectables.
- **Crafting.**
  - Raphael re-plans after any step that changed from what was predicted, not only on Cosmic crafts, and Cosmic crafts keep within the mission timer.
  - Required HQ amounts and minimum collectability are checked against your bags before a craft counts. A craft that misses them stops the order, while scrip and delivery crafts that fall short are skipped as before.
- **Navigation details.**
  - Flights land away from other players, and a varied end spot keeps clear of them too.
  - Pads in Solution Nine (east and north, both ways) are used automatically; only the east outbound ride has been checked in game so far.
  - Stellar Sprint counts as Sprint in the Cosmic zones. A refused teleport because of server load is retried up to three times, and waits stretch when the game is lagging. Landings the game refused twice are remembered for two weeks.
- **Look.** A phoenix logo and welcome flight. Sea Glass stays the default; *Phoenix Ember* is an option in the Interface settings.
- **For bug reports.** Reports now list the last gather spots found empty, with ids and numbers only. `/prov nav soak` repeats a trip and reports how often it succeeded.

## 0.41.1

**Custom Deliveries visit the quickest client first**

- **Custom Deliveries.** Before the first hand-in, Provenance compares the travel time to each client on its map and visits them in the order that takes the least time. A client with no known way is still visited, last, and the log says so. If the map answers too slowly, or you moved in the meantime, the old order is kept. With the Achievements goal the order is unchanged.
- **Clients on raised floors** are approached at their own height.
- **Debug log:** descent retries are written to the log.

## 0.41.0

**Swimming, landing at nodes, and gathering tours by travel time**

- **Swimming.** Underwater gathering and fishing nodes are reached by swimming without getting back on the mount, and the swim ends at the waterline. A swimmer drifting past the last corner re-centres before rising, and a fishing stand on dry land is reached from the surface by walking.
- **Landing at nodes and stands.** Gathering and fishing now plan a connected route to the standing place instead of guessing landing offsets, with one more bounded try when the first landing fails. A target under a roof is reached on foot after landing, and an NPC on a raised floor is tried from below within reach.
- **Islands.** A goal on a separate island is recognised with one walk, and the trip says so at once.
- **Teleports.** When every mapped way to the goal is blocked, Provenance says so before it teleports and waits a moment, instead of teleporting silently. Late map answers no longer trigger this warning.
- **Gathering tours.** Nearby nodes are visited in the order that takes the least travel time on Provenance's map; a stop that cannot be reached is left to last. If the map answers too slowly, the old order is kept.
- **Limsa Lominsa.** After changing zones the trip no longer walks back to the old crystal.
- **Refused take-offs.** One alternate launch point is tried before the trip fails.
- **German texts:** the teleport warning is updated.

Some flight and landing helpers from the old navigation were removed; they are covered by the new routes. Please report any node where the character hovers or gets stuck.

## 0.40.0

**Many fixes for crafting, scrips, vendors, hunts and flying, plus queued orders and instance hopping (testing release)**

- **Queued orders.** A favourite can be queued to start after the current order. Pause is honoured between orders, and the checks are refreshed before the next one starts.
- **Another instance at a crowded node.** While gathering on land, Provenance can offer a time-limited, optional switch to another public instance. If the switch fails, the run carries on where it was.
- **Scrips.** Spare crafts are kept in planned rounds again, restock progress is kept, appraisal limits are counted per currency, and ready collectables are handed in when the bag is full. Fishing for collectables meets the appraiser's minimum, but fishing scrip runs wait until the catch is verified in game.
- **Vendors.** A wrong shop is retried only after the menu made progress, the approach budget renews when leaving a shop, and dialogue and menu recovery share one deadline. Exchanges walk to reachable ground inside talking range.
- **Hunts.** Only eligible visible mobs are chosen, an empty sweep waits once for a respawn, spots that ran dry are remembered for five minutes, and a paid teleport is no longer spent on recovery.
- **Crafting.** A failed synthesis names the recipe and jobs. The gear-repair setting says it applies to crafts. Every re-plan is timed and summarised per craft in the debug log.
- **Retainers.** The selected bell is followed and a home bell that is out of reach falls back to the city bell.
- **Character page.** Follows a crafting or gathering level target and shows the next guild quest, with hand-in recipients checked for the first quests.
- **Navigation and flying.** Smoother short flight hooks and landings, diving paths start from mapped water, lifts are counted when pricing trips, the Jog speed is measured on foot, ground-only mounts stay grounded and outside steering pauses a quest trip. Map building reuses memory buffers.
- **Gathering.** Dropped items stay hidden until their own node is seen again, and seated interactions and duplicate logbook picks are guarded.
- **Bug reports.** Unknown dialogue stays private, and the pending take-off trace is included.
- **German texts:** obsolete strings removed, navigation failures translated.

This is a testing release: instance hopping, vendors, hunts and flying need play in game before the stable release.

## 0.39.4

**The bug report pastes into Discord as its own file**

- **Copy bug report** (Settings, the bug button in the sidebar and `/prov bugreport`) now puts the report on the clipboard as a file named `Provenance-bugreport-<version>-<date>-<time>.txt`, saved in the plugin's `logs` folder. Pasted into Discord it is attached under that name, so a second report no longer asks to replace `message.txt`. If the file can't be copied, the text is copied as before. Open on GitHub still copies the text. Report files older than 3 days are deleted.

## 0.39.3

**Cosmoliners and lifts taken reliably, steadier flying**

- **Taking a cosmoliner right after getting off the mount.** The shard was spoken to while the character was still getting off, the game said no, and the run stood there until it counted as stuck, then tried again in a loop. Provenance now waits until the character is off the mount, tries again after 2 seconds if the game still says no, and standing at a cosmoliner, lift or shard no longer counts as being stuck.
- **A cosmoliner that keeps saying no.** The first time it stays on offer; if it happens again in the same session, the trip goes another way instead. Taking it successfully clears that.
- **A ride under way is no longer started over** when the character is busy for a moment, or when the ground along the route changes, during the ride.
- **Flying:** steadier straight climbs and turns in the air (thanks to VelvetFFXIV).
- **German texts:** two tooltips showed `\n` instead of a line break.

## 0.39.2

**Fish for reductions come in as collectables, and other plugins that would interfere are paused or named**

- **Fishing for aetherial reduction.** Fish caught for a reduction (Purple Palate for aethersand, for example) could come in as plain fish, which can't be reduced, and the run fished on until the bait ran out. A plain catch now gets Collect checked before the next cast; a second one in a row drops that fish for the run with the reason. Every catch is now in the debug log.
- **AutoHook is paused while a run fishes** (and on Ocean Fishing voyages): AutoHook answers the collectable question itself and turned these fish down. Provenance switches it off for the fishing and back on afterwards, also after a crash, and only if Provenance was the one that switched it off.
- **AutoRetainer is held back during runs**, so Multi Mode can't log the character out or walk it away.
- **GatherBuddy Reborn's auto-gather and Artisan's lists or Endurance** can't be paused from outside: a run won't start while one of them is at work, and stops if one starts. The Start button and the Security tab say which.

## 0.39.1

**Reacting to conditions with Stellar Steady Hand, Poor steps, and landing beside aetherytes**

- **Cosmic crafts with Stellar Steady Hand react to conditions.** Provenance now works out Steady Hand and the actions it allows (Rapid Synthesis, Hasty Touch, Daring Touch), so these crafts react to Good, Excellent and the recipe's own conditions too, and new plans use the charges still left. A chance action is still only used while Steady Hand is really in effect.
- **Poor steps.** Ordinary crafts now react to Poor steps as well as Good and Excellent (with *React to conditions* on): a planned action can be brought forward when that ends with more quality.
- **Getting off the mount at an aetheryte.** Where there is no crafting place, the run sometimes landed on the aetheryte's base under the crystal, where the game won't let you get off, and stopped with "Couldn't get off the mount to craft." Landings now prefer open ground with room overhead; when the game refuses one, the mount lands once somewhere else, and only then does the trip stop with the reason.

## 0.39.0

**Crafter master missions in Cosmic Exploration, and crafting that keeps closer watch on the game**

- **Crafter master missions.** Master missions for crafters (the Tool Mastery tab) appear under *Selected missions* and can be ticked. The loop takes a ticked one and crafts it piece by piece, reading the score, supplies and time left before each craft: it turns in after both targets, turns in at the first target when it can't reach the second, and gives the mission up cleanly when not even the first can be reached. A mission still running when you start is picked up.
- **Food and medicine are confirmed.** Before crafting, Provenance checks that the food and medicine you picked are really in effect (HQ included). If it can't confirm them, the run stops with the reason instead of crafting without them.
- **Cosmic crafts follow the game more closely.** Stellar Steady Hand must really be in effect before a chance action; Material Miracle is confirmed; the mission's charges are read live and shared between the Crafter page and the Cosmic loop, and checked right before a craft starts. A refused action asks for a fresh plan at once, and a craft no longer waits for a new plan on ordinary steps.
- **Crafter page and Cosmic recipes.** The Crafter page now uses the running mission's Stellar Steady Hand and Material Miracle too.
- **Cosmic expert conditions.** Cosmic crafts react to more of the conditions their recipes can roll (Good Omen, Robust and others).

## 0.38.0

**Provenance's own navigation only: vnavmesh is no longer needed**

- **No navigation plugin needed.** Provenance's own navigation always moves your character now. The *Use Provenance's own navigation* switch is gone from the Navigation page, and the tour and Settings page no longer list vnavmesh.
- **If you had switched to vnavmesh,** Provenance's own navigation now moves your character instead; there is nothing to set, and vnavmesh can be uninstalled. If it is still installed and steers the character during one of Provenance's trips, Provenance notices and stops the trip with the reason.
- **After a game update** that changes the game's movement, a run that moves the character doesn't start and says to wait for a Provenance update; the Navigation page says so straight away.
- **Town aethernet from the main crystal.** Trips can now take the aethernet from a town's main crystal even where its base keeps the ground some yalms away (Solution Nine, Kugane, the Crystarium, Old Sharlayan and others).
- **Fewer pointless retries when stuck.** A trip that already stepped aside and found a new way no longer asks for the same way again before the next step, and a hunt's walk keeps its one more try.
- **Run page.** The travel tools show this zone's map ("Map: Ready", "Map: 40%").

## 0.37.2

**Cosmic picks you tick, the Crafter page and the Cosmic log, aethernet hops, and flying in Shaaloani**

- **Cosmic Exploration: Selected missions.** A ticked mission is no longer passed over while its rotation is still being worked out (ticked ones are worked out first), or because weather missions are switched off. Master missions for miners, botanists and fishers can be ticked too. A ticked mission that falls short of gold is judged again with your food and medicine and the mission's Stellar Steady Hand, and they are used for it when that reaches gold; otherwise the message says how far it gets. Ticks set while away from the planet now behave as the page says.
- **Food and medicine.** The Cosmic page has a plain *Use food and medicine* setting for every goal, and so does the Crafter page.
- **Crafter page.** It follows the Cosmic crafting log as well as the normal one, and crafts that recipe while its mission is under way.
- **Scrip exchange.** Everything bought from one exchange window is bought in one visit: the window stays open from one item to the next and closes once at the end.
- **Aethernet in towns.** Whether to take the aethernet is now worked out by travel time instead of a rough rule, so Provenance hops in Solution Nine and wherever else it saves time. A hop that doesn't work walks on instead of ending the trip, and a crystal that would save time but isn't attuned is named in the debug log.
- **Flying in Shaaloani and Urqopacha.** The flight map for these zones could not be made, so every trip there walked. It now builds. Every zone builds its flight map again once, on the first visit after the update.
- **Bug reports** list the stats each crafter's Cosmic missions are judged with.

## 0.37.1

**Book reading, hunts that run back and forth, and a gathering loop**

- **Reading books.** After buying several folklore tomes, the second one could fail with "Couldn't read …". The next book now waits until the character is free from the last one, a use the game drops is tried again, and a book is never used twice. If reading still fails, the message says what kept the character busy. The Grand Company preparation reads its books the same way.
- **Hunting monsters in the air.** Hunts for monsters such as the Mists biast in The Churning Mists no longer run back and forth by the aetheryte and teleport again and again: a place no way leads to is tried once on the ground there and otherwise left out, and when no place can be reached the hunt ends once with a clear message.
- **"No way there".** When the map shows there is no way to a place, Provenance no longer jumps and side-steps first; it teleports once to the zone's aetheryte where that helps, then stops with the reason. Standing on a crate, a prop or in a doorway still gets the jump and side-step.
- **Gathering.** A node whose only known spot is empty (such as Birch Log) is no longer walked to over and over: after two empty rounds the item is left out with the reason, and it comes back when its node shows up or another item from the same node is gathered.

## 0.37.0

**A Crafter page, Cosmic mission picks, and buying at the scrip exchange**

- **Crafter page.** A new page under *Run* crafts the recipe open in the game's crafting log as often as you ask, or as often as your bags allow. It uses only what is in your bags (parts are crafted from them too), shows what the solver will do first, and repairs, eats and extracts materia as runs do.
- **Scrip exchange.** The exchange's confirmation is now recognised, so buying the folklore tomes (and the like) at a scrip exchange goes through. If a confirmation doesn't check out, the debug log says which check failed.
- **Cosmic Exploration: master missions.** With *Master missions* ticked, Provenance now reads the board's Tool Mastery tab and takes those missions first when they bring your goal something. Every mission it leaves out is logged with the reason.
- **Cosmic Exploration: Selected missions.** A new goal for doing missions on gold: tick the missions you want (those not yet on gold are ticked for you); the loop takes a ticked one whenever it is on the board and does other missions meanwhile.
- **Logbook.** A vendor that can't be reached or talked to no longer stops the whole batch: Provenance buys from another vendor, and only the recipes that need something no other vendor sells are left out. Recipes tried one at a time no longer wait by a closed timed node.
- **Crafting in your house.** Rooms whose furniture used to hide the floor from Provenance's map are walkable again.
- **Aethernet at Foundation.** Provenance no longer stands re-planning beside the crystal for seconds before using it.

## 0.36.2

**Buying at the scrip exchange works again**

- **Scrip exchange.** Items that don't stack (such as the folklore tomes at Rowena's representative) weren't recognised in the exchange list, so the run stopped with "Couldn't find … in the exchange". Each row is now checked against the shop's own entry (item, amount and price) before anything is bought, and the debug log says what the window listed when a purchase doesn't go through.

## 0.36.1

**Scrip exchange no longer crashes the game, and starting with full bags**

- **Scrip exchange.** Buying at a scrip exchange (for example the folklore tomes at Rowena's representative) could crash the game: Provenance picked the page by its place in the game's data rather than in the window's list, and then went through the subpages blindly. It now picks pages and subpages only from what the window actually lists, looks at each real subpage once, and stops with a reason instead of guessing.
- **Starting with full bags.** When your bags are at the free-slot limit but hold collectables the scrip round turns in, the run can start: it turns them in first. It only starts when that frees enough slots and your scrips have room under their cap; otherwise the Start button says why.

## 0.36.0

**Scrips from several collectables, the crafting log in batches, and materia between crafts**

- **Earning scrips.** Gathered scrips are now earned with up to four kinds of collectable at once. When the quickest is on a timed node, one from a normal node joins (when your jobs can gather one), so the run no longer stands waiting for a window: it gathers whichever it can and ends the round as soon as the collectables in your bags pay what is short. The Run page and the compact card count the round in scrips, with how many of each kind are in.
- **Bag space for collectables.** Collectables don't stack, so a round no longer plans more than your bags hold. When the bags are nearly full of collectables, the run turns them in, buys what it can and goes on with the next round, instead of stopping at "Only 2 inventory slots left". If every node left is closed for a long while and what you have gathered would already buy something, it turns that in early.
- **Logbook: several entries at once.** The Crafting Log now plans up to eight missing recipes together, so one trip gathers for all of them, and counts each one as soon as the game records it. A recipe it can't make is left out with the reason and the rest go on.
- **Logbook: no more waiting by a closed node.** When only closed timed nodes are left for some recipes, the Crafting Log works on other missing recipes meanwhile and comes back a few minutes before the node opens.
- **Materia.** With *Extract materia* on, gear at 100% spiritbond is now also extracted between crafts. Extraction stops before the materia would fill your bags to the free-slot limit, and the run no longer stops in the middle of an extraction.
- **Sitting.** If you are sitting (/groundsit, /sit, a bed), the character stands up before the run teleports, mounts, talks to someone, opens a node or starts a craft. If it can't, the run pauses and asks you to stand up.
- **Gathering nodes on a rock or cliff.** The spot where you stop at a node stays inside the game's reach for nodes above or below you. When the game still refuses, Provenance steps to the nearest ground, then tries another side, before giving up on the node.
- **Crafting in your house.** When the run is already inside your house, apartment or inn room and can't reach the saved spot, it crafts where you stand instead of leaving the place out.
- **Compact view.** Gathering progress counts items ("6 of 159 gathered"), as the Run page does.

## 0.35.5

**Clearer words about collectables for scrips**

- **Settings and plan page.** *Count ordered items I already have* now says that collectables for scrips, like materials, always use what is in your bags. When a run earns scrips, the plan page says how to gather them all instead (untick *Inventory and crystals*).

## 0.35.4

**Collectables you already have count towards scrips**

- **Earning scrips.** When a run earns scrips first, collectables of the same kind already in your bags (at or above the appraiser's minimum collectability) now count: the run gathers only the rest and turns the ones you had in with them. If you already have enough, it only turns them in. *Count ordered items I already have* no longer changes this.

## 0.35.3

**Housing items left out of the crafting log**

- **Logbook.** The crafting log now leaves out housing items (furnishings, exterior and interior parts, tabletop and wall-mounted items, rugs, company wheels and the like): they no longer show in the missing list, count towards a job's progress, or get crafted by a Logbook run.

## 0.35.2

**Settings changes reach a paused run, and better ways into cities**

- **Changing settings during a run.** When you change a stock or buying setting (for example *count items I already have*), the plan is worked out again straight away. A paused run plans again from what you have when you press Resume, so you no longer need to order it anew; what the run already gathered or crafted stays counted. A run that is working keeps its current amounts and says that the change applies after a pause and resume.
- **Main aetherytes in cities.** Provenance now reaches crystals that stand on a wide base, such as Limsa Lominsa's Aetheryte Plaza and Foundation in Ishgard, instead of stopping with "the map has no ground near it" before taking the aethernet.
- **Second routes.** The second flight now really takes another way (it used to follow the first one), and the second walk stays closer to the first instead of a whole street away, so it is picked more often.
- **Quicker teleports in more zones.** The travel-time table that ships with Provenance now counts lifts and ferries, so aetherytes such as The Lochs, Living Memory, Elpis and Azim Steppe are timed properly.
- **Jog.** After Sprint ends, the faster pace the game gives you (Jog) is counted in how long walks take.
- **Bug reports.** Reports now carry the day's latest log lines too, so trips outside a run (such as *Go to a place*) show up, and say how each jump went.

## 0.35.1

**Update notices, and fights finished before a run stops**

- **Update notices.** After Provenance updates, a notice says so once, with *What's new* showing what changed. When a newer version is out, a notice offers *What's new* and *Open installer*. Settings → General → *Tell me about new versions* switches the check off; it only reads Provenance's own version list on GitHub.
- **Fights finished first.** In Logbook and Grand Company runs, a fight that is under way is now finished before a sale, a pause or the one-hour limit stops the run, instead of the character walking off mid-fight. If the fight goes on for more than two minutes, the run stops with a clear reason.

## 0.35.0

**Trips that look like a player's, quicker teleports, and staying active during runs**

- **Routes that vary.** Provenance now works out several ways to the same place (a walk or ride, a flight, a way over lifts, ferries or the aethernet, and a second ground route and second flight that really go a different way) and picks the quickest, or one of those that are nearly as quick, so the same trip doesn't follow the same line every time. Where you can fly, it flies from 40 yalms on.
- **Movement that looks natural.** Routes keep some distance from walls, long straight stretches bend gently, corners are taken as curves that fit the speed, and longer flights cruise a little higher. The mount takes off facing where it flies and moving forward instead of rising straight up, and the landing spot and the spot where you stop at an NPC or a gathering node vary from trip to trip, on the side you arrive from. Fishing stands, spots you saved yourself, doors, gates, jumps and lifts stay exact.
- **Sprint.** On longer walks on foot Provenance uses Sprint when it is ready (not near a jump, a drop or an exact standing spot).
- **Quicker teleports.** The aetheryte is chosen by how long the way from it really takes (from your saved maps, or a table that ships with Provenance for zones you haven't visited yet), the cheaper one when two are about as quick. Inside the zone you're in, Provenance teleports when that saves at least 20 seconds and your gil limit allows it.
- **Learns your speeds.** Provenance measures how fast your character rides and flies in each zone, and how long mounting, take-off, landing, teleports and lifts take, and plans with those times. Before your first ride in a zone it estimates the speed from the riding upgrades you have there.
- **Stay active during runs.** Settings → Security → *Stay active during runs* (on by default) keeps the game from marking you away from keyboard (AFK) or logging you out for inactivity while a run is working or Provenance is moving you. When you stop, the game's own AFK timer applies as normal, and your own /afk is never changed.
- **Cosmic Exploration.** After a tool upgrade, Provenance closes Researchingway's menu before carrying on, so the run no longer stops after every upgrade.
- **Outer La Noscea.** Provenance's own map of Outer La Noscea builds whole again: one ledge with many drops made a part of it fail since 0.31.0.
- **For bug reports.** `/prov nav exact on` switches the variation off until the plugin reloads (`/prov nav exact off` turns it back on); bug reports say whether it was on and carry what's needed to replay a trip.

## 0.34.1

**Bug reports show how a flight starts**

- **Bug reports.** For each trip, the report now holds the first corners of the way and the first six seconds of a take-off: where the mount was, which way it faced and what Provenance told it to do. This is to find out why a mount sometimes goes a short way to the side and back before it flies off. Nothing else changes.

## 0.34.0

**German, timed nodes done properly, safer combat and manual flying take-off**

- **German.** Provenance can show its window, its tour and its run messages in German. Pick it on Settings → Interface, or in the tour's first step. *Automatic* follows the game's language. Item, place and NPC names always come from the game.
- **Timed nodes.** *Go to the next timed node while waiting* sets off only shortly before the node opens (the time under *Back to gathering*) instead of straight away. During longer waits the run crafts, or waits by an aetheryte or at a saved crafting place, instead of standing in the field. A gathered node is left alone until its next opening, so the run no longer circles its spawn spots. When several nodes the order needs are open at once, it gathers them all in that window. The gathering job and Sneak are set just before setting off. An interrupted order keeps its timed gathering count for each character. Unspoiled, legendary, folklore and ephemeral nodes can only be gathered on your Home World; Provenance now says so instead of searching.
- **Combat.** After the last monster drop, the run waits for 5 quiet seconds before the next step, also after a pause, a duty or being knocked out; if the fight goes on for a minute, the run stops and says why. Monsters that attack you or your chocobo are fought off, also passive ones, and a monster another player has claimed is left alone. Fights, approaches and chocobo summons have limits, so a run can't get stuck on them. Items taken from a retainer are counted once.
- **Chat updates.** Settings → General has *Updates in the chat*. Turn it off to keep Provenance's updates ("Run started", "Arrived." and so on) out of the chat. Errors, warnings and answers to /prov commands always show.
- **Navigation.** Flying take-off works with *Flying Mount Takeoff* set to *Manual*: Provenance presses jump again while the mount is in the air. In a zone whose map is still being built, a trip waits up to 20 seconds for the map along its way before setting off, instead of failing or taking a poor route, and a map that is still loading no longer counts as being stuck. Flags and markers whose ground isn't built yet are resolved once it is. Moving targets keep their wait, and talking to someone or walking to the ship's rail on Ocean Fishing allows for it.

## 0.33.0

**A new compact view, reworked pages, steadier combat, and quest and order fixes**

- **Compact view.** The small view is now a card that shows what the run is working on, how far along it is with the time left, the next three steps and the latest log lines. It moves gently as the work moves on; with *Reduce motion* only the fades stay. The full window and the compact card each remember where they were.
- **Logbook, the Diadem and Ocean Fishing.** These pages now look and work like the rest of the window. In Logbook you can pick one or more crafters, and *Start missing entries* then works only through their crafting logs.
- **Combat.** Combat jobs follow their whole basic combo in order instead of repeating the first button. Monster-drop farming stops as soon as your bags hold enough, fights monsters near you even outside the saved spawn spot, and after the last fight waits until you have been out of combat for 5 seconds before changing jobs.
- **Allied societies.** *Belles of the Ball* and *Contents Unknown* follow their workshop steps, the walk out of the hut in East Shroud no longer gets stuck, and Big Sneeze is used only on the goobbues the quest assigns, once each.
- **Places.** Turn on *Choose a random crafting place for each order* on the Places page to vary where orders craft. The order keeps its choice while that place stays allowed.
- **Plan.** Each item you need to get yourself has a copy button, and double-clicking an item name copies it. *Save as favourite* keeps the whole order, with its quantities and HQ choices.
- **Saved progress.** Cosmic Exploration keeps each character's tool stage and research per class, and Custom Deliveries keep each client's achievement count, both marked as saved or live.
- **Navigation and Ocean Fishing.** A lift or ferry ride that a scene holds up on both ends now counts once it arrives. A Duty Finder registration Provenance can't confirm as its own is left to you within 15 seconds.

## 0.32.10

**Steadier runs through loading screens and busy moments**

- **Ocean Fishing.** A long loading screen while boarding the Endeavor no longer ends the run. Provenance recognises when a different duty starts, and leaves a Duty Finder offer it can't confirm as its own to you.
- **Cosmic Exploration.** Mech operations, Artifact Search and stellar gathering and fishing missions wait through loading screens instead of stopping. A red alert mission can still be released if the game is slow to show its details.
- **Housing districts.** If a plot gate's position can't be read, Provenance's own navigation waits a limited time, then says the ward's map is unavailable and checks again later, instead of retrying every second.
- **Navigation.** A lift, ferry or other link is no longer ruled out for the rest of the session because a cutscene or scene held it up. A refused jump is retried before the ledge is given up.
- **Grand Company, Logbook and Custom Deliveries.** A board or bag that is briefly unreadable no longer ends a run as "all done" or holds it. Unknown menus during a delivery cutscene pause the run for every goal.
- **Allied societies and crafting.** Tribes checks the objective again right before each first strike. Stopping during a synthesis allows the full time for the craft to finish.
- **Fish bite times.** Bite windows show "18:00–06:00 ET" again instead of garbled characters.

## 0.32.9

**Ga Zi's workshop and custom deliveries at the scrip cap**

- **The Sly Salvages.** Tribes answers Ga Zi's invitation to enter the workshop. Once inside, it searches the golem sites until the four required golems are defeated, then takes the waymaker bomb to the swaystone. After a loading screen, Tribes gives quest objects time to reappear even when you stay in the same zone.
- **Custom Deliveries.** Under **Expeditions → Custom Deliveries → Options**, turn on **Hand in even when scrips would be lost** to continue with any client or goal. Only purple or orange scrips above the cap are lost. With this option on, the **Scrips** goal favours rewards you can still keep.

## 0.32.8

**Neutral quest enemies and garden gates**

- **Allied society dailies.** Tribes can approach and land the first hit on a passive enemy required by the current defeat objective, including Wildfire Sprites in *A Shell to Scry On*. It checks the objective and who is fighting the creature before attacking. If it cannot mount for the approach, it can try on foot.
- **Quest progress.** In *Luring Lacovie*, Tribes stops hunting Bronze Tortoises after the third kill. In translated journals it can tell which enemy is still needed when two objectives share a hunting area.
- **Housing.** The Garden Gate and Gardener's Gate now have a walkable opening on the furnished ward map. Routes and the map overlay can connect the street to the garden when the way between the posts is clear.

## 0.32.7

**Materia rewards and allied society dailies**

You can now choose which materia Tribes takes as a quest reward. It also recognises passive enemies that count towards a daily. Two travel fixes help with the landing for *A Sappy Ending* and the trip to Bo Zu in Outer La Noscea.

### Detailed changelog

- **Materia rewards.** Under **Expeditions → Tribes → Options**, set **Preferred materia** to take that kind at any grade. If it is missing, Tribes uses its usual priorities. With Quickarm IV, Battledance IV and Savage Might IV on offer, **Automatic** picks Savage Might IV. Tribes selects the reward before pressing Complete.
- **Passive quest enemies.** Tribes can now attack a passive creature that the current objective identifies, including a named sprite in the marked quest area. It leaves FATE enemies and other players’ fights alone.
- **A Sappy Ending.** On the flight to the marked area, Provenance keeps the landing spot it chose before take-off. Passing above a lower floor could previously send the route to the wrong ledge.
- **Kobold quest giver.** When travelling to Bo Zu on foot with flight unlocked, Provenance’s own navigation can now include mounting and flying in the route.

## 0.32.6

**Walking home through garden gates**

Trips from an estate teleport to the front door can now pass through a narrow garden gate. If the route goes along the front of the gate, Provenance leaves room to walk beside the posts.

### Detailed changelog

- **Gate openings.** The Garden Gate, Wooden Garden Gate and Gardener's Gate are mapped in finer detail. Approaches from either side allow room to turn between the posts, including where two map tiles meet.
- **Side passages.** A garden path that runs across the front of the gate stays open when there is room between the posts and the edge of the path.
- **Garden changes.** Routes account for nearby furnishings and overhead clearance. Moving or removing a gate updates that part of the ward map.

## 0.32.5

*The first gate fix was tagged during testing. The stable updater received these changes in 0.32.6.*

**Walking through narrow garden gates**

Trips home could stop outside a Wooden Garden Gate even when there was room to walk through. Provenance's own navigation now maps the opening more precisely, so it can find the walk from the estate teleport to the front door.

### Detailed changelog

- **Housing routes.** Provenance maps the Garden Gate, Wooden Garden Gate and Gardener's Gate in finer detail, including gates on the edge of two map tiles. Approaching at an angle now leaves room to turn between the posts.
- **Changes to the garden.** The route takes nearby furnishings and overhead clearance into account. Moving or removing a gate updates the affected part of the ward map automatically.

## 0.32.4

**Allied society dailies and travel**

If a daily from before the reset blocks today's offers, Tribes now finishes the older dailies it can do and tells you which ones need your help. It can also confirm the journey to the Bestways Burrow aetheryte on the way to Managingway.

Provenance's own navigation now recognises Elysion as it develops. This fixes the map staying at 0% when an Omicron daily such as *Sold Out* sends you there to gather.

### Detailed changelog

- **Dailies from before the reset.** Tribes checks why the game has disabled Accept, hands in older dailies first and returns for today's offers. If you hand one in yourself while the run is paused, it counts when you resume.
- **Crystals and the quest journal.** A daily that's ready to hand in no longer sends the run to fetch crafting crystals. If the journal stays unavailable between dailies, Tribes pauses after 75 seconds and tells you how to resume.
- **Bestways Burrow.** When the run speaks to the transporter, it recognises the game's travel question in your client's language. Unrelated questions still go to you.
- **Elysion.** Navigation builds the map for the settlement stage you've unlocked, including the gathering grounds and the route back to A-4 Research once those grounds open.

## 0.32.3

**Smoother turns on the ground and in flight**

When you use Provenance's own navigation, your character now turns gradually around open corners while walking or riding. In flight, your mount can start turning earlier and spend less time hovering at a bend.

### Detailed changelog

- **Walking and riding.** Provenance checks the floor before rounding a corner. Beside a wall, it can turn through the original waypoint on the open side. It keeps the original corner if a closed quest gate, a known trouble spot or the edge of the walkable ground rules out the turn.
- **Flying and diving.** A mount can take a clear diagonal across an open bend. Tight turns, steep switchbacks and crossings of the water surface keep their original waypoints.
- **Precise approaches.** The route keeps the marked positions for jumps, drops, take-off and landing, and the spot where the character needs to stand for an interaction.

## 0.32.2

**Crafting between gathering windows and travelling home**

Orders now switch back to the right crafting job after gathering and pick up where they left off in a batch. If a recipe has to wait for its gearset, the order can work on other recipes and keep the ingredients it still needs.

Choosing a saved house in Places now takes you to that estate's teleport and entrance. A saved apartment is checked against its division and room, even when another building has the same room number.

### Detailed changelog

- **Returning to a craft.** After a timed gathering or fishing window, the crafter checks the job and its equipment before continuing the unfinished recipe. Completed crafts still count towards the batch.
- **Handing back to gathering.** The crafter gives a submitted gearset or recipe window time to appear and closes the crafting log before gathering takes over. A craft already started is accounted for before the order moves on.
- **Cosmic mission recipes.** If the mission notebook closes before a recipe selection takes effect, Provenance can reopen the list and select the intended recipe again.
- **Keeping work moving.** Between windows and during the final crafting pass, a missing gearset or an unavailable recipe can wait while suitable recipes from the order go ahead. Ingredients owed to unfinished recipes stay reserved.
- **Houses and apartments.** Places checks the estate address before using its teleport or entering the building. A shared-house ticket missing its world is matched only on the confirmed home world. Trips to saved outdoor spots stay in their housing ward during recovery.

## 0.32.1

**Qitari daily quests**

Provenance now lands on open ground beside Qhoterl Pasol when picking up or handing in daily quests. During *Mother's Recipe*, your miner tries the known Splendid Ant Egg spots before searching the middle of the marked area.

### Detailed changelog

- **Quest pickup and hand-in.** The Tribes run waits for the character to land and dismount before trying to speak to the questgiver. At the Qitari camp, the approach gives the table beside Qhoterl Pasol a wider berth. A landing spot you saved takes priority.
- **Splendid Ant Eggs.** For the mining point on the ledge, the miner lands on the bank below and walks to a spot with a clear view of the node. It checks whether the game will let it gather from there.
- **Gathering.** Trips use the recorded height of a known gathering point. If one spot cannot be reached, the gatherer can move on to another. A failed trip to the centre of a search area counts as an attempt there too.
- **Landing.** When there is no mapped floor beneath a flying character, navigation also checks places around the destination where it can land and walk the remaining distance.

## 0.32.0

**Smoother take-offs and more room for Logbook runs**

When a flight starts with a steep climb, your mount can now rise straight up and turn towards the next waypoint before moving forwards. This addresses the circles at take-off reported near Regitt in Lakeland.

The Crafting Log, Gathering Log and Fish Guide can now visit an NPC merchant when fewer than 10 bag slots are free. Logbook sells spare items from the current run and keeps what you need for unfinished recipes and queued crafts. **Sell spare Logbook items** is on by default. You can turn it off on any Logbook tab.

### Detailed changelog

- **Flight.** On a straight climb or dive, the mount holds its current bearing. When a waypoint is off to one side, it lines up before flying towards it. You can take over during that turn.
- **Items eligible for sale.** Logbook sells whole stacks it can identify as crafted, gathered or caught during this run. A stack mixed with items you already had stays in your bags. Collectables, melded gear and gear saved to a gearset also stay.
- **Materials for future crafts.** Logbook checks unfinished recipes across all crafting jobs and your current order. It keeps intermediate ingredients, the materials to make them, required high-quality stock and your selected crafting food and medicine. It checks again at the shop, so adding a craft can protect a stack right up to the sale. If even one item in a stack is needed, the whole stack stays.
- **Fish Guide voyages.** Spare catches from a voyage started in Logbook can be sold after you disembark. If you reach your configured free-slot limit at sea, Logbook puts the rod away and gives the last catch time to reach your bags.

## 0.31.1

The page number beneath Logbook’s missing entries now lines up with the previous and next arrows, including when you set the text and interface to different sizes.

## 0.31.0

**Expeditions, log completion and safer travel**

Logbook brings the Crafting Log, Gathering Log and Fish Guide together. Pick a log to work through its missing entries. For a fish that lives at sea, Logbook can choose a sailing where you have a chance to catch it.

Ocean Fishing aims for the highest voyage score by default, with a switch for voyage missions. In the Diadem you can gather a material, have it inspected and work towards a shopping list. If you play Kupo of Fortune, you choose which side of the card to scratch.

Grand Company handles daily Supply and Provisioning and pauses before a hand-in would waste seals. Custom Deliveries adds **Achievement** for the twelve client titles. Under **Character**, the materia helper shows what a new set of melds would do for your job.

Cosmic Exploration can finish a stellar mission and then join a red alert. Navigation checks the ground on both sides of a jump, follows covered routes indoors and checks that a flight can land on the floor you need.

### Detailed changelog

#### Expeditions

- **Logbook.** Craft a missing recipe on the class that owns it, gather unrecorded Miner and Botanist entries or fish with the bait, time and weather the catch needs. Progress comes from your character's game records. Available entries come first. If the next known window is beyond your run time limit, Logbook pauses and shows when it opens.
- **Ocean Fishing.** Register with Dryskthota for the Indigo or Ruby route, fish all three stops and change tackle during spectral currents. Choose *Focus on voyage missions* for an unfinished objective or *Start a Fish Guide voyage* in Logbook for a missing species. The Ocean Fishing page shows sailings, voyage achievements and the result of your trip.
- **The Diadem.** Gather as Miner, Botanist or Fisher, including clouded gathering points and weather-dependent catches. Miners and Botanists at level 80 can use the Aetheromatic Auger for the selected material. Flotpassant inspects full batches, and the shopping list earns and spends Skybuilders’ Scrips at Enie.
- **Kupo of Fortune.** Earn vouchers through eligible deliveries to Potkin or use vouchers you already have. At Lizbeth, the left stamp offers second to fourth prize. The right side also offers first and fifth. *Choose in game* saves the choice for you.
- **Grand Company.** Select Supply, Provisioning or both. The expedition reads your personnel officer’s daily list, uses suitable items from your bags and prepares missing items. If the next reward would exceed the seal cap, spend seals and press *Resume* to check the balance again.
- **Custom Deliveries.** The *Achievement* goal shows lifetime progress for each client you include. The closest title comes first. A client on 149 receives one more hand-in. The plan respects both weekly allowances, six per client and twelve overall, and waits for the game to confirm progress.

#### Cosmic Exploration

- *Red alerts and critical missions* is enabled by default. The run finishes its current stellar mission before taking eligible critical work on a selected class and delivering the supplies to the collection site.
- *Mech ops* uses ground support by default. *Apply as a pilot* spends a licence to enter the draw. Buying a missing licence is a separate choice, limited to 1,000 planetary credits.
- *Class levels* works towards a level you choose. Planetary shopping supports exploration tokens and dronebits. *Artifact Search* can launch a drone on Oizys or Auxesia and take the recovered record to Kaede. Gathering missions support Stellar Reduction, and Tool Mastery on Auxesia opens after the final cosmic tool.
- When boarding with Cruisingway, the run walks close enough to talk, dismounts and waits for his dialogue. At Researchingway, the tool upgrade checks the confirmation box and waits for Yes to become available.

#### Navigation, gear and everyday runs

- Ground routes can use checked jumps and drops, recognise closed quest gates and verify that a housing gate opens. Housing routes account for outdoor furnishings when approaching saved Places.
- Nearby targets under the same roof can be reached directly on foot. Flight checks the way into open air and looks for a landing connected to the destination’s floor. This covers the reported route to Ba Go at Camp Overlook.
- Repeated trouble on a stretch of ground can change the next route. These observations stay on your PC, distinguish the direction of travel and fade with time.
- *Plan materia melds* on the Character page compares whole sets for all crafters and gatherers. It shows expected stat gains, replacements, advanced meld chances and shared-gear effects. You can set your own targets and carry out the chosen melds in game.
- Optional society quest rewards favour commonly used materia, including Critical Hit, CP and GP, regardless of grade. Active runs also keep the automatic Away timer fresh during stationary work.
- The first-time tour now points to Expeditions. New Tripwire debug logs record the reason and distance for a stop while keeping player names out of the report.

## 0.30.0

- Provenance now moves your character with its own navigation, on by default: vnavmesh is no longer needed. It
  walks, rides and flies, lands on the ground next to where it's going (not on a roof beside it), and takes lifts,
  ferries, aethernet shards, cosmoliners and Oizys's elevators on the way. Talking to NPCs behind a counter works
  better: it walks to where the game lets you talk to them.
- Each zone you enter is mapped in the background and the map is kept on your PC for next time. The new
  Navigation page under Settings shows this zone's map and sets how much of the PC map building may take; the
  server info bar shows "Map: Ready" or "Map: 40%" while building, and clicking it opens the page. *Show the
  path and map* draws the trip's path and the mapped ground into the game world.
- A trip it can't make stops with the reason. To go back to vnavmesh, switch off *Use Provenance's own
  navigation* under Settings › Navigation; the first such message in a session says so. The tour and the
  plugin list ask for vnavmesh only while it's switched off.
- `/prov selfcheck` checks in a few seconds, only by reading, what a game update can break under Provenance,
  and says what it found.
- Safer windows: a Yes/No is answered by itself only when it is the game's own question for that step;
  any other is left to you.
- An activity that keeps running into errors (after a game update, for example) is stopped cleanly with a
  plain reason, instead of going on half-working.

## 0.29.0

- New page under Character: **Places**. Save inn rooms, your houses and apartments, and spots out in the world
  (with a name and how far from the exact spot the run may stop), each ticked "Craft here" and/or "Go here when
  a run ends". "Go" travels there now to check that the run gets there.
- The run crafts at the nearest ticked place, places in the zone you're in first, and picks at random among
  places about as near. With no place in the zone it crafts where it's safe (an aetheryte, a city or inn, a
  housing district, a house or apartment), or travels to the nearest place in another zone if you choose so.
  Cosmic Exploration never leaves the planet to craft. The plan says when a run will craft somewhere with no
  place set.
- Your earlier crafting spot and end-of-run inn or house aren't moved over: add them again on the Places page.
  "After the order" now offers "A saved place"; an earlier inn, house or crafting spot choice counts as "Stay"
  until you pick it.
- Entering inn rooms, houses and apartments answers only the game's own questions and picks menu entries by the
  game's own text; a house is matched by its ward and plot, and its own door is used.
- Search box at the top of the sidebar: finds any setting and page by its name or explanation, small typos
  forgiven. Picking one opens the page and lights the setting up.
- A short tour for new players: what other plugins are needed, gearsets, where the run crafts, supplies, safety
  and the interface, using the real settings. Take it again under Settings › General. New players start with
  the recommended safety settings switched on.
- Allied society quests: the dailies taken at a giver are done together: every objective first (nearest first),
  then all the turn-ins in one visit. Crafting they need is done in one go at the giver.
- Enemies a daily calls up, and anything attacking you, are fought down before the run travels, mounts or
  teleports, also on the way between givers (Luring Lacovie, for example). On your own mount the run still
  rides past a mob that isn't the quest's for up to 20 seconds.
- A daily that fails or is left to you no longer holds up the others. When a run stops or pauses, it says how
  many dailies are done and waiting to be handed in, and where.

## 0.28.0

- Cosmic Exploration: Fisher now does its own stellar missions, in every goal (Cosmocredits, cosmic tools and
  class score). Tick it like the other classes; a run can have only Fisher ticked.
- Missions it takes: a variety of fish, given fish, a number of any fish (as fast as possible or with limited
  bait), the largest fish, the size of the fish, a number and size, and collectables. Tool Mastery missions come
  later, and red alert missions are left out.
- The run flies to one of the mission's places to stand, fishes with the bait the mission hands out, and moves
  on when the fish get wary. It hooks only bites that could be a fish that still counts, keeps collectables on
  collectable missions, and uses Stellar Hookset and Multihook when the mission lends them. It remembers where
  it caught fish for each area.
- It reports as soon as the mission is gold, as soon as the fish are in on missions scored by time, and when the
  bait or the time runs out, giving the mission up if it hasn't reached bronze by then.
- Fishing: the "keep this collectable?" question is answered only when it is the game's own question.

## 0.27.1

- Internal restructuring into a core and feature modules; nothing changes in how it works.
- Settings, crafting spot: "Go there now" waits while any run or loop is going, and `/prov stop` ends it.
- A trade request declined while a loop is going is noted in that loop's log.
- Reasons in the plan (vendor price cap, shop and scrip costs) write their numbers the English way on any
  Windows language.
- Bug report: one part that can't be written no longer keeps the rest from being written.

## 0.27.0

- Cosmic Exploration: Miner and Botanist now do their own stellar missions, in every goal (Cosmocredits,
  cosmic tools and class score). Tick them like the crafters; a run can have only gatherers ticked.
- Missions they take: gather a set number of items (within the time limit or from a limited number of points),
  as fast as possible, chains, Gatherer's Boon, and collectables. Reduction and Tool Mastery missions come
  later, and red alert missions are left out. Fisher missions come next.
- The run flies to the mission's gathering points in the shortest order, picks its actions for the mission
  (Solid Reason and Ageless Words for chains, the Gifts for boons, King's Yield and Bountiful Yield for item
  counts, and the collectable actions with Collector's Stellar Standard), and uses Greater Reach when it lights up.
  Before a chain or boon mission it waits for full GP (at most 2 minutes, with cordials if you use them).
- It reports as soon as the mission is gold, or when its time is nearly up, and gives a mission up if it hasn't
  reached bronze by then. Missions that keep missing gold drop down the list; one that never reached bronze is
  tried again after an hour.
- Missions are reported only once no gathering window or cutscene is in the way.
- The gathering for two-class missions no longer gets stuck when a collectable window opens.

## 0.26.3

- Cosmic Exploration, cosmic tools goal: upgrades that enhance the tool you have (the v1.1 and v1.2 tools) work.
  The game won't take a tool you're wearing, so the run now puts on another class's gearset first, and the
  enhanced tool goes back into the gearset that held the old one. Before, the upgrade failed and the class was
  left out for the rest of the run.
- Cosmic Exploration: an upgrade that hands over a new tool checks first for a free bag slot.
- "Upgrade tools that have materia in them" now says what the game says: enhancing a tool loses its materia.

## 0.26.2

- `/prov landing` also works for quest objects (a pot, a crate), not only NPCs.
- Tribes: the tomestone warning is now read the way the game fills it in. Should it still not be answered with
  "Hand in even when tomestones would be lost" on, the debug log now says what it was compared with.

## 0.26.1

- Tribes: "Hand in even when tomestones would be lost" now works. The game's warning was never recognised, so
  the run stopped and asked even with the setting on; the same went for the warning when only reputation would
  be lost, which is now answered by itself again.
- Cosmic Exploration, cosmic tools and class score goals: the food and medicine picked on the Character page
  are used while they're in your bags, and missions are judged with them.
- Cosmic Exploration, cosmic tools goal: a mission that pays the research the next tool still lacks is taken
  even at bronze, rather than gold missions that pay none of it.

## 0.26.0

- Cosmic Exploration: two new goals.
  - *Cosmic tools* raises the ticked classes' cosmic tools to the stage you pick. Each class has a weight (the
    highest goes first, the same weight takes turns). The loop takes the missions that pay the most research
    the next tool still needs (silver ones too when they pay more of it), flies to the planet whose missions
    pay it best, and upgrades the tool at Researchingway as soon as the research is there. The new tool only
    goes on when it beats your main hand; research comes in either way. Miner, Botanist and Fisher get their
    tools upgraded too.
  - *Class score* raises the ticked classes' cosmic class score to a target (500,000 by default).
  - The page lists every class with its tool, a bar per research type towards the next stage (or its class
    score), its weight, and where it stands in the order.
- Cosmic Exploration, Cosmocredits: missions of class A and up that keep the gold count going count with its
  bonus, and missions that would end it count that much less.
- Cosmic Exploration: Material Miracle is used on crafts whose rotation alone doesn't reach full quality, and
  every condition it brings is re-planned on. Missions that reach gold that way count as gold from then on.
- `/prov landing`: target an NPC and stand where trips to it should end; from then on they end there.
  `/prov landing remove` forgets it, `/prov landing list` shows them.
- Travel: a target on a raised floor (a hut, a platform) is reached by the floor at its height, round by the
  stairs, instead of pushing into the wall below it; when no way up is found and it's close, the item is used
  from there. Landing gives up sooner when it can't come down.

## 0.25.6

- A boxed P in the server info bar (top right, next to the clocks) opens and closes Provenance with a click.
  Hovering it says whether a run is going or paused and what it's doing. Dalamud's own Server Info Bar settings
  can hide or move it.

## 0.25.5

- Sidebar: Expeditions and Settings are now rows of their own that open their pages underneath (indented, with a
  line joining them) and close them again, with a short slide. The page you're on is marked; a closed group shows
  a dot when one of its pages has a run going or a count. The group of the page you go to opens by itself, and
  which groups are open is remembered. Browse, Plan, Run and Character sit at the top.
- Bug reports are now copied compressed: a first line saying which version it's from, then one block of letters,
  about seven times shorter, with nothing left out. Paste all of it. It still has no character, world or retainer
  names, and it isn't encrypted: the developer unpacks it to read it.

## 0.25.4

- Sidebar: click a group's heading (Status, Expeditions, Tools, Settings) to fold its pages away, and again to
  bring them back. The page you have open stays in view, a dot beside the arrow shows a run or a count in a folded
  group, and which groups are folded is remembered.
- A small bug icon beside the version number copies the bug report, the same as the button in Settings.

## 0.25.3

- Custom Deliveries: when the last hand-in to a client raised their level, the run could stand still after
  accepting the rewards, waiting for a cutscene that only ends once the delivery window is closed. It now closes
  the window and goes on to the next client, then plans again with the client's new requests. Leaving a client
  also has a time limit now, so the run can't wait there forever.
- Your character's gearsets and stats are now read by themselves on a character Provenance hasn't seen yet, also
  when Provenance was loaded or updated while you were already logged in, and again when Custom Deliveries starts.
  Before, a second character could show "stats aren't known yet" until you changed job.

## 0.25.2

- Fixed a game crash: Provenance could ask the game for your aetheryte list while the character was still
  loading (after logging in or changing zone), which crashed the game. It only asks once the character is fully
  there now.
- Crafting: a craft now only counts once the game confirms it ("You synthesize …"); before every click the
  crafter checks that the recipe and your stats are still the ones the rotation was planned for. When the game
  reports a failed or cancelled synthesis, or a result can't be confirmed, Custom Deliveries, Tribes and Cosmic
  Exploration stop and hand over to you instead of carrying on.
- Releases are now built from exactly the tagged version, with the solver tests run against the solver that
  ships.
- Tribes, battle societies (A Realm Reborn especially):
  - Key items: the run no longer tries to use a key item where the quest wants it collected, handed over or
    reported (the Sylphs' "Feed Me", the Kobolds' "Bo Zu's Blown Cover", the Sahagin's "A Quick Snip" and others).
    When to use an item now comes from the quest's own data; if the game still answers "Invalid target", the
    run talks to that person or examines that object instead.
  - Travel to a quest spot now uses the spot's own height, so the run no longer flies to the floor below a
    raised area and gets stuck against a cliff ("Mothers of All Bombs").
  - Fights: when the enemy is out of sight or reach, the character walks closer (it stood still before, for
    example below deck); casters stop again once the enemy is in sight. The same fix applies to monster drops in
    orders.
  - Leaving a cave or building on foot now heads for the nearest open spot, and a walk that makes no headway is
    noticed after a few seconds instead of pushing into a wall. When an NPC can't be reached on foot from where
    you are (an island reached by a quest ride), the run teleports to the zone's aetheryte first.
  - The quest's own transport questions ("Ride the elbst to Moonshade Isle?") are answered when the step needs
    the ride.
  - While carrying a quest item, the run no longer goes back to whoever gave it before heading on.
  - New setting *Hand in even when tomestones would be lost* (Tribes page, off): for players at their tomestone
    cap, whose hand-ins would otherwise stop the run to ask.
- All runs: a walk that keeps being sent without moving now counts as stuck, and the "start over from the zone's
  aetheryte" step of getting unstuck really teleports (it only planned the walk again before).

## 0.25.1

- Crafting: food and medicine were only checked when a recipe's crafts began, so in a long batch they ran out
  between two crafts. The next craft then started without them, on a rotation planned with their CP, ran out of
  CP near the end and was finished with Basic Synthesis. Now, before every craft, food or medicine that would run
  out during it is renewed first, and when the stats differ from the ones the rotation was planned with (nothing
  left to renew it with), the rotation is worked out again for the new numbers.
- Crafting: HQ ingredients were passed to the rotation solver in the wrong places when a recipe has ingredients
  that can't be high quality ahead of ones that can. The solver then planned as if the craft started at no
  quality (the Juwelenremedium potions start at 10,600 from their HQ water), so rotations aimed far too low, the
  Plan page's HQ estimate was far too pessimistic, and reacting to Good and Excellent steps switched itself off
  at the first step of every craft. They're passed the way the solver counts them now.

## 0.25.0

- Crafting: on a Good or Excellent step the crafter now works out the whole rest of the rotation again from
  where the craft stands, so the extra quality, CP or durability that step brings is used for the rest of the
  craft. Measured offline on a level 100 potion: about 88 crafts in 100 come out HQ, against about 59 with
  0.24's small changes and 53 with the rotation as planned. It applies to the same crafts as before (HQ crafts
  and collectables, not expert recipes or Cosmic Exploration missions) and is part of *React to Good and
  Excellent steps* (Settings, Crafting).
  - For this, Provenance keeps its rotation solver (Raphael) running while a recipe is crafted, using at most
    half your processor's cores, at low priority, and up to about 2 GB of memory; it ends when the recipe,
    the run or the game does.
  - Most answers come within a fraction of a second. When one takes longer than 6 seconds, that step gets
    0.24's small change instead, and the craft goes on.
  - The game's numbers are still compared with the plan at every step; at the first difference the crafter
    stops reacting for that craft.
- The Plan page's HQ chance reads "at least about N%" once the solver is known to work, since reacting
  usually does better than the estimate.
- The solver Provenance ships (raphael-cli) is now built with a small patch of ours that adds this mode; see
  NOTICE.md.

## 0.24.1

- Plan page: the rotation and HQ chance shown for an HQ craft now count the crafting food and medicine picked on
  the Character page (in the quality picked) even when none are in your bags, and the note then says so: the
  crafter itself only uses what's in the bags, so without them it reaches less.

## 0.24.0

- Crafting: the run now reacts to Good and Excellent steps. Crafts follow a rotation worked out before the
  craft (Raphael), and so far a Good or Excellent step only helped when a touch happened to land on it. Now,
  on such a step, the crafter checks a few changes in a simulator of the game's rules (Precise Touch, Tricks
  of the Trade or Intensive Synthesis there, or an action from later brought forward) and takes the one that
  ends with the most quality and still finishes the item. Measured offline on a level 100 potion: about 6
  more crafts in 100 come out HQ. It applies to HQ crafts and collectables, not to expert recipes or Cosmic
  Exploration missions.
  - Before every step it compares the game's numbers with the simulator's; at the first difference it stops
    reacting for the rest of that craft and plays the rotation as it stands (the debug log says why).
  - The run log says, per craft, how many steps it reacted to and the quality it reached against the plan.
  - *React to Good and Excellent steps* (Settings, Crafting) turns it off. It's on by default.
- The Plan page and the run log give an estimated HQ chance for an HQ craft whose rotation falls short of
  full quality, counting the Good and Excellent steps that come along (for example "about 59% of crafts come
  out HQ" instead of "HQ only sometimes").
- Rotations worked out in the background (saved ones from earlier versions, the Plan page's) no longer hold
  up the crafter's own: they wait while it needs one.
- The crafting simulator is ported from raphael-rs (Apache-2.0); see NOTICE.md.

## 0.23.5

- Crafting: the specialist actions (Heart and Soul, Quick Innovation) each use up a Crafter's Delineation, and
  the game refuses them without one, soul crystal or not ("Cannot execute at this time"). The run only checked
  the crystal, so rotations planned with them went wrong. It now plans specialist actions only with at least 2
  Crafter's Delineations in the bags, says so in the run log when there are fewer, and works the rotation out
  again when they run low partway through.

## 0.23.4

- The debug log (and so the bug report) now says when the crafter eats or takes medicine, or that the buff
  was still active.

## 0.23.3

- Crafting: when the game refused an action of the rotation (here Quick Innovation, then Reflect, then
  Prudent Synthesis), the run went on without it and then used the same rotation again for every following
  craft, so each one went wrong the same way and finished after a few steps with little quality. The next
  craft now gets a rotation worked out afresh (without specialist actions once one was refused). The debug
  log notes what the game said, the step and the specialist status, to find out why.

## 0.23.2

- Arriving in the air next to an NPC where the game won't land (over a chair, a table or a step; the Dwarves'
  Slurping Dwarf), the run pressed Dismount until it gave up and asked you. After two presses it now comes
  down on the walkable floor next to the NPC and gets off there.
- Tribes: handing in a daily of a society whose reputation bar is full, the game warns that the reputation
  can't be received. The run now answers Yes when reputation is all that's lost (it plans those dailies
  knowingly); when seals or tomestones would be lost as well, it still asks you.

## 0.23.1

- Custom Deliveries: *Rank up* can't be picked any more when every client is at the top level (its button is
  greyed out, and says why on hover). A run whose goal was set to Rank up before that goes for scrips instead,
  with a line under the goal saying so.

## 0.23.0

- Tribes: the run now does the dailies of the 11 battle societies (Amalj'aa, Sylphs, Kobolds, Sahagin, Vanu
  Vanu, Vath, Kojin, Ananta, Pixies, Arkasodara and Pelupelu), and the Ixal's dailies with a fight or a
  password. They're new and still being tested: please send a bug report when one goes wrong.
  - Battle dailies are accepted and fought on the job picked under *Monster drops* (Settings), with the basic
    combo and the chocobo; when that job doesn't qualify, on the combat job you're on. *Levelling* takes a
    battle quest only on a job at least 5 levels above it, the lowest such job.
  - The run fights the quest's own enemies and whatever attacks you or your chocobo, and leaves other monsters,
    FATE monsters and enemies someone else is fighting alone. It uses a quest's key item on a weakened enemy,
    and a quest mount's action on the quest's enemies.
  - Before going after the next enemy it waits for health to come back to 70%. Something that attacks is
    always dealt with; the run never stands in a fight without defending itself, and it only stops to ask you
    once the fighting is over.
  - A knock-out leaves the quest it happened in to you for today; the run waits for Weakness to wear off and
    plans the day again. The *Knock-outs* limit (Settings, Security) applies as in an order run.
  - Ixal dailies with a fight are accepted as a crafter; for the fight the run changes to the *Monster drops*
    job (level 50 or more, with a saved gearset) and back to the crafter for talks and hand-overs.
  - Not done yet, and marked "do it yourself" with the reason: the Sylphs' three stealth dailies, the nine
    Ixal dailies with a gathering or fishing step, and dailies whose emote goes to someone the quest doesn't
    name (now nine of them).
- If you used Tribes before: the battle societies are ticked from the start. With a *Monster drops* job set,
  the day's 12 allowances now also go to them, and battle dailies already in your journal are picked up and
  fought. Untick a society on the Tribes page to leave it out.
- Tribes: without a goal picked, the run only chooses *Rank up* for a society whose dailies it can actually
  do today; before, a battle society below its top rank turned it on even with no combat job set.
- Tribes, *Levelling*: among classes of the same level, the *Monster drops* job comes first, then the
  better-geared class.
- The hand watch (society quests done by hand) writes much less to the log in combat, and the bug report
  shows the enemies it last saw.

## 0.22.9

- The Firmament: the run stopped 4 yalms from an aethernet shard, which is too far to use it; the game said
  "You can't do that from there" and only the next try worked. It now walks to within 3 yalms.

## 0.22.8

- Arriving at an NPC still in the air, the run talked to it from up there; the game answered "Target is too far
  below you" and the delivery was skipped (Nitowikwe). It now lands first, for up to 5 seconds.
- Aetherytes stand on a plinth, so a run on foot at the bottom step tried for 30 seconds to "get down (or up)"
  to it and gave up (Foundation, on the way to the Firmament). On the ground, a target that is used from
  farther away, like an aetheryte, now also counts as reached from lower down.
- Stuck on the mount close to an NPC inside a building (rubbing along the wall on the way to the spot outside
  its door), the run now comes down right there and walks in, instead of trying other ways to fly there.

## 0.22.7

- Trips to an NPC inside a building (all runs): the run found an open spot near the building but then hovered
  just above the ground there for 20 seconds without landing, gave up and flew at the wall (R'dhyanki in
  Labyrinthos). Hovering low over the spot, it now presses Dismount, which lands, and gets off.
- It also lands in a better place: it asks vnavmesh for the walking path from the open spot to the NPC (that
  path goes through the door) and lands where the path comes out of the building, just outside the door, then
  walks in. When vnavmesh can't say within a few seconds, it lands at the open spot as before. The idea is
  GatherBuddyReborn's (Apache-2.0).

## 0.22.6

- Custom Deliveries and order runs: an NPC inside a building was flown at from outside, so the character ended
  up against the wall and stayed stuck there (R'dhyanki in Labyrinthos). The rules the Tribes run already uses
  for buildings now apply to every trip to a vendor, an appraiser or a delivery client: the run lands in the
  open near the building, gets off and walks in through the door, and it walks out of a building before it
  mounts up. Trips to gathering nodes and fishing holes go as before.

## 0.22.5

- Other automation plugins: Provenance now deals with the three that get in a run's way most.
  - YesAlready and TextAdvance stand aside while a run is working (orders, Cosmic Exploration, Custom
    Deliveries, Tribes) and carry on as soon as it pauses, finishes or stops. Provenance uses their own
    "stand aside" lists for this, so their settings stay as they are. *Pause YesAlready and TextAdvance while a
    run is going* (Settings, Security) turns it off.
  - Questionable can't be paused from outside, so a run won't start while it's running its quests, and a run
    that is going stops when Questionable starts.
  - The Security page has an "Other plugins" card that says what each of the three is doing right now, and the
    run pages show a warning only when one of them is actually in the way.
  - The bug report says which of the three are loaded, running and paused.
- The README and the FAQ list the other plugins whose automatic features are best switched off during a run.

## 0.22.4

- Tribes: some crafting dailies only count their item made high quality: 59 of them, most of the Ixal's and
  some of the Moogles', Namazu's, Dwarves', Loporrits' and Yok Huy's. The run crafted every daily the fastest
  way, so the item came out normal quality unless the recipe was easy enough to fill the quality bar by
  accident, and the run then talked to the giver over and over (The Heart of Tankiness). It now reads from
  the quest's own script which dailies want that, crafts those for full quality, and counts and hands in only
  the high-quality ones. When one comes out normal quality all the same, it fetches new materials and tries
  again; after two tries it asks you.
- The Tribes page says "high quality only" on those dailies.

## 0.22.3

- Tribes: talk windows inside an event scene weren't clicked through (the quest mounts' actions play one, like
  the cloud mallow's Seed at Zenith), so the run stood there until you clicked. They're clicked now, unless
  the run is set to pause for cutscenes.
- Tribes: key items weren't handed over (the Moogles' Training Supplies for the mentee moogles). The run
  looked for the wrong item among the offered ones, closed the window and went on to the next NPC, where the
  window then never filled. Key items are handed over like other items now, and a hand-over window gets a
  moment to settle before anything is pressed.
- Tribes: after crafting, the run still talked to the NPC with the materials three times when the made items
  go to someone else before the report (Mogwon instead of Moguppo). On a crafting step the game's data names
  whoever the work goes to first and where the materials come from second, and the run goes by that now: the
  materials first when there's nothing to craft from, then only whoever the work goes to.
- Tribes: getting off the mount next to an NPC could take 20 seconds. From the air the game lands on the
  first press and gets off on the second; the run started a new trip in between, which took off again. It now
  waits for the landing and presses again, and nothing else meanwhile.
- Tribes: on a quest mount, the run no longer flies back to whoever gave the mount between two targets (they
  stay marked on the map, and were sometimes the nearest marker).
- Every run: "stuck" was counted while vnavmesh was still working out a long path (the character stands still
  meanwhile), so a trip backed off, side-stepped, teleported or gave up for nothing. The stuck check now
  waits until the path is there.

## 0.22.2

- Tribes: after crafting a quest's items, the run kept talking to the NPC who hands out the materials (he still
  shows the quest's marker, for spare materials) instead of going to hand the quest in. Once the quest's items
  are made or gathered, the run now only goes to the NPC the quest is handed in to.
- Tribes: when a quest makes you choose a reward, the run picks one: a sack of gil when there is one, otherwise
  the item that sells to vendors for the most (the first listed when they're equal), then completes the quest.
- Tribes: trips to quest NPCs indoors or on raised floors. A run that couldn't get down to an NPC in time got off
  its mount in mid-air and dropped straight down: into the water below a platform, or outside a building. The run
  now checks whether a roof is over the NPC; if so, it lands on open ground nearby and walks in through the door,
  and when it starts indoors it walks out before mounting. It only gets off in the air right above the NPC.
  Orders, Custom Deliveries and Cosmic Exploration travel as before.

## 0.22.1

- Fixed: trips walked instead of flying in A Realm Reborn zones (North Shroud, Coerthas and the others). Flying
  was judged by the zone's aether currents, and those zones have none: their flight comes with the story.
  Provenance now asks the game whether you can take off, so orders, Custom Deliveries and Tribes fly there too.
- Tribes: the Ixal have one giver per rank, standing side by side, so the run fetched their dailies one giver
  at a time, doing each quest before going to the next giver. Givers of one society close together are now all
  visited for their dailies first, then the quests are done.

## 0.22.0

- New: **Tribes** (Expeditions), the allied society quests. Nothing here has been tried in game yet, so please
  send a bug report whenever something looks wrong.
  - The page shows all 20 societies: unlocked or what's missing (the quest, who gives it and where), rank and
    reputation, the days to the next rank and to the top, a notice when a rank quest is ready, what each rank
    opens in the society's shop and what you already own, and the rank achievements and titles.
  - Today's quests from each giver are worked out ahead the way the game picks them, each marked "the run does
    it", "do it yourself" (with the reason) or "needs …" (a class level, a saved gearset, crystals, an item to
    wear). Opening a giver's list in the game checks them, like the deliveries' check.
  - Allowances left of the 12, and the daily reset (15:00 UTC) in your local time.
  - The run does the crafter and gatherer societies' dailies: the Moogles, Dwarves, Loporrits, Yok Huy, Namazu,
    Qitari, Omicrons and Mamool Ja, and the Ixal dailies that need nothing but a crafter. It finishes dailies
    left from before the reset first, takes up to 3 from each giver within your allowances, travels (in-zone
    portals and sub-zones included), changes class, accepts only what it planned, and does the steps: talking,
    hand-overs, emotes, a /say phrase (said once), key items, quest mounts, carrying, entering areas. Crafting
    quests are crafted with the fastest rotation (quality never matters); crystals come from your bags, then
    retainers, then gathering. Gathering quests are done as Miner or Botanist at the society's own nodes, whose
    places are learned on your PC.
  - Goals: Rank up (fill each bar first, then spare allowances go to more dailies), Currency, and Levelling
    (your lowest classes). A society whose bar is full waits for its rank quest (do it yourself for now; a
    button comes later) and its allowances go elsewhere.
  - Never done by the run, with the reason on the page: the shooting and bow minigames (the only automation
    fakes their result), FATE dailies, the Ixal's Deliverance, and Fisher for gatherer dailies (no fishing
    spot or bait in the game data). For now also the Dwarves' two cannon dailies and two emote dailies.
  - When it can't go on, the run pauses with the reason and a notification, and Resume carries on once you've
    done that step.
  - Options: Pause for cutscenes, Leave out quests that /say in public, and "Note what the run would do while I
    do society quests myself": while you do a society quest by hand, the debug log notes the steps and targets
    the run would pick, which helps check it before it acts. It only watches, logs no player names, and starts
    once you've opened the Tribes page.
  - Today's plan shows on the Tribes page and on the Plan page when the order is empty; the compact window
    shows the run.
- Bug reports: retainers appear as "retainer 1, 2, ..." instead of their names, and a section that fails no
  longer loses the rest of the report.
- The README has sections for Custom Deliveries and Tribes, and a new FAQ answers common "why does it do this"
  questions.

## 0.21.5

- Custom Deliveries: a client's level-up rewards are now accepted, and the level-up cutscene is skipped.
  The game counts the delivery a moment before the cutscene starts, so the run had already moved on to
  leaving the client, and neither the skip nor the rewards were looked after from there. Both are now
  handled at any point of the tour, and the run doesn't travel on while a cutscene plays.
- After a level-up, the run waits until the rewards have been accepted before it goes on.
- The debug log notes whether the cutscene skip could hook into the game, and each cutscene and rewards
  window it meets.

## 0.21.4

- Aetherial reduction no longer counts on timed fish (fish that only bite in a time window or in certain
  weather): waiting for their window held a run up for the sake of a reduction. Gathered collectables and
  fish without a window are used as before; an item that only comes from timed fish is one to get
  yourself, and the plan says so.

## 0.21.3

- Custom Deliveries: rank-up cutscenes are now skipped (the game's own skip, answered with Yes), unless
  "Pause for rank-up cutscenes" is on, which pauses so you can watch.
- Fixed: the Firmament's aethernet shards open the aethernet list, not a menu; the run waited for a menu,
  then tried to walk off with the list still open (and got stuck at the Mendicant's Court). It now picks
  the destination in the list; a destination not attuned yet means walking, with the list closed first.
- Fixed: arriving "close" to an NPC counted only the distance on the ground, so a trip could end right
  above them (on a roof, or hovering on the mount): "Target is too far below you", and the vendor couldn't
  be talked to. Close now has to be on the same level too; above or below, the trip goes down (or up) to
  them, dismounting if need be.
- Fixed: leaving a client closed the delivery window without ending the conversation, so the game kept
  you busy for a while and the next teleport was refused ("you are busy with something else"). The run
  now leaves like a player: closes the windows and picks "Nothing".
- The compact window shows what you ran last (an order, Cosmic Exploration or the custom deliveries)
  instead of always Cosmic Exploration when nothing is going; its Start starts that one.

## 0.21.2

- Fixed: trips in the Firmament walked all the way (200 to 350 yalms, getting stuck on the way) instead of
  taking its aethernet. The Firmament's aethernet isn't in the game's usual aetheryte data, so Provenance
  didn't know it was there; now it does (its eight shards), and takes it when walking to the nearest shard
  and from the one nearest the target is clearly quicker. A destination the shard doesn't offer yet (not
  attuned) means walking, as before.
- After "Travel to the Firmament" the trip can now take that aethernet too (it counted as a hop already).
- The debug log says when a trip walks a long way and why (no aethernet hop is quicker there).

## 0.21.1

- Fixed (Custom Deliveries): under the Rank up goal, the plan gave the week's deliveries to the top-level
  clients' bonus requests first, so the clients still below the top level got none. Ranking up now serves
  the clients below the top level first (the lowest first); the deliveries left over go to the top-level
  clients, bonus requests first. Under Scrips and Gil, bonus requests still come first.

## 0.21.0

- **Custom Deliveries, step 2: the delivery run** (crafted and gathered requests; fish come later).
  - Start plans the week's deliveries, makes what isn't in your bags yet (the components bought from the
    vendor next to the client, crafted at the tier the goal wants, or gathered as collectables), then
    takes one tour through the clients and hands everything in. A rank-up changes a client's requests,
    so the run plans again afterwards while deliveries are left (up to three rounds).
  - Goal: Rank up (the clients below the top level first, the lowest first, the lowest tier), Scrips or
    Gil (the best tier your gear reliably reaches). Picked for you until you choose: Rank up while a
    client is below the top level, then Scrips. Bonus requests always come first.
  - Options: prefer crafting and gathering; deliver anyway while ranking up (past the scrip cap); pause
    for rank-up cutscenes (otherwise the run carries on after them); food and medicine for a higher tier.
    Each client has "Include in the run" when opened; left-out clients say so.
  - This week's plan shows on the page and on the Plan page (with no order): what goes to whom, made by
    which class, at which collectability, and who gets nothing this time and why.
  - Pause, Resume and Stop in the action bar and the compact strip; the Tripwire, /prov stop and the bug
    report cover the run, and YesAlready is asked to stand aside while handing in.
  - The Firmament: Provenance now travels there through Foundation's aetheryte.
  - Locked clients no longer show a level and deliveries.

## 0.20.0

- New: **Custom Deliveries** (Expeditions), the first step: where you stand, no deliveries made yet.
  - The week: deliveries left of the 12, when they reset, and this week's bonus requests.
  - Every client: their level (1 to 5) with progress, deliveries made this week, and what's in the way:
    locked (with the quest that unlocks them), a story quest first, a class level too low, or done for the
    week.
  - Open a client for this week's three requests (crafted, gathered, fish or spearfishing), their
    collectability tiers and what they pay, and for what's ahead: deliveries to the next level, the items
    for reaching it, story quests still to do and their rewards, and the two achievement series.
  - At the top level the requests change weekly; they're worked out from the week's data the way the game
    does it. Opening a client's delivery window in the game checks them: the client then shows "Matches
    the game", or "Differs from the game" (please send a bug report then).
  - The game sends the delivery data once its client list (Timers, Custom Deliveries) is opened or a
    client talked to; the page has a button that opens the list.
  - The bug report has a Custom deliveries section.

## 0.19.12

- The debug log now follows every trip, as [travel] lines: where a trip goes and from where, each
  teleport (aetheryte, zone, cost) and aethernet hop, each walk or flight leg, mounting up, arriving,
  getting stuck and each step to get unstuck, the Cosmic planet trips (Bestways Burrow, Cruisingway) and
  the trip back after an order step by step, and when Provenance expects a move of its own (what the
  Tripwire goes by). A teleport the game won't do yet is noted once, not on every retry. So when the
  Tripwire or a trip goes wrong, the bug report shows what happened just before.

## 0.19.11

- New (Security): *Tripwire*. While a run or the Cosmic loop works, any of these stops everything at once,
  even a craft under way, and the chat says what set it off (the debug log notes it too, with the player's
  name and world only base64-encoded as a "ref", so it doesn't read at a glance but decodes for debugging). Your
  own teleports, Provenance's own trips and your party never count.
  - *The character is moved* (on by default): another zone, or a jump far across the zone in an instant,
    with no teleport, aethernet, door, ferry, knock-out, duty or cutscene just before it (a game master
    can summon a character, for example).
  - *A game master is around* (on by default): anyone the game shows as a game master.
  - *A player appears close by* (off): someone who didn't walk there; arrivals at an aetheryte don't count.
  - *A hidden player is close by* (off): someone the game knows is there but doesn't draw, for 3 seconds.
  - "Close by" is a distance you set (15 yalms to start). The last two are off to start because busy
    places set them off more often (players logging in or coming back from a duty next to you, a low
    character display limit).

## 0.19.10

- Expeditions: placeholder pages for Tribes, Custom Deliveries, The Diadem and Ocean Fishing. They only say
  what they're planned for; nothing on them works yet. Their sidebar rows sit a step quieter and say
  "Not built yet" on hover.

## 0.19.9

- Fixed (Cosmic Fortunes): the game could crash at the fortune wheels. Picking the second wheel sent the
  game a click it wasn't made for. The wheel is now picked the way the game itself marks it, with no
  click; the prizes are read only from what the window really holds (a draw can come with one wheel);
  and Spin is pressed only once it's there and enabled. When the game offers another draw on the spot,
  it says yes while there's enough to pay with, and no otherwise.
- Cosmic Exploration: no more long wait before reporting a mission. After a mission's last craft the
  game doesn't open its crafting log again, and the crafter waited eight seconds for it each time; now a
  moment.
- The debug log goes per run: every order run and every Cosmic loop writes a file of its own (the plugin's
  logs folder, the last 40 runs), and the bug report carries the whole run going and the one before it
  (up to 5,000 lines each), so an early problem in a long run, or a run that ended in a crash, comes
  along. The order run's log goes in too, and Cosmic Fortunes notes every step (menu, wheels and prizes,
  clicks, draws).

## 0.19.8

- Fixed (Cosmic Exploration): the second craft of a mission with Stellar Steady Hand started without a
  rotation and was finished with Basic Synthesis alone, so it broke. Its rotation was dropped to be worked
  out again for the uses left, but the craft didn't wait for the new one; now it does.
- Fixed (Cosmic Exploration): crafting another item for gold didn't see the Cosmic Containers left when
  they sat in the bags rather than the Cosmopouch, so a mission was reported after one craft. Supplies
  and gathered materials now count wherever they are.
- A detailed debug log: every step of the Cosmic loop and the crafter, what the board offered and how it
  was judged, each rotation and action, and each decision with its numbers, kept in memory and in a file
  per day in the plugin's logs folder (a week's worth). The bug report carries its last 150 lines.

## 0.19.7

- New option (After the order): *Also after Cosmic Exploration*. With it on, the Cosmic Exploration loop
  goes to the place picked there (where it started, an inn room, home, the crafting spot) when it
  finishes on its own: its goal, its time limit, or the shopping list bought, after any fortunes it still
  draws. Stopping it yourself or a problem leaves you where you are; Pause and Stop work on the way.
- Cosmic Exploration: *Pause* and *Resume* next to *Stop* (on its page, on the Plan page and in the
  compact strip). A pause waits for the item being crafted; anything else (the trip, buying, drawing
  fortunes, gathering) stops where it is, fishing reels in first, and Resume carries on from there. A
  mission's own time limit keeps running meanwhile.
- Pausing an order run on its way back after the order (home, inn room, crafting spot) now stops the
  trip; Resume sets off again. Before, the trip went on regardless.

## 0.19.6

- Character page: in the food and medicine lists, the three that add the most at your stats wear a pill
  on the right, *Best* in gold, *2nd best* in silver and *3rd best* in bronze, instead of a few words at
  the start of the line where they got lost.

## 0.19.5

- Cosmic Exploration, from the first runs in game:
  - Fixed: a mission lends Stellar Steady Hand for all its crafts together, but every craft's rotation
    counted on the full uses. The second craft then had none left, its Rapid Synthesis steps failed and
    the synthesis broke. The uses left now carry from craft to craft, and each rotation is worked out
    with them; the plan judges a mission of several crafts without them for the last.
  - Fixed: the loop reported after the crafts the objective names, though the score adds up per item:
    one Botanic Garden Sheet was bronze with supplies for another left. While short of gold, with
    supplies left and the score still rising, it now crafts another (a few at most) before reporting.
    What earlier runs learned is cleared once, as it came from stopping too early.
  - Fixed: Cosmic Fortunes didn't answer "Pay 1,000 … credits for a cosmic fortune?" (it's a menu with
    Yes and No), so it waited, then gave up before picking a wheel.
  - The compact strip shows the Cosmic loop (mission, Cosmocredits against the goal) with Start and
    Stop, instead of the empty order.
- Character page: the food and medicine pickers' tooltips name the three that add the most at your
  stats (the strongest crafter's or gatherer's gearset, HQ where they come HQ), with what each adds; the
  list marks them too. Ranked by what they add, CP (or GP) counting double.

## 0.19.4

- Fixed: with the Cosmic Exploration plan on the Plan page (and no order), the action bar still belonged
  to the empty order: "The order is empty" and a Start that couldn't be pressed. It now shows the Cosmic
  plan's pace, starts the Cosmic loop, and has *Clear* to untick the crafters and go back to the order
  (the goal, extras and shopping list stay); *Stop* while the loop runs.

## 0.19.3

- Cosmic Exploration: new option *Leave out EX and EX+ missions* (under the crafters): the loop and the
  plan take nothing above class A, even when EX or EX+ missions would reliably reach gold. The plan lists
  them as left out.

## 0.19.2

- Crafting rotations are kept between sessions (next to the settings): once worked out, a recipe at the
  same stats, level and food is there at once next time, so the Cosmic plan and order estimates come
  up much faster after the first time. A new raphael-cli starts them afresh.
- Up to three rotations are worked out at a time (was two).
- The Cosmic plan says when it was worked out, and *Work it out again* shows the loading screen for a
  moment, so the click is seen even when every rotation is already known (it then comes to the same).
  A rotation going past the most quality an item has reads "reaches full quality".
- The Cosmic plan works out a mission's steps in between (pulp before the paper) for progress only:
  the judgement only goes by the last craft's quality, and the craft itself still aims every step at full
  quality.

## 0.19.1

- Cosmic Exploration: the plan (and the loop, for the board's missions) gives the rotations up to a minute
  to be worked out before taking the best found, instead of 30 seconds.

## 0.19.0

- Fixed: the first action of a craft could be sent while the character was still sitting down to craft,
  so the game refused it (seen with Quick Innovation), and the crafter then finished the item with Basic
  Synthesis alone, burning the durability with CP left and quality low. The crafter now waits out the
  game's animation lock before every action. Should the game still refuse one, the crafter skips it and
  goes on with the rotation (Basic Synthesis only finishes what progress is left); only an action that
  saves or restores durability still means Basic Synthesis. A refused specialist action (Heart and Soul,
  Quick Innovation) leaves them out of the rotations for the rest of the session, and the log says the
  game's reason, for bug reports.
- Cosmic Exploration:
  - **Two-class missions** (Sinus Ardorum): a miner, botanist or fisher gathers the material at the
    mission's map marker (the fisher with the mission's bait, at the hole's recorded stands) and the
    crafter it pairs with makes the item, round after round until gold, keeping time to report. Tick
    both classes and turn on *Two-class missions* under Extras. Miner, Botanist and Fisher can be ticked
    for that now; their own missions come later.
  - **Cosmic Fortunes** (extra): draws with the planet's credits, 1,000 a spin, when they near the 10,000
    cap and before the loop ends; Big Bang tickets are drawn too. It picks the wheel with the better
    prizes (unlockables, then rarer items).
  - **Drone Modules** can go on the shopping list: bought from Kaede on Oizys or Auxesia with that
    planet's dronebits, and bought when dronebits near their 5,000 cap.
  - The page shows Cosmocredits, the planet's credits and dronebits against their caps; the loop's log
    says when one nears its cap and what would spend it.
  - The Plan page shows a loading screen while Provenance works out the missions, and takes the
    best found within 30 seconds; the plan then stays as it is until the planet, crafters, gear or food
    change (or *Work it out again*), instead of switching around while late rotations come in. The loop
    gives the board's missions the same 30 seconds.

## 0.18.0

- **Cosmic Exploration** (new sidebar section *Expeditions*): a loop that does stellar missions on the
  planets with your crafters. Pick the planet, tick the crafters, and choose a goal: a number of
  Cosmocredits, a shopping list from the Cosmocredit trader, or until you stop it, with an optional time
  limit. The loop goes to the planet (from anywhere through Bestways Burrow, between planets with
  Cruisingway), takes the best-paying mission each crafter reliably golds with its gearset, crafts it with
  a Raphael rotation (using the mission's Stellar Steady Hand), reports it and goes on. When no mission
  reaches gold for a crafter it takes silver ones and says so.
- "Reliably" means the rotation reaches it without lucky procs. Until a mission has been done, gold is
  judged from the quality the rotation reaches; after that, from what runs of it actually scored, and the
  pace and credits per mission go by what runs of it paid and took.
- The Plan page shows the Cosmic Exploration plan: the mission each crafter takes, Cosmocredits an hour,
  how long the goal takes, and why the other missions aren't taken. When the crafting food and medicine
  from Settings, Crafting would let a crafter reliably gold better missions, a card says how many it
  takes and how much sooner the goal is reached; with them in use, it drops back to the lower missions
  when they run out.
- Extras the loop may take on, each explained in its tooltip: chained missions, weather and time missions
  (only while they're on the board), Master missions on Auxesia, and buying the top crafter and gatherer
  materia when Cosmocredits reach the cap (down to 5,000). Gathering and fishing missions, critical
  missions and red alerts, two-class missions, Cosmic Fortunes and mech ops come in later versions; the
  page says so where they'd be.
- The bug report has a Cosmic Exploration section.

## 0.17.1

- Things to get yourself now say where they really come from, and whether it's the game or Provenance
  that can't get them:
  - sold for another currency, with the price and who sells it ("Sold for 3 Bicolor Gemstones by the
    gemstone trader in Old Sharlayan, and Provenance doesn't spend Bicolor Gemstones"), for Grand
    Company seals, brought back by retainers on ventures, or sold by other players on the market board;
  - only in the Diadem, Cosmic Exploration or Ocean Fishing: "which Provenance doesn't support yet";
  - over the vendor price cap: where to change it (Settings, General).
  Before, many of them only said "No gathering, fishing, vendor or monster source".

## 0.17.0

- Colours (Settings, Interface): pick the accent, the background, the cards and the text. Each opens a
  colour wheel with a field for the hex code (#86D0C2, or the short #8DC) and a few swatches to pick at
  once; the window changes while you pick, Escape puts the colour back. Fields, buttons, lines and the
  muted text follow as shades of what you pick. When the text gets hard to read on the cards or the
  background, or the accent hard to see, the card says so with the contrast. *Reset to defaults* brings
  back the first colours.

## 0.16.2

- Bait sold only for scrips is bought at a scrip exchange before fishing, like other scrip items: with
  the scrips you have, or earned first with collectables. Before, the run only bought bait for gil and
  fished with Versatile Lure instead, on which every fish in the hole bites. Red Maggots for Purple
  Palate, for example, cost 5 Orange Gatherers' Scrips each.
- Running out of such bait during a run no longer means Versatile Lure: the run goes back to the
  exchange and buys what the catches still need (with the spare), earning the scrips first with
  collectables when short, then goes on fishing.
- Bait per catch is learned: every session with a fish's own bait counts the bait used up and the
  fish landed, and the next plan buys by that. Some holes take far more than the data's guess, because
  other fish with the same tug and bite time get hooked in its place (Purple Palate, for one).
- Fish caught for aetherial reduction bring their bait onto the plan, like fish on the order. Before,
  their bait didn't show at all, so nothing said it was missing.
- New setting (Fishing): *Fish for aetherial reduction*. Off, the run only reduces gathered
  collectables and waits for their nodes, crafting meanwhile; an item that only comes from fish is
  then one to get yourself.

## 0.16.1

- Fixed: when a timed node's time ran out before the order had enough, the run kept flying round its
  spawn spots until it came back (up to a whole Eorzean day), while other things on the order could
  have been gathered meanwhile. The run now leaves a timed node as soon as its time is over, on the way
  there or between its spots, and gathers what's up instead (or waits for the next window when nothing
  is). The run log says when it moves on.

## 0.16.0

Filters in the Browse search, and a reset for the Interface page.

- The Browse search takes filters as well as words, such as
  `job:fsh or job:fisher aetherial.reduction level:50-70`: `job:`, `level:` (also `level:mine`), `ilvl:`,
  `stars:`, `cat:` (the item's category), `in:` (world, diadem, cosmic, ocean) and `is:` (recipe,
  gather, fish, timed, reduction, expert, hq, book, unlearned, specialist, ready). A space means and,
  `or` goes before and, a comma means one of, `-` leaves out, and brackets group. Job names work in
  English and in your game's language. The chips and the level range still apply on top.
- Anything the search doesn't understand is left out, not fatal: an amber line under the search says
  what, with the likely meaning to click ("Did you mean job:fisher?").
- The *?* next to the search shows what it understands, with examples to click, and links to the full
  guide on GitHub (docs/search.md).
- *Reset filters* next to the number of items clears the search, the chips and the level range at once.
  The search is now kept when you close the window, like the chips.
- Hovering an item's name in Browse shows its category and item level.
- A star on every Browse row saves that item as a favourite order of its own, with the amount and
  HQ choice set on the row. The star shows amber while it's a favourite; clicking it again removes it.
- Settings, Interface: *Reset to defaults* puts the interface scale, text size, tooltip size and the
  window's size back to how they started. It shows while any of them is changed. Reduce motion stays.

## 0.15.3

- "Open on GitHub" next to "Copy bug report" (Settings, General): copies the report and opens a new
  bug report on GitHub in your browser, with the plugin and version filled in. Paste the report into
  its "Provenance bug report" box. Bugs and suggestions can be filed there from now on.

## 0.15.2

- Fixed: "The aethernet didn't open" when a trip started at an aethernet shard (anywhere in Ul'dah -
  Steps of Thal, Limsa's Upper Decks, Old Gridania, and at any shard nearer than the city's
  aetheryte). Shards weren't recognised as something to talk to, only the big aetherytes were. The
  run also walks right up to a shard now.
- Scrip exchanges are picked by the trip: the one in the area or city you're in first, then the one
  the teleport costs the least to from where you stand. Before, it was always the same one (Ul'dah,
  for most things), whatever it cost. The collectable appraiser is picked the same way, so turning
  in and buying happen in one city. In Radz-at-Han, for one, the run now stays in Radz-at-Han.
- At a city's aetheryte the run picks "Aethernet" by the game's own text for it, in every client
  language, and no longer risks "Residential District Aethernet".
- An aethernet window that doesn't list the stop (or lists it as not attuned) is closed and the run
  says so, instead of waiting in it.
- When the aethernet still doesn't open, the run log says what happened at the crystal: none found,
  how far away it was, or which menu came up.

## 0.15.1

- Fixed: HQ items came out HQ only sometimes. A hard recipe like Caramel Popcorn reached about two
  thirds of its quality (22% HQ) because everything went in NQ. Now:
  - The crafted materials that go into an HQ item are made HQ too (a quality rotation instead of the
    fastest one), all the way down. The plan marks them "HQ", and only the HQ ones you own count for
    them; NQ ones in your bags would pull the quality down.
  - An HQ craft puts the HQ ingredients in first, swapping out NQ ones the game filled in.
  - Raphael is told which ingredients go in HQ. They start the craft with quality, so the rotation
    reaches 100% HQ where it couldn't before, and is often shorter.
  - When even the best rotation can't reach full quality, the run log says how far it gets and
    what would help (HQ ingredients, food and medicine, better gear).
- The bug report shows which plan lines are made HQ and the last rotation: stats, HQ ingredients,
  steps and the quality it reaches.

## 0.15.0

An Interface page, and a text size of its own.

- Settings has a new Interface page, after General, for how the window looks: Interface scale, Text
  size, Tooltip size and Reduce motion. They used to sit in General's Window card.
- Interface scale and Text size are separate settings now, each 75% to 150%. Interface scale sizes
  the spacing, buttons, icons and the window itself, on top of Dalamud's own scale. Text size sizes
  all the text in the window: item names, page names in the sidebar, headings, buttons, chips and
  the drop-down lists. If you'd picked an interface size before, the text starts at that size.
- Both change at once. Until the sharp fonts for a new text size are built, the text in use is
  stretched to it ("sharpening the text…" next to Size), so it never stays at the old size.
- Tooltips keep their own size (Small to Largest), whatever the other two are.
- The bug report gives the interface scale and the text size.

## 0.14.1

- Fixed: the text didn't change with the interface size (nor with the tooltip size). Fonts made after
  the plugin loaded waited for a rebuild of the font atlas that nothing asked for, so the new size
  never came. The atlas is now asked to build them, and asked again if they're still missing a few
  seconds later; anything that goes wrong is written to /xllog.
- The bug report says which interface size is in use and how the fonts are doing.

## 0.14.0

Crafting somewhere safe, and an interface size.

- Interface size (Settings, General, Window): 75%, 90%, 100%, 110%, 125% or 150%. Text, spacing,
  icons and the window grow or shrink together, on top of Dalamud's own scale; the text is built at
  the new size, so it stays sharp. The old size stays on screen until the new fonts are ready.

- Fixed: crafting while waiting for a timed node could start on the mount, in the air (after
  travelling ahead to the node), and the run stopped with "The synthesis didn't start". The crafter
  now gets off the mount first, landing when flying (and flying down to the ground when a landing
  doesn't take).
- Crafting while timed nodes are closed no longer happens out in the field, where monsters attack:
  - with a crafting spot saved and 10 minutes or more until the window: at the crafting spot,
    leaving in time to be back when the node opens;
  - otherwise where the run is, when that's safe (a city, a housing district, an inn room, a house,
    the crafting spot, or next to an aetheryte);
  - otherwise by the aetheryte of the next node's zone nearest to where it spawns, with 4 minutes
    or more to go;
  - with less time than that it waits, on the mount, and says so.
  The run doesn't fly out to the node first when it's going to craft somewhere else meanwhile.
- The crafting after gathering does the same without a crafting spot: to the nearest aetheryte of
  the zone first, unless the run is somewhere safe already.

## 0.13.0

Favourite orders, a bug report, and nodes next to each other.

- Fixed: with two nodes of what the order needs side by side, the run gathered one and then stood
  waiting ("trying the node again soon"). The node just gathered stays targetable for a moment while
  it despawns; the run tried to open it again, failed, and gave up on the whole node group, the node
  next to it included. Now the node just gathered is left alone, a node of the group already in view
  is gone to straight away, marking a node done no longer marks its neighbour, and a node that won't
  open only sets that node aside while another of its group is in view. Choosing the next node also
  prefers one in view over a trip to another spawn spot.
- Bug report (Settings, General, or /prov bugreport): copies what Provenance knows right now to the
  clipboard: settings, the order and its plan, what the run, the gatherer and the fisher are doing,
  the run log, the gathering nodes within 120 yalms with what they hold, and the zone and position.
  No character name, world or retainer names.

- Browse has a "Favourites" chip after the content chips. With it on, the saved orders show instead
  of the items, each with a cover of its first items' icons, its name, what's on it and when it was
  saved; hovering lists every item.
- "Save current order" keeps the order as it is now and puts the cursor in the new favourite's name.
  Names rename in place (click and type), like the order's name on the Plan page.
- Load makes a favourite the order (asking once before it replaces a different one); Add puts its
  items on the order as it is. Overwrite takes the current order over a favourite, Delete removes it
  (both ask once).
- Copy puts the favourite on the clipboard as Teamcraft text, one "10x Item" per line: paste it into
  Teamcraft, or back into Provenance with Import list.
- The search finds favourites by name or by the items on them.

## 0.12.0

Buying materials with scrips.

- Materials only sold at a scrip exchange (white, purple or orange scrips, such as Flint Corn for
  15 Orange Crafters' Scrips) are no longer "Get these yourself": the plan lists them under "To
  buy with scrips", with the price, the exchange, and whether your scrips pay for them now.
- The run buys them at the exchange before gathering, as many at a time as the exchange hands over.
  Short of scrips, it earns them first with collectables (the setting is now "Earn scrips when
  short"), together with any books the order needs: one budget for both, cheapest per item first,
  and past the 4,000 cap it buys what it can, earns more and buys again.
- Bait sold only for scrips is bought the same way.
- Anything a run can gather, fish, buy for gil or reduce still comes from there first; the scrip
  exchange is the last resort before "Get these yourself".

## 0.11.1

Ephemeral nodes, and aetherial reduction you can follow.

- Fixed: ephemeral nodes never counted as up, so a run waited for them forever without saying when
  they open. Every ephemeral node points at an empty placeholder row of the game's timed-node table,
  which was read as "never up" instead of using the node's own hours. This hit most aethersands
  (Levin Quartz, Calamus Root, Goldbranch, Electrocoal, Fire Moraine and the rest come from ephemeral
  nodes) and anything else ordered from an ephemeral node; 90 nodes in all.
- The Run page lists, under each item from aetherial reduction, every collectable it comes from: the
  job, the zone, and what's going on with it now ("node up now", "node opens in 12 min (04:00–08:00
  ET)", "bites now", or why the run can't get it), plus how many wait in the bags to be reduced. Almost
  every aethersand comes from ephemeral or unspoiled nodes, so a run often waits for one to open; now
  it says which and when.
- The run log says where each reduction item comes from when gathering starts.
- The aetherial reduction windows close when the reduction is done (the result, the automatic run and
  the item list); the run waits for that before calling the order done.
- No trip to the crafting spot when the order has nothing to craft (an order of aethersand only).
- Crafting spots out in a housing district (in a ward, not inside a house) are saved with the ward
  and reached through the teleport to your house or apartment there; before, the run couldn't get
  back to them ("No unlocked aetheryte leads there"). A spot is only saved where a run can get back
  from anywhere, not just from where you stand.
- A run no longer stands still when collectables are waiting to be reduced while the character is on
  a mount (after travelling ahead to a node, or when the run starts mounted): it gets off (landing
  first when flying) and reduces them.

## 0.11.0

Aetherial reduction from fish.

- Items that come from reducing fish collectables are now fetched by a run, rod fishing and
  spearfishing alike (Dawnborne, Seaborne and Everdeep Aethersand, the fish behind Levinchrome
  Aethersand, and the rest). The fisher turns Collector's Glove on for those fish only, keeps them
  as collectables, and reduces them between catches; every other fish still comes in as a normal item
  with the glove off. Items with both gathered and fished collectables are worked from whichever is up.
- Browse shows these with the teal "aetherial reduction" tag under FSH; amber is left for
  collectables from content a run can't go to.
- The run's scheduling goes by the collectables an item is reduced from, gathered or fished: it waits
  for their windows, travels ahead and crafts in the meantime, and reduces what's in the bags before
  going on.

## 0.10.0

A sidebar instead of tabs.

- The pages are listed down the left side of the window, in groups: Browse and Plan on top, then
  Run (Status), Character (Tools) and the settings. The selection slides to the page you pick and
  stretches on the way; the page comes in with a short fade, rising from below or settling from
  above depending on where it sits in the list.
- Settings are split into pages: General (items you already have, vendors, books and scrips, the
  summoning bell, the plugins a run needs), Crafting, Gathering, Fishing, Monster drops, After the
  order, and Security.
- While a run is going, a dot on Run shows it from any page: pulsing while it works, amber while
  it pauses or stops. The plan's count of things to sort out first sits on Plan.
- Each page keeps its own scroll position.
- "Reduce motion" (General, Window) turns the sliding off; fades stay, shorter. It also stops the
  drop-down lists and the import window from sliding in.
- Crafting spot (Settings, Crafting): stand where the run should craft and press "Save where I'm
  standing". Before it crafts, the run goes there: into your house (teleport, walk to the door, enter),
  your apartment (the building's entrance, "Go to your apartment"), an inn room (the innkeeper), or
  anywhere a teleport and a walk reach, then walks to the exact spot. Crafting while waiting for timed
  nodes stays by the nodes. When it can't get there, it says why and crafts where it is. "After the
  order" can go back there too. Private chambers and other people's houses can't be saved.
- Crafting spot, "Go there now": makes the trip right away, outside a run, to see it work. The house
  you stand in is now recognised by the game's own house ids, which fixes free company houses being
  turned down as "not in your teleport list".
- Aetherial reduction from timed nodes: Levinchrome Aethersand and the like come from collectables
  that only grow on ephemeral nodes (Levin Quartz, Calamus Root). The run treated them as always up and
  stood still without saying why; now it waits for their hours like any timed node, says when the next
  one opens, travels ahead and crafts in the meantime.
- The Teamcraft import no longer turns the whole screen hazy: only Provenance's window darkens behind it.
- "Tooltip size" (General, Window) picks how big the text in tooltips is: Small, Normal, Large,
  Larger or Largest. Their lines get wider with the text. Next to it, "Hover for a sample" shows one.
- The Character page puts the crafter cards two to a row when the window is too narrow for four.
- The window starts a little larger (1100 by 720) and can't go narrower than 960.

## 0.9.0

Books on the order, and items that only come from aetherial reduction.

- Character page: every master book and folklore tome row has a round add button, and each section
  has "Add all missing". They put the missing books on the order (joining whatever is already on it).
  Books a run can't get by itself are left out, and a note under the heading says which and why: not
  sold at an exchange, sold where you can't teleport yet, or sold for something a run can't earn.
- Books on the order are read, not made: the run buys each at a scrip exchange, earning the scrips
  with collectables when you're short, and reads it. One copy each, and books you've already learned
  are skipped.
- Scrips stop at 4,000, so a big batch of books is earned and bought in turns: the run buys every book
  the scrips at hand pay for (cheapest first), earns up to the cap with collectables, buys again, and
  so on until every book is in. Before, each book that the scrips could pay for on its own counted as
  bought, even when all of them together cost more.
- Aetherial reduction: items that only come from reducing collectables (the aethersands and others,
  from Teamcraft's reduction data) are now planned and fetched. The run gathers the miner's or
  botanist's collectables they come from (with the collectable rotation, for the best yield), reduces
  them between nodes, and keeps going until the amount is in. The extras are kept.
- Reduction only runs when it's safe: never while a collectable the order needs is in the bags, and,
  with "Reduce spare collectables" off, never while other reducible collectables are there (the
  game's reduction takes them all). Otherwise the run stops and says what's in the way.
- Items only reduced from fish collectables, or from collectables of the Diadem, are listed under
  "Get these yourself" with the reason; a run doesn't fish collectables for reduction yet.
- Browse lists the items that come from reduction under the job that gathers their collectables,
  tagged "aetherial reduction"; the tag is amber when a run can't do it.
- The Import tab is gone: "Import list" on the Browse tab (next to the search) opens the Teamcraft
  import in a smaller window over the page, with the same field and options. Ctrl+Enter imports,
  Escape closes, Cancel stops a download that's under way, and after an import it shows what came
  in, with "Open plan". `/prov import` opens it too.
- Plan page: a "To reduce" section with the collectables each item comes from. The character check
  blocks reduction until its quest ("No Longer a Collectable") is done and warns when the
  collectables are above your gatherer's level.

## 0.8.0

Fishing and spearfishing without AutoHook.

- This is also the first release with 0.7.0's changes, which didn't go out on their own: Provenance
  gathers by itself (GatherBuddy Reborn is no longer needed), with collectables, cordials for GP,
  materia extraction and aetherial reduction between nodes, and content filters in Browse. The full
  list is under 0.7.0 in the changelog.
- Orders with fish run now. Provenance fishes by itself, rod fishing and spearfishing; AutoHook and
  GatherBuddy Reborn aren't needed. The catching is ported from AutoHook, getting to the water from
  GatherBuddy Reborn.
- Getting there: the run picks the fishing hole by the fish's time and weather window, your Fisher
  level and the zones you can teleport to, changes into your Fisher gearset, travels to a recorded
  place to stand, lands, faces the water and checks that a cast works (stepping forward a little
  when it doesn't). Places to stand that work are remembered on this PC (never uploaded).
- Catching: only the fish the order needs are hooked, with the right hookset; everything else is let
  go. Mooch chains and the fish for Fisher's Intuition are caught along the way, timed so Intuition
  is up when the window opens. Patience, Chum, Surface Slap, Identical Cast and the lures are used
  when the catch calls for them, with cordials for GP. Fish come in as normal items: the Collect
  toggle stays off.
- When the fish turn wary, the run moves to another place to stand at least 10 yalms away; when they
  sense something amiss, it tries another spot.
- Bait: the plan lists the bait the fish need, and the run buys it from a gil vendor before fishing,
  and again if it runs out. Bait only sold for scrips or crafted has to be in your bags, unless
  "Versatile Lure when the bait can't be bought" is on (the default): those fish are then caught
  with Versatile Lure, bought in Limsa Lominsa Lower Decks.
- Spearfishing: the run goes from node to node at the spot (never straight back to the last two)
  and gigs only the wanted fish. It leaves a node when none of the wanted fish can show up there any
  more (their window has closed).
- Gathering and fishing share the run: a fish whose window is open comes first, then nodes, then fish
  that always bite, and a switch waits for the node or catch under way. While only closed windows are
  left, the run crafts in the meantime, as it does for timed nodes, and is back at the water in time
  ("Be at the fishing hole" in Settings, 3 minutes before by default, plus the time to catch the fish
  for Fisher's Intuition).
- Pause finishes the catch under way and reels in; Stop reels in. The rod is put away before a
  teleport, before crafting and when the run ends.
- Fish caught on the side are kept while fishing and thrown away once gathering is done ("Throw away
  fish caught on the side" in Settings, on by default): main bags only, never anything the order
  uses, never what you had before. Release is never used. "Also from timed nodes" is now "Also from
  timed nodes and rare fish": extra fish that only bite at some hours or in some weather follow it too.
- Run page: a Fishing card shows the fish and its fishing hole, catches and casts (nodes when
  spearfishing), when it bites, Fisher's Intuition, and the bait with how much is left. Fish in the
  list say when they bite ("fish, bites in 12 min"), progress says "caught" for fish, and the
  headline names the fish the run is waiting for.
- Plan page: the bait the fish need is listed with what to buy, fish rows say when they bite and with
  which bait, and the check of what your character can do covers fishing (Fisher gearset, a fishing
  hole you can use, the actions a fish needs), with a heads-up for big fish, long or weather-bound
  windows and Fisher's Intuition.
- Settings: a new Fishing section for buying bait and how much spare, the Versatile Lure stand-in,
  fishing buffs, cordials, how early to be at the fishing hole, and throwing away fish caught on the
  side.
- Time left counts the waits for fish windows, and how fast you fish is learned from your own runs.
- A run with fish only starts when every fish can be caught, and otherwise says which one and why:
  Fisher level, a fishing hole you can't reach, a missing action such as Mooch or Snagging, no
  Fisher gearset, or a fish (or the fish it needs for Fisher's Intuition) that doesn't bite in the
  next 7 days of the weather forecast. Within those 7 days the run waits for the window. Fish that only live in a housing district need a house or apartment there in your
  teleport list (yours, your free company's or a shared one); Provenance doesn't travel between
  wards. Ocean Fishing and the Diadem stay "get it yourself".
- Earning scrips no longer waits forever when a collectable's materials include fish.

## 0.7.0

Gathering without GatherBuddy Reborn.

- Provenance gathers by itself now; GatherBuddy Reborn is no longer needed. It picks the next node
  (timed nodes while up, then the current zone, then the cheapest teleport), changes into the
  gatherer's best gearset, uses Prospect/Triangulate and Stealth, travels and flies to the node's
  known spawn spots, lands and walks the last yalms (nodes set in cliffs open from their foot),
  opens the node and works it with a rotation solver ported from GatherBuddy
  Reborn (King's Yield, Bountiful, Gift of the Land, Tidings, Solid Reason, Wise to the World,
  Twelve's Bounty, The Giving Land; best yield on timed nodes, best yield per GP on regular ones)
  or the collectable rotation (Scour, Brazen, Meticulous, Scrutiny), always to the end of the node.
- Settings: "Throw away extra gathered items" has a new option under it, "Also from timed nodes"
  (on by default). Switch it off to keep the extras that unspoiled, legendary and ephemeral nodes
  bring in.
- Collectables: items nodes hand out as collectables (the Rarefied ones, aethersand sources such as
  Fire Moraine, custom delivery and quest items) are counted from the collectables in your bags,
  and aetherial reduction never touches anything the order names, even when the bags already hold
  it. Before a collectable on a regular node the run waits until there's
  GP for the full rotation (600), so collectability reaches the top reward; with "Drink cordials
  instead of waiting" (on by default) it drinks a Hi-Cordial, Cordial or Watered Cordial from your
  bags instead, the smallest that fills the gap. Timed nodes are never waited for.
- Estimates count collectables by node visits and include the wait for GP and the cordials drunk;
  the plan says how much of the gathering time is waiting. What a collectable visit gives, spends
  and takes is learned from your own runs.
- Between nodes: materia extraction from fully spiritbonded gear, and aetherial reduction of spare
  collectables when the bags run low (never while a reducible collectable the order needs is in the bags).
  Both in Settings.
- Node positions seen during runs are remembered on this PC (never uploaded).
- Fishing isn't in this testing build yet; orders with fish can't start until it arrives.
- Items that only come from content a run can't go to are no longer planned as gathering: the plan
  lists them under "Get these yourself" and names the content, for example "Only gathered in Cosmic
  Exploration" or "Only fished in Ocean Fishing", instead of the run stopping halfway. This covers
  the Diadem, Cosmic Exploration (its gathering, fishing and mission recipes), Ocean Fishing, and
  quest-only or removed content.
- Browse: a new row of content filters (Open world, The Diadem, Cosmic Exploration, Ocean Fishing).
  Toggle one or more to show only those; "All content" shows everything. Items a run can't get
  carry an amber tag naming where they come from.
- Browse no longer lists what can't be got any more: items only gathered or fished during quests
  or in removed content (the older versions of the Diadem), and quest-only recipes.
- Browse: when the jobs you picked have nothing (Ocean Fishing with only Miner and Botanist on, for
  example), it says which jobs do and offers "Show all jobs".
- Gathering finds more nodes: items the game links to single nodes (Mythrite Ore in Coerthas
  Western Highlands, for one) are now known.
- Groundwork for gathering and fishing without GatherBuddy Reborn and AutoHook: exact node
  positions, the fish database (bait, mooch chains, intuition, time and weather windows, hooks,
  bite times) and fishing spots with places to stand ship with the plugin (tools/GbrExport), plus
  Eorzea weather forecasting and fish uptime windows.

## 0.6.2

- Plan page: quieter remove actions. Each row in "Get these yourself" and "Your character can't do
  this yet" has a small round trash button, centred on the row, muted until hovered; hovering a row
  highlights it, and the tooltip names what gets removed. "Remove all" sits in the card's title line
  as a quiet red action, lined up with the trash column. "Check again" for the stats sits on the
  stats line.

## 0.6.1

- Specialist crafters: intermediates no longer fail with "Raphael found no rotation". raphael-cli
  crashes when offered Heart and Soul / Quick Innovation for a rotation that needs no quality, so
  those are only offered when quality is wanted.
- Raphael errors show the real reason instead of Rust's backtrace hint; an internal error is retried
  without the specialist actions, then without Manipulation, and only "no solution" keeps a run
  from starting. A craft that needs no quality and still can't be planned is finished with Basic
  Synthesis instead of stopping the run.
- Plan page: "Your character can't do this yet" and "Get these yourself" rows have a Remove button
  that takes the ordered items needing that material out of the order (the tooltip names them),
  plus "Remove all" for everything the character can't do.

## 0.6.0

Scrips, monster drops, travel and security.

- Timed nodes: while waiting for one, the run goes to where it spawns (teleport, then mount up and
  ride or fly there) and crafts or waits on the spot, so gathering starts as soon as it opens.
  "Go to the next timed node while waiting" in Settings turns this off. During a run, GatherBuddy
  Reborn's "teleport to next node" setting is on (your own value comes back afterwards), so it
  doesn't go home while waiting.
- Trips to vendors and nodes mount up for longer distances and fly where the zone allows it.
- Time left while waiting for a timed node includes the wait.
- A node is gathered to the end even after the order's amount is in (GatherBuddy Reborn's "abandon
  nodes" is off during a run). Afterwards the extras are thrown away, so 93 of 91 leaves 91;
  normal quality only, never what you had before. "Throw away extra gathered items" in Settings.
- Readiness check on the Plan page: job levels, the Craftsmanship/Control a recipe asks for,
  specialist-only recipes, whether Raphael finds a rotation that finishes each craft, and the
  Perception gathered items ask for, all against your best gearsets plus the picked food and
  medicine. Anything the character can't do keeps the run from starting.
- Run page counts gathered items ("6 of 10 gathered") instead of finished kinds.
- Master books and folklore tomes are bought at scrip and token exchanges when you have the
  currency: the run travels to a scrip exchange it can reach, picks the page and subpage, buys the
  book and reads it before anything else. The plan says what it costs and how much you have; a
  book you can't afford still has to be got first. Exchange NPC positions are now in vendors.json.
- Earning scrips ("Earn scrips for books" in Settings, on by default): when the books cost more
  scrips than you have, the run first makes or gathers the quickest collectables your jobs can
  handle (fewest items for the scrips missing, counted at the middle reward), crafts them for the
  top collectability, turns them in at a collectable appraiser (job tab, row, submit; stops at the
  scrip cap), buys the books and then runs the order. Short after a round: up to three rounds.
- Monster drops (M6): items only monsters drop are farmed after the vendors, before gathering, with
  a basic combo on the combat job picked in Settings (highest item level gearset): one monster at
  a time, never one someone else is fighting, attackers first, the job's heal or Rampart/Second
  Wind below a health threshold. Spawn areas come from Teamcraft's drop data (Resources/mobs.json,
  tools/MobTable); drops without a known spawn are "get it yourself".
- Chocobo companion: "Call the chocobo" (on by default) uses Gysahl Greens from the bags and sets
  the stance picked in Settings (attacker by default).
- Travel mounts up for longer trips in open zones (and flies where the zone allows it).
- Books: the exchange is picked by what you can pay now, then a scrip the run can earn, then the
  cheapest; a tome no longer lands on a token exchange you have no tokens for. Scrip names are
  written properly ("Purple Crafters' Scrips").
- Combat job picker is a dropdown with a search box; job names and role colours.
- Earning scrips weighs the materials: every candidate collectable is planned, those needing
  monster drops, books or items to get yourself are left out, and crafts, gathering and timed
  nodes count as effort; the least work wins. The card says how many materials are on timed nodes.
- Scrips in one round: collectables are counted at the appraiser's lowest reward, extra gathered
  materials are kept while earning scrips, and leftovers become more collectables before the
  turn-in. Collectables in the bags are found by their collectable flag (they don't count as normal
  items); ones below the appraiser's minimum are named with their collectability, and a turn-in
  that takes nothing stops the run with the reason instead of starting another round.
- Crafting: the rotation is planned only once the live stats have settled after a gearset change
  or food (a rotation planned on the previous job's numbers fell short). If one still falls short,
  the next craft gets a fresh rotation.
- Compact view: the progress text no longer runs into the bar.
- Aethernet inside cities: when an attuned shard is much closer to where the run is going than
  walking, it walks to the nearest crystal, takes the aethernet and walks the rest. Aetheryte and
  shard positions now come from the zone map's markers (the game data has no other position for
  them), which also picks the right aetheryte to teleport to in a zone with several.
- After the order (Settings): once an order is finished the run can stay, go back to where it was
  started (into the same inn if it started in an inn room), take a room at an inn you pick (the
  innkeepers of the eight cities with inn rooms), or teleport to a house or apartment from your
  teleport list. A stopped run stays where it is.
- Security tab: advanced unstuck for Provenance's own walking (path again, jump and back off,
  side-step, teleport, give up) with an adjustable stuck time; refuse trade requests (during runs or
  always); limits for a run: gil spent at vendors, run time, knock-outs to get back up from, free
  inventory slots to stop at.

## 0.5.0

Retainers and vendors.

- Retainers: Provenance remembers what each retainer holds whenever you open it at a summoning
  bell. With "Retainers" ticked, those items count as owned and a run takes them out first: it
  walks to a nearby bell (or teleports to the aetheryte set in Settings), opens each retainer that
  holds something the order needs, and moves the stacks into your bags.
- Vendors: materials sold for gil under your price cap are bought. The run picks a vendor in a
  zone you can teleport to (never a housing district), closest to an aetheryte, reuses a vendor
  already on the route, walks there, picks the shop from the menu and buys up to 99 at a time.
- Order of a run: retainers, books, vendors, gathering (crafting while timed nodes are closed),
  crafting.
- Getting stuck while walking: retried, then restarted from the zone's aetheryte, then reported.
- Plan shows where vendor items are sold; the action bar says what an order needs instead of
  "0 crafts".

## 0.4.0

The whole run.

- One run takes the order start to finish: books first, then gathering, and once only timed
  nodes are left and none is up, it crafts what already has its materials, handing back to
  gathering a set number of minutes before the next window (2 by default). Afterwards it crafts
  everything left.
- Materials used up by crafting in between still count as gathered, and GatherBuddy Reborn's
  targets are lowered to match, so nothing is gathered twice.
- Knock-outs: the run accepts a raise or returns to the home point and carries on (up to three
  times). Duties pause gathering or crafting until they end.
- Plan shows when each timed node is up or opens next; settings for crafting while waiting and
  the hand-back time.

## 0.3.0

Crafting.

- After gathering, the run crafts the whole order, intermediates first. For each recipe it
  switches to the job's best gearset, repairs below a set percentage (self-repair with Dark
  Matter), uses the food and medicine picked on the Character page, and asks Raphael for a
  rotation worked out for your live stats. Ordered items aim for high quality; intermediates get
  the fastest rotation.
- Ingredients are filled in NQ first, then HQ. The rotation is played action by action; if it
  ends early the item is finished with Basic Synthesis.
- Pause and Stop wait for the item being crafted, so no materials are lost ("Stop now" skips
  the wait). Recipes whose materials aren't in your bags are skipped and listed at the end.
- Run page shows the recipe, craft number, the current action of the rotation and the queue.
- Crafting settings: aim for high quality, specialist actions, repair threshold.
- HQ per item: a toggle in Browse and on the plan; only HQ items get a quality rotation.
- Compact strip (`/prov compact`): run state, progress and buttons in a small window.
- Time estimates: each ordered item shows when it's ready ("ready in about 12 min", counted in
  the order the run works), the plan shows the whole order split into gathering and crafting,
  and the Run page and compact strip show the time left. Crafting times come from Raphael's
  rotation length at your checked stats; every craft and gathering session adjusts the timings.
- Master books and folklore tomes: Browse names the book a recipe needs ("needs Master
  Carpenter VIII") and where it's sold. Ordering such a recipe, or a material only found on
  legendary nodes, adds a "Learn first" step to the plan: once the book is in your bags the run
  reads it before anything else; until then it's listed as something to get first.

## 0.2.0

Gathering runs.

- *Start* on the plan runs the gathering step: Provenance gives GatherBuddy Reborn a list named
  "Provenance" with exactly what the order still needs (your own lists are paused and restored
  afterwards), switches auto-gather on, and stops when everything is in your bags.
- Pause finishes the current node first; Resume carries on; Stop ends the run.
- Stops on its own when knocked out, at 2 free inventory slots, or when GatherBuddy Reborn or
  vnavmesh is unloaded. A duty pauses gathering until it ends. Each stop notifies you.
- Run page shows what the run is doing, per-item progress and a log of what happened.
- Provenance's own teleport (`/prov tp <aetheryte>`) and vnavmesh movement to the map flag
  (`/prov flag`).

## 0.1.0

First testing build: plan an order, but don't run it yet.

- Import Teamcraft lists from a list link, an import string, or *Copy as text*. Pasted
  materials are dropped automatically; Teamcraft progress is respected unless you turn it off.
- Recipe browser with name search, crafter filter and a crafting-level range.
- Plan page: every material once, totalled over the whole order and grouped by source (gather,
  fish, buy, monster drops, craft first, crystals), with how many are left and have/need.
  Anything the run can't get on its own is listed at the top and blocks the start.
- Owned items from inventory, crystals and saddlebag are used first; the armoury chest never is.
- Vendor price cap and a choice to buy vendor materials instead of gathering them.
- Character page with *Check character*: levels, the best gearset per crafter and gatherer with
  its stats, specialist and Manipulation, master books and folklore tomes. Recipes above your
  level or behind an unlearned master book, and legendary nodes behind an unread tome, show up
  in the plan as items to get yourself, with the reason.
- Food and medicine for crafting and for gathering, picked on the Character page (with HQ and
  how many you own). Each job's stats show what they add in brackets.
