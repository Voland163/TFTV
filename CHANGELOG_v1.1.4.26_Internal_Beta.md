# TFTV v1.1.4.26 — Internal Beta 20261130

Changes since the last internal beta, **v1.1.4.25** (Internal Beta 20261129).

This internal test build fixes an enemy turn that could freeze when a fence or window broke during simultaneous enemy moves, and dead Chirons that stood up again after loading a save.

## Installing over v1.1.4.25

Replace `TFTV.dll` and `meta.json`. No other files changed.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` after any enemy turn that stops, and after loading a save with dead Chirons on the map. New log lines to look for: `[PathDuringMapUpdate]`, `[DeadPose]`.

---

## Enemy turn froze after a fence broke

- With simultaneous enemy moves, a unit can pick its next action while another is still walking. When something broke during that time (a metal fence exploding, a window shattering), the game rebuilt the map's walking grid. Any path asked for during that rebuild raised an error. Reported case: an enemy was choosing where to move while the grid was rebuilt, the error stopped the whole enemy turn, and the game stayed on the Pandoran turn.
- A path asked for during the rebuild now counts as "no path for now": the unit plans as if that spot were out of reach for that moment, and the turn carries on.
- A move range worked out during the rebuild is not kept; it is worked out again on the next request.
- v1.1.4.24 fixed this in one place in the AI. This fix covers every place that asks for a path.
- TFTV.log: `[PathDuringMapUpdate]` the first few times it happens.
- Not playtested yet.

## Dead Chirons standing after loading

- Old vanilla bug. A Chiron has no ragdoll: its corpse is the end of its death animation, turned into a static mesh once the animation ends. After loading, the game made that static mesh before anything had put the corpse back in its death pose, so it was made from the standing pose.
- Chirons (and any other unit without a ragdoll) that are already dead when a save loads are now put in the last frame of their death animation right before that happens. Units that die during play are not affected.
- TFTV.log: `[DeadPose]` for each corpse posed.
- Playtested: two dead Chirons now lie down after loading.

## Known and untested

- Untested by testers: everything listed as untested in v1.1.4.21 to v1.1.4.25.
- A path search that runs in the background (the move-range precalculation) can still fail once with "Collection was modified" while several units move at once. It only shows in Player.log and the game recovers.
- The Mindfragger-on-rescuee case is still only logged (`[MCDBG]`), not fixed.
