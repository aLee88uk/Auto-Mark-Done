AUTO TRACKER  -  extension for "All Map Markers" (Red Dead Redemption 2, PC)
==========================================================================

Marks All Map Markers pins as DONE for you, exactly as if you had marked them in the map. It reads the game itself (pickup events,
the game's collectable lists, world props) instead of a key you hold, and it falls back to a manual key for the few things the
game does not expose. It has three parts:

  LIVE TRACKING  marks pins live while you play (pickups, proximity, skinning, carrying a fish on your horse ...).
  CATCH UP    at load, marks the pins of collectables you ALREADY had before you installed the mod, from anywhere, no walking.
  CLEAN UP    the reverse: clears pins that are marked done although the game says you do not have that collectable in this save.

HOW EACH KIND OF PIN IS DETECTED
  Items / Loot / Weapons (pin categories Item, Loot, Weapon)
      The game's own "item picked up", "loot complete" and "ambient pickup" events. When one fires, the nearest unmarked
      pin is marked: Loot within eventRadius (3 m), Item pins within itemRadius (10 m, hats, gems and the like sit away from
      their pin), Weapon pins within weaponRadius (6 m). Loot the item normally.
      Hats and masks: picking one up (or putting it on) near an unmarked hat or mask pin marks it (12 m, the Pig Mask 25 m).
      Black Merino Sheep, Shark Tooth Trinket, Frank Heck book and a few weapons are recognised by their item hash wherever you
      stand (up to 80 m), and the sheep's gold ring is also caught when it lands in the satchel (a carried carcass is looted
      without a pickup event).
      Catch Up marks the Items and Weapons the save can show: books, trinkets, the shell, the compass, the sheep ring that are
      still in the satchel, and the Viking Hatchet, Civil War Knife, Hunter Hatchet and Broken Pirate Sword if you own them.
      Clean Up now covers these too whenever it is on (the per-category Clean Up rows were removed from the F11 menu). A sold
      item is gone too, so its pin gets unmarked; switch Clean Up off, or mark it again with K, if that is not wanted.

  F11 menu extras: UI size row (small / medium / large, live), mouse wheel scrolls the category list, and bulk results
      (catch up, clean up, spoiler proof) show ONE notification; press F7 (ReportKey in the ini) for the full report window.
      Not detected, mark them yourself with K: Dutch's Speech Notes, Molly's Poem, and weapons locked behind missions.

  Treasure, Graves, Hunting Requests (eventCategories=15,16,24)
      Same pickup events, with a wider search (collectRadius, 6 m). Hunting Requests start switched OFF in the menu.

  Cigarette Cards (144)                                  Live Tracking + Catch Up + Clean Up
      The game lists all 144 cards, 12 sets of 12, and says which are found. Set + card number identifies the pin exactly
      ("<set> - Card N"), so at load every card you already own is marked, and a new card is marked the moment you pick it up.

  Dinosaur Bones (30)                                    Live Tracking + Catch Up + Clean Up
      The game's bone list is not in the map's order, so the 30 item-to-pin pairs were learned by collecting every bone on a fresh
      save and are built into the mod. At load every bone you already found is marked; new ones are marked on pickup.
      (If you ever collect a bone the table does not know, the mod learns it and saves it to AutoMarkDone\bones_learned.txt.)

  Rock Carvings                                          Live Tracking + Catch Up + Clean Up
      The game gives each carving's coordinates, so every found carving is matched to its pin and marked (the match must be
      within catchupRadius = 10 m and be the pin's closest carving, otherwise it is only logged).

  Legendary Fish                                         Live Tracking + Catch Up + Clean Up
      The game's item order equals the challenge list order, so each fish the game counts is matched to its pin by name: marked at
      load, and marked straight away once you carry a new one on your horse (you do not have to mail it). If you lose the fish
      afterwards the game stops counting it, and Clean Up unmarks the pin again (on load, or when Clean Up is switched on).
      Legendary Northern Pike is not in the game's list, so that pin uses the manual key and is never unmarked.

  Dreamcatchers                                          Live Tracking + Catch Up + Clean Up
      The game records each dreamcatcher you inspect in your save. The script reads that record: a pin is marked when you inspect
      its dreamcatcher, and the ones you inspected before installing the mod are marked at load. Turn the live marking off with
      dreamcatcherAuto=false.

  Bounty Posters                                         Live Tracking + Catch Up + Clean Up
      A pin is marked when you PICK UP the poster. Bounties already picked up or completed are marked at load.
      Benedict Allbright is not covered; use the manual key. Turn off the live marking with bountyAuto=false.

  Hunting Requests                                       Live Tracking + Catch Up + Clean Up
      A pin is marked when you TAKE the request (pin "Hunting Request 3" is the third one). Turn off the live marking with
      huntingAuto=false.

  Graves                                                 Live Tracking + Catch Up + Clean Up
      A grave is marked when you pay your respects at it; graves already visited are marked at load. Turn off the live marking
      with graveAuto=false.

  Treasure Hunts                                         Live Tracking + Catch Up + Clean Up
      The six multi-stage hunts (22 pins): a stage is marked when you loot it. Turn off the live marking with treasureAuto=false.
      TREASURE HUNT switch (F11, off by default): shows only the next stage of each hunt and marks all its other stages done.
      Switching it off brings back the later stages. Single treasures (Gold Bar, Otis Miller, Reed Cottage, Money Lending) are
      not affected.

  Legendary Animals                                      Live Tracking + Catch Up + Clean Up
      The game saves a record for each legendary animal once it is dead: animals you already killed are marked at load.
      While playing it is also marked when you SKIN the animal: after the skin the game flags the carcass as fully looted, and a legendary animal reports
      "rarity 2" where an ordinary animal of the same species reports 0. A fully looted carcass with rarity 2 and a species model
      marks that species' legendary pin when the pin is within 350 m of the body. Each carcass marks only once. Ordinary animals
      are never marked.

  Points of Interest                                     Live Tracking + Catch Up + Clean Up
      For 48 of the 51 places the game records that you examined them: the pin is marked when you do, and places you examined
      before installing the mod are marked at load.
      Mysterious Hill Home, Stilt Shack and The Loft have no such record: a pin is marked when Arthur's journal gets a new entry
      while you are within journalRadius (30 m). Turn live marking off with journalAuto=false.

  Item Requests                                          Live Tracking + Catch Up + Clean Up
      The 9 camp requests that have a pin. A pin is marked when you hand the item over, and requests handed over before
      installing the mod are marked at load. An item already in your satchel also counts, at load and when you pick it up.
      Lenny's watch and Tilly's necklace are common valuables: any one in your satchel counts at load, but while playing
      only one you pick up within 10 m of the pin does.
      Turn off the live marking with itemRequestAuto=false.

  Spoiler Proof                                          F11: "Spoiler Proof - by chapter" (on by default)
      Follows the chapter of your story. Missions, side missions, camp jobs and item requests of LATER chapters are set to
      "Later"; missions, side missions and camp jobs of EARLIER chapters are marked done (missed ones too). Item requests are
      never completed by chapter, so the ones you have not done stay visible. It updates when the chapter changes.
      Inside the CURRENT chapter, finished missions are marked done, the missions the game itself has made available (the ones
      with a blip on the map, or being played) stay visible, and the rest of the chapter's missions and side missions are set to
      "Later". Camp jobs
      that a mission opens (Hunting, Home Robbery, Fishing, Rustling, loansharking debts) stay on Later until that mission is done; the
      others are open from the start of the chapter. It updates a few seconds after a mission opens or ends, and waits while one is being
      played. Missions are recognised by their English titles. 
      Accuracy: missions and side missions follow the game's own records and map blips, so they stay in step with your save.
      Camp jobs are only an approximation: the game keeps no per-job record the mod can read and opens them with many conditions,
      so the mod only holds a few back until one mission is done and never marks a camp job as completed. Expect some camp
      jobs to show before the game offers them, or that you have already done.Switching
      it off takes back only the marks it made. In the map mod, hide "Later" pins so they do not show.
      While it is on, item request notifications say only "Found a requested item", without the name.

  Exotic orchids                                         F11: "Orchids - Later while regrowing"
      Orchids grow back, so a picked one is not marked done: its pin is set to Later (silently) once nothing is left to pick
      there, and Later is removed when the game lets the plant grow again. The mod reads the game's own list of picked plants,
      so there is no timer and the computer clock is not used; it also follows whichever save you load. The game's rule is
      3 in-game months, or sooner if the entry drops out of its 500-spot list as you travel.
      Pins you set to Later yourself are left alone. Gator Egg / Rare Bird territory pins are not handled.

  Shacks
      Stay within shackRadius (10 m) of a shack pin for shackHold (10 s) and it is marked. Leaving the radius resets the timer.
      Works on foot or on horseback. Turn off with shackAuto=false or the Shack switch in the menu.

  Anything else (Camps, Hideouts ...)
      Manual key (default K): marks the nearest unmarked pin. Collectible categories and dreamcatchers are matched against the real
      object first, so the offset pins still work. Press K again while the notification is showing (5 s) to UNDO the last marking,
      auto-marked ones included. If All Map Markers' own map is open, K is left to that mod (it marks the pin you selected).
      Controller: click both sticks (LS + RS) does the same as K, undo included. Works with or without Steam Input (XInput plus the
      game's own pad controls). Change it with the 'Controller combo' row in the F11 menu or manualPad= in the ini (A B X Y LB RB LT RT
      LS RS Up Down Left Right Back Start joined with +; L1/R1/L2/R2/L3/R3/Cross/Circle/Square/Triangle also work; empty = off).

