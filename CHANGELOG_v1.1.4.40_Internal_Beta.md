# TFTV v1.1.4.40 — Internal Beta 20261213

Changes since the last internal beta, **v1.1.4.39** (Internal Beta 20261212).

This internal test build removes the stutters caused by the exact hit boxes from v1.1.4.39, which could take up to a tenth of a second to update while aiming or while enemies shot, and adds a log line to find out where the Chiron's worms go when a volley lands few or none of them.

## Installing over v1.1.4.39

Replace `TFTV.dll` and `meta.json`. No other files changed.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` from:

- missions with a Chiron, especially if its worms don't land;
- missions with Sirens, Chirons, Acherons, Mindfraggers or Arthron shield bearers, especially if aiming at them stutters, or shots pass through them or hit them where nothing is drawn.

Please also send `TFTV_MeshHitboxRecord.tsv`, in the same folder as `Player.log`, once in a while.

New log lines to look for:
- `[MeshHitbox] X's <weapon> arcing projectile hit ... at (...), N m from it` for each worm, grenade or mortar round and what it hit (the first 60 of a session).
- `[MeshHitbox] X's <weapon> shot hit Y ... (mesh hit box)` when a bullet hits one of the exact hit boxes.

---

## Stutters from the exact hit boxes

- Blathergut's logs from v1.1.4.39: the exact hit boxes now work (23 kinds of body part found to need them so far, among them the Siren, the Chiron, the Acheron, the Mindfragger and the skirts of sniper armour), but updating a unit's hit boxes took 10 to 28 ms each time, even when nothing needed updating, and 110 ms once for a Triton.
- The cause: TFTV searched the unit's whole body for the body part's vanilla hit colliders at every update, whenever those were switched off.
- Each body part's colliders are now looked up once.
- Not playtested.

## Chiron worms that don't land

- Blathergut (Synedrion haven defence): a Chiron fired six volleys and few worms landed. Two volleys gave no worm at all, and two worms of another volley came down right beside the Chiron.
- The worms' arc is fixed and doesn't steer around anything, so roofs and overhangs near the Chiron can catch them. The game makes a projectile ignore its own shooter, so the Chiron's new exact hit box should not stop its worms, but the log can't show what they hit.
- TFTV now logs what every worm, grenade and mortar round hits, and every bullet that hits an exact hit box. The next mission with a Chiron should tell.

## Base ambush: who ran

- Blathergut asked whether the Siren, an Umbra and worms should have run away at the end of a base ambush.
- The Siren did run: its side had fallen to 14% of its strength and under half of yours, so it broke and ran for an exit, as intended.
- The Umbra did not run: Umbras wander to random spots when they sense nobody, as in the base game.
- The worms in that log advanced and blew up; none of them ran.

## Known and untested

- Untested by testers: everything above, and everything listed as untested in v1.1.4.21 to v1.1.4.39.
- One earlier Mindfragger death without damage (a Rescue Soldiers rescuee) is still unexplained and only logged (`[DeathNoDamage]`).
- Large units such as the Aspida can end their turn with AP left next to a soldier when they find no path to it.
- The Equip All popup can grow taller than the screen when a lot of gear is missing, which hides its close button. Space closes it. This is a base-game problem and is not fixed.
