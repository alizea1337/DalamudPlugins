# Questions

Common questions about Provenance, many of them "why does it do X and not Y". What each page does is in
the [README](../README.md). Something not answered here? Ask in
[Issues](https://github.com/alizea1337/DalamudPlugins/issues).

## General

### Can I see the first-time tour again?

Yes: *Take the tour again* under Settings › General. It shows your settings as they are and changes nothing
until you do.

### Where do I start after the tour?

For a daily hand-in, open **Expeditions → Grand Company**. For a weekly client title, open **Custom Deliveries**
and choose **Achievement**. To fill gaps in your Crafting Log, Gathering Log or Fish Guide, start on **Logbook**.
Ocean Fishing, the Diadem and Cosmic Exploration each have their own expedition page.

### Can my character go Away while an expedition is waiting?

The game counts only your own keys, clicks and buttons as activity. With *Stay active during runs* (Security page,
on by default), Provenance keeps the game's inactivity timers fresh while a run is working or its own movement is
moving your character, including during stationary crafting and timed waits, so you aren't marked Away or logged out
for inactivity. Pausing or stopping the run lets the game's own timers run as normal. A character who is already
Away, by the game or by your own `/afk`, keeps that status. Typing `/afk` during a run stops this, so the game's
inactivity log-out can then end the run.

### Why doesn't Provenance use the market board?

It's left out on purpose. Provenance turns a list into finished items from what the game hands out
itself: gathering, fishing, vendors, scrip exchanges, retainers, monster drops and crafting. Something only
other players sell is listed under "Get these yourself", with that as the reason.

### Why doesn't it use Artisan, GatherBuddy Reborn or AutoHook?

It gathers, fishes and crafts by itself, so one run plans all of it together. Early versions drove
GatherBuddy Reborn and AutoHook and had to take over their lists and settings during a run; since 0.7
(gathering) and 0.8 (fishing) neither is needed. The gathering rotations, the crafting (Vulcan, with the
Raphael solver) and much of the fishing are ported from those two, as [NOTICE.md](../NOTICE.md) lists;
Artisan isn't needed either.

### Do I need a navigation plugin?

No. Provenance moves your character with its own navigation: it walks, rides and flies, and takes lifts,
ferries, aethernet shards and cosmoliners on the way. Teleports are Provenance's own too, so no teleport or
navigation plugin is needed, and one you still have installed can go. If another plugin steers your character
during a trip, Provenance notices: the run pauses with that reason, or stops where it can't be paused. Stop the
other plugin's movement, then resume or start again.

### What are the maps, and why is my PC busy after entering a zone?

Provenance's navigation needs a map of each zone. It builds one in the background when you enter a zone it
hasn't mapped yet, and keeps it on your PC for next time. *Map building speed* on the Navigation page sets how
much of the PC that may take. A bar at the top of the screen shows what Provenance is loading or building.
It lets clicks through and can't be moved. It disappears as soon as you can walk and fly with the map. Click *Map: Ready* in the server info bar to open the
Navigation page. *Show the path and map* there draws the
trip's path and the mapped ground into the game world, for checking the map.

### Why does Provenance walk a different way after getting stuck?

When a step aside and a new route both fail at the same place, Provenance remembers the spot and the direction
it was walking. After three failures there within a week it looks for a way round. If the original route is the
only one it can find, it keeps it. Walking successfully through the spot in that direction reduces its count.
A stop where something pushed the character towards the edge of the path isn't counted.
The observations stay on your PC. The bug report includes the current zone's observations and map correction IDs.

### Why does my mount hover briefly in flight?

After jumping into the air, your mount flies along its route at once, while its body is still turning round.
When the next point is directly overhead, it climbs straight up first. Corners are flown at full speed too, and
so is a new route in another direction.

At a sharp corner with something solid close by on the outside, the mount stops for a moment to turn, in case it
swings wide there. It also stops where the way turns back within a few yalms, and to face a corner it was
carried past. You can steer manually to take over during the turn.

### Why did navigation stop at a ledge or gate?

Before crossing a ledge, a trip checks the take-off point and landing. If the character misses the jump, it
waits for their feet to reach the ground before looking for another route. It won't take that jump the same way
(mounted, on foot, with Jog or with Sprint) again on this trip. A jump the game refuses gets one more try.
The trip stops and says why after three misses, four take-offs that came to nothing, or a minute spent finding
new routes. A closed quest gate can block a route even when the destination is only a few steps away. In housing
wards, Provenance maps garden gates in finer detail. A furnishing in the opening, or one hanging too low
overhead, can still block the walk to the front door. Moving it updates the route. Use *Show the path and map* under **Settings → Navigation** to see it.

### Why did a trip stop because the way leads out of the zone?

A step into a zone line takes your character into the next zone, so a trip keeps its walks and flights out of
those it isn't meant to cross, and takes another of the ways it has found. When every way it finds leads through
such a line, it may teleport to an aetheryte and try once more from there, then stops with this reason.

### How do I run Grand Company Supply and Provisioning?

Open **Expeditions → Grand Company**. Choose **Supply missions** for your crafting classes or
**Provisioning missions** for Miner, Botanist and Fisher. You can select both. Start visits your
company's personnel officer to read the current requests. The expedition uses items already in your bags,
prepares what is missing and returns for the hand-ins. The page shows which requests carry a bonus.

Choose individual jobs, **Starred requests only** or **Only jobs that can earn EXP**. The preview uses
the last list verified at the officer for this character and company. After a reset, visit the officer again.
With the EXP filter on, a job that reaches maximum level during preparation is skipped. Its items stay
in your bags. You can keep HQ items when a normal stack will do. If only an HQ stack fits, it can still be used.

Equipment bought for a request can land in your Armoury Chest. Provenance moves that one piece to your bags once
the shop is closed. Anything that was in the chest before stays there, and so does a piece it can't be sure
it has just bought. If a request then can't be handed in, the page names the piece so you can move it yourself.
A piece that one of your gearsets holds without materia, dye or glamour is neither bought nor crafted: the game would
count the new one as part of the gearset, and it couldn't be handed in. A crafted piece that landed in the Armoury Chest
is named too and isn't crafted again. While the chest holds a copy that could be handed in, no other one is bought or
crafted: move that one to your bags to use it, or put it elsewhere.

The expedition pauses before a reward would put you over the seal cap. With **Hand in what fits**, it
first hands in other ready items whose rewards still fit. Spend some seals and press **Resume**.
Provenance checks the officer's list and your seal balance again. When the daily
allowance resets, start a new expedition to pick up the new requests.

### Can I travel to a missing vista?

Open **Logbook** and choose **Sightseeing**. Search for a number, name, expansion or area, or choose
**Ready now** to see which vistas are open. You can also travel to a vista that opens within the trip
time limit, up to ten minutes. If the window closes on the way, the trip continues to the spot.
With **Use the emote at the vista** on, Provenance steps or lands inside the spot, waits for the right
conditions and uses the emote shown. Where you can fly, your mount dives to vistas in open water.
**Visit every vista** visits the ready ones one after another. Jump puzzles stay with you: a tour names
them at its end. Climb up yourself, then use the emote. A locked vista shows under its unlock quest, with
**Do the quest**. Only the game can record the vista. Entries 21 to 80 open after you record the first
20 and speak to Millith Ironheart in Old Gridania.

### Is the Doman Enclave planned?

Not for now. It may come later if players ask for it. Levequests have their own page under **Expeditions**.

### What about Ocean Fishing and the Diadem?

Both have their own page under *Expeditions*. Ocean Fishing registers for one sailing, fishes all three stops,
adapts to spectral currents and shows the results. It aims for points unless you enable voyage missions.
Start from Logbook’s Fishing tab to favour missing species. Registration must leave time for the whole voyage.
With the run limit off, a Fish Guide voyage looks up to a day ahead.
The page also keeps statistics of every voyage you finish, whether Provenance or you fished it: average and best
points, points by route, fish per voyage, how often a stop had a spectral current, and your last ten voyages against
the average. They are kept per character and can be cleared on the page.

The Diadem gathers a selected material, including weather-dependent materials and fish. Flotpassant inspects
full batches. Add an item from Enie to the shopping list to earn and spend Skybuilders’ Scrips for it.
In *Kupo of Fortune*, choose an eligible delivery to earn a voucher or use vouchers you already hold.
Pick the left stamp for second to fourth prize, the right side for a chance at first or fifth, or *Choose in game* to keep the voucher.

For the final Skysteel stage, *Relics* lists the Diadem materials you still need, even if you gather them yourself.
Only what is in your bags counts, so take materials out of your saddlebag and retainers first, and have raw items
you gathered yourself inspected.
To have Provenance fetch them, turn on *Let Provenance exchange relic tools* and *Make missing items for the stage*,
then review the stage before starting. Provenance checks your bags after each trip. If a trip ends early,
**Continue** sets off again for what is still missing. Crafters need two approved
materials. For Miner or Botanist, accept the final quest on that class and equip the matching Skysung tool.
Oddly Delicate Raw Jade and Oddly Delicate Birch Logs go straight to the exchange without inspection.
During a relic trip, **Plan** also shows what was missing at departure when no order is open.

### Can I queue several orders?

On **Plan**, open **Order queue** and add favourite orders in the order you want to run them. With an empty order, the first favourite becomes the current one. Start the current order as usual. The queue keeps a copy of each favourite. While something is running, a favourite you load or a Teamcraft list you import to replace the order goes to the queue instead. A failed or stopped order holds the remaining queue for you. The time, gil and knock-out limits cover the whole queue. A pause at the end of an order holds the queue. Use **Load next order** on Plan to continue when ready. The trip home follows the last order, or a blocked order when the character can still travel safely.

### Can two favourites share a gathering trip?

Open **Order queue** on Plan and choose **Preview shared materials**. The preview counts stock once across
the current order and the next favourite. Choose **Combine orders** to review them together before starting.
Repeat this for the next order if you like. The original favourites stay unchanged. **Split orders** puts them
back in the same order with their original quantities. If you stopped partway through, check the amounts
before starting again.

Two orders for two and three pieces of lumber now ask for five in one plan. The first two go towards the first
order. Matching items need the same recipe, source and HQ choice. Turn off **Count ordered items I already
have** before combining. Turning it back on later leaves the combined quantities unchanged. Restocking, saved timed gathering progress, unresolved materials and an ordered item used to make another
can prevent combining. A shared plan can still need several trips.

### What happens if a run is interrupted?

Enable **Keep progress for review** in Security before starting. On returning to the same character, check
**Interrupted run** on Run. Compare the item and HQ counts with your bags. Items gained outside the run may
count too. Check any unresolved purchase or delivery against the game before acknowledging it.
If another order is on Plan, **Load the saved order** lets you replace it when the saved progress can be
restored. Loading alone starts nothing. **Approve and resume** starts a fresh vendor allowance in addition
to earlier purchases. Choose **Forget saved progress** to discard the saved order progress.
Nothing restarts automatically. If you chose *Make again* for an item the run had finished, choose *Take back Make again* to
finish the run first, or forget its progress and start the order as it is.

Keep **Inventory and crystals** on and make sure all gains are visible in the stock you count.
If timed gathering progress has changed, or the same item has both HQ and ordinary requests,
check the quantities yourself before starting a new order. The review will not restart it for you.

### How does the gil limit work?

A purchase reserves its displayed cost while the game confirms it. Buying bait uses the same vendor allowance.
Receiving gil does not undo a purchase. If the shop confirms only part of a purchase, the full price
stays reserved. In regular orders, Grand Company expeditions and Custom Deliveries, teleport fees can
also leave less gil for shopping.

Teleports inside the zone you are in are held to the limit as well. A run takes the quicker way by aetheryte, or
starts over from the aetheryte when it is stuck, only when the gil left under the limit and the gil you carry cover
the fee. A stuck run that can't pay for it stops and says so. A teleport to another zone is made all the same.

A teleport that an Aetheryte Ticket is sure to pay for costs no gil, so the limit doesn't hold it back. That is so when
the game's own Teleport Settings use a ticket without asking, and when the game asks first and *Aetheryte Tickets*
(Settings, Navigation) is on *Use a ticket*. On *Ask me* the fee counts, as your answer may be No. A stuck run that needs
the teleport while you don't carry the gil for it lets the game ask anyway, as only a ticket can pay then. On *Pay gil* it
stops instead.

A queue shares one limit. A lower limit applies straight away. To spend more than the limit you started
with, start a new run. If you started without a limit, the run follows the current setting.

### Can I switch instances at a crowded gathering node?

In Settings, under **Gathering**, set **Offer another instance at crowded nodes** to the number of nearby players that should trigger an offer. The default is off. At ordinary gathering nodes in a public instance, Provenance counts other players within 20 yalms. Use **/prov instance** within 15 seconds to accept the trip to the aetheryte. Ignoring the offer keeps you at the node. After a successful switch, gathering resumes for the same item. Each zone gets at most one offer per hour.

## Orders & planning

### What does "Get these yourself" mean?

These are things a run can't get on its own: sold only for another currency or by other players, sold only by a
vendor or exchange that a quest or an achievement still closes to you, over your vendor price cap (Settings, General), monster drops with no known spawn area, or only found in the Diadem,
Cosmic Exploration or Ocean Fishing. For these activities, open the matching page under **Expeditions** to get the item, then return to the order. Each row gives the source. The order doesn't start until you have them, so a
run never stops halfway for something it was never going to get; each row's trash button takes the ordered
items that need it off the order instead.

### Why does the plan say my character can't do something?

The plan checks the order against your character: job levels, master books and folklore tomes, specialist
recipes, the Craftsmanship, Control and Perception asked for, and whether a rotation finishes each craft, all
with your best gearsets plus the food and medicine you picked. Crafting food and medicine count while their effect
is on or a copy is in your bags; gathering food counts only while its effect is on, so eat it before you start.
It goes by the last check of your character;
*Check again* on that card reads gearsets, stats, books and tomes again after you level or change gear.

### How do I see which materia to meld?

On **Character**, choose **Check character**, then **Plan materia melds** and pick a crafter or gatherer.
The helper compares whole sets for that job, shows the resulting stats and gives the order for each piece.
It reads the item's quality, stat caps and meld slots. For advanced melds it shows the chance per attempt.
You carry out the melds in the game and check your character again afterwards.

The automatic plan looks for a recipe or gathering item available at your level whose stat requirements
your gear can meet. It then weighs the remaining stat gains for your job. Fisher uses the fishing priorities
shown on the page. Use **Edit stat targets** to set your own unbuffed totals. The plan shows any shortfall.
For a long comparison, **Compare more sets** continues looking for a better combination.

The helper warns if all the proposed changes together could put another job below one of its saved targets.
Expand a piece to see which jobs may wear it. Food and medicine are excluded.

### Which of my items count, and why does it make more of an item I already have?

Materials count from your inventory, crystals and saddlebag, and from your retainers with *Retainers* ticked
(Provenance remembers what each one holds whenever you open it at a summoning bell); the Armoury Chest never
counts for materials. Ordered items themselves are made on top of what you own: 1,000 owned and 2,000 ordered
means 2,000 more. *Count ordered items I already have* (Settings, General) changes that.

The game loads the saddlebag only once you open it. When a run asks you to open your chocobo saddlebag, open it
once and start again.

A retainer that can't be called at the bell, for example after its subscription ended, stops counting once the
run is over. The Retainers setting names it. Open it at a summoning bell to count its items again.

### What happens to an order line once its items are made?

It stays on the Plan page, marked as done, and isn't made again. Choose *Make again* on the line to make the
same amount once more, on top of what you already made. With *Count ordered items I already have* on, lines aren't
marked: what you hold counts, the Armoury Chest included, and what you used up is made again.

### Where do the time estimates come from?

Crafting times come from each rotation's length at your checked stats, and your own runs adjust the rest:
every craft and gathering session, how fast you fish, and what a collectable node visit gives and takes.
Waits for timed nodes and fish windows are counted in.

## Gathering & fishing

### How do I try a recipe or gathering node without using supplies?

In the Crafting Log, select a recipe and click **Simulate** below **Characteristics**. In the
Gathering Log, select an item and click **Simulate** on the title bar. If space is tight, look for
a calculator icon or a button beside the log. You can also move the log or use the command below.

If the gathering row cannot be read, search for the item in the simulator. The window shows the
stats it used. Choose 1 to 5,000 trials and select **Simulate**. No game actions, materials or GP
are needed.

With one log selected, `/prov simulate` opens the window and `/prov simulate 5000` runs 5,000 trials.
If both logs are open, use the button on the one you want. **Cancel** or `/prov simulate cancel` keeps
the completed trials. Closing the window also cancels a run. Reopen the same selection to see those
partial results. Use **Refresh** to read the current stats and clear the results.

- **Gathering** estimates one fresh node for a miner or botanist. Check starting GP, attempts,
  items per hit, success and boon against the node. A saved gearset starts with full GP.
  The average includes visits that yield nothing. GP left includes GP gained on hits. Active buffs,
  cordials and revisits are excluded. After Wise to the World grants another attempt, the simulator
  follows the original plan. In game, the gatherer can change its plan and spend a different amount
  of GP. Crystals, collectables, hidden-only items and fishing need different calculations and
  are unavailable here.
- **Crafting** shows starting quality, the result on Normal and how often the trials make an item
  or fill the quality bar. Average quality covers items made. Estimated HQ chance includes every
  attempt. A full bar guarantees HQ on an HQ-capable recipe, but a high average alone does not.
  Check the selected HQ ingredients before relying on the estimate. The simulator says when it had
  to assume zero starting quality. Live replanning, reaction time and mission deadlines can change
  the result.
- **Manual crafting hints** suggest the next action on a supported ordinary or trial synthesis.
  Turn them on before the first step. They never press an action or use supplies. If the craft
  diverges from the plan or another activity starts, the hints stop.

### Why does it throw away extra fish or overgathered items?

A node is always gathered to the end, so it often brings in a few more than the order needs; afterwards the
extras are thrown away, so 93 of 91 leaves 91. Fish caught on the side (fish with the same tug and bite time
as the wanted one get hooked now and then) go once gathering is done. Only what this run brought in is thrown
away, never what you had before or anything the order uses, and of gathered items only normal quality.
*Throw away extra gathered items* (with *Also from timed nodes and rare fish*) and *Throw away fish caught on
the side* turn this off.

### Why are timed fish left out of aetherial reduction?

Waiting for a fish's time or weather window held whole runs up for the sake of one reduction. Since 0.21.4
reduction uses gathered collectables and fish without a window; an item that only comes from timed fish is
one to get yourself, and the plan says so. *Fish for aetherial reduction* (Settings, Fishing) is off by default, so
reduction uses gathered collectables only: a catch can take hours of bad luck and the plan can't tell how long, while
gathering can be planned. Turn it on to let runs fish for reduction too.

### Where are node positions stored, and are they uploaded?

On your PC, next to the plugin's settings. The gathering node positions and the places to stand for fishing
that a run learns are never uploaded.

### Why does it wait before gathering a collectable?

Before a collectable on a regular node the run waits until there's GP for the whole collectable rotation
(600), so the collectability reaches the top reward. With *Drink cordials instead of waiting* (on to start)
it drinks the smallest cordial from your bags that fills the gap instead. Timed nodes are never waited for.

While a timed node of the order opens within 15 minutes, *Keep GP for the next timed node* (on to start) holds back
the GP its best rotation will need, less what comes back by itself before then. Regular nodes spend only the rest, and the
run doesn't wait or drink cordials for the collectable rotation meanwhile.

### Why did aetherial reduction stop with something in the way?

The game's reduction takes all your reducible collectables, not only the ones the run gathered. So the run
never reduces while a collectable the order needs is in your bags, nor, with *Reduce spare collectables*
off, while other reducible collectables are there; it stops and says which instead.

### What bait does it buy?

Bait sold for gil (under the price cap in Settings) and bait sold for scrips at a scrip exchange, earning the
scrips first when short; how much bait a catch uses is learned from your own sessions. Crafted bait has to be
in your bags, unless *Versatile Lure when the bait can't be bought* is on, which buys Versatile Lure in Limsa
Lominsa Lower Decks instead.

## Crafting

### Why does it craft at a crafting place and not out in the field?

Monsters can interrupt a craft in the field. By default an order picks the nearest reachable place marked
*Craft here* in its current zone, picking at random when several are about as near by travel time.
Turn on *Choose a random crafting place for each order* on the Places page to include farther spots.
During a stretch of crafting, the order keeps its random choice for as long as that place remains eligible.
If none are reachable in this zone, *Go to the nearest place*
applies the same choice across other zones. With *Craft where it's safe*, or with no reachable place anywhere,
it stays where it is if it's safe or the zone has no aetheryte. Otherwise it goes to the nearest aetheryte.
While timed nodes are closed, it goes to
a crafting place when there are 10 minutes or more to spare, crafts where it is when that's safe, or goes to
an aetheryte of the next node's zone; with less time it waits on the mount. Cosmic Exploration always crafts
on the planet it's on.

When the chosen place is a house or apartment, the run checks its estate teleport and entrance against the saved
address. If the game cannot confirm a shared house's world while you are visiting another world, return to your
home world before using that place.

Standing near your house already, in its ward and up to about 60 yalms from the door, the run walks there instead of
teleporting. It teleports after all if it finds no way to the door of the house or apartment building on foot.

### Can a large order make room while gathering?

Yes. With the default limit of two free slots, Provenance starts checking at five free slots.
It keeps gathering if ordinary materials fit in existing stacks. Fishing and aetherial reduction
can need extra slots for by-catch or collectables. When space is tight it looks for a
ready recipe in the order whose batch uses up whole stacks of its ingredients. It finishes the
current node or catch, crafts a batch at a safe spot and goes back for the remaining materials.
The batch counts towards the order, including any ingredients it used. A timed node or fish that
opens soon still takes priority when the remaining amount fits above your limit, with a slot spare
for high-quality results and other fish.

This works even with crafting during timed waits turned off. It leaves space for both normal and
high-quality results, but a batch that splits into both can take back the slots it freed. Leftover
materials can still take up slots. Materia waits until the batch is done. Ingredients kept for
high-quality results are never used for this. After two trips in a row that craft nothing, it stops
trying for the rest of the order. If there is no suitable batch, or the bags reach the limit during
a node or catch, the usual stop still applies.
Earning scrips has its own rules for handing in collectables.

### How does an order pick up a craft after a gathering window?

The order waits for the current synthesis to finish, closes the crafting log and switches to gathering.
When crafting resumes, it equips the job for the next available recipe. With *Extract materia* on, it checks
that job's gear before the first craft. Pieces worn only by the previous job wait until that job is equipped
again in the same order. If no crafts remain, Provenance stays on the gathering job.
If a gearset is missing, it can make other recipes between windows or during the final crafting pass. It keeps materials
reserved for the unfinished work. The run log says which job or recipe needs attention.

### Where do the crafting rotations come from?

From Raphael, a solver that works out a rotation for your live stats, food and medicine: the best quality for
HQ items, the fastest for everything else. Rotations are kept between sessions, so a recipe at the same
stats is ready at once next time.

### Why are the materials under an HQ item made HQ too?

HQ ingredients give a craft a head start on quality. Provenance uses them first and aims for HQ when making
parts for an HQ item. The plan counts only HQ stock for these parts. Food and medicine follow your crafting
settings. If the planned rotation falls short of full quality, check the Plan page for an estimated HQ chance
and the run log for ways to improve it.

### What happens if an HQ order produces a normal-quality item?

Provenance checks your bags after each required HQ craft. If it cannot confirm the new HQ items, the order
stops before spending more materials. Check your bags before restarting. A full-quality prediction assumes
normal conditions, and a Poor step can change the result. Workbench's "Aim for high quality" remains optional.

### What does "Adapt to crafting conditions" do?

Raphael plans a rotation as if every step were Normal. When a step comes up Good, Excellent or Poor (Poor always
follows Excellent and halves the quality a touch adds), Raphael works out the rest of the rotation again from the
craft as it stands, with that step's condition; a copy of Raphael kept running for the recipe (on half your CPU
cores) usually answers in well under a second. It uses up to about 2 GB of memory while the recipe is crafted, and
stops when the recipe changes or the run ends. When it has no answer within 6 seconds, or Heart and Soul is active,
the run tries a few small changes to the rest of the rotation instead: Precise Touch, Tricks of the Trade or
Intensive Synthesis in place of the next action or before it, or any one of the next eight actions brought forward
(on a Poor step only that last kind can be used). It works out each in a simulator and takes the one that ends with
the most quality and still finishes the item; when nothing beats the plan, the plan stays. Raphael's new rotation
is taken only when the simulator says it does better than those small changes, or as well in fewer actions; when
the rotation already reaches full quality (or a collectable's target), Raphael isn't asked. The HQ chance on the
Plan page counts only the small changes, so it's a floor. The Crafter checks each step of every supported synthesis, including expert
recipes outside Cosmic Exploration. On Normal steps it follows the rotation while the craft matches the state
Raphael planned for. If a condition or a small edit changes that state, it can ask again. Progress-only crafts
keep their speed target. Quick Synthesis has no individual actions to change.

A Cosmic mission can lend Material Miracle or Stellar Steady Hand. The Crafter checks the charges
again before starting. Steady Hand makes Rapid Synthesis, Hasty Touch and Daring Touch certain for
its duration. A part that needs quality can use a charge the final craft would otherwise receive.

If a step, effect or required spend cannot be confirmed, the Crafter stops issuing actions. Finish
the item manually and check your bags before restarting. A change to a predicted value on an ordinary
craft can also end condition adjustments while the original rotation continues.

### Why does the Crafter check quality with HQ turned off?

Some recipes require a minimum quality to make anything, including parts that cannot come out HQ.
The Crafter checks those parts before starting a batch. The preview shows what the planned rotation
achieves on Normal and, when available, how low the same steps can go under changing conditions.
A warning means the outcome can vary. A blocked recipe needs a different plan or better stats.

### Can I turn off risky expert actions?

Yes. Open **Settings → Crafting**. Under **Adapt to crafting conditions**, turn off **Allow risky
actions on expert recipes**. It starts on. With both settings on, supported level 100 expert crafts
can use chance-based actions when the planned rotation falls short. A miss can cost materials.
Your chances can drop sharply with less CP or weaker gear. Choose **Simulate** on the Crafting Log
to check your current setup before using expensive materials.

Provenance checks the outcome before choosing another action. If you turn the setting off during
an expert attempt, be ready to finish the craft manually.

Turning risk off still allows actions made certain by Steady Hand. Conditions can still affect
quality. If the planned rotation cannot reach a compulsory minimum and no eligible expert attempt
is available, the Crafter stops before starting that recipe.

### How do I craft one recipe many times without an order?

Use the Crafter page, under Run. Open the recipe in the game's crafting log: the page takes the recipe you pick
there (there's no recipe list on the page), and keeps it while a run crafts or after a run that leaves the log on
one of its parts. Choose a number of crafts or *As many as the bags allow*, then *Start crafting*. It only uses
what's in your bags: parts the recipe needs are crafted first from bag materials, but nothing is gathered, bought
or fetched from your retainers or saddlebag. When the bags hold too little, the page says what's missing and Start
stays grey. It crafts where you stand, with repairs, materia extraction, food and medicine as for an order.

With *Extract materia* on, Provenance extracts materia when the recipe changes or crafting ends.
It skips extraction between repeats, even when the same recipe has both HQ and ordinary items to make.
Gear at 100% spiritbond gains no further spiritbond while it waits for extraction. A Crafting Log batch keeps free
the bag slots it still needs, so extraction can wait until there is room.

## Scrips

### How does Provenance get scrips?

With *Earn scrips when short* (Settings, General; on to start), a run that is short makes or gathers
collectables your jobs can handle, turns them in at a collectable appraiser, then buys what the order
needs: master books, folklore tomes, materials and bait sold for scrips. Anything a run can gather, fish, buy
for gil or reduce still comes from there first; the scrip exchange is the last resort.

### Which collectables does it use?

For gathered scrips, up to four kinds at once: the least work per scrip, and the others that take at most three
times as much. When the quickest is on a timed node, the quickest one from a normal node joins (when your jobs
can gather one), so the run doesn't stand waiting for one window. It gathers whichever it can now, preferring
open timed nodes, and the round ends as soon as the collectables in your bags pay what is short. Collectables of
these kinds you already have count too (while *Inventory and crystals* counts as stock). Crafted scrips still use
one recipe. Fishing and spearfishing can join a gathering round when your Fisher can reach the spot and use
Collector's Glove. The fisher declines a collectable only when its rating falls short for every possible
collectable at that spot. When a catch could be useful by-catch, the fisher keeps it. Only fish that pay scrips count towards the round.

If every node left is closed for a long while and what you have gathered would already buy something, the run
turns it in early, buys, and starts the next round.

### Why does it earn and buy in rounds?

Scrips stop at 4,000. When the order needs more, the run buys what the scrips at hand pay for (cheapest
first), earns up to the cap again, and buys again until everything is in.

Collectables don't stack either: each takes a bag slot. A round plans no more than your bags hold (keeping the
free slots from Settings and a few more), and ends early when the bags are nearly full of collectables. The run
turns them in, buys what it can and goes on with the next round. With room for fewer than five, it first turns in
the collectables for the round already in your bags; with none to turn in, it stops and asks you to free some
slots.

### Which scrip exchange does it use?

The one in the area or city you're in, otherwise the one the teleport costs least to. The collectable
appraiser is picked the same way, so turning in and buying happen in one city. When an exchange can't be
reached or won't talk, orders, Logbook fishing and Grand Company supplies buy at another one that sells
everything still wanted there for the same price.

## Cosmic Exploration

### Why does it only take missions it reliably golds?

"Reliably" means the rotation reaches gold without lucky procs. Until a mission has been done, gold is
judged from the quality the rotation reaches; after that, from what your runs of it actually scored. When no
mission reaches gold for a crafter, it takes silver ones and says so.

### Why does working out the plan take up to a minute?

Every mission a crafter could take is judged with a full rotation, and the plan takes the best found within a
minute. Rotations are kept between sessions, so it comes up much faster after the first time; it then stays
as it is until the planet, crafters, gear or food change, or until *Work it out again*.

### How does the cosmic tools goal work?

Tick the classes and give each a weight (the highest goes first; the same weight takes turns, the one
furthest behind first) and pick the stage to reach. For the class it's on, the loop takes the mission that
pays the most research its next tool still needs, per hour; research only needed for later stages counts a
little, and research over the tool's cap counts for nothing. Silver missions count too when they pay more of
what's needed, and bronze ones when only they pay the type the next tool still lacks. The food and medicine
picked on the Character page are used while they last. When the planet it's on pays nothing the class needs,
it flies to an open planet that does.
As soon as a tool has the research, it goes to Researchingway and upgrades it. Research comes in whether the
tool is worn or not, so the new tool only goes on when it beats the main hand in the class's gearset. A tool
with materia in it isn't upgraded unless *Upgrade tools that have materia in them* is on.

### When does the cosmic tools goal move to another planet?

It stays on the planet it's on for as long as that planet's missions still pay research the class's next tool
needs, and moves only when one of these happens:
- the planet it's on pays nothing the next tool still needs (every type it lacks comes from missions on
  another planet), or
