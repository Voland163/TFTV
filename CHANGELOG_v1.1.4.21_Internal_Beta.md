# TFTV v1.1.4.21 — Internal Beta 20261126

Changes since the last internal beta, **v1.1.4.20** (Internal Beta 20261125).

This is an internal test build. It fixes simultaneous-move problems found in playtesting, adds a long 25 s freeze fix and a VIP fix, tunes several AI behaviours, and shows Pandoran research in the enemy info. It also carries two diagnostic loggers. Only the "can only move backwards" fix and the HUD/move-menu fixes have been confirmed in play; everything else is untested.

## Installing over v1.1.4.20

Replace `TFTV.dll` and `meta.json`, and this one asset file:

- `Assets/Localization/TFTV_AbilitiesEffectsStatusesTactical_Localization.csv` (6 new English lines for the Pandoran research info)

TFTV settings are not reset by this version. The Tactical Tempo settings file (`TFTV_TacticalTempo.json`) gets two new entries with their defaults the first time the game runs: `AIThinkBudgetMs` (25) and `AIProfiler` (on). Neither is on the options tab yet.

## What to send back

`TFTV.log` (in the TestMod/TFTV folder) and `Player.log` after tactical missions. Most useful this time:

- missions with many enemies, especially high-AP ones (frenzied Anu, high ranks): the new `[AI profile]` lines show where AI turn time goes;
- any melee riposte (an Anu with the electric tentacle torso that you shoot from close range);
- the Mr. Spark, Felipe, Calendar or Helena rescue missions, played until the enemy is losing.

---

## Simultaneous moves (Tactical Tempo)

**Fixed: a soldier could only move backwards after a simultaneous move** (confirmed in play)
- After a 2 AP simultaneous move, the soldier's remaining move area was still the one around its starting tile, so it could step back but not on.
- Cause: the interface kept asking for the walker's move area while it walked, and the game cached the answer mid-walk. A walking soldier now has no move area until it arrives; it is worked out afresh from where it stands.

**Fixed: HUD blink and a clickable MOVE button over the destination** (confirmed in play)
- The MOVE menu that the first click opens over the destination tile is now closed as the walk starts, and click menus are ignored for a soldier that is still walking.
- When the selected soldier arrives, its selection is refreshed in place where possible instead of going through the waiting state that hid the HUD for a moment.

**Move camera: less rotation**
- The follow camera now steers by the smoothed direction of travel (blended toward the destination) instead of the soldier's facing, turns at most 55° per second, and starts from the game camera's angle. A soldier walking toward the camera is filmed from a three-quarter side angle rather than the camera swinging round.

**Bullet camera**
- Shots under 8 m are no longer followed (point-blank cuts in and out were jarring); TFTV.log: `bullet shot skipped: <N> m is too short to follow`.
- The camera rides on the side of the bullet the game camera is on, and keeps that side at impact.

**Idles stay frozen through the whole attack**
- With "Freeze idles while aiming" on, everyone came back to life the moment the shot was confirmed (Tritons starting to move as the Armadillo opened fire). Idles now stay frozen until the attack is over. A unit is let go at once if it is hit, dies, moves or starts an action of its own (return fire).
- TFTV.log (debug log on): `idles held through <unit>'s attack`, then `idles released (attack over)`.

**Faster AI turns: more thinking time while nothing moves**
- The game lets the AI think 10 ms per frame. In a mission with a dozen frenzied Anu, AI turns took about 3 minutes, more than half of it units deciding, and the AI computed for less than half of that time.
- During AI turns the budget is now 25 ms per frame whenever no unit is walking and the action camera is idle, and stays at 10 ms otherwise, so walking stays smooth. Expect AI decisions to take roughly half as long, with a lower frame rate while the AI thinks. Set `AIThinkBudgetMs` to 0 for the old behaviour.

## Fixes

