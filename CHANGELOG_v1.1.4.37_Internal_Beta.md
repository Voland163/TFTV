# TFTV v1.1.4.37 — Internal Beta 20261212

Changes since the last internal beta, **v1.1.4.36** (Internal Beta 20261212).

In this internal test build, Void Omen 36 has its final rules: operatives no longer gain a Delirium perk in the middle of a mission; after a mission, those who came back with a disabled body part may gain one, more likely the higher their Delirium. Haven defenders and soldiers awaiting rescue now look for positions they can shoot from, and take the shot instead of setting an overwatch that nobody walks into. With Harsh Attrition on, an Arthron whose arm gun runs out of ammo leaves the battlefield and comes back a turn later with it full, the way human enemies whose weapon is destroyed already do. Enemies attacking a haven no longer give up a shot at a building just because they could set an overwatch toward a soldier.

## Installing over v1.1.4.36

Replace `TFTV.dll` and `meta.json`, and this file:

- `Assets/Localization/TFTV_VoidOmensAndODI_Localization.csv`

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` from:

- missions with Void Omen 36 in play where an operative comes back with a disabled body part (and the save, if the perk prompt does not show on the operative's screen);
- haven defences and Rescue Soldiers missions, especially if the defenders or the soldiers awaiting rescue still never shoot;
- missions with Arthrons and Harsh Attrition on, especially if an Arthron runs out of ammo.

New log lines to look for:
- `VO36: <name> came back with <parts> disabled; Delirium N gives X%, rolled Y%` for every operative the omen checks after a mission.
- `TFTV AI defender: ... takes position ..., shot from there this turn True/False` for every move of a defender or a soldier awaiting rescue to a position.
- `TFTV AI empty gun: ...` and `[HarshAttrition] ... is empty`, `... fled disarmed`, `... returned at ...`, `... refilled X -> Y` for an Arthron leaving with an empty gun and coming back.

---

## Void Omen 36: Delirium perks after badly injured missions

- Until now the omen's rules were placeholders: an operative left at half their Hit Points or less, with Delirium at least half their maximum Willpower, gained a Delirium perk on the spot, in the middle of the mission.
- No perk is given during a mission any more. After the mission, every operative who comes back alive with a body part disabled has a chance to gain a Delirium perk:
  - no chance below 4 Delirium;
  - 10% at 4 Delirium, and 5% more for each Delirium point above 4 (35% at 9, 60% at 14);
  - the perk is picked the usual way: one the operative doesn't have, and never Wolverine for an operative with a bionic torso.
- The perk goes away the usual way, as the operative goes on missions.
- The usual Delirium perk prompt shows the first time you open that operative's screen.
- The omen only turns up while some operative has 4 Delirium or more. Its title now reads: "Operatives who come back from a mission with a disabled body part may gain a Delirium perk, more likely the higher their Delirium".
- Not playtested. Not yet checked: that the game reports a disabled body part the way TFTV reads it after the mission.

## Haven defenders that never fired

- Blathergut: in a Synedrion haven defence against the Forsaken, the three Synedrion defenders never fired a shot in five turns, with enemies 24 to 33 m away.
- Three causes in the log:
  - Moving to a position always came first, even when a shot was on offer. And a "good position" only meant a clear line of a few metres toward the enemy, not a line of fire to it. The sniper ended every turn with no shot.
  - After moving, an Assault with an 8 AP shot and 8.6 AP left chose to watch from cover (score 5.07) over a peek shot (5.28), by the random pick between close options. The overwatch never fired because nobody walked into it.
  - From turn 3 on the defenders could only watch, then lost sight of the enemy and moved from building to building.
- Now, for haven defenders and soldiers awaiting rescue, when an enemy is known:
  - a position counts fully only if, after getting there, the unit has a line of fire to one of the three nearest known enemies within its gun's effective range, and the AP left to shoot. Other positions count 0.7 times as much. So the unit moves to a spot it can shoot from, and shoots;
  - a unit that can afford a shot from where it stands no longer watches from cover instead.
- They still don't run into the open, and haven defenders still stay within 12 m of where their turn began.
- Not playtested.

## Arthrons with an empty arm gun (Harsh Attrition)

- Blathergut: in a New Jericho haven defence, an Arthron Tyrant fired its six bursts by turn 3. From then on its gun was never an option again, and for three turns it walked around with 18 AP, ending up next to Lars without shooting. Arthrons can't reload.
- With Harsh Attrition on, an Arthron whose arm gun is empty and that has no other attack (no claw, no other loaded gun; the head spitter doesn't count) now leaves the battlefield:
  - it gets the ability to leave the mission, and its side gets an exit zone if the map has none, on its deploy zone farthest from your squad;
  - it walks to the exit the way a broken faction flees, over as many turns as it takes, and doesn't walk toward your squad on the way;
  - if it has no way to an exit, it moves out of sight of the enemies it knows.
- At the start of its side's turn after it got away, it comes back with the same rules as a human or Triton whose weapon was destroyed: above half its Hit Points, while someone of its side is still on the map, at a spot of its side's deploy zones your squad can't see, once per mission. It comes back with its own gun refilled.
- If its gun runs dry a second time, it leaves for good.
- Without Harsh Attrition, Arthrons behave as before.
- Not playtested. Not yet checked: that refilling an arm gun works in game (the log line `refilled X -> Y` will show it).

## Haven attackers giving up shots at buildings

- Enemies attacking a haven go for people before the haven's buildings and civilians: when they have an attack on a soldier or a defender, shots at buildings and civilians are dropped.
- An overwatch toward a soldier counted as such an attack. Blathergut's shielded Arthron Tyrant dropped its shot at a key structure (score 6.19) because it could set an overwatch toward Lars (0.25), and then advanced (0.62) without firing.
- An overwatch toward a soldier no longer counts: only a real attack makes attackers leave the buildings for later.
- Not playtested.

## Known and untested

- Untested by testers: everything above, and everything listed as untested in v1.1.4.21 to v1.1.4.36.
- The Arthron arm gun's magazine size was not checked in the game data; 36 rounds (six bursts) is inferred from the log.
- One earlier Mindfragger death without damage (a Rescue Soldiers rescuee) is still unexplained and only logged (`[DeathNoDamage]`).
- Large units such as the Aspida can end their turn with AP left next to a soldier when they find no path to it.
- The Equip All popup can grow taller than the screen when a lot of gear is missing, which hides its close button. Space closes it. This is a base-game problem and is not fixed.
