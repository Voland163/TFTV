# TFTV v1.1.4.33 — Internal Beta 20261210

Changes since the last internal beta, **v1.1.4.32** (Internal Beta 20261208).

This internal test build adds a red silhouette, shown while aiming, for enemies the squad can see but the aiming soldier has no line of fire to, to help aim shots through cover. A Mindfragger riding a soldier now always has its head's hit points: it no longer starts out looking wounded, gets healed by allies, or dies with no damage when it mounts or at a turn start. Ambushing enemies no longer give themselves away with long shots.

## Installing over v1.1.4.32

Replace `TFTV.dll` and `meta.json`. No other files changed.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` from:

- any mission where you aim at an enemy that another soldier can see but the shooter can't, especially if the red silhouette doesn't appear or looks wrong (a screenshot helps);
- infested haven missions and any mission where a Mindfragger rides a soldier;
- missions where enemies lie in ambush near an objective.

New log lines to look for: `[HiddenOutline]`. Still collecting `[FraggerHead]` and `[DeathNoDamage]`.

---

## Red silhouette for enemies hidden behind cover

- While a soldier aims a shot (normal aim or free aim), an enemy your squad can see but this soldier has no line of fire to is drawn as a translucent red silhouette through whatever is in front of it. It shows where to aim when the shot can break through the cover.
- "No line of fire" is the game's own test: the enemy is not among the shot's targets from where the soldier stands, stepping out of cover included.
- Only enemies your side already sees are drawn, so it gives nothing away.
- Weapons that aim at a spot rather than a unit (grenade launchers, mortars) don't need a line of sight and show no silhouettes.
- It is a filled see-through shape, not a thin edge outline.
- It is always on; there is no option for it.
- TFTV.log: `[HiddenOutline] silhouettes use shader ...` once, then which enemies are hidden from each soldier and weapon.
- Not playtested.

## Mindfragger riding a soldier

- v1.1.4.32 tied a Mindfragger riding a soldier to its head's hit points, but its maximum often stayed higher than its hit points. It looked wounded, and an infested Aspida healed it.
- Mounting also swaps the Mindfragger's body for a smaller one, which takes about 70 hit points off it (in the base game a mounted Mindfragger goes from 110 to 40, the same as its head). A Mindfragger whose Harsh Attrition roll was low was left with nothing: it died with no damage as it mounted, or at the start of a later turn, and freed its soldier. This was also behind the Mindfragger that died at a turn start without being hit in an earlier playtest.
- A Mindfragger now gets its head's hit points and maximum the moment it mounts, whatever its roll.
- A mounted Mindfragger still dies the moment its head is disabled, as in v1.1.4.32.
- Playtested once (seven mounts, all at their head's hit points, no deaths). Mindfraggers already riding someone in a save made before this version keep their old values.

## Ambushers giving themselves away

- An enemy lying in ambush near an objective stayed hidden but then went on to fire a weak shot at a soldier 38 m away, which revealed it.
- An ambusher now takes no shots while it lies in wait. Its ambush still springs as before when it has a shot from its spot, an enemy comes within reach, or it is spotted.
- Not playtested.

## Known and untested

- Untested by testers: everything above, and everything listed as untested in v1.1.4.21 to v1.1.4.32.
- One earlier Mindfragger death without damage (a Rescue Soldiers rescuee) is not explained by the fix above and is still only logged (`[DeathNoDamage]`).
- Large units such as the Aspida can end their turn with AP left next to a soldier when they find no path to it.
- The Equip All popup can grow taller than the screen when a lot of gear is missing, which hides its close button. Space closes it. This is a base-game problem and is not fixed.
