# TFTV v1.1.4.52 — Internal Beta 20261228

Changes since the last internal beta, **v1.1.4.51** (Internal Beta 20261227).

This small internal test build fixes reports from the last two days. Saves with badly wounded Pandorans no longer give errors when loading in Harsh Attrition, and enemies search for your squad where they last saw it. Berserkers no longer stop just short of a strike, and the deployment screen opens as soon as a training ends. AI changes that the latest Renderforge mod was switching off work again alongside it.

## Installing over v1.1.4.51

Replace `TFTV.dll` and `meta.json`. No other files changed.

Keep the standard body file (Assets/TFTV_StandardBody.bin) from v1.1.4.47.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` from any mission where the enemy loses sight of your squad and has to look for it, or with enemy berserkers in it. Also from any mission played with the Renderforge mod on; please say so in the message. Everything asked for in v1.1.4.49 is still useful.

In the log, `[AI scout]` tells where a unit goes looking and how far that is from the newest sighting.

---

## Loading a save

- In Harsh Attrition, a tactical save with Pandorans that had lost the use of a limb gave an error on every load. The limb was reported before the game had given the creature its side.

## Searching for the squad

- An Arthron that lost sight of the squad walked away from it. Older sightings of other soldiers added up and outweighed the newest one. Now only the best sighting counts for each place, and the newest is worth the most.
- A haven's unarmed civilians no longer end the search. Whoever can attack them still may, then the side goes on looking for somebody who can fight back.

## Renderforge

- Version 1.7.0 of the Renderforge mod replaces some of the game's AI calculations with faster ones of its own, and parts of TFTV's AI no longer ran. Enemies sent to search did something else, the AI counted armour that had already been shot off, and lines of fire were worked out again each time. TFTV's own versions now go first.

## Berserkers and other melee soldiers

- They chose where to end a turn mostly by whether they were hidden there, and could stop 1 AP short of being able to strike on the next one. A position from which they can strike next turn now comes first, and a hidden one is still better.

## Haven defenders

- A defender stopped half way by an enemy it had just seen could end its turn without firing, with AP left and the enemy in its sights. It can now always fire from where it stands.

## Quick Aim

- An enemy that couldn't pay for a shot and then cast Quick Aim could, for up to a second, still take itself to have no shot. It now looks again as soon as the cost of the shot changes. Checked in the game; no case of it was found in the test logs.

## Training

- With the base rework, the deployment screen for a soldier who had finished training could open up to an hour of game time late. It now opens as soon as the training ends, and also on loading a save made in between.

## Known and untested

- Checked in automated tests only: loading the reported save, three haven battles with everything in this build, and searches with old and new sightings set up by hand. Not yet seen by a player.
- Not seen in a test: the exact case of the haven defender above, and the effect of shot-off armour on the AI's choices with Renderforge on.
- Untested by testers: everything listed as untested in v1.1.4.21 to v1.1.4.51.
