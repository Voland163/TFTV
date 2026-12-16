# TFTV v1.1.4.29 — Internal Beta 20261202

Changes since the last internal beta, **v1.1.4.28** (Internal Beta 20261201).

This internal test build fixes free aim being unable to shoot around a corner at an enemy the normal shot can hit, hover tooltips whose values were blank, and dead Acherons standing after a save is loaded. The free aim, tooltip and Acheron fixes have been playtested.

## Installing over v1.1.4.28

Replace `TFTV.dll` and `meta.json`. No other files changed.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` after missions where you use free aim from behind cover, and after loading a tactical save that has corpses on the map. New log lines to look for: `[FreeAimStepout]` and `[DeadPose]`.

---

## Free aim around corners

- Vanilla bug. A soldier behind a corner fires a normal shot by stepping out. Free aim takes the same step when it turns to its target, and places its camera at the gun from the stepped-out spot. Without the step, the gun is behind the wall: the view ends up against the wall and the shot is disabled.
- **No step for the default body part:** free aim looks for a firing spot for one body part only, and the normal shot checks each part. In a playtest, an Arthron's torso had no firing spot, but its head could be hit from a step 1 m to the side. Free aim took no step and couldn't shoot. Now, when free aim finds no step and nothing on that enemy can be hit from where the soldier stands, it takes the step the normal shot found for another part of the same enemy.
- **Step dropped while aiming:** free aim dropped its step whenever the camera looked within 45° of the step's own direction. Around the end of a wall the step often points roughly at the target, so the step was lost as soon as the camera settled. Now the step is dropped only when the camera turns more than 45° away from the target it was taken for.
- **Own cover under the reticle:** when the shooter's own cover, within 2 m of the camera, blocks the reticle, free aim now moves to another spot the normal shot may fire at this enemy from, if that spot can see the aimed point. It doesn't help where the game offers no step-out at all for the enemy (seen in a playtest: an Arthron behind the edge of a pillar). Not playtested in a case where it applies.
- TFTV.log: `[FreeAimStepout]` when free aim borrows a step, keeps one vanilla would have dropped, or steps aside.
- Playtested: the borrowed step and the kept step.

## Blank values in the hover tooltip

- The enemy hover tooltip sometimes showed its row names with no values at all, for the rest of the session.
- Cause: when TFTV greyed out the acid total in the tooltip, it also reset every value's colour to one taken from the first row, opacity included. That overwrote the values' opacity, often with a transparent colour.
- Now each value keeps its own colour and opacity, and only the acid total's hue is changed.
- Playtested: values show again.

## Dead Acherons standing after loading

- v1.1.4.26 fixed dead Chirons standing after a tactical save was loaded, by putting each such corpse at the last frame of its death animation before the game bakes it into a static mesh. Dead Acherons still stood. The death animation the fix used for them is a Chiron one, which doesn't fit an Acheron's skeleton.
- The fix now checks that the death animation actually moves the body. If it doesn't, it tries the unit's other death animations, including the Death clip of every idle set in its own animation definitions, and keeps the first that works. For Acherons that is `Acheron_Death`.
- **Any other corpse:** two seconds after a loaded mission starts, every unit that was dead on load and is still drawn is checked. A corpse still held by a running animator is put in its death pose and its animator stopped. A running animator is what made such corpses stand.
- TFTV.log: `[DeadPose]` for each corpse posed, and one summary line per load.
- Playtested: the dead Acheron lies down.

## Known and untested

- Untested by testers: everything above, and everything listed as untested in v1.1.4.21 to v1.1.4.28.
- The summary line counts ragdoll corpses that have settled as "no active ragdoll". This only affects the report: they are left as they are.
- Under consideration: letting free aim step to a free neighbouring tile when its own cover blocks the reticle and the game offers no step-out.
- Reports of Pandoran Citadel growth blocking shots: still needs a save at a spot where it happens.
- The Mindfragger-on-rescuee case is still only logged (`[MCDBG]`), not fixed.
