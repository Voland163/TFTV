# TFTV v1.1.4.55 — Internal Beta 20261229

Changes since the last internal beta, **v1.1.4.54** (Internal Beta 20261229).

This internal test build brings the performance fixes and picture settings of Morgott's Renderforge into TFTV: shorter loading times, somewhat faster frames, and a new PERFORMANCE page in the TFTV options tab. Upscaling, frame generation and the picture filters stay in the Renderforge mod. If you have that mod enabled, TFTV's copy switches itself off and the mod does the work. It also fixes a load that never finished when a save was loaded straight from the Geoscape.

## Installing over v1.1.4.54

Replace `TFTV.dll` and `meta.json`, and this file in the mod folder:

- `Assets/Localization/TFTV_Options_Localization.csv`

Keep the standard body file (Assets/TFTV_StandardBody.bin) from v1.1.4.47.

TFTV settings are not reset by this version. The new settings are kept in a file of their own, `TFTV_Renderforge.json`, in the folder with your saves.

## What to test

- Play with the Renderforge mod **disabled**, or TFTV's copy stays off. If you use the mod and want to keep it, that is useful to know too: tell us whether anything is wrong with both installed.
- Compare: options, TFTV tab, PERFORMANCE page, PERFORMANCE FIXES on and off. It can be changed at any time, without a restart. SHOW THE FRAME RATE puts the frame rate at the top of the screen.
- Above all we need slower PCs, and long sessions: several missions and back to the Geoscape without closing the game.
- If something looks or behaves wrong, switch PERFORMANCE FIXES off and see if it is still there. That tells us where to look.

Send `TFTV.log` and `Player.log`, and say whether PERFORMANCE FIXES was on. Everything asked for in v1.1.4.49 and v1.1.4.52 to v1.1.4.54 is still useful.

---

## Renderforge inside TFTV

- The performance fixes of Renderforge 1.7.1, on by default: faster versions of many of the game's own calculations for loading, enemy turns, the Geoscape, the interface and drawing. They are meant to change nothing in how the game plays.
- Measured on one fast PC: a mission save loads in 18 seconds instead of 25 (in a long session 25 instead of 50), going from the Geoscape into a mission takes 12 to 15 seconds instead of 21, and coming back 10 instead of 16. A frame in a large mission takes about 5 % less time, and the game stops less often to clear its memory.
- New PERFORMANCE page in the TFTV options tab: PERFORMANCE FIXES, FRAME RATE LIMIT (60 as in the game, 0 for none), SHOW THE FRAME RATE, SHARPER INTERFACE (on), DARK SCREEN EDGES, SHARPER SHADOWS, SIMPLER SHADOWS, SIMPLER GLOW, SHARPER GROUND TEXTURES, DETAIL AT A DISTANCE. Apart from the performance fixes and the sharper interface, everything starts as the game has it. English only for now.
- The resolution list in the video options shows each resolution once.
- With the Renderforge mod enabled, TFTV's copy stays off and the PERFORMANCE page is not shown. The mod's own settings do not carry over to TFTV.
- Renderforge is by Morgott (https://github.com/UberMorgott/PhoenixPoint-Mod-Renderforge), used under the licence CC BY-NC 4.0 (https://creativecommons.org/licenses/by-nc/4.0/). Changed for TFTV: only part of it is included, under another namespace and with settings of its own.

## Loading

- Loading a save straight from the Geoscape with an aircraft selected, without going through the pause menu (quick load), could leave the game on an empty screen for good. As the Geoscape closed, the aircraft view opened itself once more over a level that was already gone. An error box that cannot be shown no longer stops a load either.

## Known and untested

- Checked in the game by script: saves written with the fixes on and off are the same; a Geoscape save and a mission save load to the same state with and without them; cover, sight, walking distances, damage and lines of fire are the same in two missions; Geoscape to mission and back, the Geoscape screens, Geoscape time running, and several enemy turns gave no errors.
- Not checked: slower PCs, long sessions played by a person, and controllers with the new page.
- Untested by testers: everything listed as untested in v1.1.4.21 to v1.1.4.54.