- another open planet pays at least a quarter more of the research that's still needed than the best mission
  here.

So it's normal for it to stay on the first planet through several tool stages: the early stages mostly need
research the first planet pays. Only planets you have opened count. It compares the research the class's best
mission pays on each planet, counting research for the next stage in full and research only needed for later
stages at a tenth, so it doesn't fly to another planet for research the tool can't use yet. The quarter's margin
keeps it from flying back and forth between two planets that pay about the same.

### Why does it take missions below class A when the gold count resets?

For the cosmic tools and class score goals the gold count doesn't matter: its bonus only adds Cosmocredits,
not research or class score. For the Cosmocredits goal it does: missions of class A and up that keep the count
going count with its next bonus, and a mission that ends it counts that much less.

### Does it use Material Miracle?

Before the first step of a craft that falls short of full quality, if the mission still lends a use
and adaptation is on. Provenance can save a charge for a later item with a larger shortfall against
its minimum. The Crafter uses the condition shown by the game (Sturdy uses half the
durability, Pliant half the CP, Malleable adds half again to progress, Primed makes buffs last longer). Once a
mission has reached gold this way, the plan counts it as gold from then on.

### Can it join a red alert or mech operation?

*Red alerts and critical missions* is enabled by default under *Extras*. Provenance finishes the current stellar
mission, then joins an active alert on one of your selected classes and delivers its supplies to the marked collection site.
For *Mech ops*, ground support is the default. Turn on *Apply as a pilot* to spend a pilot's licence on a lottery
application. The game decides who gets a seat. With no licence, the expedition joins ground support unless
you also turn on *Buy a missing pilot's licence*. That setting allows a quoted price of up to 1,000 planetary credits.

