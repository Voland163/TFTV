# TFTV v1.1.4.32 — Internal Beta 20261208

Changes since the last internal beta, **v1.1.4.31** (Internal Beta 20261207).

This internal test build ties a Mindfragger riding a soldier to its head: it has as many hit points as its head, and it dies when its head is disabled. Synedrion soldiers spawned with laser weapons now carry full ammunition instead of a single 6-charge battery. Acidworms no longer hold their explosions next to a mindfragged Synedrion soldier that was freed and joined Phoenix.

## Installing over v1.1.4.31

Replace `TFTV.dll` and `meta.json`. No other files changed.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` from:

- any mission where a Mindfragger rides a soldier, especially if you shoot it;
- missions with Synedrion soldiers carrying laser weapons, including mindfragged ones;
- missions with acidworms or fireworms near freed Synedrion soldiers;
- any mission where an enemy dies without being hit, or a Mindfragger lets go of a soldier for no clear reason.

New log lines to look for: `[FraggerHead]`. Still collecting `[DeathNoDamage]`.

---

## Mindfragger riding a soldier with its head disabled

- A Mindfragger's head has far fewer hit points than the whole creature (40 of 110 in the template). Shooting a Mindfragger riding a soldier disabled its head long before it died, and it kept its hold on the soldier with no head.
- Once a Mindfragger rides someone, its hit points and maximum hit points are lowered to its head's. When it lets go, its maximum goes back.
- Equal hit points alone don't make both reach 0 together: armour counts once against the head but once per damage type against the creature, and healing raises the creature but not its head. So a Mindfragger riding someone also dies the moment its head is disabled, and the soldier is freed. The kill counts for whoever hit the head.
- A Mindfragger that is not riding anyone can still live on with a disabled head, as before.
- Mindfraggers already riding someone in a save made before this version only get the second part.
- TFTV.log: `[FraggerHead] ... rides ...: HP a/b -> c/d (head ...)` when it mounts, `... head was disabled while it rides ...: it dies` and `... let go of ...`.
- The first part was playtested once, which showed its maximum came out wrong (36/50 instead of 36/36); that is fixed. Neither part has been playtested since.

## Enemy laser weapons spawned with 6 charges

- With the Aircraft Rework on, laser weapons use TFTV's 6-charge battery. Enemies spawned from templates got only as many full batteries as fit the magazine, so a Synedrion sniper had 6 of 9 shots in its sniper rifle and 6 of 10 in its pistol.
- They now get a partly filled battery for the rest, so their laser weapons start full.
- Not playtested.

## Acidworms held next to freed Synedrion soldiers

- When a Mindfragger riding a mindfragged Synedrion soldier dies, the soldier joins Phoenix for the rest of the mission. The game still records the Pandorans as the side it came from.
- The check that stops worms from exploding next to their own side counted it as a Pandoran under Phoenix mind control, so worms next to it crawled about instead of exploding.
- Units that joined Phoenix for good, such as these soldiers, haven defenders and civilians, no longer count. Pandorans you mind-control are still spared, as before. Chirons launching worms are covered by the same fix.
- Not playtested.

## Known and untested

- Untested by testers: everything above, and everything listed as untested in v1.1.4.21 to v1.1.4.31.
- The Mindfraggers that died at the start of a turn without taking damage are still only logged (`[DeathNoDamage]`), not fixed.
- The Equip All popup can grow taller than the screen when a lot of gear is missing, which hides its close button. Space closes it. This is a base-game problem and is not fixed.
