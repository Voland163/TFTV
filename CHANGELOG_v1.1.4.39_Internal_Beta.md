# TFTV v1.1.4.39 — Internal Beta 20261212

Changes since the last internal beta, **v1.1.4.38** (Internal Beta 20261212).

This internal test build fixes two problems in v1.1.4.38: the stream of error messages when enemies shot at units right next to them, and the exact hit boxes for bulky body parts, which never switched on in v1.1.4.38 and should now work.

## Installing over v1.1.4.38

Replace `TFTV.dll` and `meta.json`. No other files changed.

TFTV settings are not reset by this version.

## What to send back

Same as for v1.1.4.38: `TFTV.log` and `Player.log` from missions where units shoot enemies right next to them, missions against Forsaken, Anu and enemies whose body seems to take shots poorly, and missions with melee enemies. Please also send `TFTV_MeshHitboxRecord.tsv`, in the same folder as `Player.log`; with v1.1.4.38 it was never written.

New log lines to look for are listed in the v1.1.4.38 changelog. `[MeshHitbox] record ...` should now show up at the start of every mission.

---

## Errors when enemies shot at units next to them

- Blathergut: in an Anu haven defence, a stream of errors as soon as the Pandorans started moving (47 in the log).
- They all came from the log line v1.1.4.38 writes when it moves the start of a shot out of a body: asking the game for some units' names failed. The shots themselves were adjusted correctly.
- The log now falls back to another name when the game can't give one.
- A shot's start is also now only moved out of units, never out of buildings or other objects.

## Exact hit boxes never switched on

- The exact hit boxes for body parts whose drawn body sticks out of their hit capsules (v1.1.4.38) did nothing: TFTV read the game's list of a unit's body parts the wrong way, found none, and gave no message. Blathergut's log had no `[MeshHitbox]` line at all.
- They now read the list properly.
- Not playtested: this general version has never run in a game. The earlier version, limited to the Forsaken heavy berserker, was playtested.

## Known and untested

- Untested by testers: everything above, and everything listed as untested in v1.1.4.21 to v1.1.4.38.
- Mesh hit boxes on large units (Scylla, Chiron, Acheron) and many units at once may cost frame time while aiming; slow updates are logged.
- One earlier Mindfragger death without damage (a Rescue Soldiers rescuee) is still unexplained and only logged (`[DeathNoDamage]`).
- Large units such as the Aspida can end their turn with AP left next to a soldier when they find no path to it.
- The Equip All popup can grow taller than the screen when a lot of gear is missing, which hides its close button. Space closes it. This is a base-game problem and is not fixed.