### What does Artifact Search do?

On Oizys and Auxesia the expedition follows a drone's marker, recovers the artifact and takes its record
to Kaede for appraisal. It can buy a drone module for 200 of that planet's dronebits. Enable *Artifact Search*
under *Extras* to include one search between stellar missions. If a launch cannot be confirmed, ordinary missions
continue. On that planet, check your map and bags, stop the expedition and select *I have checked the drone launch*
under *Extras*. If the same module is still in your bags and no site or record appeared, the next run can use it again.

### Does it do gathering and fishing missions?

Miner and Botanist take their own missions: limited gathering points, item counts, time attack, chains,
Gatherer's Boon, collectables and Stellar Reduction. Tool Mastery on Auxesia opens after the final cosmic tool.

Fisher takes its own missions too: a variety of fish, the fish asked for or so many fish as quickly as possible,
a variety of fish with limited bait, the largest fish, collectables, size, and number and size. It fishes at the
mission's fishing hole from a recorded place to stand, with the mission's bait, and hooks only bites that could
be a fish that still counts (it goes by the tug and how long the bite took, so now and then something else comes
in). On the size missions it uses Patience when *Use fishing buffs* is on and the right hookset is known for
every fish that counts. It reports as soon as the mission is gold (a quick one as soon as its fish are in); when time is
nearly up or the limited bait runs out it reports whatever medal it has, and abandons it only below bronze.
Missions whose fish are missing from the fishing data show a reason on the Plan page.
Miner, Botanist and Fisher also take part in two-class missions on Sinus Ardorum (an extra).

