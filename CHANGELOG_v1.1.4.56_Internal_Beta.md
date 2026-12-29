# TFTV v1.1.4.56 — Internal Beta 20261229

Changes since the last internal beta, **v1.1.4.55** (Internal Beta 20261229).

This small internal test build fixes melee attacks on vehicles. Since v1.1.4.53, once somebody had shot at a vehicle, melee attacks could no longer find it: Arthrons with pincers walked around a Scarab and never struck it. The AI also judged such an attack by the vehicle's thickest armour and found it not worth making.

## Installing over v1.1.4.55

Replace `TFTV.dll` and `meta.json`. Nothing else is needed.

Keep the standard body file (Assets/TFTV_StandardBody.bin) from v1.1.4.47.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` from any mission with a vehicle on either side. Above all, tell us whether melee enemies attack your vehicle, and whether your own soldiers can strike an enemy vehicle in melee after it has been shot at. Everything asked for in v1.1.4.49 and v1.1.4.52 to v1.1.4.55 is still useful.

---

## Melee attacks on vehicles

- A melee attack looks for its targets with the game's own hit shapes. TFTV replaces those with the drawn shape of the unit as soon as a shot goes near it, and nearly all of a vehicle's shapes were then gone for the attack. They are now put back while a melee attack looks for targets. Shots go by the drawn shape, as before.
- This concerned everybody's melee attacks, the player's included. Before v1.1.4.53 it could only happen with Freeze Idles While Aiming switched on.
- Soldiers and most Pandorans could still be struck, but some of their body parts could not. All parts within reach can be struck again.

## Enemy AI

- When sharing out targets, the AI measured attacks on a vehicle against its thickest plate. Two pincer strikes at a Scarab came out as not worth making. Melee and explosive attacks on a vehicle now count with the average of its working parts, since any of them can be hit.

## Known and untested

- Seen working in a replay of the tester's mission: both Arthrons walked up to the Scarab and struck it twice each. Before, neither attacked.
- A soldier's melee attack finds an enemy Scarab from all four sides, but the strike itself was not played. Vehicles other than the Scarab were not tried.
- Untested by testers: everything listed as untested in v1.1.4.21 to v1.1.4.55.
