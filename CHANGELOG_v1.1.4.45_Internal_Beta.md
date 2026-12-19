# TFTV v1.1.4.45 — Internal Beta 20261219

Changes since the last internal beta, **v1.1.4.44** (Internal Beta 20261217).

This internal test build makes Ancient turns quicker and aiming smoother. Hoplites turn with a short rotation instead of their slow chained turn animations, enemy turns on the spot, shield raises and shield lowers play three times faster, and a Hoplite no longer stands still for 8 seconds after firing its beam with its shield up. Free aim rebuilds fewer hit boxes, prepares them while you aim, and repeats the hidden-enemy check only when something has changed. It also fixes a move area that stayed stale after a unit finished walking during the enemy turn.

## Installing over v1.1.4.44

Replace `TFTV.dll` and `meta.json`. No other files changed.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` from:

- missions against Ancients, especially Hoplites and Cyclopses, if their turns, attacks or shields look wrong or slow;
- any mission where aiming feels sluggish or stutters;
- enemy turns where a unit walks while others act at the same time (Tactical Tempo simultaneous moves).

New log lines to look for:
- `[TurnSpeed] <unit> turned at x3 for N s (<facing turn | turn in place | turn clip ...>; ...)` (first 40 per mission).
- `[ShieldSpeed] <unit> <ability> at x3 took N s` and `[QuickTurn] <unit> turns without turn animations`.
- `<unit> fired with its shield up; not redeploying it`.
- `[SlowFrame] N ms (free aim): ...` for frames over 50 ms (40 while aiming and 15 others per turn) and `[SlowFrame] summary ...` per turn.
- `[AimCost] ...` per turn: what free aim cost.
- `[MeshHitbox] pre-built N of M units' boxes during that aim: ...`.
- `[HiddenOutline] target search for ... took N ms` and `[HiddenOutline] <soldier>: nothing changed since the last search, reused it`.

---

## Ancients: quicker turns, shields and turning

- Enemy Hoplites now turn on the spot with a short rotation (about 0.2 s), the way the game turns units that have no turn animations. Before, a turn before a beam shot or a move chained 90-degree turn animations and took 6 to 11 s. This applies to the turn before a shot, a shield or an overwatch, and to the turn at the start of a walk.
- Every other enemy turn on the spot plays three times faster. This includes the turn animations inside an attack, such as the Hoplite's step aside before and after a shield strike.
- Enemy shield raises and shield lowers play three times faster.
- A Hoplite that fired its beam with its shield already up no longer raises it again. The game played no animation for that and waited 8 s for it to end.
- An enemy raising or lowering a shield no longer waits for walking units to arrive first.
- Checked in test missions: the Hoplites' turns before moves and shots went from 2 to 3.6 s (already at x3) to 0.2 to 0.5 s, and no 8-second wait came up.

## Move area after a walk in the enemy turn

- With Tactical Tempo's simultaneous moves, the move area of a unit could stay as it was before another unit finished walking. A berserker on a rooftop in an Overrun mission was shown a move area that no longer matched.
- The move areas are now worked out again whenever a walking unit arrives.
- Not playtested.

## Smoother aiming

- Free aim rebuilds the mesh hit boxes only when a unit's pose has really changed, and at most 4 times a second while you move the reticle.
- A burst no longer rebuilds the hit boxes for every bullet. The stall at the start of a burst went from about 800 ms to about 30 ms.
- While you aim, the frozen units' hit boxes are built ahead of time, nearest first, a few milliseconds per frame. The build starts only after the game's own slow frame at the start of aiming, so it no longer adds to it.
- The red outline of hidden enemies used to run the game's full target search twice a second while you aimed, up to 50 to 60 ms each time. It now searches only when the soldier, the weapon, the spot, the enemies or the squad's action points change, and keeps the result between aims.
- While units are frozen for aiming, the game's soldier aiming scripts are paused too, so their upper bodies stay still.
- Checked in test missions: aiming frames over 50 ms went from 1.3 to 3.7% to under 1%. The remaining slow frame when aiming starts (about 120 to 150 ms) is the game's own and is the same with TFTV's hit boxes off.

## Developer keys

- Ctrl+Shift+F6 switches TFTV's mesh hit boxes off and on, to compare with the game's own. Each press writes the costs so far to the log.
- Ctrl+Shift+F4 shows the units' own game hit boxes in yellow: through walls, then on top, then off.

## Known and untested

- Untested by testers: everything above, and everything listed as untested in v1.1.4.21 to v1.1.4.44.
- The Cyclops still turns with its turn animations (at x3).
- A Hoplite's torso was seen turning during free aim while frozen; the cause is not known.
- The game's own free-aim damage preview still takes 36 to 62 ms in some frames.
- A Heavy with the shield riposte drill shows its shield on its back after a load instead of deployed.
- The Punisher perk lowers the willpower of Ancient automata, which it shouldn't.
- An enemy berserker with a pistol still sometimes walks a whole turn without attacking.
- A tester froze with the UI gone after walking up to a Synedrion vehicle in a vehicle-rescue mission. Not reproduced or fixed yet.
- The 10 to 15 s freeze after DEPLOY with the deployment phase on is not fixed yet.