### How does it judge a gathering mission?

Chain and boon missions are worked out from your GP, Perception and the actions you've learned: the plan says
the score it expects against gold. Item counts, time attack and collectables have no score to work out ahead,
so each is tried once and then judged by what your runs of it scored, and so is every Fisher mission (the fish
data has no bite times to work a score out from). A mission that misses gold twice in its
last five runs drops down the list, judged by the best medal those runs reached. One that didn't even reach
bronze is left out, and tried again an hour after its last miss (better gear may get it there). Runs that
stopped because of a problem on Provenance's side, such as a gathering point or a place to stand it couldn't get
to, aren't counted.

### When does it hand a gathering mission in?

As soon as it's gold; a time attack as soon as the items are in. With only a few seconds of the mission left it
reports whatever medal it has, and it abandons the mission only when it's below bronze then. It reports only
once the gathering window is closed and nothing else is under way.

## Logbook

### Why is an item I own still missing?

The game records the recipe you made, the gathering entry you discovered or the fish you caught. Buying an
item or bringing it out of storage does not earn that record. Logbook can use materials you already own.
If two crafters have recipes for the same item, each recipe earns its own check mark. A shared Miner and
Botanist discovery counts once.

### Can I fill the Gathering Log with just one job?

Choose **Miner** or **Botanist** on **Logbook** → **Gathering**. The count, missing entries and
run follow your choice. For a shared entry, the run uses only the job you picked. **Both** is
the default and lets the run choose either job. Stop the run before changing jobs.