CLEAN UP  (cards, bones, rock carvings, legendary fish, dreamcatchers, points of interest, bounty posters, hunting requests, graves, treasures, legendary animals, item requests)
  The map mod keeps ONE done list for every save. If you load an older save, or start a new one, pins you marked on another save stay
  marked. Clean Up compares each pin it can verify exactly with what the game says about THIS save and finds the ones that do not
  belong. It never touches anything it cannot verify.
    - report (default): you get a notification such as "3 bone pins completed on the map but not in this save"
      and a reminder to switch Clean Up on. Nothing is changed.
    - on: those pins are cleared and the notification says how many were unmarked.
  Switch it with the "Clean Up" row in the F11 menu (the ini value eraserReverse=off|report|unmark is the starting point, the menu
  choice is remembered). Turning it on (or turning a category on) runs the check immediately.
  Warning: do NOT leave it on while you play a throw-away or fresh save, because it would clear marks made on your real save.
  Note: the game counts a legendary fish once you carry it on your horse and stops counting it if you lose it, so a fish you
  marked by hand but do not have (lost, or never caught) is cleared.

THE MENU  (F11, key set by toggleKey; Esc or F11 closes it)
  Left panel, categories: "Select all categories", the category groups and every pin category, each with its done / total count.
  Right panel, settings (click, or Up/Down + Enter / Space). The three features switch on and off independently:
      Live Tracking      marks pins as you play.
      Catch Up           marks what your save has already done (at load, and when you switch it on).
      Clean Up           the switch described above, with thirteen indented switches under it: Cards, Bones, Rock carvings,
                         Legendary fish, Points of Interest, Dreamcatchers, Bounty posters, Hunting requests, Graves, Treasures, Legendary animals, Item requests, Items and weapons (they grey out while Clean Up is off).
      Treasure Hunt      earlier stages are completed, the next one stays active, and
                         the ones after it are set to "Later" (the mod's L key). After you
                         finish a stage, a second message says the next one is on the map.
      Spoiler Proof      later chapters set to "Later", earlier ones completed (see above).
      Manual mark key    allows or blocks the manual key.
      On foot only       auto marking of pickups ignores you while you are on a horse.
      Notifications      the on-screen "Completed" and Catch Up messages.
  Left/Right jump between the panels; PgUp/PgDn scroll the category list.
  Your choices are saved in AutoMarkDone.state and win over the matching ini values. Delete AutoMarkDone.state to reset them.

NOTIFICATIONS
  Every automatic mark shows "Completed: <name>". Marks made when the game loads are shown together, e.g. "Already completed (35): Cigarette Card x35",
  with separate boxes for Clean Up reports.

It does NOT modify All Map Markers; it only talks to it while the game is running.

REQUIREMENTS
  - All Map Markers v5 (AllMapMarkers.asi, build 2c)  - the live link checks the build and falls back
    to editing settings.json (applies after a restart) if the mod is a different version.
  - ScriptHook RDR2 V2 + ScriptHookRDR .NET (ScriptHookRDRDotNet.asi / ScriptHookRDRNetAPI.dll)

INSTALL
  Copy the "scripts" folder from this package into your RDR2 folder (next to RDR2.exe), merge if it exists:
      Red Dead Redemption 2\scripts\AutoMarkDone.dll
      Red Dead Redemption 2\scripts\AutoMarkDone\pins.csv
      Red Dead Redemption 2\scripts\AutoMarkDone\AutoMarkDone.ini
  Start the game. Check scripts\AutoMarkDone\AutoMarkDone.log - it should say "matched 1335 of 1335".
  Uninstall: delete AutoMarkDone.dll and the AutoMarkDone folder.
  Updating: replace AutoMarkDone.dll; keep your AutoMarkDone.ini (new settings are optional, the defaults apply) and AutoMarkDone.state.

TUNING  (AutoMarkDone.ini)  eventRadius, itemRadius, weaponRadius, eventCategories, collectRadius, catchupRadius, shackAuto / shackRadius / shackHold,
  journalAuto / journalRadius, dreamcatcherAuto, bountyAuto, huntingAuto, graveAuto, treasureAuto, itemRequestAuto, onFootOnly, notify, eraserReverse, manualKeys, manualPad, manualRadius, panel size/scale.
  Press Insert in game to reload scripts after editing.
  Logging is quiet by default; for troubleshooting set logEvents (pickup events) to true.

source\AutoMarkDone.cs is the full source (C#, builds with csc against ScriptHookRDRNetAPI.dll).
Pin coordinates come from All Map Markers' own data (pins.csv).
