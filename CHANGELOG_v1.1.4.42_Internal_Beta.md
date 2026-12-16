# TFTV v1.1.4.42 — Internal Beta 20261216

Changes since the last internal beta, **v1.1.4.41** (Internal Beta 20261215).

This internal test build makes shots hit what is drawn. Cover props on every map (crates, sofas, fences, slotted panels, alien coral and tentacles) now block shots with their drawn shape instead of collision that sticks out past it, and with Freeze Idles While Aiming on, every body part of every unit gets hit boxes that match what is drawn. It also fixes Umbras and other Pandorans scoring spots farther from their target as closer, and adds developer keys to show and mark colliders.

## Installing over v1.1.4.41

Replace `TFTV.dll` and `meta.json`. No other files changed.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` from:

- any mission, but especially on maps with a lot of cover (havens, cities, nests), and especially if a shot hits empty air next to cover, or goes through cover;
- missions with Umbras, Scyllas, Chirons or Acherons;
- missions where a unit's armour, weapon or limb can't be hit in free aim, or is hit where nothing is drawn.

If you see a bad hit box or collider, aim at it and press **Ctrl+Shift+F10**: it saves a screenshot to the `TFTV_HitboxMarks` folder next to `Player.log` and writes what the aim ray met to `TFTV_HitboxMarks.txt` in the same place. Please send both.

New log lines to look for:
- `[PropCollider] N of M cover prop(s) now block shots with their drawn shape (...)` at mission start, and `[PropCollider] left alone, <reason>: ...` for props that kept their old collision, and why.
- `[PropCollider cost] mission start: N ms = ...` and `[PropCollider cost] per ray against a prop ...`.
- `[MeshHitbox cost] ...` per turn and per mission, and `[MeshHitbox] ... cape or coat, no mesh hit box`.
- `[HitboxMark] ...` for each Ctrl+Shift+F10 mark.
- `TFTV AI closest path: N walks over the AI's path cap ... estimated from straight lines instead of vanilla's 8 m`.

---

## Cover props block shots with what is drawn

- Many map props block shots with simple collision shapes that reach past what is drawn: a sofa's collider is the full 1 m tile; a supply crate's is about 5 cm bigger on every side; a buttress's is a plain slab where the drawn one is chamfered 50 cm in; a metal fence's fills the gaps between its rails; a slotted panel's fills its slots; alien coral and tentacles are wrapped in piles of convex pieces, with up to a third of their collision more than 10 cm outside what is drawn.
- At the start of every tactical mission, every cover prop on the map now gets its drawn shape as its collision. Shots past a prop's corner, through a fence's gaps or a panel's slots, and between coral tubes now go through.
- Props with see-through parts (wire fences, nets, foliage, glass) keep their old collision, so their drawn shape doesn't block shots through holes you can see through. Walls, buildings and floors are not changed.
- Copies of a prop share one collision shape. On a nest map this took 67 ms at mission start for 145 props, and checking a shot against these props is about 4 times faster than before.
- Playtested: an ambush map (sofas, crates, buttresses, window corners, fence, slotted panel) and a nest. Every other map is not playtested yet.

## Hit boxes for every body part (Freeze Idles While Aiming on)

- Many body parts, armour pieces and weapons had hit boxes smaller or bigger than what is drawn. 225 of 286 parts checked by hand on 31 kinds of unit needed fixing.
- With **Freeze Idles While Aiming** on (TFTV options, Tactical Tempo), every body part and held item of every unit now gets hit boxes built from its drawn mesh, and the game's own hit boxes are shrunk inside them. With the option off, hit boxes are the game's own.
- Capes, coats, ponchos and similar cloth don't get hit boxes, so a shot at the hem of a flapping coat doesn't count as a hit on the unit.
- The list of hand-checked parts and the `TFTV_MeshHitboxRecord.tsv` file are no longer used.
- Not playtested beyond the 31 units checked by hand.

## Umbras and other Pandorans moving the wrong way

- In a playtest, Umbras moved away from the soldier they were after.
- When the game can't find a path within an enemy's walking range, it reports the distance as 8 m. Enemies that pick spots by walking distance to their target (Umbras, Scyllas, Chirons, Acherons, and dashing and advancing enemies) scored far spots as 8 m away, closer than real near ones.
- Such walks are now estimated from the straight distance.
- Not playtested.

## Developer keys (tactical missions)

- **Ctrl+Shift+F8**: draw the map's shot-blocking scenery colliders in see-through cyan; press again to draw them on top of everything, again to stop.
- **Ctrl+Shift+F10**: mark what is under the reticle (see "What to send back").
- **Ctrl+Shift+F11**: draw every mesh hit box in see-through magenta; again to stop. Only with Freeze Idles While Aiming on.

## Other fixes

- The point-blank shot log (`[PointBlank]`) now stops after 40 lines per mission; one nest mission had logged 379.

## Known and untested

- Untested by testers: everything above, and everything listed as untested in v1.1.4.21 to v1.1.4.41.
- A solid cover prop with a small see-through decal on it keeps its old collision; the `[PropCollider] left alone, see-through material` line lists them.
- Some alien rocks and fake tentacles in nests have no shot-blocking collision of their own and are not changed.
- The 10 to 15 s freeze after DEPLOY with the deployment phase on is not fixed yet.
- One earlier Mindfragger death without damage is still unexplained and only logged (`[DeathNoDamage]`).
