# TFTV v1.1.4.50 — Internal Beta 20261227

Changes since the last internal beta, **v1.1.4.49** (Internal Beta 20261227).

This small internal test build follows up on reports about v1.1.4.49. Enemies now plan attacks on spider drones and worms that can reach them, instead of ignoring them, and the spider drone's blast does double damage to scenery, as grenades do, so it can blow a hole in a roof.

## Installing over v1.1.4.49

Replace `TFTV.dll` and `meta.json`. No other files changed.

Keep the standard body file (Assets/TFTV_StandardBody.bin) from v1.1.4.47.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` from any tactical mission with spider drones or worms in it, with a line on what the enemy did about them and on which turn. Everything asked for in v1.1.4.49 is still useful.

In the log, `[AI plan] enemies:` marks a drone or worm that counts as a threat with "may blow up on us".

---

## Enemy AI

- The battle plan left out spider drones and worms because they carry no weapon, so a soldier could shoot at somebody far away with a drone a few metres off. A drone or worm that could reach one of the side's units on its next turn is now a target. Those too far away are still left out.
- They count for less than a soldier, and only destroying them counts, so a side shouldn't drop everything to chase them.
- Weapons that can't be used against drones and turrets, such as paralysing ones, are no longer planned against them.

## Spider drone

- Its blast does x2 damage to scenery, like grenades and most rockets: 140 instead of 70. A roof tile has 100 HP, so one drone now makes a hole in a roof. Damage to characters is unchanged. This goes for the player's drones and the enemy's.

## Known and untested

- Checked in automated tests only: a haven battle with drones and worms placed next to the troops, and drones blown up on roofs. Not yet seen by a player.
- Not checked: a soldier standing on a roof that a drone breaks.
- Untested by testers: everything listed as untested in v1.1.4.21 to v1.1.4.49.
