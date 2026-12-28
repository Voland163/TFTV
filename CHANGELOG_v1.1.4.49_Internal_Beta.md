# TFTV v1.1.4.49 — Internal Beta 20261227

Changes since the last internal beta, **v1.1.4.48** (Internal Beta 20261221).

This internal test build gives the enemy AI a planning phase: each side now looks at all its units and all the enemies it knows of, hands out tasks (heal, buff, mind control, paralyse, strip armour, suppress, attack) and carries them out in an order that makes sense, instead of each unit deciding alone. With nobody in sight a side sends out scouts, and the AI estimates its hit chances properly for the first time. It also adds a key (H) that shows where a shot can land on the target while aiming, removes several freezes (breaking glass, Myrmidons, changing target in free aim), replaces the music volume workaround on Ancient maps, and removes the black blast marks left hanging in the air.

## Installing over v1.1.4.48

Replace `TFTV.dll` and `meta.json`, and these files:

- `Assets/Localization/TFTV_AbilitiesEffectsStatusesTactical_Localization.csv`
- `Assets/Localization/TFTV_Options_Localization.csv`
- `Assets/Localization/TFTV_VoidOmensAndODI_Localization.csv`

Keep the standard body file (Assets/TFTV_StandardBody.bin) from v1.1.4.47.

TFTV settings are not reset by this version. If the music has been too quiet since playing an Ancient map, raise the music slider once: the old workaround could save the lowered volume, and that can't be told apart from a volume chosen by the player.

## What to send back

`TFTV.log` and `Player.log` from any tactical mission, with a line on what the enemy did that looked wrong and on which turn. The most useful:

- missions against human factions, and haven defences with two AI sides;
- missions where the enemy loses sight of everybody;
- Phoenix base defences;
- any long pause during an enemy turn;
- a mission on an Ancient map (is the music at a sensible level, and unchanged afterwards?).

New log lines to look for:
- `[AI plan]` which units and enemies were counted, the tasks given, and why a task was dropped.
- `[AI scout]` who was sent to look for enemies, and the posts taken.
- `[AI decide]` what each unit chose and what else it considered.
- `[AI step]`, `[AI spot]`, `[AI bash]`, `[HitChance]`, `[SpiderDrone]`, `[DroneLaunchers]`, `[BlastMarks]`, `[Fatigue]`, `[CrushKill]`.

---

## Enemy AI: planning

- At the start of its turn, and again when things change, a side plans for all its alerted units, mind-controlled ones included. Units that can't act usefully (paralysed, panicked, stunned with no attack left) are left out, and so are enemies about to die or no longer able to do much.
- Support goes first: healing the badly hurt, Instil Frenzy, Electric Reinforcement. Casting it doesn't end the unit's turn. Spider drones and worms also act early, because they strip armour.
- Armour is broken first (Armour Break, shredding) and the guns that need it fire afterwards. A flamethrower meant for a target goes before the shots at it.
- Attacks are spread over several enemies rather than piled on one. An enemy that is paralysed, will be paralysed by a planned attack, is heavily suppressed or has about 1 AP left is mostly left alone.
- Walking distances are now right when the turn is planned. Before this fix, melee units were told there was no way to any enemy and were never given a task at the start of a turn.
- Units don't step away from an enemy they have just struck, unless there is clearly better cover.

## Enemy AI: searching

- With no known enemy, a side first uses its support abilities and then sends its best scouts one at a time, by jump or flight where they can; Chirons launch worms at places nobody has looked at. When somebody is found the battle plan is made.
- In a haven defence the attackers keep searching with everyone. When nobody is left to look for, they go for the haven's structures. In other missions two units search and the rest take covered posts.

## Enemy AI: shooting and moving

- Hit chances are estimated from the gun's real spread, the distance and the body parts in view. Before, the AI hardly looked at them and nearly always aimed at the helmet. In the last test, 78 of 160 rounds were expected to hit and 73 did.
- The AI now sees armour that has already been shot off.
- Enemies no longer fire and then walk closer to a spot they could have fired from, run away from a target before shooting at it, or crowd in among several enemies for one shot.
- Hopelessly long shots are avoided in favour of moving up. Units reload before falling back.
- Snipers fire and set Overwatch from where they are if they can, use their rifle for Overwatch, and back off from flamethrowers and other close threats.
- Flamethrowers try to catch more than one enemy and don't fire between targets.
- Enemies now bash with their guns when it does more than shooting. Units with a jetpack, jet jump or Exo leap can jump next to somebody and bash.
- Shields are turned toward the enemies who have a line of fire, not toward the biggest group far away. Cover already there and walls are taken into account, and enemies who only have melee weapons are ignored.
- The Aspida moves up to where it can strike next turn and joins the fight as soon as its side is in contact.
- Quick Aim, Armour Break, Demolition State and Jamming Field are only used where they help.

