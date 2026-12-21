# TFTV v1.1.4.48 — Internal Beta 20261221

Changes since the last internal beta, **v1.1.4.47** (Internal Beta 20261221).

This internal test build fixes the standard body of enemies that were still hidden when the mission started: it stood upright while they crouched, so aiming at a crouching soldier's head hit the torso and aiming at his back hit a leg (reported by Blathergut on Dreamers Awaken).

## Installing over v1.1.4.47

Replace `TFTV.dll` and `meta.json`. No asset files changed; keep the standard body file (Assets/TFTV_StandardBody.bin) from v1.1.4.47.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` from any mission with Freeze Idles While Aiming on, especially if aiming at a part of a soldier highlights another part.

New log line to look for:
- `[MeshHitbox body] <unit>: N of M transforms are its target dummy's, left out of the body's bones` for the first six units of a session.

---

## Hit boxes (Freeze Idles While Aiming on)

- The game keeps a posed copy of every unit to aim at, with its own skeleton stored inside the unit under the same bone names. Enemies are set up before they are seen, with none of their armour drawn, so their standard body could be tied to that copy's skeleton, which stands in its idle pose. The body is now always tied to the unit's own skeleton. Checked in game on Blathergut's save: the head, torso and legs of crouching New Jericho soldiers highlight the right part.

## Known and untested

- Untested by testers: everything listed as untested in v1.1.4.21 to v1.1.4.47.
- A held weapon still blocks a blast aimed at the soldier holding it. This is how the unmodded game works.
- The Cyclops still turns with its turn animations (at x3).
- A Hoplite's torso was seen turning during free aim while frozen; the cause is not known.
- An enemy berserker with a pistol still sometimes walks a whole turn without attacking.