**Fixed: a melee riposte could freeze the game for about 25 seconds**
- An Anu with the electric tentacle torso answered an Armadillo burst with its tentacle; its animation never started and the game waited out three animation timeouts before going on.
- Cause (base game): hits taken during return-fire slow motion are held back and play when it ends, which is the moment the riposte starts. The held hurt reaction replaced the riposte animation a frame in, so the riposte never sent its hit and end signals.
- A unit's hurt reaction is now skipped while it is running its own melee attack, as the game already does once the attack animation has started. TFTV.log: `[BashReaction] <unit>'s hurt reaction skipped: it is running <ability>`.

**Fixed: the enemy shot the VIP in rescue missions**
- In the Mr. Spark mission, an Anu shotgunner shot Mr. Spark on turn 6.
- Cause (base game rule): a faction that is losing turns hostile to the mission's "environment" side, which in these missions is where TFTV keeps the VIP until he is convinced. Player.log showed `Anu became enemy with Neutral` a second before the shot.
- In the VIP rescue missions (Spark, Felipe, Calendar, Helena) this no longer happens while the VIP is still waiting on that side. At mission start and on load, any side that is already hostile to it is made neutral again (this also repairs saves made after the switch). Once convinced, the VIP joins Phoenix and is a target like any soldier.
- TFTV.log: `[RescueVIP] <faction> is losing but stays off <faction>: the VIP is on it`, and `[RescueVIP] <faction> set neutral to the VIP's faction ...` at start/load.

## AI

**Crabmen (and other melee units) no longer dither**
- An Arthron kept walking back and forth between the same spots. Its walking-distance advance now ignores spots it already stood on this turn, and a unit that has already moved must get at least 1 m closer by walking for another advance to count. When most of its path checks find no path, a spot is no longer assumed reachable.

**Rescuees and haven defenders don't take a new position after shooting**
- An Anu priest shot, then walked to a new position and fell back. A unit that has shot this turn no longer looks for a new firing position.

**Instil Frenzy needs at least 2 allies in range**
- A priest cast frenzy for a single ally. The AI now casts it only when at least 2 allies who aren't frenzied yet are in range.

**Bottle test: big units weigh less in the starting force**
- An Acheron's HP made up a quarter of the Pandoran starting strength. Each unit now counts as the square root of its max HP, times its share of health left: in the playtest, the Acheron's share went from 24% to 16%.
- Saves made during a mission with the old measure take their starting strength from the units on the map when loaded. TFTV.log: `[Bottle] <faction>: save from before unit worth; starting strength taken from the units on the map now (<N>)`.

## Interface

**Pandoran info shows autopsy and vivisection**
- Hover tooltip: AUTOPSY and VIVISECTION rows (DONE / NOT DONE) after Accuracy.
- Full info screen: a PANDORAN RESEARCH entry at the top of the abilities list, with both states.
- Types that can't be vivisected (eggs, sentinels, spawnery, nodes) show only the autopsy row; their info entry says so. Shown with or without Harsh Attrition, for Pandorans only (not Umbras). English only for now.

## Diagnostics in this build

- `[AI profile]`: after every AI decision, its wall time, frame rate, actual AI computing time and where it went (per AI action, per scoring check, per spot generator); a summary after each AI turn. Switch off with `AIProfiler: false` in `TFTV_TacticalTempo.json`.
- `[BashProbe]`: for every melee attack (and riposte), the animation picked and a short trace of the animator. Kept to confirm the riposte fix; it will be removed.

## Known and untested

- Untested: the riposte fix, the VIP fix, idles held through attacks, the AI thinking budget, the move/bullet camera changes, the AI changes and the Pandoran research info.
- The AI thinking budget lowers the frame rate while the AI thinks with nothing moving. Tell us if that feels bad.
- Player.log may show `Collection was modified` from `TacticalPathRequest.Calculate`: the game's background move-range precalculation collided with a walking AI unit. Its result is thrown away and recalculated; harmless.
