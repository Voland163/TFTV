# TFTV v1.1.4.47 — Internal Beta 20261221

Changes since the last internal beta, **v1.1.4.46** (Internal Beta 20261220).

This internal test build gives every human soldier the same plain body to be hit on, whatever armour they wear, while Freeze Idles While Aiming is on. It removes the long freezes when Myrmidons plan a fly-and-strike, stops Sirens, priests and the Cyclops from screaming at civilians only, and stops haven defenders from casting Quick Aim at enemies out of their gun's range. It also fixes an error from ground fire, a leftover ODI tooltip error after a mission, the "killed or captured" text on Spawneries and Sentinels, and shows the camera chase only for the first Revenant when Void Omen 30 brings several.

## Installing over v1.1.4.46

Replace `TFTV.dll` and `meta.json`, and these files:

- `Assets/Localization/TFTV_Research_Localization.csv`
- `Assets/TFTV_StandardBody.bin` (new)

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` from:

- any mission with Freeze Idles While Aiming on, especially if a shot at a soldier hits or misses where it shouldn't (Ctrl+Shift+F10 marks what is under the reticle);
- missions with Myrmidons, Sirens or haven defenders;
- a mission with Void Omen 30 (several Revenants).

New log lines to look for:
- `[MeshHitbox body] standard body read from ...` at the first mission, then one line per soldier saying which parts use the plain body.
- `[AI jump cache] <unit>: N jump spots cached over F frames ...` on Myrmidon and jetpack turns (first 40).
- `[PsychicScream] AI counts screams' targets among Combatant only ...` at game start.
- `[Objectives] <unit>: no camera chase, a Revenant was already announced this mission`.

---

## Hit boxes (Freeze Idles While Aiming on)

- Human soldiers are now hit on a standard body under their armour: the torso and arms of an Anu civilian, the head of a Synedrion civilian and the legs of the Synedrion leader armour, posed on each soldier's own skeleton. It is the same for every faction, armour and sex, so bulky armour no longer catches shots aimed past it. Hits still land on the armour piece of that slot, with its armour value and HP. Bionics and mutations keep their own shape.
- The body ships as `Assets/TFTV_StandardBody.bin`. Without it, the parts are copied from the first civilians and Synedrion leader armour met in a mission.
- The groin capsules of leg armour and the stray hit boxes of some gear (the New Jericho heavy jetpack wings) are switched off with the body, so they no longer stick out of it.
- Hoods, ponchos and similar cloth hanging off the body are left out of the drawn-shape hit boxes.
- Ctrl+Shift+F3 switches between the standard body and the armour's own shape (developer key).
- With Freeze Idles While Aiming off, hit boxes are unchanged from the unmodded game.

## Enemy AI

- Myrmidons worked out every spot they could jump to in a single frame each time they planned a fly-and-strike: freezes of 0.75 to 1.5 s, 3.7 s over one alien turn. The game's own spot list is now built over several frames before each decision, under the AI's per-frame time budget. The jumps chosen are the same. Checked in game: 516 spots in 0.13 s, no long frames on that turn.
- Siren, priest and Cyclops screams only count enemy fighters when the AI decides whether a scream is worth it, so a scream at a group of civilians no longer scores. A scream still hits everyone in range.
- Haven defenders cast Quick Aim only with an enemy within their gun's effective range. One cast it at a Siren 24.6 m away with a 13 m gun and then ended its turn without shooting. Not playtested.

## Tactical

- Ground fire burning a unit at the start of its turn could throw an error when the burning tile had no damage type left; the damage is now applied without the tile as its source.
- The ODI widget left over from the previous mission threw an error at every idle end.
- With Void Omen 30, only the first Revenant of a mission gets the camera chase and the objective announcement. The others' objectives are still in the list, and clicking one still moves the camera to it. Not playtested.

## Research

- The bonus text of the Spawnery and of the Hatching, Mist and Terror Sentinel researches said "killed or captured"; these cannot be captured, so it now says "killed" (English and Polish).

## Known and untested

- Untested by testers: everything above, and everything listed as untested in v1.1.4.21 to v1.1.4.46.
- A held weapon still blocks a blast aimed at the soldier holding it: an acid Myrmidon killed by a bash exploded into the attacker's heavy cannon, which took all the damage. This is how the unmodded game works.
- The Cyclops still turns with its turn animations (at x3).
- A Hoplite's torso was seen turning during free aim while frozen; the cause is not known.
- An enemy berserker with a pistol still sometimes walks a whole turn without attacking.