### Can Logbook gather several missing items at one point?

Yes. The Gathering Log can take nearby entries from other levels on the same trip. It gives
priority to reachable points that close within ten minutes. It only sets off early for a closed
point when nothing else is ready. Once the game marks an item as gathered, Logbook can use the remaining attempts for other
ordinary items missing from your log at that same point. It checks your chosen job and free bag
space before continuing. Hidden items and collectables need their own visit.

### Can the Fish Guide catch several missing fish on one trip?

Yes. While fishing for an ordinary fish, Logbook can also hook up to seven other missing species
from the same group of ten levels. They must use the same spot, bait and Snagging setting.
In your current area, Logbook prefers a spot with more missing fish if the estimated journey
takes no longer. It checks again before setting off. For another area, it keeps the original
destination so an extra fish cannot send you to a more expensive aetheryte.
Bag space can reduce the group. Each catch counts once the game records it in the Fish Guide.
Fish with special requirements, such as a time or weather window, still get their own trips.

### What if a timed gathering point is missing?

Logbook can leave for other available work while the point is still closed, once for each opening, and
come back later. Once the point is open, it looks at every known spot before it moves on. If an
ordinary item is missing from a timed point's gathering window, Logbook gives it three seconds to
load. It then goes to another source of the item if there is one, even if that source opens later.
Otherwise it tries again after 30 seconds, once in each opening. After any other failed attempt it
waits at least ten minutes. It works on other entries in the meantime.

A used-up unspoiled or legendary point waits for its next opening. Using one up without getting the
item counts as an attempt. After three failed attempts Logbook leaves the entry out until you resume
and keeps the reason for you to check.

### How do I work on the Hunting Log?

Choose a class or your Grand Company on the **Hunting Log** tab. It shows the current rank and the
kills the game has credited for each remaining target. A class and its jobs share a log. The Grand
Company log uses your current combat job or the one you picked in Settings.

**Take me there** travels to the area and leaves the fight to you. **Hunt as…** works on one target.
**Hunt every target** compares estimated travel times for up to ten eligible entries at a time
and checks the route again after each target. Your job needs to be at
least two levels above the highest known level of the monster in that area. Class ranks 2 to 5 also
require level 10, 20, 30 or 40 respectively. Dungeon and FATE monsters are left to you, even when
ordinary monsters in the area have the same name.

The hunter also defends you and your chocobo against other monsters, then resumes the hunt.
If it cannot finish defending you, **Hunt every target** pauses for you to take over.
Only kills the game credits to the entry count. If you're stunned, asleep or petrified, the hunter waits for it to wear off
and checks the target again. A knock-out ends the run.

Each target has a ten-minute limit including travel and stuns; a credited kill leaves at least five more
minutes for the next one. Once the first fight with an eligible
target starts, the hunt stops after six minutes without progress or two eligible kills without credit;
a fight under way at that moment is finished first. When none stands at the log's place, the monster's other
known areas in the zone are searched once each before the hunt gives up. After a credited kill that round
starts over and ends back at the area that gave the kill. Each further area adds a minute to these three
limits, and with further areas a credited kill leaves one minute more on top.
If the game stops showing the count, Provenance waits up to five seconds for it to return. These shorter
timers pause during a stun, and so do the short waits while searching.

### Does Logbook craft one recipe at a time?

The Crafting Log works through ten levels at a time: first levels 1 to 10 for all the jobs you picked, then 11 to 20
and so on. A recipe that waits for a closed timed node doesn't hold the next levels up; Logbook goes back for it.
Within those levels it plans up to ten missing recipes together and counts each as soon as the game records it.
It groups recipes that need the same materials or different items from the same gathering point. Among equally
convenient points, it prefers the one with more items still needed. Limited gathering attempts can mean a return
visit. The log explains when bag space or the gil limit in Security calls for a smaller batch. A batch crafts
job by job, each job's recipes from the lowest level up, and fits the parts in so that the job changes as rarely as
possible. The compact view's *Next* lists the batch's remaining recipes by job and level.

### Where does the Crafting Log craft?

Tick *Craft here* on the Places page. Logbook picks one reachable place for the batch, including all its
parts and finished items. If the trip fails or the place changes, Logbook pauses. Check the place and
resume to have it check your progress and bags again. If you untick the last place, choose another
before resuming or start a new run to use the usual travel rules. *Go here when a run ends* is a separate setting.

Logbook checks the spot before it starts crafting and when it resumes. A yard check has up to ten seconds,
or less if a search is already under way. If the check times out, Logbook lets any craft under way finish
before pausing. If it says it couldn't check the house spot, let the yard load before resuming.
If you left the spot, return to it. If Logbook says it couldn't stand on the spot, furniture or a slope may be in the way.
Stand on open, level floor and use *Save where I'm standing* on the Places page. Tick *Craft here* for
the new spot and untick the old one before resuming.

While a timed node is closed, Logbook can craft ready recipes from the group at that place if crafting
while waiting is on and there is time for the return trip. If you're already there, you need at least two minutes
to craft after allowing for the return trip and the time set for leaving early. It doesn't make that trip if
*Go to the next timed node while waiting* is off or it can't confirm a way back. It can still gather other materials for the group.
When nothing is left to do for the group, or a return trip no longer fits, Logbook works on other recipes and
comes back a few minutes before the node opens. If the node opens within minutes, it waits there instead.

If a recipe needs a particular piece of equipment, check the ingredient marked *Unselected*. When
Provenance asks, choose the piece you want to use in the game's crafting log within one minute.
Check the quality before confirming. The craft waits for the game to register the choice.

The Crafting Log counts shared ingredients once across the batch. If two recipes need five ore between them
and you have two, it gathers three more. Move saddlebag items into your bags first. With *Retainers* on,
Logbook can fetch ingredients from retainers and checks what actually arrived before gathering.
If it cannot reach the bell, Logbook names the missing ingredient for each recipe it leaves out.
Recipes covered by the materials already delivered can still go ahead. If a withdrawal or a retainer
menu needs checking, Logbook pauses so you can check your bags and close the window before resuming.

If a vendor is unavailable, the run tries another vendor. Recipes covered by your stock can still go ahead.
Logbook gives a reason for each recipe it has to leave out.
If an earlier craft uses up an ingredient and a later recipe is skipped for lack of it, Logbook checks the bags
again and tries the unfinished recipe once on its own. It also tries unfinished recipes individually when the
cause of a batch failure is unclear. A failed retry leaves the other recipes in the queue.

### Why does the Crafting tab list items to get myself?

Some ingredients can't be gathered, bought or crafted by a run, such as drops from a duty. The Crafting tab lists
them before you start, with how many you're short and how many missing entries need them. Put them in your
bags first, or Logbook leaves those entries out. Your bags only count while *Inventory and crystals* is on under
Settings, General; with it off, a run still uses what came into your bags since you started or resumed it. Materials and folklore tomes sold for scrips are listed when no exchange you can use sells them,
or when you're short of scrips and the run can't earn them. Scrips the order on Plan is about to spend are kept
for it. Recipes above your level, without a gearset or whose master book you haven't read are not looked at.

### What does Logbook sell, and when?

The Crafting Log visits an NPC vendor after every ten levels and sells what is left over: what it crafted,
gathered, caught or bought from a vendor for gil. With fewer than 10 bag slots free, it can also sell
midway through a group. When possible, it first crafts a missing recipe that frees up space using
ingredients already in your bags. Your minimum free-slot setting still applies. It keeps
materials for the levels it is working on, for recipes waiting for a timed node and for your current order, including
materials used to make other ingredients. Materials that only a later level needs are sold too, and gathered or bought
again when their turn comes. So are the materials of a recipe Logbook had to leave out.
It doesn't sell bait or gear it bought, items bought with scrips or items fetched from retainers.

