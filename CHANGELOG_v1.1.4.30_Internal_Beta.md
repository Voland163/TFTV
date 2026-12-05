# TFTV v1.1.4.30 — Internal Beta 20261205

Changes since the last internal beta, **v1.1.4.29** (Internal Beta 20261202).

This internal test build:

- stops shots and free aim from passing through the joints of stalagmite pillars and similar props;
- makes hidden Acherons untargetable through walls;
- makes hostile factions ignore paralysed Pandorans and the AI deprioritise stunned or heavily paralysed targets;
- fixes an enemy turn that waited 45 s on a path error;
- fixes a slow decision by distant melee units;
- stops ambushers waiting by loot crates;
- fixes the research bonus of the Bionics Lab and of assigned personnel;
- pauses the game the moment a research completes;
- corrects two texts.

The pillar, Acheron and Bionics Lab fixes have been playtested.

## Installing over v1.1.4.29

Replace `TFTV.dll` and `meta.json`, and these files:

- `Assets/Localization/TFTV_AircraftRework_Localization.csv`
- `Assets/Localization/TFTV_BaseReworkPersonnel_Localization.csv`

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` from:

- missions on Pandoran maps with stalagmites, lairs and citadels, especially Acherons behind walls;
- haven defences against Pandorans where you paralyse or stun enemies;
- a geoscape session where research completes at speed 2 or 3.

New log lines to look for: `[SeamFill]`, `[LowThreat]`, `[PathError]`, `[ResearchPause]` and `[WorkSlots]`.

---

## Shots through the joints of stalagmite pillars

- The collision of tall Pandoran props, such as stalagmite pillars and walls, is a stack of pieces, one on top of the other. Each piece tapers at its ends, so where two meet the solid part is only about half the visible stone, for a few centimetres.
- Free aim could take a target behind a pillar through such a joint. In a playtest, a soldier could aim at a Mutog behind a pillar in a Derleth lair, and 1 of 6 bullets went through the pillar.
- At the start of each mission, every joint between two stacked pieces of the same prop now gets an invisible filler that closes it.
- The fillers block shots, aim and sight lines like the stone around them. Walking, cover and navigation are unchanged.
- They belong to the prop: a bullet that hits one counts as a hit on the prop, and they disappear when the prop is destroyed.
- TFTV.log: one `[SeamFill]` line at mission start with the number of fillers and the time taken, then the props that got the most.
- On the lair map tested, 13,505 fillers were added to 1,869 props, which took 1.7 s at mission start.
- Playtested: the aim line and all 6 bullets stop on the pillar.

## Hidden Acherons targetable through walls

- The game listed an Acheron's arm weapons as body parts you could aim at. Their aim point is empty air beside the Acheron, so a shot at them often found nothing in the way, even through a wall. A hidden Acheron could be targeted where no real part of it could be hit.
- The arm weapons are now left out of the parts you can target, for the player and the AI. The Acheron's real body parts are unchanged.
- Playtested: the Acheron behind the wall can no longer be targeted.

## Paralysed and stunned targets

- **Paralysed Pandorans:** Phoenix and its allies already ignore fully paralysed enemies. Now every other faction that isn't Pandoran also ignores fully paralysed Pandorans: hostile haven defenders and other human enemies. The AI's squad planner leaves them out as well. Reported by voda: hostile haven defenders kept shooting a fully paralysed Pandoran instead of other enemies.
- **Low-threat targets:** a unit with a stun that takes away at least half its action points, or one at least half-way to paralysis, is now a lower priority for the AI. Shots at such a target score half as much, unless the shot is expected to kill it. The squad planner halves the value of hurting such a target, but not of killing it.
- TFTV.log: `[LowThreat]` when a target is first scored down, and a count of scored-down attacks after each AI turn.
- Not playtested.

## Enemy turn waiting 45 s on a path error

- The game threw an error while working out a path for an Acheron's move. The move never started or ended, and the whole enemy turn waited 45 s until the AI watchdog stepped in.
- v1.1.4.26 already treated the "Map is updating" error this way. Now any error in a path search counts as no path: the move ends at once and the unit decides again.
- TFTV.log: `[PathError]` for the first ten such errors, with what was asked, to find the cause.
- Not playtested.

## Slow decisions by distant melee units

- In a playtest, one melee-only Triton 28 m from any enemy took 12 s to decide its move, during which the enemy turn stood still.
- **Repeated walks:** TFTV's stalking check worked out the same walk again on every frame of the decision, 264 times. It now remembers each walk while neither unit has moved.
- **Walk cap:** the closest-enemy check now stops measuring walks after 1 s per decision, and estimates the rest from the walks it measured, as it already did after 300 walks.
- Not playtested.

## Ambushers and loot crates

- Ambushers and defenders could take up positions by unopened loot crates, treating them as places the player has to reach. On a Lair mission, four defenders waited by one crate for 8 turns, away from the fight around the Spawnery.
- Loot crates are optional, so they are no longer among the places ambushers wait for the player.
- Not playtested.

## Research bonus of the Bionics Lab and assigned personnel

- Research upgrades such as Sentient AI give each Research Lab a bonus. A Bionics Lab also provides a research slot, but didn't count for those upgrades. The upgrades were then averaged over every research slot. With 8 Research Labs and 1 Bionics Lab, each slot was worth 8/9, and each person assigned added 0.9 less than their output, giving odd decimals. Reported by Simpleheizer.
- **Bionics Lab:** it now counts as a Research Lab for research upgrades.
- **Per slot:** each slot is now worth its own facility's upgrades, and assigned personnel fill the slots worth least first.
- TFTV.log: `[WorkSlots]` when the slot breakdown changes.
- Playtested: the Bionics Lab bonus.

## Research completion pauses the game at once

- Research advances once per game hour and finished on time. But the game paused only when the "research complete" popup came up, and at higher speeds the clock kept running meanwhile. A 13-hour project finished at 13:00 showed up at 13:12 on speed 2 and at 14:18 on speed 3. Reported by Blathergut.
- If the next hour started before the pause, that hour's research points were lost, because nothing was being researched when they were added.
- The game now pauses the moment a research completes, so the clock stops at the hour it finished, at any speed. The popup comes as before.
- TFTV.log: `[ResearchPause]` with the research and the time.
- Not playtested.

## Text corrections

- **Training a class that isn't researched:** someone who keeps their class in training, but whose class Phoenix hasn't researched yet, got "Could not determine class for <name>". The notice now names the class and says it has not been researched yet. Reported by Blathergut.
- **Scylla capture module, Aircraft Rework:** the description promised 4 passenger slots. Only the basic passenger module adds seats in the rework, so the description now reads "Provides additional capture capabilities."

## Known and untested

- Untested by testers: everything above, and everything listed as untested in v1.1.4.21 to v1.1.4.29.
- Untested: destroying a prop that has fillers, and maps other than the lair.
- The Equip All popup can grow taller than the screen when a lot of gear is missing, which hides its close button. Space closes it. This is a base-game problem and is not fixed.
- Under consideration: letting free aim step to a free neighbouring tile when its own cover blocks the reticle and the game offers no step-out.
- The Mindfragger-on-rescuee case is still only logged (`[MCDBG]`), not fixed.
