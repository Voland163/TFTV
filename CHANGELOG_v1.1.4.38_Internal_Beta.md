# TFTV v1.1.4.38 — Internal Beta 20261212

Changes since the last internal beta, **v1.1.4.37** (Internal Beta 20261212).

In this internal test build, free aim at an enemy right next to the shooter now faces the enemy, shows a damage prediction, and hits what the reticle is on, because shots no longer start inside the target's body. Body parts whose drawn body is much bigger than their hit box, such as the Anu heavy berserker torso worn by Forsaken, now get a hit box of the exact shape of what is drawn, so a shot through the visible body no longer misses; TFTV finds these body parts on its own and keeps a record of them. Melee enemies no longer waste Dash when they have a shot and can't reach anyone to strike, rush a soldier together when they can overwhelm it instead of shadowing it from cover, and no longer step away from the soldier they are after.

## Installing over v1.1.4.37

Replace `TFTV.dll` and `meta.json`. No other files changed.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` from:

- missions where you shoot enemies standing next to your soldier, in free aim or not;
- missions against Forsaken, Anu and any enemy whose body seems to take shots poorly (shots passing through it, or hitting it where nothing is drawn);
- missions with melee enemies: bandits with axes, berserkers, Forsaken;
- any mission where aiming or the enemy turn stutters near enemies.

Please also send `TFTV_MeshHitboxRecord.tsv`, in the same folder as `Player.log`. It lists the body parts TFTV has judged so far.

New log lines to look for:
- `[PointBlank] X's muzzle reached into Y ...: shot origin pulled back ...` when a shot's start is moved out of a body.
- `[MeshHitbox] <body part> (on <unit>): N% of M drawn points more than 6 cm outside the vanilla hit box ... -> mesh hit box | vanilla hit box kept` for every body part judged, and `[MeshHitbox] record ...` at the start of a mission.
- `[MeshHitbox] baking ... took N ms` when updating a hit box is slow.
- `TFTV AI dash: X won't dash: ...`
- `TFTV AI rush: X can't strike anyone this turn (...) but rushes Y in the open (...)`

---

## Free aim at an enemy right next to the shooter

- Playtest: a mind-controlled Forsaken with a hand cannon, 1 m from another Forsaken. Entering free aim, the camera first pointed away from the enemy; aiming at its arm showed no damage on the arm; the shot hit the torso.
- The gun's muzzle was 1 m in front of the shooter, which put it inside the target's torso. The free-aim camera, the damage prediction and the bullet all start from the muzzle, so the camera had no direction to look in, the prediction started inside the torso, and the bullet hit the torso it started in.
- Now, when an enemy stands so close that the muzzle reaches into its body (at any height), the shot starts from just in front of the body instead, on the line from the shooter. Free aim faces the enemy, the prediction shows what the reticle is on, and the bullet hits the first body part on that line.
- Playtested for the camera and the arm shot.

## Hit boxes that match the drawn body

- Playtest: aiming in free aim at the hunched back of a Forsaken, 1 m and 2 m away, showed no damage prediction and the shot flew past into the scenery.
- The game hit-tests units with simple capsules along their skeleton, not with the drawn body. The Anu heavy berserker torso is drawn with the bulky Regenerator body, about 0.7 m across, around a chest capsule 0.3 m across, so the reticle passed between the capsules.
- Now, body parts whose drawn body sticks out of their hit capsules get extra hit boxes of the exact shape of what is drawn, in the current pose. A hit on them counts on that body part. The vanilla capsules stay.
- TFTV judges each kind of body part once, the first time a shot can reach a unit wearing it: if more than 20% of its drawn surface lies more than 6 cm outside every hit capsule of the unit, it gets the exact hit box. The verdict is kept in `TFTV_MeshHitboxRecord.tsv` next to `Player.log`, so each kind is judged once ever, not every mission. Body parts that pass keep their vanilla hit box and cost nothing.
- To keep it cheap, a unit's hit boxes are only updated when a shot can reach it (near the free-aim reticle, the line of a damage prediction, or a bullet about to be fired), and only if its pose has changed.
- The aim is to collect a closed list of the body parts that need this from your records, and then stop judging.
- Playtested on the Forsaken heavy berserker torso and arms. The judging, the record, and every other body part are not playtested; the 20% and 6 cm thresholds may change.

## Melee enemies and Dash

- Playtest: a Forsaken berserker with a pistol shot at a soldier 9 m away dashed toward her, could not reach her for a blade strike, and fired one shot instead of three.
- A plain Dash costs a quarter of a unit's AP and covers up to half its movement, so it always beats walking the same way; the only waste was dashing when it brought no strike.
- Now an enemy doesn't dash when it can already walk up and strike, dashes when only a Dash brings a strike within reach, and otherwise doesn't dash if it has a shot to take from where it stands.
- Not playtested.

## Melee enemies that shadowed a lone soldier

- Zig Zig Zog: two scavengers with axes followed a lone Assault up the side of the map for four turns, always a few AP short of a strike, hiding or stopping 7-12 m away, so she rescued the vehicle untroubled.
- Hiding is still the rule for melee enemies that can't strike this turn, since rushing into the open too often gets them shot. But such an enemy now rushes a soldier it could reach and strike by the end of its next turn when there is a good chance to overwhelm it:
  - the soldier is bleeding, below 60% of their Hit Points, stunned, paralysed, or carrying paralysis of at least a quarter of their threshold; or
  - its side brings 2 to 1: the melee enemies that could reach that soldier by next turn are at least twice the soldier and the soldier's allies within 8 m.
- A rushing enemy picks spots by how close they bring it to that soldier, cover or not.
- One scavenger also stepped 3.8 AP away from the soldier it was after, to a hidden spot. A melee enemy's first move of a turn may still go sideways, but no longer more than half a metre further from the nearest enemy on foot (where the walking distances were measured rather than estimated).
- Not playtested.

## Known and untested

- Untested by testers: everything above, and everything listed as untested in v1.1.4.21 to v1.1.4.37.
- Mesh hit boxes on large units (Scylla, Chiron, Acheron) and many units at once may cost frame time while aiming; slow updates are logged.
- One earlier Mindfragger death without damage (a Rescue Soldiers rescuee) is still unexplained and only logged (`[DeathNoDamage]`).
- Large units such as the Aspida can end their turn with AP left next to a soldier when they find no path to it.
- The Equip All popup can grow taller than the screen when a lot of gear is missing, which hides its close button. Space closes it. This is a base-game problem and is not fixed.
