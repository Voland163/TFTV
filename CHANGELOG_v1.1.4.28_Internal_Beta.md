# TFTV v1.1.4.28 — Internal Beta 20261201

Changes since the last internal beta, **v1.1.4.27** (Internal Beta 20261130).

This internal test build fixes shots through Synedrion stairs, two ways the game could freeze around Tritons that picked up Arthron arms, fleeing units ending their turn after a few steps, and two overwatch shots playing at once with simultaneous moves. It also brings fixes for salvage drones, aircraft modules, reclaimed bases and an incident crew card crash, adds Harsh Attrition naming changes, renames bases from the bases list, and reworks the Kara Volonte incident. Only the stairs fix and the Scylla freezing while you aim have been playtested so far.

## Installing over v1.1.4.27

Replace `TFTV.dll` and `meta.json`, and these files:

- `Assets/Localization/TFTV_AbilitiesEffectsStatusesTactical_Localization.csv`
- `Assets/Localization/TFTV_Incidents_SY_Localization.csv`

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` after missions with fleeing or routing enemies, overwatch against several moving enemies, Tritons, salvage drones, or Synedrion maps with stairs. New log lines to look for: `[Flee]`, `[StairRamps]`, `[SalvageDrones]`, `[ReturnFire]`, `[RenameSite]`, and `[TacticalTempo] idle freeze skipped`.

---

## Shots through Synedrion stairs

- Synedrion's open staircases carry an invisible slab running diagonally from the bottom step to the top, the surface units walk up. Shots counted it as solid, so you couldn't shoot through the gaps between the steps. Free aim refused targets seen there, and shots hit the stairs.
- The slab is now left out of everything that decides or flies a shot: the line of fire, the damage prediction, free aim, the bullets themselves and blasts. Units still walk on it, and shots still hit the steps and their supports.
- Applies to every staircase that has this slab (SYN_Floor_Stairs_4x2_B, its flipped copy and _C), on every map.
- TFTV.log: `[StairRamps] N staircase ramp(s) left out of shot checks` at mission start, and `cast passed through ...` when a shot passes one (first 30 per mission).
- Playtested: a Deadeye shot between the steps now hits.

## Game froze after a soldier's shot (Tritons with Arthron arms)

- Enemies that scavenge gear could pick up an Arthron's arm gun or grenade launcher left on the ground. A Triton with a dry laser rifle took one and dropped its rifle for it.
- Its shots then had nowhere to fire from. Working out its return fire threw an error: the shooting screen errored every time it opened, and after a soldier's shot the game waited forever.
- Scavenging units no longer pick up body parts.
- Return fire that can't be worked out is now skipped instead of stopping the game. TFTV.log: `[ReturnFire]`.

## Fleeing units ended their turn after a few steps

- Vanilla bug, also behind TFTV's rout. A fleeing unit's run stops when it spots one of your units it didn't know about, and the unit then ended its turn on the spot, with nearly all its AP left. Seen in a playtest: a routing Triton spotted a stealthed soldier next to it 0.4 s into its run and was shot there next turn.
- Now a unit whose run was cut short, with at least 10% of its AP left, decides again from where it stands, so it normally carries on to the exit. At most three times per unit per turn.
- TFTV.log: `[Flee]`.

## Two overwatch shots at once with simultaneous moves

- With simultaneous enemy moves, other walkers were let go while an overwatch shot was still waiting to play. A second walker could then step into another soldier's overwatch cone, and two overwatch shots played at once.
- Walkers now hold still until every overwatch shot has played. The unit being shot at keeps moving as in vanilla.
- A shot that hasn't played after 15 s stops holding the others.

## Harsh Attrition

- **Names of unknown types:** a Pandoran whose species has been autopsied or vivisected, but whose type has never been killed or captured, is now shown as its class and "Unknown type" (for example "TRITON - UNKNOWN TYPE") instead of the type's name, which would tell what it carries. Unidentified creatures are still UNKNOWN SPECIMEN. Applies to the info screen, the hover tooltip, the target name when shooting and the name popups.
- **Scylla objective:** while Scylla has been neither autopsied nor vivisected, the "Kill the Scylla" objective and its line in the mission summary read "Kill the Pandoran monstrosity".
- **Free aim description:** aiming at a part free aim isn't allowed to describe left the previous target's description on screen (an unknown Scylla's part read "Launches projectiles causing acid damage"). It's now cleared.
- **Armour pips:** a Pandoran's armour pips showed past an empty gap at the end of its hidden health bar. They're hidden with the health bar now; the armour text stays.

## Enemies frozen while you aim (Tactical Tempo)

- Hovering Myrmidons and the Scylla were never frozen while you aim, because their idle runs without the idle ability. A unit running no ability now counts as idling, as long as its animation loops.
- Playtested with the Scylla: it now freezes with everything else.
- A unit that still isn't frozen is named in TFTV.log: `[TacticalTempo] idle freeze skipped <unit>: <why>`, once per unit per aiming.

## Scylla and Instil Frenzy

- The Scylla has its own copy of Instil Frenzy. It now follows the same rule as Sirens and Anu priests from v1.1.4.27: cast only when your units are known and its allies still have AP to use it.

## Salvage drones and dropped items

- Items your soldiers dropped during a mission were never collected by salvage drones. That included enemy loot a soldier had picked up and put down again, because the game only recovers items from the map's own containers.
- With salvage drones fitted, those items now go to the drones too. TFTV.log: `[SalvageDrones] N item(s) soldiers dropped in M container(s) go to the drones`.

## Aircraft modules fitted to the wrong aircraft (Aircraft Rework)

- With the aircraft class filter off, the air force screen listed modules meant for other aircraft, and they could be fitted by dragging or double-clicking (a Helios took two).
- Modules the selected aircraft can't take are now refused when fitting, whichever way it's done.

## Rename bases and outposts from the bases list

- Double-click a row in the bases list (the Bases icon on the geoscape) to rename that base, outpost or site. It opens the game's own rename prompt, and the name is kept in saves.
- A single click still centres the globe on the site.

## Reclaimed bases stayed inactive (Base Rework)

- With Base Rework on, winning the mission to reclaim a base lost in a base defense never reactivated it. The base came back in the base list still owned by the aliens.
- Reclaimed bases are now activated (without the vanilla "base activated" window), and the debriefing no longer lists them twice.
- Bases already stuck this way in older saves are repaired when the geoscape loads.

## Crash when hovering an incident crew card

- Hovering the card of an operative with an accented name (for example é or ñ) could crash the game outright. The sound engine registers objects by name and fails on non-ASCII names. Cards are now named by character id.

## Synedrion incident: Kara Volonte

- Kara Volonte now comes from a nearby Independent haven and is no longer introduced as a New Jericho spokesperson, so the investigation route's discovery that New Jericho is behind her is a real revelation.
- The incident now needs a nearby Independent haven that isn't destroyed or infested, and the texts name it.
- Text changes: no "(Volonte Event 1)" note in the title, and some reworded lines. If the incident fails, her supplies and escorts are now traced to traders tied to New Jericho.

## Known and untested

- Playtested: the stairs fix and the Scylla freezing while you aim. Everything else above is untested by testers, as is everything listed as untested in v1.1.4.21 to v1.1.4.27.
- Reports of Pandoran Citadel growth blocking shots: an offline check of the Citadel maps' collision found nothing like the stair slab. A save at a spot where it happens is needed.
- A Synedrion assault shot through a window on turn 1 without breaking it: no save yet, not investigated.
- The Mindfragger-on-rescuee case is still only logged (`[MCDBG]`), not fixed.