The Gathering Log sells after working through the available entries across levels.
The Fish Guide sells after each group of ten levels, starting with levels 1 to 10. Within each
group, it gives priority to fish whose window closes soon or that it is time to set off for.
Both can also sell with fewer than 10 bag slots free. They can sell spare materials the Crafting Log
bought for gil earlier in the same login session, too.
They keep what your current order needs, but nothing for the Crafting Log, which gathers its materials itself. Items and
fish waiting for their time or weather don't hold other entries up. If Logbook goes back for one
after a sale, it can keep that item until the next sale or the last window of the run.

Gear the game put in your Armoury Chest is sold along with the rest; with low bags it causes no visit on its own.
Logbook remembers these items when a run is paused or stopped, until you log out or take them out of your
bags. It always keeps your selected crafting food and medicine.
Logbook checks again at the shop in case you changed your order. If a sale would take items you already had or
leave you short for a craft, the whole stack stays in your bags. Your minimum free-slot setting still applies
when there is nothing spare to sell.

Logbook can teleport to the merchant's town and walks to the shop without using the local aethernet. If it
can't get to a merchant or talk to them, it tries up to two others before it pauses for you. It waits for the
shop to finish updating between stacks, and opens it again if it closes after a sale. If an inventory menu
never appears, Logbook can ask for that menu once more before selling. If payment is uncertain, it pauses for
you to check your bags and gil. It won't send the sale again.

**Sell spare Logbook items** is on by default. Untick it on the crafting, gathering or fishing tab to keep all
your items. Hunting trips never sell anything. The same setting applies to the Crafting Log, Gathering Log and
Fish Guide. On a voyage started from the Fish Guide, Logbook sells spare catches after you disembark if fewer than
10 bag slots are free, and keeps the ingredients of every unfinished Crafting Log recipe. If you
reach your free-slot limit at sea, it puts the rod away and waits for any remaining catches to reach your
bags.

### What happens when a node is used up before there is enough?

A regular gathering node comes back once other nodes near it have been used up. When the node for a material runs
out, the gatherer uses up as many as four others near it, then looks at the first place again. The Crafting Log also comes back
later for a recipe whose node stayed away, and leaves it out only after three batches in a row made nothing with that
material. In the Gathering Log and the Fish Guide, an entry whose place is no use right now also waits while Logbook
does others, and is left out after three tries.

### What happens when only timed entries or voyage fish are left?

Logbook works on entries available now before waiting for a known gathering or fishing window. If that
window opens beyond your run time limit in Security, the expedition pauses and shows its local opening
time. With no limit set, it waits until the window opens. On the Crafting Log, when only closed timed nodes
are left for a batch and other missing recipes can be worked on, Logbook turns to those meanwhile and comes back a
few minutes before the node opens. With no other recipe left, it gets the other materials for recipes that need
that node too. Fish caught on an Ocean Fishing voyage count in
the Fishing tab. *Start a Fish Guide voyage* chooses a route with missing, reachable species and hands the trip to Ocean Fishing.

## Custom Deliveries

### Which goal does the delivery run pick for me?

Until you pick one, *Rank up* while any client you've unlocked is below the top level, otherwise *Scrips*.
Picking a goal keeps it; *Pick the goal for me again* goes back to the automatic one.

### How do I choose a title for the Achievement goal?

Under **Expeditions → Custom Deliveries**, choose **Achievement**. Open a client's row and use **Include
in the run** to choose whose title to pursue. For *Taco Hero*, for example, include Tiisol Ja. To focus on
her alone, untick the other clients. With several clients selected, the one closest to 150 comes first.

The count beside each title is for this character across all weeks. *Saved* shows the last confirmed count after a restart. *Live* shows the current reading from the game. At 149, the plan asks for one more.
An earned title or a client whose progress the game has yet to confirm gets no hand-ins. The plan aims
for the lowest collectability the client accepts. The usual limits of six deliveries per client and twelve
in total apply each week. When the weekly allowances reset, start a new run to use them. Your goal and
client choices are saved.

If an included client's count stays unavailable, close the game's Achievements window and press **Start**
again. This gives Provenance another chance to read that client's progress.

### Why does Rank up serve the clients below the top level first?

The 12 deliveries a week are shared between all clients, and a delivery to a top-level client levels nobody.
Under *Rank up* the clients below the top level get theirs first, the lowest level first, up to their next
level; what's left goes to the top-level clients, bonus requests first. Under *Scrips* and *Gil*, bonus
requests come first. If you allow scrip loss under *Scrips*, the run favours the request paying the most
scrips you can still keep when a purse reaches its limit.

### Why does Rank up use the lowest collectability?

Every tier gives the same satisfaction towards the next level, so *Rank up* takes the lowest. Under *Scrips*
and *Gil*, crafted requests aim for the best tier your gear reliably reaches, with food and medicine when
*Food and medicine for a higher tier* is on, and gathered requests aim for the top tier.

### Where do the components and crystals come from?

What's in your bags counts first. The other components of a crafted request are bought from the vendor next
to the client. Crystals are never bought: they have to be in your bags, and a crafted request whose crystals
aren't there isn't planned (the plan says which crystals it needs).

### Why does the run go round again after the tour?

A rank-up changes the client's requests, so after a tour with a successful hand-in the run can plan again.
The *Achievement* goal can use the remaining weekly allowances across rank-ups. If a visit fails it can
try the next included client. Other goals run up to three rounds.

### Why does it skip a client's delivery at the scrip cap?

Purple and orange scrips each stop at 4,000. By default the plan stops before a hand-in would lose scrips.
Under *Expeditions → Custom Deliveries → Options*, turn on *Hand in even when scrips would be lost* to
continue with any goal, including *Achievement*. The run confirms the scrip warning and only the amount above
the cap is lost. To allow this just for clients below the top level under *Rank up*, use *Deliver anyway while
ranking up* on its own. A shopping list to spend scrips at the cap is planned.

### Why are fishing deliveries not done yet?

The run comes in steps: crafted and gathered requests came first (0.21), and fish and spearfishing requests
are the next step. Until then the plan leaves fish requests out before it judges the others, so a client whose
crafted and gathered requests can't be made shows why one of those can't, or "none of this week's requests can
be made yet". With *Prefer crafting and gathering* on, fish will only be delivered when neither the crafted nor
the gathered request can be done.

### Why is a client left out of this week's plan?

