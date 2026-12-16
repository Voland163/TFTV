# TFTV v1.1.4.31 — Internal Beta 20261207

Changes since the last internal beta, **v1.1.4.30** (Internal Beta 20261205).

This internal test build opens the doorways of Pandoran lair igloos to shots and aim, and stops enemy units from ending up on the same tile or spawning in a spot they can't walk out of. Chirons no longer use their area stun on soldiers who are behind cover. Loading a tactical save no longer grants turn-start bonuses such as Killer Instinct a second time. It also fixes "?" on a held weapon's bar with Harsh Attrition, and a Delirium tooltip that stayed on screen. The igloo fix has been playtested.

## Installing over v1.1.4.30

Replace `TFTV.dll` and `meta.json`. No other files changed.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` from:

- any mission with Pandoran enemies, especially Arthrons, Mindfraggers and Chirons;
- missions on lair maps with igloos;
- tactical saves you load mid-turn;
- any mission where an enemy dies without being hit, or a Mindfragger lets go of a soldier for no clear reason.

New log lines to look for: `[DoorTrim]`, `[SelfBlast]`, `[TurnStartOnLoad]`, `[DeathNoDamage]`, and `[SpawnSpots] ... has no walk to the game's spot`.

---

## Shots blocked by lair igloo doorways

- The collision of the top of a lair igloo bulges into both of its doorways above about 1.2 m. At 1.4 m it seals them, though the arch looks open.
- A soldier couldn't shoot a Chiron through the arch: the game showed no damage prediction, because it didn't count it as a valid shot.
- At the start of each mission, the shape of the arch is now cut out of the igloo top's collision. The rest of the igloo blocks as before.
- TFTV.log: one `[DoorTrim]` line at mission start with the number of igloos and the time taken.
- Playtested: the shot through the arch goes through. On the map tested, 3 igloos took 84 ms.

## Units stacked on one tile

- With simultaneous AI moves, the next unit decides while the last is still walking. A spot a walking unit is heading for should be off limits to the others, but that check never applied to a unit's own options.
- Two Arthrons that decided a second apart both walked to the same tile, and stayed stacked for the rest of the mission. Neither could move again, so each turn they only put their shields up and down. Two Mindfraggers ended up on one tile the same way. Reported by Blathergut.
- The check now removes those spots from every move the AI considers.
- Not playtested.

## Enemy spawned in a spot it can't walk out of

- TFTV moves spawning enemies to a nearby spot in the same deployment zone when the game's spot is in sight of your soldiers or crowded. The new spot could be a pocket closed off by Pandoran growth.
- An Arthron moved 2 m this way never got a single move option. It stood in place for the whole mission and only threw grenades once a soldier came within 6 m. Reported by Blathergut.
- After such a move, the unit now has to have a walk back to the spot the game picked. If it doesn't, it goes back to the game's spot.
- TFTV.log: `[SpawnSpots] ... has no walk to the game's spot` when that happens.
- Not playtested.

## Chiron area stun behind cover

- The AI counted who a blast around the user would hit by distance alone. A Chiron walked to a spot with three soldiers 7 to 9 m away, inside the 10 m range of its area stun but behind cover. Its stun hit only props and a crate.
- Blasts set off around the user now count an enemy only when a line from the blast reaches one of its body parts without passing through walls or cover. The real blast hits along the same lines.
- This covers the blasts the AI sets off around itself, such as the Chiron's area stun.
- TFTV.log: `[SelfBlast]` when a target is left out because the blast wouldn't reach it, at most 20 a turn.
- Not playtested.

## Turn-start bonuses granted again on load

- Loading a tactical save plays the start of the saved turn again. Bonuses given at the start of a turn, such as Killer Instinct and Master Marksman, were then given again, depending on where units stood when the game was saved.
- A Berserker who had moved next to a Triton got Killer Instinct after loading, though it started the turn nowhere near an enemy. A bonus already spent that turn came back the same way.
- While the turn start replays on load, these bonuses are no longer given again: the ones units really had come with the save. Auras are not affected.
- TFTV.log: `[TurnStartOnLoad]` for each bonus not given again, at most 20.
- The log showed it working on the save it was made for.

## "?" on a held weapon's bar (Harsh Attrition)

- When aiming at a Triton holding a Deimos laser assault rifle, the weapon's hit points and armour showed "?". Weapons held by human enemies have no body slot, and the check for what you've learned about a creature's body parts was asking for one.
- Held weapons now always show their real values.
- Not playtested.

## Delirium tooltip stuck on screen

- The Delirium tooltip could appear and stay on screen. The tooltip caught the mouse itself, so moving off the icon never closed it, and a new tooltip could open over an old one and leave it behind.
- The tooltip now ignores the mouse, and the old one closes before a new one opens.
- Not playtested.

## Diagnostics

- **Mindfraggers dying without a hit:** twice now, a Mindfragger riding a soldier died at the start of a turn without taking any damage, and the soldier was freed. In the latest case, the freed soldier was one of the Pandorans' mindfragged Synedrion soldiers, and it joined Phoenix as the base game intends.
- What set the Mindfragger's health to 0 is still unknown. TFTV.log now records `[DeathNoDamage]` with the full chain of game methods whenever a unit's health reaches 0 while no damage is being applied. The `[MCDBG]` line keeps 40 steps of that chain instead of 10.

## Known and untested

- Untested by testers: everything above, and everything listed as untested in v1.1.4.21 to v1.1.4.30.
- The Mindfragger deaths are only logged, not fixed.
- The Equip All popup can grow taller than the screen when a lot of gear is missing, which hides its close button. Space closes it. This is a base-game problem and is not fixed.
