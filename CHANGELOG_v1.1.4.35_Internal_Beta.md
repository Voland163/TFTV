# TFTV v1.1.4.35 — Internal Beta 20261211

Changes since the last internal beta, **v1.1.4.34** (Internal Beta 20261211).

This internal test build fixes the clumping at the start of missions that v1.1.4.34 introduced. Enemies moved away from the squad now go to the nearest spot out of range and stay apart from each other. An enemy whose floor is blown away under it now drops to solid ground instead of hanging in place. Bullets fired at an enemy right next to the shooter should no longer pass through it without a hit.

## Installing over v1.1.4.34

Replace `TFTV.dll` and `meta.json`. No other files changed.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` from:

- missions where enemies start close to the squad (haven attacks, story missions, anything with the deployment phase), especially if they still bunch up;
- any mission where a unit's floor is destroyed under it;
- any mission where someone shoots an enemy standing right next to them, hit or miss.

New log lines to look for: `[SpawnSpots] ... nearest spot out of range`, `[FallRescue] ... vanilla landed it on its own spot, which has no floor support`, `[PointBlank]`.

---

## Enemies bunching up at the start

- v1.1.4.34 moved every enemy that started within 20 m of the squad to the spot in its deploy zone farthest from the squad. Every such enemy in a zone was sent to the same far corner. In an Anu haven attack five Pandorans ended up in a 2 x 4 m patch, and at the start of Phase Two three Arthrons landed in a cluster with two others.
- Such an enemy now goes to the spot nearest where the game put it that is at least 20 m from the squad, at least 5 m from other units and out of sight. If no spot keeps 5 m, 2 m is allowed. If no spot in the zone is 20 m away, it takes the farthest one that is at least 3 m farther than where the game put it, as before.
- Not playtested.

## Arthron hanging in a wall after its balcony was blown up

- A grenade took out the floor under an Arthron in a Phoenix base ambush. The game looked for a spot to drop it to and chose the spot it was already on: that check asks whether a unit could stand there, not whether the floor is still there. The Arthron "fell" 0 m and stayed sunk into the wall below until it was killed, with only some of its body parts targetable.
- When the game lands a falling unit on its own spot and that spot has no floor, it now drops to the nearest supported spot within 6 m instead.
- Not playtested.

## Shots at point-blank range passing through the target

- A New Jericho Heavy stood diagonally next to an Arthron Shieldbearer Alpha (shield planted) and fired a 12-round burst at its pincer from 1.2 m. No bullet hit anything, though every one passed within 0.3 m of the Arthron's centre.
- The game starts a bullet at the gun's muzzle and only checks a 1 cm point there before tracing forward. A trace does not register a body part it starts inside. So when the barrel already reaches into or past the target, the bullet can fly through it.
- When that 1 cm check finds nothing, the stretch from the shooter's body out to the muzzle is now checked too. If it crosses an enemy, the bullet hits that enemy there. Walls on that stretch are ignored (a barrel poking past cover shoots as before), and so are friends and neutrals, so there is no new friendly fire.
- This is the most likely cause but it is not confirmed. With its shield planted the Arthron crouches, so the burst may instead have passed over its body, and this change does nothing for that case. TFTV.log: a `[PointBlank]` line for each bullet fired with an enemy within 2.5 m of the muzzle shows where it started and ended, what it hit, and which of the enemy's body parts it crossed.
- Not playtested.

## Known and untested

- Untested by testers: everything above, and everything listed as untested in v1.1.4.21 to v1.1.4.34.
- One earlier Mindfragger death without damage (a Rescue Soldiers rescuee) is still unexplained and only logged (`[DeathNoDamage]`).
- Large units such as the Aspida can end their turn with AP left next to a soldier when they find no path to it.
- The Equip All popup can grow taller than the screen when a lot of gear is missing, which hides its close button. Space closes it. This is a base-game problem and is not fixed.
