# TFTV v1.1.4.19 — Internal Beta 20261124

Changes since the last internal beta, **v1.1.4.18** (Internal Beta 20261122).

This is an internal test build. The TFTV options tab and Tactical Tempo were tried in a short session on the title screen and in one tactical mission. Nothing else in this build has been playtested. New player-facing text is in English only.

## Installing over v1.1.4.18

Replace `TFTV.dll` and `meta.json`, and copy these changed assets:
- `Assets/Localization/TFTV_Options_Localization.csv`
- `Assets/Localization/TFTV_AbilitiesEffectsStatusesTactical_Localization.csv`

TFTV settings are not reset by this version. Tactical Tempo keeps its settings in a new file of its own, `TFTV_TacticalTempo.json`, next to the game's other settings files.

If you tried the separate Tactical Tempo test mod, remove it from your `Mods` folder first. It is now part of TFTV, and running both would apply every change twice.

## What to send back

`TFTV.log` (in the TestMod/TFTV folder) and `Player.log` after tactical missions. For Tactical Tempo, turn on **TFTV → TACTICAL TEMPO → TACTICAL TEMPO: DEBUG LOG** in the options first: the logs then record every simultaneous move, frozen idle and camera decision. Its lines are tagged `[TacticalTempo]`.

---

## TFTV options in the game's Options screen

**A new TFTV tab in Options**
- The Options screen (from the title screen, and from the pause menu in geoscape and tactical) has a new **TFTV** tab after INTERFACE. Settings no longer have to be changed from the title screen's mod settings.
- It opens on a summary: a **RESTORE DEFAULTS** button (it asks first) and a list of every setting that differs from its default.
- Pages: **ALL**, **TACTICAL**, **CAMPAIGN**, **INTERFACE**, **TACTICAL TEMPO** and **CHEATS**. Pointing at a setting shows what it does at the bottom of the panel.
- Changes are saved and take effect at once. Trading, limited raiding, hand grenade scatter and equip before ambush re-apply their game data straight away; turning on a cheat shows the usual warning.
- Settings that are fixed for a campaign (tactical difficulty, disable tactical saves) stay on the new game screen, and the debug setting stays in the title screen's mod settings.
- Works with a controller: the stick reaches the TFTV tab, the bumpers cycle into it, and the list scrolls with the cursor.
- TFTV.log: `[TFTV options tab] built: ...` when the options screen is set up, and `[TFTV options tab] <setting> set to <value>` for every change.

## Tactical Tempo (new, all on by default)

Every part can be switched off on the TFTV → TACTICAL TEMPO page.

**Simultaneous moves**
- A move order no longer locks the screen: you can select and move other soldiers while one is still walking.
- Shots, abilities, the inventory, saving and the options menu still wait until everyone has arrived. A walking soldier can't be given another order until it arrives, and the camera no longer chases a walking soldier while you pick the next one.
- If a walker is spotted and an enemy takes an overwatch shot, every walker pauses until it is resolved.

**Simultaneous AI moves**
- Enemy and allied AI units start plain moves without waiting for the previous unit to arrive. Shots, abilities and move-and-attack actions still wait for every walking unit. The AI doesn't pick a spot another unit is already walking to.
- TFTV.log, at the end of each AI turn: `AI turn <faction>: N moves started without waiting, ... estimated S s saved`.

**Action camera**
- Follow moves (35% of moves of 6 m or more): the camera follows the soldier from behind. The screen waits for that move, as in the base game.
- Follow bullets (30% of your shots): when a bullet will hit or land close to the target, the camera follows it in slow motion to the impact.
- Space, Escape or right-click skips a shot. Chances, distances, flight time, enemy shots and hiding the interface can be changed on the TACTICAL TEMPO page.

**Idles frozen while aiming**
- When you pick an attack, every other unit snaps to the start of its idle animation and holds still until you fire or cancel, so you can't time a shot for an enemy's idle sway.
- **Let hurt reactions finish:** a unit that was just hit plays its hurt animation out before it freezes. Your next attack can't be fired until every hurt animation has finished (clicking does nothing until then).

## Enemy AI

**Human enemies pick up gear visibly**
- Picking a weapon or magazine off the floor now plays the pick-up animation and shows "PICKED UP <item>" over the unit when you can see it.

**Heavies return fire with their machine gun**
- Units with a return-fire ability switch back to a non-explosive gun after each action, instead of keeping the rocket pack selected.

**No more explosives into their own feet**
- The AI no longer fires an explosive when it stands inside the blast (plus 1 m).

**Worms attack next to each other**
- Worms and eggs no longer stop a nearby worm from blasting, so worms dropped next to each other attack instead of wandering around.

## Interface

**Health bars**
- Health bars wait for their important popups like the base game (7 s each). The safeguard now only closes a bar whose popup outlived its time; TFTV.log marks those `[Healthbar] ... STUCK` / `OVERDUE`.

## Known and untested

- Simultaneous AI moves only overlap plain moves, which are a minority of AI actions, so the time saved per AI turn is small so far. Send the `AI turn` log lines.
- A refused attack during a hurt reaction gives no message on screen; the click simply does nothing until the reaction ends.
- The TFTV tab has only been tried briefly from the title screen. Tell us if anything looks wrong in it from the geoscape or tactical pause menu, especially with a controller.
- Restore Defaults resets every setting in the tab, cheats and Tactical Tempo included.
