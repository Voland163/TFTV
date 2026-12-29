# TFTV v1.1.4.54 — Internal Beta 20261229

Changes since the last internal beta, **v1.1.4.53** (Internal Beta 20261228).

This small internal test build fixes two faults in the enemy AI found in a tester's log: melee units ended their turn with most of their AP unused after one short step, and units spent their turn on covering fire for a charge that could not reach anybody. A save made with an old Aircraft Rework beta is now also recognised when the beta is switched off, and the mod is about 70 MB smaller.

## Installing over v1.1.4.53

Replace `TFTV.dll` and `meta.json`. Nothing else is needed.

The picture files of v1.1.4.53 can stay as they are. `TFTV.pdb`, if you have one next to the DLL, can be deleted: the game does not use it and it is no longer part of the mod.

Keep the standard body file (Assets/TFTV_StandardBody.bin) from v1.1.4.47.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` from any mission against Pandorans with Arthrons or other melee units, or against human enemies with melee units. Above all, tell us about enemies that stop short with nothing in their way, or that fire at long range for no reason you can see. Everything asked for in v1.1.4.49, v1.1.4.52 and v1.1.4.53 is still useful.

In the log, `[AI decide]` tells what each enemy did and with how much AP, and `[AI squad] suppression` why it did or did not give covering fire.

---

## Enemy AI

- A unit without a gun could move up only once a turn: an Arthron that took a short step into cover ended its turn there with 16 of its 23 AP left. It can now move up a second time, as units with guns already could. Two advances a turn is the limit for all of them.
- Covering fire for a charge was ordered whenever the target was near enough in a straight line. A Triton spent its whole turn firing at 37 m, with a 17 % chance to hit, so that an Arthron could reach a target it had no way of reaching. It is now ordered only if the charging unit has the AP for the way there and for the attack. Dash, jumps, flamethrowers, and worms and drones that explode are taken into account.
- Not changed: enemies that have not noticed anybody yet still wander about, even if others on their side are fighting. That is the game's own rule, and what makes it possible to sneak up on them.

## Saves

- With the Aircraft Rework beta switched off, TFTV does not load a save made with it on, but offers to switch the beta on and restart. Some saves from before the base rework (August 2026) were not recognised as such, and the game froze on the loading screen. They are now recognised by the items that only the rework has.

## Size of the mod

- 82 pictures that nothing uses were removed, and the largest of the others saved again at a smaller size. The full mod folder went from 181 to 111 MB.

## Known and untested

- The two AI fixes were seen working in a replay of the tester's mission: the same Arthron took its short step and then moved up again with the AP it had left, and two Tritons pinned down soldiers before the Arthron charged in and struck. Covering fire for units that Dash, jump, burn or explode has not been seen in a fight.
- All screens and event pictures were checked for missing files, with the beta on and off: none.
- Untested by testers: everything listed as untested in v1.1.4.21 to v1.1.4.53.
