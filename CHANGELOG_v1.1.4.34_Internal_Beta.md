# TFTV v1.1.4.34 — Internal Beta 20261211

Changes since the last internal beta, **v1.1.4.33** (Internal Beta 20261210).

This internal test build fixes the error popups that came up while a Triton was moving or being shot at, and makes enemies that start far away or out of reach keep coming: units more than 32 m from the squad no longer stand still, and melee units stop hiding after two turns without a strike. Enemies placed close to the squad at the start of a mission are moved farther away, a Mutoid's worm launcher keeps its charges when a save is loaded, and a check for an incident that finds nothing tries again a day later instead of four to six days later.

## Installing over v1.1.4.33

Replace `TFTV.dll` and `meta.json`. No other files changed.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` from:

- missions with reinforcements that arrive far from the squad (scavenging, raids, ambushes);
- missions with melee-only enemies (bandit bosses with axes, Arthrons without guns, berserkers);
- haven attacks and other missions played with the deployment phase, especially if enemies still start very close to the squad;
- any mission where you load a save with a Mutoid carrying a worm launcher;
- the first weeks of a new campaign, for incident timing.

New log lines to look for: `[AdaptiveWeapon]`, `[SpawnSpots] ... too close to the squad at the start`, `TFTV AI stalk: ... stops hiding and advances in the open`, `[Incidents] Nothing rolled; trying again in 24 hours`.

---

## Error popups around a Triton

- A Triton that had run out of ammunition picked up an Arthron's arm gun from the ground. The arm gun can only be fired from an Arthron's arm, and every check of whether the Triton could shoot then failed. That brought up the mod's error popup each time it moved, was aimed at or could return fire, and stalled its move for 45 seconds.
- The same thing was fixed on 2026-11-30 for items that are body parts, but this arm gun isn't one.
- Enemies now pick up only what a soldier could pick up from the ground (what your inventory screen lists), and nothing that is fixed to a body.
- A save where a Triton already carries an arm gun keeps showing the popup until that Triton dies.
- Not playtested.

## Enemies far from the squad standing still

- Every one of the game's "move toward the nearest enemy" checks stops at 32 m and gives nothing beyond it. A unit that couldn't get within 32 m of a known soldier this turn had no move worth making and ended its turn with all its AP. In a long scavenging mission a Triton and two Mindfraggers that arrived 45-60 m away stood still turn after turn.
- Beyond 32 m a move now gets a small score that grows the closer it gets, so far units keep closing in. Anything within 32 m is scored as before, and a closer spot always beats a farther one.
- Not playtested.

## Melee enemies hiding forever

- An enemy with only a melee weapon that can't reach anyone this turn moves only through spots the squad can't see. A bandit boss with an axe spent four turns behind a rock this way, 13-15 AP of walking from the squad, ending its turns with 17-18 of its 20 AP.
- After two turns in a row that it starts out of reach, a melee enemy now stops hiding and advances in the open. On the first two turns it still uses cover on the way in.
- Not playtested.

## Enemies starting next to the squad

- With the deployment phase on, enemies are placed after the squad. In a haven attack three Pandorans landed 11-14 m from the nearest soldier, one of them already in view, and were killed by grenades in the squad's first turn before they had acted.
- At the start of a mission, an enemy the game puts within 20 m of a soldier is now moved to the spot in its own deploy zone farthest from the squad, out of sight and clear of other units, if that spot is at least 3 m farther away. If no such spot exists, it stays where the game put it.
- Reinforcements that arrive later are not affected.
- Not playtested.

## Mutoid worm launcher empty after loading

- A weapon grown from a mutation (the Mutoid's worm and grenade arms) is not stored in a tactical save. Loading a save rebuilt it with an empty magazine, so a Mutoid that had fired one fireworm had none left after loading a quicksave. In the base game the launcher never runs out, which hid the problem; TFTV gives it 5 charges.
- TFTV now saves the charges these weapons have and gives them back when the save is loaded. A save made before this version gives back a full launcher.
- TFTV.log: `[AdaptiveWeapon]` lines show the charges when a save is loaded.
- Not playtested.

## Incidents

- TFTV checks for a new incident every 4 to 6 days. A check that found nothing to start (no visited haven without a mission, or no incident that fits) waited another 4 to 6 days, so in a new campaign the first incident could come around day 10 or later.
- A check that finds nothing now tries again 24 hours later. Once an incident starts, the next check is again 4 to 6 days away.
- Not playtested.

## Mindfragger leaving the map

- A Mindfragger running for an exit zone was treated as if it had mounted the exit zone, and its hit points were cut to its head's. Only a Mindfragger riding a unit gets its head's hit points now.
- Not playtested.

## Known and untested

- Untested by testers: everything above, and everything listed as untested in v1.1.4.21 to v1.1.4.33.
- One earlier Mindfragger death without damage (a Rescue Soldiers rescuee) is still unexplained and only logged (`[DeathNoDamage]`).
- Large units such as the Aspida can end their turn with AP left next to a soldier when they find no path to it.
- The Equip All popup can grow taller than the screen when a lot of gear is missing, which hides its close button. Space closes it. This is a base-game problem and is not fixed.
