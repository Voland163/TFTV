# TFTV v1.1.4.36 — Internal Beta 20261212

Changes since the last internal beta, **v1.1.4.35** (Internal Beta 20261211).

In this internal test build, enemy soldiers with a deployed shield no longer return fire, and an enemy throwing a grenade after moving no longer stalls in a gun animation. Aiming a grenade launcher no longer slows the game down, and soldiers no longer take long detours around fire that would barely hurt them. Enemies you can shoot but can hardly see, in or behind Mist or fire, are now drawn in red while you aim. Void Omen 36 (badly injured operatives with high Delirium gain a Delirium perk) is still pending fixes: its rules are placeholders and will change.

## Installing over v1.1.4.35

Replace `TFTV.dll` and `meta.json`. No other files changed.

TFTV settings are not reset by this version.

## What to send back

`TFTV.log` and `Player.log` from:

- missions with human enemies that carry shields (Pure and New Jericho heavies), especially if one returns fire with its shield up or pauses before a grenade throw;
- any mission where you aim a grenade launcher, mortar or rocket launcher and the game feels slow;
- missions with fire on the ground, especially if a soldier still walks far around fire that would barely hurt them;
- missions with Mist or fire where a red silhouette is missing, or drawn on an enemy you can clearly see.

New log lines to look for:
- `[HiddenOutline] target search ... took N ms` appears when the check behind the red silhouettes is slow.
- `[HiddenOutline] ... (in or behind Mist or fire: ...)` lists the enemies drawn because Mist or fire hides them.
- `[HiddenOutline] ... aims at spots; in Mist or fire: ...` lists the same for spot weapons.

---

## Enemy heavy returning fire with its shield deployed

- After every enemy action, TFTV puts the soldier's best gun back in its hands, so that return fire and overwatch use a gun rather than a grenade or a rocket. It did this right after a Pure heavy deployed its shield. The heavy then held its machine gun with the shield still up, and returned fire.
- An enemy with a deployed shield now keeps the shield in hand. In the vanilla game a deployed shield is also the only thing that stops return fire.
- Not playtested.

## Enemy grenade throw stalling in a gun animation

- The same weapon switch also ran halfway through an enemy's move-and-throw: after the move and before the throw. The soldier turned with its machine gun, put it away and took out the grenade again. The game waited almost 4 seconds for an animation that never came, and for a moment it looked as if a missile was about to be fired.
- The switch now only happens when the enemy's turn is over: at the start of the next faction's turn, for every enemy that is not acting.
- Not playtested.

## Slow game while aiming a grenade launcher

- While aiming the Armadillo's Purgatory the game ran at 15-29 fps, against 53-63 fps when aiming a rifle. Blathergut's logs show the same with the soldier grenade launcher and the rocket launcher.
- The likely cause is the red-silhouette check added in v1.1.4.33. Twice a second it asked the weapon for all its targets. For a weapon that fires at a spot, that means every spot in range, and the answer was then thrown away.
- Weapons that fire at a spot are now recognised from their definition and skip that search. A search that takes longer than 20 ms is logged (see above).
- Not playtested.

## Soldiers walking far around weak fire

- The pathfinder priced a burning tile at up to 25 normal tiles, whatever it would cost to cross. Since the fire rework, walking into fire only costs the fire's value minus the unit's average armour. A mind-controlled berserker lost 4 of 260 Hit Points per burning tile, yet the movement preview kept routing it around the fire, so it had to be moved one tile at a time.
- A burning tile is now priced by what entering it would cost that unit, as a share of its current Hit Points: 1 + 25 × damage ÷ current HP, never more than 25.
  - The berserker's tiles now cost about 1.4 normal tiles each.
  - A soldier who would lose 20 of 100 HP pays 6.
  - A tile that would kill still costs 25.
  - Enemies use the same pathfinder, so they also cross fire they can afford. They still avoid ending their turn in it.
- Not playtested.

## Red silhouettes for enemies hidden by Mist or fire

- Until now, while you aim, only enemies the shot cannot reach were drawn in red. An enemy behind fire and its smoke could be shot but was nearly invisible, for example when sniping across a burning field.
- An enemy you can shoot is now also drawn in red when the line from the shooter to it crosses Mist or burning tiles, or when it stands in Mist or fire. This works in normal aiming and in free aim.
- Weapons that fire at a spot draw the enemies standing in Mist or fire.
- Same red for both kinds. Only enemies your squad has already revealed are drawn.
- Not playtested.

## Void Omen 36 is still pending fixes

- Void Omen 36 says "Badly injured operatives with high Delirium gain a Delirium perk". Its rules were never settled. The current build uses placeholder values:
  - The perk comes when a hit leaves the operative at half their Hit Points or less, and their Delirium is at least half their maximum Willpower.
  - Each operative gets at most one perk per mission, and it lasts until the end of the mission.
- So an operative at exactly half Hit Points gets a perk. For example, a sniper shot took Atomik from 160 to 80 Hit Points and she gained Wolverine (the claw) mid-mission. A medkit then healed her to 120, which made it look as if she was not badly hurt.
- These rules are likely to change. When the claw is gained mid-mission the game logs a skin error, so the claw may not show on the operative's arm, although the attack works.
- No change in this build.

## Known and untested

- Untested by testers: everything above, and everything listed as untested in v1.1.4.21 to v1.1.4.35.
- One earlier Mindfragger death without damage (a Rescue Soldiers rescuee) is still unexplained and only logged (`[DeathNoDamage]`).
- Large units such as the Aspida can end their turn with AP left next to a soldier when they find no path to it.
- The Equip All popup can grow taller than the screen when a lot of gear is missing, which hides its close button. Space closes it. This is a base-game problem and is not fixed.