Under "Not this time" the plan lists each ticked client that gets nothing this time, with the reason: a story
quest first, no crafter or gatherer at the client's level, why its requests can't be made (a class level, a
saved gearset, crystals, a collectability your gear doesn't reach), done for the week, the scrip cap, or no
deliveries left. Locked clients and the ones you've unticked aren't listed there; opening a locked client's
row on the page names the quest that unlocks it. Clients in the Firmament only take deliveries on your home
world, where the Firmament is open. The run does no quests, so unlocks and story quests are yours to do.

### Why is the Custom Deliveries page empty?

The game only sends the delivery data once you open its client list (Timers, then Custom Deliveries) or talk
to a client. *Open the client list* on the page opens it for you.

### What does "Differs from the game" mean?

At the top level a client's requests change every week. Provenance works them out from the week's data the
way the game does, and checks them when you open that client's delivery window; "Differs from the game" means
the window showed other items. Please send a bug report then.

## Tribes

The run does the dailies of all 20 societies. The crafter and gatherer societies' dailies have been done since
0.22. The 11 battle societies' dailies, and the Ixal's with a fight or a password, are new and still being
tested: a bug report helps when one goes wrong. Some dailies stay "do it yourself"; the questions below say
which and why. Many rank quests can be played by button (see below). The intersocietal quests and a shopping
list for the society shops are planned.

### I used Tribes before the battle societies were added. What changes?

The battle societies are ticked from the start. With a job picked under *Monster drops* (Settings), the day's
12 allowances now also go to them (under *Rank up* the lowest ranks first), and battle dailies already in
your journal are picked up and fought. To leave a society out, untick *Include in the run* in its opened row
on the Tribes page.

### How many dailies does it take a day?

Within the 12 allowances a day, up to 3 from each giver. Most societies have one giver; the Ixal and the four
ARR battle societies (Amalj'aa, Sylphs, Kobolds, Sahagin) have one for each rank, so more than 3 a day is
possible there. On the day you rank up, the giver offers 3 more when the new rank has dailies of its own:
reaching Sworn gives none for most societies, and reaching Bloodsworn none for any.

### Why is Accept grey when a society giver offers me a new daily?

An allied society daily left in your journal from before the reset can block new dailies across all societies.
When the game shows that requirement, Tribes finishes and hands in the older dailies it can do, then returns
to today's offers. If an older daily needs you, Tribes asks you to hand it in. Choose *Resume* afterwards if
the expedition is paused.

### What does Rank up do with my allowances?

Reputation past a full bar is lost until the rank quest is done, so *Rank up* first takes the dailies that
fill each society's bar, the lowest rank first. Allowances still left after that go to more dailies, since
they still pay currency, gil, crystals and EXP. A society whose bar is full waits for its rank quest: it gets a
notice, and its allowances go elsewhere. *Currency* and *Levelling* keep doing its dailies.

Enable **Pause for rank quests** to pause between reports when one fills the bar and more are ready for
that society. If the next quest and its giver are known, **Travel to the rank quest** takes you there, and
**Play the rank quest** plays it for you when Provenance has been checked on it (see "Does the run unlock
societies or do rank quests?"). Or do the quest yourself and press **Resume** to check today's journal and
allowances again. You can also resume straight away if you only want the other rewards. Start again if the day
or character changed.

### Which goal does the Tribes run pick for me?

Until you pick one, *Rank up* while a ticked society is below its top rank, then *Currency*. A society counts
for that only when the run can take one of its dailies today: a battle society doesn't while no combat job
qualifies for its dailies.

### Why do some givers' dailies come last under Currency?

Their dailies pay none of the society's currency, so under *Currency* those givers get allowances last: the
Ixal's givers below Respected (no Oaknots), and the Neutral and Recognized givers of the Amalj'aa, Sylphs,
Kobolds and Sahagin, whose dailies pay a Venture and no tokens.

### How are the days to a rank counted?

From the reputation each daily gives at your rank, up to 3 dailies a day, plus the 3 more on a rank-up day
when the new rank has dailies of its own, with each rank quest done as soon as the bar fills. The page counts
to the next rank and to the society's top rank: Bloodsworn for most, Sworn for the Ixal.

### What do "the run does it", "do it yourself" and "needs …" mean?

"The run does it": the run can take it today. "Do it yourself" comes with the reason the run doesn't take it
(a minigame, a FATE, a rank quest and the like). "Needs …" says what's missing first: crystals, a class level, a
saved gearset, a combat job for a fight, or an item to wear (the Ixal's Ehcatl Wristgloves, sold by their
vendor).

### Which job does the run fight on?

A battle society's daily is accepted and fought on the job picked under *Monster drops* (Settings) when it
qualifies: Provenance has a combo for it, it's at the quest's level, and it has a saved gearset (the job
you're on needs none). When it doesn't qualify, the daily goes to the combat job you're on, if that one
qualifies. A job that was on earlier in the same run also counts. Otherwise the quest shows "needs …" and
isn't accepted. Fights use the basic combo and the chocobo as set under *Monster drops*.

The Tribes page shows the picked job under *Combat job*, and each quest says what's missing: "Pick a combat job
under Settings, Monster drops", a level ("PLD is below level 60") or a gearset ("No gearset saved for PLD").

### What does the run attack?

On a combat job, the run approaches and attacks passive creatures that the current quest asks you to defeat.
For example, it can make the first attack on an idle Wildfire Sprite. It follows the quest's mark or matches
the creature to the defeat objective, using the hunting area when the quest gives one. It also defends you and
your chocobo, and leaves other players' fights alone. On a crafting or gathering job it carries on with the quest step.

Riding its own mount on the way, the run rides on past things that attack unless they're the quest's, and
fights when it's still attacked on arrival. It gets off its own mount for a fight. On a quest mount with an
action, that action is used on the quest's enemies, and the run rides on past anything else.

Where a quest has a key item for a weakened enemy, the run stops attacking and uses the item. An item that can
be thrown from 10 yalms or more is thrown first, and where the quest wants nothing else of the enemy only the
item is used. Before going after the next of the quest's enemies, or a step close by that can call some up,
the run waits for health to come back to 70% (at most 40 seconds). At level 100 it doesn't wait before enemies
below level 85. Whatever attacks is fought at once.

### What if a fight goes badly?

An enemy that isn't attacking and can't be reached or hurt is left after a time: 45 seconds without reaching
it, 30 seconds without hurting it, 3 minutes in all. Something that attacks is fought for as long as it takes,
with a notification after 3 minutes; one that can't be reached or hurt is left for 30 seconds while the run
carries on with its step, then tried again. After two enemies left, or 15 defeats that didn't move the quest
on, the run pauses and asks you once the fighting is over (at the latest after 3 minutes, saying you're still
in combat). A paused run doesn't fight back, so have a look when that happens.

A knock-out counts against the *Knock-outs* limit (Settings, Security). The run returns, leaves the quest it
happened in to you for today, waits for Weakness to wear off before the next fight, and plans the day again.
When the game doesn't offer the return within 90 seconds, the run stops and tells you.

### How are the Ixal's dailies with a fight done?

They're accepted as a crafter like the Ixal's others. For the part of the quest with the fight the run changes
to the *Monster drops* job, and back to the crafter at the NPC for talks and hand-overs, always out of combat,
because the quest only moves on as the class it was accepted as. That job needs level 50 and a saved gearset; without it the quest shows "needs …"
and isn't accepted. Like all battle dailies these are new and still being tested: a bug report helps when one
goes wrong.

### Why does it craft some dailies for high quality?

Some crafting dailies only count their item made high quality (the journal shows a small mark after the item's
name, and the Tribes page says "high quality only"). The quest's own script says so, and the run reads it:
those are crafted for full quality, counted and handed in high quality, and the others with the fastest
rotation. When a craft comes out normal quality all the same, the run fetches new materials and tries again;
after two tries it asks you, since gear that can't fill the quality bar won't do better next time (food,
medicine or better gear help). The game itself says to discard the normal-quality ones: they serve no purpose.

### Where do the crystals for crafting dailies come from?

From your bags, then your retainers, then gathering. A quest the crystals still don't cover is left out, with
the reason. The game only says how many crafts a daily asks for once it's accepted, so the check assumes up
to 4.

### Why won't the run do the shooting and bow minigames?

The only known way to automate them fakes the minigame's result to the game, and Provenance doesn't fake
results. The Namazu's bow quest and the Kojin, Ananta and Pixies snipes are marked "do it yourself", with that
reason, and not accepted. The two rank quests with a minigame, the Kojin's "Under Wraps" and the Namazu's "Out
of the Frypan", are left to you too.

### Why are the Dwarves' cannon dailies "do it yourself"?

"Demolition Demo" and "Substitute Tester" fire a cannon that has to be aimed at each target, which the run
can't do yet. They're "do it yourself" for now.

### Why are some emote dailies "do it yourself"?

In nine dailies the emote goes to people or things the quest's data doesn't name; it only points at an area or
an object. Emotes are public, so the run only emotes at someone the quest names, and leaves these to you for
now: the Moogles' "The Moogle Motivator", the Yok Huy's "Romanced by the Stone", the Kobolds' "Hells Have No
Fury", the Vanu Vanu's "Dance Commander", "Electric Gunduloo" and "Wildwort and Sundrop", the Kojin's "You Have
the Rite", the Ananta's "When Feathers Fly" and the Arkasodara's "Blood from a Stonemason". Phrases for `/say`
are different: when a step points at a place, the run goes there and says the phrase once.

### Why are the Sylphs' stealth dailies "do it yourself"?

"Now You See Me", "Waterbringer" and "Mist Opportunities" are done while a sylph's spell keeps you unseen,
before it runs out; blooms on the way make it last longer. The run can't do that yet, so they're "do it
yourself" for now.

### Why are the FATE dailies left out?

The nine ARR FATE dailies wait on a named FATE spawning, sometimes only after other FATEs, which can take a
long time. They're marked "do it yourself" and not accepted.

### Why is the Ixal's "Deliverance" left out?

It has a quota system of its own, so it's marked "do it yourself" and not accepted.

### Which Ixal dailies does the run do?

The crafting ones and, new and still being tested, the ones with a fight and the ones with a password to
`/say`. Nine have a step for a Miner, Botanist or Fisher partway through; the run doesn't change to a gatherer
inside a quest yet, so those are "do it yourself" for now, whatever else they ask. "Deliverance" is left out
too.

### Where does the Qitari run land for daily quests?

At Qhoterl Pasol's camp, the run lands clear of the table and approaches the giver on foot. For *Mother's Recipe*, the miner checks known Splendid Ant Egg spots before searching the centre of the quest marker. If one spot is empty or the path to it fails, it tries another.

### Can Tribes gather in Elysion for the Omicrons?

Yes. When *Sold Out* sends you to Elysion, Provenance's own navigation maps the settlement stage you've unlocked. Once the gathering grounds are open, it can find a route to the nodes and back to the A-4 Research portal.

### Why doesn't it take gatherer dailies as Fisher?

The game data has no fishing spot or bait for those quest fish. Gatherer dailies are taken as Miner or
Botanist instead.

### Why does the Levelling goal skip my lowest combat job?

*Levelling* only takes a battle quest on a job at least 5 levels above the quest's level, and picks the
lowest such job that Provenance has a combo for and that has a saved gearset (the job you're on needs none).
Between jobs of the same level the *Monster drops* job comes first, then the better-geared one. The basic combo
has little healing, and ARR society quests aren't level-synced, so the extra levels make the fights safer.
When no job is that far above, the quest goes to the job it's fought on under the other goals.

### Does the run unlock societies or do rank quests?

Unlock quests: a locked society's card shows **Unlock <society>**. Press it and the run plays the society's
unlock quests one after the other: it travels to each giver, puts on a class that qualifies, accepts the quest,
plays it to the hand-in, and finishes once the society shows a rank. A quest already in your journal goes on
where it is. The button is greyed, with the reason under it, when the next quest can't be played: a quest
outside the chain isn't done yet (it names the quest, whether it's main scenario, its giver, where, and the class
and level it needs; Provenance never plays those), none of your classes qualifies, the game data doesn't say
where it starts, or it has a step Provenance doesn't do. Staying unseen under a spell is always yours; solo
duties, escorts, minigames, carrying something in both arms and a step for another class partway through are
yours for now, as is a /say line when you've chosen to leave those out. When only a later quest of the chain
can't be played, the button still works and says so under it: the run plays up to that quest, then stops with
the reason. Anything it doesn't know pauses the run with the reason; **Resume** tries the quest again (three
starts per quest a run), and after **Stop** the button starts again from the first quest not done. Being
knocked out pauses it too: the fight isn't tried again until you press **Resume**. The Run page's compact view
lists the quests (done, now, planned, or yours with the reason) and the class.

Rank quests: with **Pause for rank quests** on, the run pauses when a daily fills a society's bar. If
Provenance has been checked on that rank quest, **Play the rank quest** appears next to **Travel to the rank
quest**. Only when you press it does the run travel to the giver, put on a class that qualifies, accept the
quest, play it to the hand-in, wait for the new rank, and plan the day again. Before the Qitari's 4th, 5th and
6th rank quests you pick one of the two stela quests, each with its own button. It never starts a quest on its
own, and it stops to ask at anything it doesn't know: a question, a window it doesn't expect, a cutscene choice,
an accept that takes longer than 90 seconds or three talks, or a quest that takes more than 45 minutes. You can
start a quest three times a run at most. If you're knocked out during one, it's left to you and the run goes
on with the dailies.

Provenance plays 75 of them: each society's last rank quest, the crafting and gathering hand-ins, and the
open-world fights and quest mounts. The others are yours, and the button stays greyed with the reason: the
three with a solo duty (Kojin, Ananta, Pixies; Provenance never enters a duty), the two minigames, the ones
where someone walks along with you, the Sylphs' stealth quest, the ones in a zone only the quest uses
(Kobolds, Sahagin, a Pixie quest, the Omicrons), the Vanu Vanu's dance, and any it hasn't been checked on yet.
The intersocietal quests for the "Allied" rank are planned.

### Can I keep some allowances for myself?

Tick only the societies the run should do (*Include in the run*, in each society's opened row). It takes up to
3 quests from each giver of a ticked society, within the 12 allowances a day, so ticking fewer leaves the rest
for you; there's no separate setting for it.

### Will it say things in public chat?

Some quests ask you to `/say` a phrase. The run says the quest's own phrase once; if the game doesn't take it,
the run hands that step to you. *Leave out quests that /say in public* (off to start) skips those quests
altogether. Emotes get one more try after 15 seconds when nothing changed.

### Which reward does the run choose when a society quest offers several?

Under **Expeditions → Tribes → Options**, use **Preferred materia** to choose a kind such as Battledance.
The run takes your preferred kind whenever it is offered, at any grade. If it is missing, or you leave the
setting on **Automatic**, the usual priorities apply.

Automatic favours materia for Critical Hit, CP or GP. Its next choices are Direct Hit, Determination, Craftsmanship,
Control, Gathering and Perception. When every option is specialist materia, it favours Skill Speed or Spell Speed.
Between equally preferred materia it takes the first one shown, whatever its grade.

When a mixed selection offers none of the commonly used materia, the run takes the largest sack of gil on offer.
If there is no sack, it picks the item a vendor would pay the most for. Guaranteed quest gil is paid alongside
the chosen item.

### My tomestones are at the cap. Does the run stop at every hand-in?

The game warns before a hand-in whose rewards you can't all receive. The run answers that warning itself only
when the reward lost is reputation (a society's bar is full). With *Hand in even when tomestones would be lost*
(off to start) it also accepts the loss of Allagan Tomestones. *Hand in at full reputation even when Company
Seals would be lost* (off to start) allows seals only if the daily is at its report and the warning also lists
Reputation as lost. Mixed warnings must meet the conditions for both currencies. An unrecognised reward always
needs your decision.

### What do the bug report options on the Tribes page do?

A held reward warning is logged with the rewards it lists. Other held questions appear by their quest text when it matches the game data.

With *Note what the run would do while I do society quests myself (for bug reports)*, while you do a society
quest by hand and no Provenance run is going, the debug log notes what the run would do, with no player names.
Bug reports carry it, which helps check the run before it acts on a quest. It's on to start, and only active
once you've opened the Tribes page.

## Safety & bug reports

### What does the Tripwire do?

While a run, the Cosmic loop, the delivery run or the Tribes run works, it stops everything at once, even a
craft under way, and the chat says why. It goes off when the character is moved with nothing to explain it (a
game master can summon a character, for example) or a game master is around, and, if you turn them on, when a
player appears close by or a hidden player is close by. Your own teleports, Provenance's own trips, walking or
flying across the border into the next zone and your party never count; it's under Settings, Security.

### What does a Tripwire stop record?

Your in-game chat can show the player's name. New debug logs and bug reports record the reason for the stop
and how far away the player was. Older logs can contain a name and world in an encoded reference.

### Which plugins get in Provenance's way?

Plugins that click through the game's windows or play the character by themselves. Provenance takes care of
these itself:

- YesAlready and TextAdvance are paused while a run is going, and carry on as soon as it pauses, finishes or
  stops. That's *Pause YesAlready and TextAdvance while a run is going* (Settings, Security; on to start).
  Their own settings stay as they are. With it off, YesAlready is still paused while custom deliveries are
  handed in.
- AutoHook is switched off while a run fishes (it would hook the fish and keep or throw back collectables
  itself) and switched back on afterwards, also after a crash (at the next start). If it can't be switched
  off, or you switch it on again while the run fishes, the run stops, and it's left as you set it.
- AutoRetainer is held back while a run is going (its Multi Mode and bell features would take the character
  away), and let go when the run pauses, finishes or stops.
- Questionable, GatherBuddy Reborn's auto-gather and Artisan's lists and Endurance mode can't be paused from
  outside. A run won't start while one of them is at work, and a run under way stops when one starts: two
  plugins can't drive the character at once.

The Security page shows what each of them is doing, and the run pages warn while one of them is in the way.

Turn these off yourself while a run is going:

- Pandora's Box: the features that act by themselves, such as filling in hand-overs, mounting up and
  interacting with things.
- Artisan: its automatic action mode. Provenance crafts by itself.
- Rotation plugins' autorotation, and BossMod's AI.
- Any other automation for the same content, such as another plugin for Cosmic Exploration missions, custom
  deliveries or allied society quests.

Plugins that only show things, and teleport plugins, are fine.

### What's in a bug report, and how do I send one?

*Copy bug report* (Settings, General) or `/prov bugreport` copies what Provenance knows right now: settings,
the order and its plan, what the run is doing and its log, the debug log of the current and the previous run,
nearby gathering nodes, your zone, position and levels, and the plugins loaded. There's no character name,
world or retainer names in it. *Open on GitHub* copies it too and opens a new bug report with the plugin and
version filled in; paste the report into it.

The copy is compressed: a line saying which version it's from, then one long block of letters, about seven
times shorter than the plain text and with nothing left out. Paste all of it. It isn't encrypted or secret:
the developer unpacks it to read it, and anyone with the same unpacking step could too.

### Does Provenance send anything over the internet?

Only when you import a Teamcraft list by its link: it downloads the list from Teamcraft's public database.
Bug reports go to the clipboard for you to post yourself, and everything a run learns (node positions, places
to stand, rotations, timings) stays on your PC.

### What happens when I'm knocked out, a duty pops or the bags fill up?

After a knock-out the run accepts a raise or returns to the home point and carries on, up to the *Knock-outs*
limit (3 to start); a duty pauses the run until it ends; and the run stops at 2 free inventory slots (*Free
slots*). When you teleport away yourself or are summoned to another zone while a run is on a trip, the run stops
and says so: it doesn't pay for a teleport back. Every stop shows a notification and a chat line. These limits are under Settings, Security, with gil
and time limits for a run.
