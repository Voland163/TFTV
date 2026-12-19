# TFTV v1.1.4.43 — Internal Beta 20261217

Changes since the last internal beta, **v1.1.4.42** (Internal Beta 20261216).

This internal test build lets shots and sight lines through the holes of wire fences, gates and other see-through props, and extends the drawn-shape collision to cover props with decals or glass. Enemy priests now mind control before their squad attacks, enemy gunners stop running into the open with no AP left to shoot, the Pandoran Physiology research bonus finally works (a vanilla bug), and Psychosociology's post-mission Stamina is no longer wiped by a disabled limb. It also adds a key to switch the new prop collision off and on, and a log of how much time the enemy turn spends on physics checks, to measure the cost on slower PCs.

## Installing over v1.1.4.42

Replace `TFTV.dll` and `meta.json`. No other files changed.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` from:

- missions with wire fences, chain-link gates or other see-through props, especially if a shot through a fence's holes is blocked, or a shot hits wire you can't see;
- enemy turns with mind controllers (Sirens, enemy priests) or enemy shotgunners;
- a Geoscape save from after Pandoran Physiology is researched (by you or traded from New Jericho);
- missions where an operative with Psychosociology in the squad comes back with a disabled limb.

**Older or slower PCs:** if you can, play one busy enemy turn, reload, press **Ctrl+Shift+F7** to switch the new prop collision off, reload again (the setting stays for the session) and play the same enemy turn. Send `TFTV.log`; the `[PhysicsCost]` lines compare the two.

If you see a bad hit box or collider, aim at it and press **Ctrl+Shift+F10**, then send the `TFTV_HitboxMarks` folder and `TFTV_HitboxMarks.txt` next to `Player.log`.

New log lines to look for:
- `[Cutout] <material>: ... holes in N% of it` for each see-through texture read at mission start, `[Cutout] a cast went through a hole in ...` (first 20 per mission) and `[Cutout] last mission: N casts went through holes, M met the wire`.
- `[PropCollider] N props got collision for their cut-out parts ...`.
- `[PhysicsCost] before <faction>'s AI turn ...` and `[PhysicsCost] AI turn <faction> ...`, with `prop swap on` or `OFF`.
- `[ResearchBonus] <faction>: <research> researched x1.25 (tags ...)`, once per research.
- `<name> keeps N Stamina from PsychoSociology after the broken-limb reset`.
- `TFTV AI advance: N spots ...` and `[AI squad] <name> saves its turn for mind control ...`.

---

## Shots through wire fences and other see-through props

- Chain-link fences and gates (for example `IN_NoCov_WireFence_2x_B` and `IN_NoCov_WireSmallGate_1x__A`) are drawn as flat panels with the wire painted on in a see-through texture. Their collision was the whole panel, so every shot at a unit behind the wire hit the fence.
- At mission start, props with see-through (cut-out) textures now get two pieces of collision: their solid parts (posts, frames) and their see-through parts. The see-through texture is read once per mission. A shot, a sight line, a damage prediction or the free-aim picker that meets a hole now carries on to what is behind it; one that meets wire is stopped as before.
- Props with sign or dirt decals, or with glass, are no longer left with their old collision: they get their drawn shape too. The decal and glass parts stay solid, but only where the old collision already was.
- Playtested on one map (PX13): free aim and a burst through the chain-link fence hit an Arthron behind it. Other maps are not playtested.

## Enemy mind control

- An enemy priest walked toward the player and shot while its squadmate attacked the soldier it was about to mind control.
- An enemy that can mind control a soldier this turn now acts before the rest of its squad, the others leave that soldier alone, and its own other attacks count for half, so it takes the mind control.
- The reach check now counts the walk to within mind-control range (10 m), not to the soldier's tile.
- Playtested on one map, 6 runs: the priest took the same soldier first every time.

## Enemy gunners advancing

- An enemy shotgunner with no shot from its spot spent all its AP running to a spot with a line of fire 3 to 4 m from the squad, then had no AP left to fire.
- A spot only counts as having a line of fire if the enemy can still afford the shot after walking there.
- Enemies low on AP no longer pick advance spots in the open (the move was cancelled when they got there) or their own tile.
- Playtested on one map, 6 runs.

## Pandoran Physiology (vanilla bug)

- Pandoran Physiology says "Pandoran related research speed increased by 25%". The game recorded the bonus but never used it, so it did nothing.
- Research tagged as Pandoran-related, and every vivisection, now goes 25% faster once you have Pandoran Physiology. The research screen's time estimate shows the faster speed.
- Not playtested.

## Psychosociology Stamina recovery

- Psychosociology's post-mission Stamina recovery was given, then wiped when a disabled limb set the operative's Stamina to zero.
- Operatives with a disabled limb still go to zero Stamina, then get the Psychosociology Stamina back.
- Not playtested.

## Developer keys and logs (tactical missions)

- **Ctrl+Shift+F7**: switch the drawn-shape prop collision off and on for the session. Reload the save for a clean comparison: the switch carries over to the next mission.
- **Ctrl+Shift+F8** (collider overlay): convex colliders are now drawn as the shape physics actually uses.
- **Ctrl+Shift+F10** (marks): each collider the ray meets now lists its layer, whether it is a trigger, whether the point is a hole or wire in a see-through prop, and why the overlay doesn't draw it.
- `[PhysicsCost]` logs the time each enemy turn spends on physics checks. On the playtest map it was the same with the new prop collision on and off (2.9 µs per check).

## Known and untested

- Untested by testers: everything above, and everything listed as untested in v1.1.4.21 to v1.1.4.42.
- A shot that passes a hole in one panel of a see-through prop also passes the rest of that same prop's see-through part. Area checks (no single hit point) still meet the wire.
- An enemy berserker with a pistol still sometimes walks a whole turn without attacking.
- A tester froze with the UI gone after walking up to a Synedrion vehicle in a vehicle-rescue mission. Not reproduced or fixed yet; logs from that mission are welcome.
- The 10 to 15 s freeze after DEPLOY with the deployment phase on is not fixed yet.