## Enemy AI: classes

- Technicians put turrets first, prefer Remote Deployment to placing by hand, and choose spots with a line of fire. They walk toward such a spot if there is none in reach.
- Technicians with robotic arms now heal with them; the ability was always disabled for the AI. Pure technicians always carry something to heal with.
- Level 6 technicians can use Remote Control on their own side's turrets and vehicles.
- Level 6 infiltrators get the Spider Drone Pack, and Synedrion infiltrators of level 6 and 7 carry a launcher. No more than 2 enemies per mission have a spider drone launcher.
- Enemy soldiers kept only their basic skills after loading a save in the middle of a mission; the ones of their level are now given back.
- Void Omen 3 (all abilities cost 50% more Willpower) now applies to human enemies too.

## Hit shapes view (H)

- While aiming, the first press of H shows in red the enemies you have no line of fire to. The second also shows in blue where a shot fired from here can land on the target, with cover taken into account. The third hides both.
- The red silhouettes are no longer always on. There is a HIT SHAPES button in the ability panel; in free aim use the key. The key can be changed in the controls.
- Option HIT SHAPES: HOLD THE KEY (TFTV tab, INTERFACE): both are shown only while the key is held.

## Performance

- Glass walls broken by a walking unit froze the game for up to 1 s; the shards are now much lighter. Debris from destroyed scenery comes to rest sooner.
- The remaining Myrmidon freezes, up to 1 s, are gone from our tests.
- Changing target in free aim no longer costs a 50 ms frame. The first press of H and the first enemy icons of an aim view are lighter too.
- The enemy's thinking time is lower: 2 to 5 s for a Pandoran turn in the last test battles.
- The Geoscape agenda is refreshed 4 times a second instead of every frame.

## Tactical fixes

- Explosions above the ground no longer leave a black mark hanging in the air. Marks on floors stay.
- Tired and Exhausted soldiers got back action points they had lost to paralysis.
- Spider drones and worms that failed to appear when their landing spot was taken are now placed next to it.
- Units run over by a vehicle count as its kills, no longer as the kills of whoever hurt them last.
- The bionic shield folds away completely when lowered.
- Units moving at the same time could leave a unit without a move range for its decision.
- Rounds that hit what a soldier is holding now count toward suppression.
- Solid coral in nests no longer lets shots and sight through, and large rocks block shots with their drawn shape.
- Hit boxes: the part of the standard body's head that stuck out beside the neck of crouching soldiers is gone, and hit boxes no longer switch off after showing the hit shapes several times.
- Objectives, enemy leader, capture and Delirium widgets: the interface no longer stays hidden after two announcements in a row, the leader widget can be clicked anywhere, the capture total is right after loading a save, clicking an objective goes to the right target, and positions are right in windowed mode.

## Music and text

- Music on Ancient maps is lowered only while it plays there; the volume in the options is no longer touched.
- Void Omen 36 has a shorter title.

## Known and untested

- Checked in automated battles between AI sides, and most of the planning in the author's own missions as well: planning, scouting, attacks on structures, bashing, hit chances. Not yet seen by a player: structure attacks on Phoenix bases, Remote Control by enemy technicians, the hold option of the hit shapes key, the widget fixes.
- The hanging blast mark fix was not tested with a floor destroyed under an existing mark.
- Enemies that plan together are more dangerous. Reports on difficulty are welcome.
- The Pure may be too reckless once only the player's squad is left.
- Untested by testers: everything above, and everything listed as untested in v1.1.4.21 to v1.1.4.48.
- A held weapon still blocks a blast aimed at the soldier holding it. This is how the unmodded game works.
- The Cyclops still turns with its turn animations (at x3).
- A Hoplite's torso was seen turning during free aim while frozen; the cause is not known.
