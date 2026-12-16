# TFTV v1.1.4.27 — Internal Beta 20261130

Changes since the last internal beta, **v1.1.4.26** (Internal Beta 20261130).

This internal test build makes enemies cast Instil Frenzy when their allies can still use it, fixes one more way an enemy turn could stop, and makes the Flinching option take effect during a mission. None of it has been playtested by testers yet.

## Installing over v1.1.4.26

Replace `TFTV.dll` and `meta.json`. No other files changed.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` after missions against Sirens or Anu priests, and after any enemy turn that stops. New log line to look for: `[Frenzy]`.

---

## Enemy AI: Instil Frenzy

- Instil Frenzy gives allies within 20 tiles 33% more Speed and panic immunity for two turns. An ally only gets the extra movement this turn for the AP it still has: one that hasn't acted gets all of it, one that has finished its turn gets nothing until next turn.
- Enemies could cast it at the end of their turn, after their allies had already moved, with no enemy anywhere near (a Siren Harbinger in a playtest).
- Now an enemy casts it only when:
  - its faction knows where at least one of your units is;
  - the allies it reaches (not already frenzied, not Chirons) still have at least two full turns of AP between them.
- An enemy that will cast it at the start of the turn now acts first, so its allies move after being frenzied.
- Applies to Sirens and Anu priests.
- TFTV.log: `[Frenzy]` for each caster at the start of the enemy turn, saying whether it acts first and how many allies it reaches.

## Enemy turn could stop after a unit took too long to move

- With simultaneous enemy moves, a unit still walking after 45 s is treated as arrived. Its move could stay marked as running, and the enemy turn would then wait on that unit forever.
- The move is now ended properly, and the unit sits out the rest of its turn.

## Flinching option during a mission

- Changing Flinching in the TFTV tab of the game Options during a mission saved the setting, but shots kept the old behaviour until the mission was loaded again.
- The change now applies at once. During a Bullet Hell turn it takes effect when Bullet Hell ends, and while a shot is playing it applies from the next shot.

## Known and untested

- Untested by testers: everything above, and everything listed as untested in v1.1.4.21 to v1.1.4.26.
- The Mindfragger-on-rescuee case is still only logged (`[MCDBG]`), not fixed.
