# TFTV v1.1.4.20 — Internal Beta 20261125

Changes since the last internal beta, **v1.1.4.19** (Internal Beta 20261124).

This is an internal test build that fixes the AI turns that never ended in v1.1.4.19. None of it has been playtested yet. There is no new player-facing text.

## Installing over v1.1.4.19

Replace `TFTV.dll` and `meta.json`. No other files changed.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` (in the TestMod/TFTV folder) and `Player.log` after tactical missions, especially any where an AI turn takes unusually long. Haven defences are the most useful this time. The changes below say which log lines to look for.

---

## AI turns that never ended

**Fixed: AI turns stuck forever (Dreamers Awaken, haven defences)**
- With Tactical Tempo's simultaneous AI moves on, an AI turn could go on forever: two units kept choosing a move that never happened, one after the other. Testers had to use `win` to get out (Dreamers Awaken, first NJ turn; a haven defence, Pandoran turn 4).
- Cause: a unit low on AP whose destination has no cover stays where it is (Art of Crab), and the game then rules that move out for the unit's next decision only. The simultaneous-moves loop let another unit decide in between, so the ruling was lost and both units picked the same do-nothing move again and again.
- Now a move that ends without moving is followed straight away by the same unit's next decision, as in the base game. A unit that chooses to end its turn ends it at once. As a safety net, the AI stops asking a unit for the rest of the turn after 4 decisions in a row that change nothing, or after 60 decisions.
- TFTV.log: `[TacticalTempo] AI <unit>: stopped deciding for this turn (...)` if the safety net is ever needed. With the Tactical Tempo debug log on, also `AI <unit>: <action> ended without moving; deciding again`.

## Haven defenders

**Defenders look further for a firing position**
- A New Jericho sniper in a basement sat behind high cover with no line of fire for four turns, with an Arthron 12 m away: it only looked for firing positions within half its move.
- Haven defenders with no shot now look across their whole move for a firing position. A far one scores a little lower, since moving there costs this turn's shot. Spots with cover but no line of fire still only count within half the move, and only to get out of the open. Rescuees (Rescue Soldiers missions) keep the old range.
- TFTV.log: `TFTV AI defender: <unit> takes position, moving <N>m to <spot>, post <score> (...)`.

**Move-and-shoot no longer throws the turn away**
- The same sniper twice stepped out to shoot, found no target from the new spot, and lost the rest of its turn ("can't execute Weapon_ShootAbilityDef. Ability target is null" in Player.log).
- Now, when that happens to an AI unit, the shot is checked again from where it actually stands, the way the AI checked it when deciding. If that still finds nothing, it shoots the nearest other known enemy it has a line of fire to. Only with no shot at all does the turn end as before.
- TFTV.log: `[AI shot fallback] <unit>: ...` says which of these happened.

## Known and untested

- None of these changes have been playtested.
- Tell us if an AI turn still takes minutes, and send the logs.
