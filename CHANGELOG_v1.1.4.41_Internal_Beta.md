# TFTV v1.1.4.41 — Internal Beta 20261215

Changes since the last internal beta, **v1.1.4.40** (Internal Beta 20261213).

This internal test build makes enemy soldiers fight more sensibly: they leave fire instead of standing in it, keep their stepped-out firing position between shots, fall back only a short way and only when they have no shot left, and use Quick Aim when it buys an extra shot, including against vehicles. It also makes shots that step out of cover faster, keeps bodies from vanishing when something explodes, gives the heavy berserker armour exact hit boxes, sends the Citadel Scylla to only one haven attack per wave, and rewrites the Phoenixpedia fire entry.

## Installing over v1.1.4.40

Replace `TFTV.dll` and `meta.json`, and this file:

- `Assets/Localization/TFTV_Phoenixpedia.csv`

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` from:

- missions with fire, especially if enemies stay in it or walk through it;
- fights with enemy Assaults, Berserkers with poison spikes, or anyone shooting from behind cover;
- haven defences against Pandorans, especially with the Citadel Scylla;
- any mission where a body disappears, or where free aim at an enemy shows no damage prediction.

Please also send `TFTV_MeshHitboxRecord.tsv`, in the same folder as `Player.log`, once in a while.

New log lines to look for:
- `[FireAI] X enters a burning tile ... -> N damage` for every move into fire, by either side.
- `[StaySteppedOut] X steps back after N shot(s)` and `X back behind cover in N s`.
- `[StepOutAim] X: HL_ShootAim (...) skipped from a to b, saving N s` and `[ShotTiming]` (time spent in each phase of a shot).
- `[ClassSkills AI] X won't use BC_QuickAim: ...` when an enemy skips Quick Aim, and why.
- `[CorpseSupport] X died standing at ... body kept, floor under its feet`.
- `[AimMiss] free-aim ray picked nothing, passing ...` when free aim passes close to a unit but picks nothing.
- `[EnemyNames] X is already on the map; drawing another name`.

---

## Enemies and fire

- In a playtest, Forsaken stood in fire, or walked back into it.
- A unit that heals itself now first walks to the spot it chose. Before, it healed standing where it was, in the fire.
- Every spot an enemy considers is now scored down if it burns, not only the spots of plain moves. Standing still counts as the unit's own tile.
- A low-AP unit on a burning tile may now leave it. Before, a rule against stepping out of cover with too few AP for a shot kept it in place.
- Not playtested; the walk before a self-heal has not happened in a log yet.

## Shots from behind cover

- Berserkers with poison spikes took about 5.5 s per shot: after stepping out, the game waited for a 1.9 s aiming animation to finish. That animation is now skipped to its end once the step out is done.
- An enemy that fires twice from the same spot now stays stepped out between the shots, instead of stepping back in and out again. It steps back behind cover after its last shot.
- An enemy whose next shot was planned from a neighbouring tile with the same target in sight now fires from where it stands. Before, a berserker shuffled between two cover spots either side of its firing tile.
- Playtested: the step-out skip and staying out between shots.

## Falling back after a shot

- An enemy that has shot and is seen now falls back only as far as it needs to. Before, every hidden spot scored the same and the farthest won, so one ran 13 m.
- It doesn't fall back while it can fire the same gun again from where it stands and the shot is worth it.
- Playtested: the shorter fall back.

## Quick Aim

- Enemy Assaults use Quick Aim only after they have acted this turn, and only when it buys an extra shot. Quick Aim can be used twice a turn, and this is now counted: with 9 AP left and a 9 AP shotgun, two Quick Aims make two shots of one.
- The extra shot must be worth it: its damage, on the body part it hurts most, must take at least a fifth of the target's health. For a vehicle this is measured against its side's typical soldier, so a shotgun burst for 50 to 100 on an Armadillo counts.
- In a playtest, a shotgun Assault shot an Armadillo every turn without ever using Quick Aim.
- Not playtested.

## Enemies' damage estimates against vehicles

- Enemies with Gauss and laser rifles judged that they could not hurt an Armadillo (0 per shot) and so didn't look for a spot to shoot it from. The estimate used the vehicle's thickest armour (the front, 60), while real hits on its sides and turret did 20 to 26.
- The estimate now uses the body part the gun hurts most, which is how the AI picks where to shoot.
- Not playtested.

## Bodies vanishing

- In a playtest, a soldier who bled out at the start of a turn vanished, in the same moment a burning gas pump blew up nearby.
- When anything on the map is destroyed, the game checks every body for floor under it and sends bodies with none off the map. It measured from the body's middle while she was still standing, found no floor there, and removed her.
- A body that is still upright with floor under its feet is now kept.
- Not playtested.

## Heavy berserker armour

- Free aim at a heavy berserker's armour gave no damage prediction and no hit. The check that decides which body parts need exact hit boxes had wrongly found the heavy torso and arms fine, and saved that.
- These three body parts now always get exact hit boxes, whatever the saved record says.
- Playtested: aiming at the armour works.
- `[AimMiss]` logs what the aim ray hit when free aim passes close to a unit and picks nothing.

## Citadel Scylla in haven attacks

- A tester found Scylla haven attacks too easy, and asked whether the Citadel's Scylla attacked many havens at once.
- The Citadel's Scylla now joins only one haven attack of each wave.
- Haven defence logs now also show the attackers' points and what is held back for reinforcements.
- Not playtested.

## Other fixes

- Kill objectives (kill the Revenant, kill the Scylla) could be dropped for the whole mission when the deployment phase was on, because no enemy was on the map yet.
- Base defence missions no longer write "Facility damaged" to the Geoscape log for every facility switched to damaged for the mission map.
- A briefing for an abandoned base infestation no longer throws an error; it had shown up in 6 tester logs since 2026-11-28.
- Enemy reinforcements no longer get names already used on the map. The name lists refill on every load, so after loading a tactical save, two Fallen Ones could share a name.
- The red silhouette for enemies in or behind Mist or fire is no longer drawn on an enemy standing right next to the shooter.
- A failed path search now logs which code asked for it.

## Phoenixpedia: fire

- The English text of the fire entry is rewritten to match how fire works: an incendiary hit sets every body part on fire; values don't stack (the higher stays); at the start of each turn the value drops by 10 (20 with fire resistance), then deals that value minus armour; Hit Points take the average; healing items put it out; and fire on the ground only takes Hit Points.
- Other languages still have the old text.

## Known and untested

- Untested by testers: everything above, and everything listed as untested in v1.1.4.21 to v1.1.4.40.
- Burning has no linked debuff outside Harsh Attrition: the limb malus is only on with Harsh Attrition.
- The 10 to 15 s freeze after DEPLOY with the deployment phase on is not fixed yet.
- One earlier Mindfragger death without damage is still unexplained and only logged (`[DeathNoDamage]`).
