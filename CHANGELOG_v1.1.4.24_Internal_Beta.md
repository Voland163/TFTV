# TFTV v1.1.4.24 — Internal Beta 20261128

Changes since the last internal beta, **v1.1.4.23** (Internal Beta 20261127).

This internal test build fixes two ways an enemy turn could freeze for good, adds a watchdog against any other stuck AI action, and fixes melee units misjudging vehicles. None of it has been playtested by testers yet. There is no new player-facing text.

## Installing over v1.1.4.23

Replace `TFTV.dll` and `meta.json`. No other files changed.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` after tactical missions, and right away if an enemy turn stops progressing. Lines to look for: `[AI watchdog]`, `[AI guard]`, `[AI redecide]`. The diagnostics from earlier betas (`[AI profile]`, `[BashProbe]`, `[MCDBG]`, `[VehicleDoor]`) are still in.

---

## AI turns that never ended

**A broken window could freeze the enemy turn**
- With simultaneous AI moves, enemies decide while others are still walking. A walker breaking a window starts a navmesh update, and a path request made during it failed and stopped the whole enemy turn.
- The path code now uses straight-line distances while the map is updating.
- Any AI action that fails while it is being scored is now dropped from that decision instead of ending the turn. TFTV.log: `[AI guard]`.

**An enemy picking up a weapon could freeze the turn**
- A disarmed enemy walking to a dropped weapon started TFTV's pick-up animation, which failed to start; the pick-up never finished and the turn waited for it forever. This was the first pick-up in any log: it had never worked.
- The pick-up animation now plays without that failing step. If it can't play at all, the enemy takes the item without one.

**Watchdog for any other stuck AI action**
- If nothing on the map changes for 45 seconds during an enemy action (no unit moves, spends AP, loses health, or starts or ends an ability), the action is stopped, any ability still running is ended, that enemy sits out the rest of the turn, and the turn goes on.
- TFTV.log: `[AI watchdog] <unit>'s <action> made no progress for 45 s: stopped`. If you see this line, please send the logs.

## AI behaviour

**Melee enemies now see they can reach vehicles**
- Melee enemies measured their striking distance to a vehicle's centre, which sits inside the vehicle, so they always found "no path" and kept sneaking around the Armadillo instead of attacking it.
- Striking distance now includes the target's size.

## Diagnostics

- `[AI redecide]`: when an enemy waits for its walking teammates before attacking and then decides again, the log shows both decisions, whether they match, what changed during the wait and how long deciding again took. A summary per enemy turn follows.
- Enemy turns where nothing moved at the same time (for example when most enemies panicked) now also get their turn summary.

## Known and untested

- Untested by testers: everything above, and everything listed as untested in v1.1.4.21 to v1.1.4.23.
- The Mindfragger-on-rescuee case is still only logged (`[MCDBG]`), not fixed.
