# TFTV v1.1.4.22 — Internal Beta 20261126

Changes since the last internal beta, **v1.1.4.21** (Internal Beta 20261126).

This is a small internal test build with one AI fix for haven defenders, from Blathergut's NJ haven defence report. It has not been playtested yet. There is no new player-facing text.

## Installing over v1.1.4.21

Replace `TFTV.dll` and `meta.json`. No other files changed.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` after tactical missions. Haven defences are the most useful this time, especially their first turn. The diagnostics from v1.1.4.21 (`[AI profile]`, `[BashProbe]`) are still in.

---

## Haven defenders

**Defenders take cover on turn 1 instead of standing in the open**
- In an NJ haven defence, on the first turn, before anyone had seen the attackers, the New Jericho Assault and Heavy moved to tiles with no cover at all. They were swarmed there.
- Cause: with no enemy known yet, TFTV's "is this a good firing position" check rated every tile as perfect, so cover was never weighed.
- Now, until an enemy is known, a defender rates spots by their cover toward where the attackers will come from (their deploy zones). It moves only within half its move, and stays put if it is already in cover.
- TFTV.log: `TFTV AI defender: <unit> takes position, moving <N>m to <spot>, post <score> (no known enemy: cover toward their deploy zones), cover <score>`.

## Known and untested

- Untested: this fix, and everything listed as untested in v1.1.4.21.
- Where defenders spawn is still the base game's layout, so a defender can still start in the open.
