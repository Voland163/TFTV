# TFTV v1.1.4.46 — Internal Beta 20261220

Changes since the last internal beta, **v1.1.4.45** (Internal Beta 20261219).

This internal test build shows Hoplites and Cyclopses with Energy instead of Will Points, keeps them from being dazed or poisoned before Ancient Automata research after a load, and stops the Punisher perk from draining them. It brings back the Argus Array scan button after a load, the Pandoran meat lines in the food tooltip and the riposte shield in a Heavy's hand after a load. It also eases free aim, adds a Harsh Attrition version of the handgun loading tip, keeps see-through props from borrowing another copy's holes, and brings in the December Polish translation.

## Installing over v1.1.4.45

Replace `TFTV.dll` and `meta.json`, and these localization files:

- `Assets/Localization/PR_BC_Localization.csv`
- `Assets/Localization/TFTV_AbilitiesEffectsStatusesTactical_Localization.csv`
- `Assets/Localization/TFTV_AircraftRework_Localization.csv`
- `Assets/Localization/TFTV_CharactersItemsFacilities_Localization.csv`
- `Assets/Localization/TFTV_Events_Localization.csv`
- `Assets/Localization/TFTV_GeoUIElements_Localization.csv`
- `Assets/Localization/TFTV_HintsGeo_Localization.csv`
- `Assets/Localization/TFTV_Incidents_ANU_Localization.csv`
- `Assets/Localization/TFTV_Incidents_ANY_Localization.csv`
- `Assets/Localization/TFTV_Incidents_NJ_Localization.csv`
- `Assets/Localization/TFTV_Incidents_SY_Localization.csv`
- `Assets/Localization/TFTV_LoreAndTips_Localization.csv`
- `Assets/Localization/TFTV_Options_Localization.csv`
- `Assets/Localization/TFTV_Research_Localization.csv`
- `Assets/Localization/TFTV_VoidOmensAndODI_Localization.csv`
- `Assets/Localization/Vehicles.csv`

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` from:

- missions against Hoplites and Cyclopses, especially from a save loaded from the main menu;
- a Geoscape session with an aircraft carrying the Argus Array or another scanner module, if its scan button is missing;
- anything that looks wrong in Polish.

New log lines to look for:
- `[Automata] N automata checked against the research state ...` at the start of a mission.
- `[ShieldedRiposte] <unit>: loaded with its shield deployed and ...` after loading a mission.
- `[EnergyLabel] status screen Will Points label: ...`.
- `[ScannerBar] <aircraft>: N abilities; scan: ...` when an aircraft is selected (first 30).
- `[AimThrottle] that aim worked out the reticle info N times and skipped M ...` after each aim.

---

## Ancient automata

- Hoplites and Cyclopses show ENERGY instead of WILL POINTS on the status screen and on the selected-unit panel. Their ability texts (self repair, Powered Up, the Ancients rules) say energy too.
- A mission loaded from the main menu gave the automata their immunities after they were already on the map, so a Hoplite could be dazed or poisoned before you had researched Ancient Automata. Their immunities are now set again from the research state at the start of each mission.
- The Punisher perk no longer lowers the willpower of Ancient automata.

## Geoscape

- Aircraft with the Argus Array or another scanner module lost their scan button after a load. The scan ability is now added or removed to match the modules on load and whenever the aircraft's action bar is shown. Checked in game.
- The Pandoran meat to process lines are back in the food tooltip; the top bar rewrote the tooltip on every hover and dropped them. Checked in game.
- The food that would be wasted, shown in the warning, is rounded up to a whole number.

## Tactical

- A Heavy with the shield riposte drill loaded with its shield deployed now holds it in its hand instead of on its back. Checked in game.
- Free aim updates the reticle information at most 30 times a second while you move it, and every half second while you hold still. In test missions this skipped 75 to 88% of the updates.
- Props with see-through parts (wire fences, nets) share their collision only with copies drawn with the same materials. A copy with another see-through texture could have used the first copy's holes, letting shots through solid parts or stopping them at holes (Codex review). Not playtested.

## Harsh Attrition

- With Harsh Attrition on, the handgun loading tip explains that a disabled arm can still hold a two-handed weapon, with each disabled arm doubling its spread, while a handgun keeps its aim until every arm is disabled.

## Polish translation

- The December Polish translation is in, including the first Polish text for the Anu, New Jericho, Synedrion and general incidents.
- About 30 texts whose English changed since the translation was made were corrected to match the current rules (Void Omen 36, Argus Eye, Affinity base duty, the personnel and bases tutorials, OPS HOURS, three loading tips, hints). These corrections were not written by the translator.
- About 260 newer texts are still in English.

## Known and untested

- Untested by testers: everything above, and everything listed as untested in v1.1.4.21 to v1.1.4.45.
- The Cyclops still turns with its turn animations (at x3).
- A Hoplite's torso was seen turning during free aim while frozen; the cause is not known.
- An enemy berserker with a pistol still sometimes walks a whole turn without attacking.
- A tester froze with the UI gone after walking up to a Synedrion vehicle in a vehicle-rescue mission. Not reproduced or fixed yet.
- The 10 to 15 s freeze after DEPLOY with the deployment phase on is not fixed yet.
