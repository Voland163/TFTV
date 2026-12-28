# TFTV v1.1.4.51 — Internal Beta 20261227

Changes since the last internal beta, **v1.1.4.50** (Internal Beta 20261227).

This small internal test build changes how enemies deal with spider drones and worms, and when they hit with a gun instead of firing it. They shoot when shooting should do more damage, a side that sees only drones or worms goes on searching for the squad, and units avoid walking closer to drones and worms that can reach them.

## Installing over v1.1.4.50

Replace `TFTV.dll` and `meta.json`. No other files changed.

Keep the standard body file (Assets/TFTV_StandardBody.bin) from v1.1.4.47.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` from any tactical mission with spider drones or worms in it, above all one where the enemy sees them before it sees your soldiers. Also any time an enemy hits somebody with a gun when it looks like it should have fired. Everything asked for in v1.1.4.49 is still useful.

In the log, `[AI bash]` tells when shooting was judged better than a bash, and `[AI scout]` when a side looks past the drones.

---

## Bash or shoot

- An infiltrator hit a spider drone twice with its pistol for 16 HP each time, when two shots should have destroyed it. A shot's score also went down for things that a bash's score ignored, so the two couldn't be compared.
- The AI now compares the damage of all the shots its AP pays for this turn with the damage of all the bashes. It looks at shooting from next to the target and from where the unit stands. Damage beyond the target's remaining HP doesn't count for either.
- If shooting should do more and the unit has a shot at that target, it doesn't bash it. Units still bash when that should do as much or more: a heavy with a machine gun does about 85 HP to a drone with one blow.

## Drones and worms in sight

- A side that could see only spider drones took them for the enemy it was looking for, stopped searching and walked up to them. Whoever can attack them still does. After that the rest of the side goes on searching for the squad.
- Units avoid advancing, scouting or taking a position closer to a drone or worm that could reach them on its next turn. They don't back away from one that is already close.
- Drones and worms count as a danger when a unit chooses where to shoot or bash from, and no longer as somebody to close in on or rush.

## Known and untested

- Checked in automated tests only: four haven battles with drones placed next to the attackers. The bash rule and the search going on past the drones were seen working. Not yet seen by a player.
- Not seen clearly in a test: units keeping away from drones.
- Synedrion infiltrators may still launch their own spider drones at a single enemy drone.
- Untested by testers: everything listed as untested in v1.1.4.21 to v1.1.4.50.
