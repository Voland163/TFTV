# TFTV v1.1.4.23 — Internal Beta 20261127

Changes since the last internal beta, **v1.1.4.22** (Internal Beta 20261126).

This internal test build fixes the pause when boarding a vehicle, the loss of a Rescue VIP mission on loading a save, an AI turn that could stall for 30 s, and three bugs from #bug-reporting. None of it has been playtested yet. One hint text is shorter.

## Installing over v1.1.4.22

Replace `TFTV.dll` and `meta.json`, and copy `Assets/Localization/TFTV_HintsGeo_Localization.csv` over the one in your TFTV folder.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` after tactical missions. Most useful this time:
- boarding or leaving a vehicle, especially after aiming with it and cancelling (`[VehicleDoor]` lines);
- Rescue VIP missions (Mr. Spark, Felipe, Dr. Calendar, Dr. Helena) where you save and load after the VIP has joined you;
- any mission where a Mindfragger latches onto someone, above all a rescuee who has not joined you yet (`[MCDBG]` lines).

The diagnostics from v1.1.4.21 (`[AI profile]`, `[BashProbe]`) are still in.

---

## Tactical

**Boarding or leaving a vehicle no longer pauses for 10 seconds**
- After aiming with the Armadillo and cancelling without firing, every boarding afterwards froze the game for about 10 s, until the Armadillo fired again.
- Cause (base game): cancelling the aim left the vehicle in its aiming animation, and its door cannot open from there. The game waits a fixed 10 s for the door before letting the soldier in anyway.
- Now the leftover aim is cleared before the door opens, and the wait for a door that still doesn't open is 3 s instead of 10 (a normal door takes under 1 s).
- TFTV.log: `[VehicleDoor] <vehicle>: opening the door from <animation>`, plus `cleared a leftover aim` when that was needed.

**Rescue VIP missions no longer end when a save is loaded**
- Loading a save made after the VIP had joined the squad handed him back to the neutral side. In some saves the mission ended at once, as lost.
- Cause: every load redid the start-of-mission setup. It moved the VIP back, added another talking point, and replaced the remaining objective.
- Now a save that already holds the talking point keeps the VIP, the console and the objectives as they were saved.
- TFTV.log: `[RescueVIP] loaded mission: <N> talking point(s) already in the save`.

**Hostile haven defenders no longer attack their own civilians and buildings**
- A haven's defenders who are hostile to Phoenix used to turn on the haven's civilians and structures once they started losing.
- Cause (base game): a hostile side that is losing turns on the mission's "environment" side, which in a haven defence is the haven itself.
- The haven's own defenders are now exempt. A save made after they have already turned keeps them hostile.

## AI

**An AI unit could think for 30 s and hit the game's limit**
- In an NJ mission a Triton spent 30 s on one decision and the game cut it off. The enemy turn took 124 s.
- Cause: Tactical Tempo slows the AI's thinking while one of its units is walking. It only noticed the walker had arrived once the next unit had finished thinking, so the thinking stayed slow for 26 s after the walk ended.
- Now it checks every frame whether a unit is really still walking.

**Ambushers guard the right console**
- In missions with a TFTV-made console (the Rescue VIP talking point, base defence and quest consoles), ambushers guarded the middle of the map instead of the console.
- They now use where the console is actually used.

## Geoscape

**Augmenting or mutating no longer saves a loadout**
- The base game saved a loadout every time a soldier got a bionic or a mutation, so the loadout icon appeared even for soldiers whose player never saved one.
- A soldier without a saved loadout now keeps having none. A soldier who had one is re-saved as before.

**Aircraft hint fits at 4K**
- The aircraft hint (Aircraft Rework mode) was too tall for the screen at 4K. Its text is about a third shorter.

## Notes

- **FREEZE IDLES WHILE AIMING** (other units hold still while you aim) can be switched off in Options → TFTV.
- New diagnostic: whenever a mind control ends, TFTV.log gets a `[MCDBG]` line with who was controlled, by whom, during whose turn, and which code ended it. A Mindfragger riding a rescuee who had not joined Phoenix lost its control at the start of the player's turn and died; the cause is not known yet.

## Known and untested

- Untested: everything above, and everything listed as untested in v1.1.4.21 and v1.1.4.22.
- The Mindfragger-on-rescuee case is not fixed, only logged.
