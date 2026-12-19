# TFTV v1.1.4.44 — Internal Beta 20261217

Changes since the last internal beta, **v1.1.4.43** (Internal Beta 20261217).

This internal test build is checked against Phoenix Point 1.35 and lets units see and mind control through the holes of wire fences, the same way shots already went through them. It fixes two base-game bugs seen after loading a save: a blown-up ladder could be climbed again, and a soldier killed in a crouching or climbing pose could stay upright. Haven defenders no longer walk into the open next to an enemy they can't shoot, an incident's intro event is now cleared from its site, and reloading a mission with wire fences is faster.

## Installing over v1.1.4.43

Replace `TFTV.dll` and `meta.json`. No other files changed.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` from:

- missions with wire fences or chain-link gates, especially if a unit behind the wire can or can't be seen or targeted when you don't expect it;
- loads of a save where a ladder or drain pipe was destroyed, or where a dead body still stands or kneels;
- haven defences, especially if a defender ends its turn next to an enemy in the open.

New log lines to look for:
- `[Cutout] a sight line went through a hole in ...` (first 20 per mission) and `[Cutout] last mission: N sight lines went through holes`.
- `[ClimbLink] N climb link(s) of props loaded broken switched off: ...`.
- `[DeadPose] <unit> (<name>): corpse held by nothing stood N m tall; dropped as a ragdoll` and `[DeadPose] <unit> after its ragdoll fall: ...`.
- `TFTV AI: <name> is expected to mind control <soldier> ... [its WP .. ; <soldier> WP n (worth w): weight a x will b x limbs c = score; ...]`.
- `[Cutout] ... textures, N of them kept from an earlier load` in the `[PropCollider]` line.

---

## Phoenix Point 1.35

- Checked TFTV against the new game version: every TFTV patch still finds its target and nothing else needed changing.

## Seeing and mind controlling through wire fences

- Shots already went through the holes of chain-link fences and gates, but sight did not. Seeing a unit and targeting abilities (mind control among them) still treated the whole fence panel as a wall, so a Priest couldn't mind control a soldier standing right behind a fence.
- Sight lines now go through the holes too, and are stopped by the wire as before. This works both ways: enemies also see and target through wire fences.
- Playtested on the tester's save: the Priest could target the soldier behind the fence.

## Blown-up ladders climbable again after a load (vanilla bug)

- A ladder destroyed in a mission stops units climbing the wall, but after saving and loading the climb was back.
- After a load, the climb route of every ladder or drain pipe saved as destroyed is now switched off.
- Playtested on the tester's save.

## Dead bodies left upright after a load (vanilla bug)

- A soldier killed on a ladder stayed kneeling on the wall top after the save was loaded.
- After a load, a body that isn't lying down and isn't held by anything now falls the way the game drops a dying soldier.
- Playtested on the tester's save.

## Haven defenders

- In an Anu haven defence, the Arthrons had their shields deployed toward the defenders, so the defenders had no shot. An Assault walked into the open, to under 3 m from an Arthron Brute, and ended its turn there with AP left.
- Defenders may only move closer to the enemy if they end behind cover. That check measured only the enemy nearest to where the turn began; it now counts every known enemy.
- A spot right next to an enemy no longer counts as a firing position for a defender with no shot from it.
- Not playtested.

## Incidents

- An incident's intro event is now cleared from its site once the incident starts. TFTV looked for a game method that doesn't exist, so the event was left there.
- Not playtested.

## Faster reloads with wire fences

- The see-through textures of wire fences are read once per mission at mission start. On a tester's PC, reloading the same mission spent 1.2 to 2.4 s reading them again.
- They are now kept between loads of the same mission. They are emptied when another mission no longer uses them, and when you go back to the Geoscape or the main menu.

## Known and untested

- Untested by testers: everything above, and everything listed as untested in v1.1.4.21 to v1.1.4.43.
- An enemy mind controller picks its target at the start of its side's turn from the soldiers its side knows about; if one of its squadmates reveals a better target first, it switches. It can also hold a soldier it can't actually target that turn.
- An enemy berserker with a pistol still sometimes walks a whole turn without attacking.
- A tester froze with the UI gone after walking up to a Synedrion vehicle in a vehicle-rescue mission. Not reproduced or fixed yet.
- The 10 to 15 s freeze after DEPLOY with the deployment phase on is not fixed yet.
