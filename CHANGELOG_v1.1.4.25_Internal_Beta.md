# TFTV v1.1.4.25 — Internal Beta 20261129

Changes since the last internal beta, **v1.1.4.24** (Internal Beta 20261128).

This internal test build fixes melee and explosions that failed against targets right next to them, a dead worm blocking shots, two Void Omens that never took effect, and a few tester reports. It also reworks the Tactical Tempo action camera. Except where noted, none of it has been playtested by testers yet.

## Installing over v1.1.4.24

Replace `TFTV.dll`, `meta.json` and these two files:

- `Assets/Localization/TFTV_LoreAndTips_Localization.csv`
- `Assets/Localization/TFTV_Options_Localization.csv`

TFTV settings are not reset by this version. Tactical Tempo adds two settings to its own settings file, with default values.

## What to send back

`TFTV.log` and `Player.log` after missions where melee, explosions or shots behaved oddly, and a save if you can. New log lines to look for: `[IconGuard]`, `[ExplorationTime]`, `[VehicleTeleport]`, `[MaskedLook]`, `[VO25]`.

---

## Melee, explosions and shots

**Melee against an enemy right next to you**
- A strike needs a clear line of sight. A stair step, a curb, a low fence or the target's small size could cut every line, so an adjacent worm or an enemy behind a broken fence could not be hit.
- Melee within striking distance now also tries lines at several heights between the two bodies, and around a corner through an open side tile. A wall between them, or a corner closed on both sides, still blocks the strike.
- Bash had its own wall check that cut diagonal strikes past the end of a wall or a column; it uses the same rules now. Playtested: a Fireworm diagonally past a wall column can be bashed.
- Applies to enemies as well.

**Explosions and stomps against low targets**
- Blasts that go off on a floor traced their damage along the floor, so the smallest bump could absorb it: a worm on a slightly raised tile or worms next to a stomping Cyclops could take no damage.
- Blasts that go off on a floor are now traced from just above it. This covers grenades, rockets that hit the floor, worm explosions and stomps.

**Dead worms no longer block shots**
- While shots are worked out, corpses are made physical so that they catch bullets. A worm's hit box is larger than the worm, so a dead worm became an invisible wall. A live worm that landed where another had died could not be targeted at all.
- Dead worms are now left out. Other corpses (Chirons, Scyllas, soldiers) still catch shots. Playtested.

**Crate loot not showing**
- A crate opens from up to 1.85 m away, but the inventory only listed items within 1.42 m, so a crate opened diagonally from a slightly higher or lower tile showed no loot. The inventory now reaches as far as crate opening.

## Geoscape

**Void Omen 31 (Mist exploration takes longer) now works**
- The longer exploration time in the Mist never applied. The Exploration affinity's time reduction had the same problem and now works too. TFTV.log: `[ExplorationTime]` when an exploration starts.
- The site menu shows the same time.

**Void Omen 25 (fallen havens)**
- A fallen haven that hosts a scavenging mission now has its own violet scavenging icon on the Geoscape.
- Fallen havens only open their scavenging mission while the omen is active. Missions already open stay open.

**Void Omen 24**: the mutagen tooltip shows the raised extraction cap.

**Teleported aircraft**: an aircraft teleported while flying (geoscape events, interception results, the `tpv` console command) kept counting as flying with no destination. That could stop exploration from completing. Fixed. TFTV.log: `[VehicleTeleport]`.

**Outposts and bases**: the personnel list no longer lets you post more people than the site needs. Extra picks were lost.

## Aircraft Rework

- A Manticore fitted with the Bioflux Assimilator uses the Masked Manticore's pictures and its 3D model in the air force tab, as soon as the module is fitted. The aircraft on the globe looks the same either way.

## Tactical Tempo action camera

- **Bullet shot**: a moment over the shooter's shoulder, then the camera follows the bullet from behind, slowing down as it arrives, with a small shake on a hit and a stronger one on a kill.
- **When it plays**: key moments get the camera first (a dash or a move of 12 m or more; a bullet that hits a badly hurt target, the last enemy, a big target, or from 20 m or more). Ordinary moments only by chance. New options in the TFTV tab of the game Options: shots per turn (default 1) and pause between shots (default 20 s).
- **Move shot**: a three-quarter view from behind, for the start of the move only.
- **Walls**: camera spots are checked against walls and ceilings. Blocked spots give way to others, and a shot with no clear spot is skipped.

## Other fixes

- An ability button on the tactical bar could lose its icon (Recover, in one playtest). Missing icons are now put back. TFTV.log: `[IconGuard]`, with how the icon went missing.
- A rare error in the move-range calculation while several units were moving at once is fixed.
- Loading tips: the capture-capacity tip no longer mentions the Masked Manticore, tips about options point to the TFTV tab of the game Options, and there are new tips about Harsh Attrition and Tactical Tempo. Translations of the reworded tips are unchanged.

## Known and untested

- Untested by testers: everything above not marked as playtested, and everything listed as untested in v1.1.4.21 to v1.1.4.24.
- The Mindfragger-on-rescuee case is still only logged (`[MCDBG]`), not fixed.
