# TFTV v1.1.4.53 — Internal Beta 20261228

Changes since the last internal beta, **v1.1.4.52** (Internal Beta 20261228).

This small internal test build makes two things the same for everyone. The hit shapes that follow the drawn bodies are now used whether or not Freeze Idles While Aiming is on, so shots hit what you see in both cases. And with the Renderforge mod installed, aiming again sees through the gaps in stairs and fences, as the bullets already did.

## Installing over v1.1.4.52

Replace `TFTV.dll` and `meta.json`. No other files changed.

Keep the standard body file (Assets/TFTV_StandardBody.bin) from v1.1.4.47.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` from any mission played with Freeze Idles While Aiming **off**, above all on an older or slower PC: tell us if free aim stutters when you turn to a group of units. Also from any mission played with the Renderforge mod on; please say so in the message. Everything asked for in v1.1.4.49 and v1.1.4.52 is still useful.

In the log, `[MeshHitbox cost]` tells what the hit shapes cost in each turn.

---

## Hit shapes that follow the drawn bodies

- They were only used with Freeze Idles While Aiming on, because moving targets were expected to cost too much. Measured on three maps, they don't: the game itself slows time almost to a stop in free aim, and the average time per frame was within half a millisecond of the unmodded hit shapes. They are now always on.
- There was one real cost with the option off: a single slow frame on first turning to a group of units, up to 50 ms on a map with 21 units. The work is now spread over several frames, nearest unit first; the worst such step measured 13 ms.
- Real shots are not affected by this: every bullet still gets exact shapes before it leaves.
- Freeze Idles While Aiming itself works as before.

## Renderforge

- With Renderforge's performance fixes on, the line of fire was blocked by the invisible ramps in Synedrion stairs and by the holes in fences, railings and plants, while the bullet itself would pass. TFTV now adds its fixes to Renderforge's version too. The author of Renderforge has been told; when it is fixed there, both work together.

## Known and untested

- Checked in automated tests only, on one fast PC: free aim on three maps, and the same 1,484 test shots with Renderforge's performance fixes on and off, which now all agree. Not yet seen by a player.
- Not tested on a slower PC.
- Untested by testers: everything listed as untested in v1.1.4.21 to v1.1.4.52.
