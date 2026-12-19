# Wiki update for unreleased TFTV master (v1.1.4.45), 2026-12-19

Based on live revision 17683 (unchanged on 2026-12-19). Code: unreleased `master` commit `cea046c7e49c441ed59300b6db5955bfafed2f66`, Dist version 1.1.4.45. This is release-preparation material: do not publish it until its code is in the public release and the final release version/name are known.

## Scope

The user explicitly asked for changes after public `v1.1.4.7`. Discord has no new announcements by the user's confirmation, so this run uses the repository's `CHANGELOG_v1.1.4.*_Internal_Beta.md` files and the merged `master` code as the change record. The code remains the source of truth.

## Summary

- Adds the optional, new-game-only <b>Harsh Attrition</b> ruleset: persistent wound penalties, variable Pandorans and research-gated intelligence.
- Adds all 18 new Void Omens (20–37), including the scavenging, Mist-exploration and disabled-limb-perk rules.
- Documents the fire rework and expanded experimental suppression system.
- Adds Tactical Tempo controls and describes the durable enemy-AI changes: skills, squad coordination, smarter movement and routs.
- Updates Pandoran mission composition caps and Citadel Scylla participation.
- Extends Vanilla bug fixes with current research, collision, free-aim, load and Mindfragger-rider fixes.
- Records the Aircraft Rework incident retry, salvage-drone and laser-ammunition changes.
- Completes the Aircraft Rework reference tables: every aircraft module now lists its unlock research and tier research, and every Drill lists its class-level, proficiency and research requirements.
- Removes the parenthetical final-mission exclusion from the Revenant appearance sentence, as requested.

## By section

**Campaign settings** — added Harsh Attrition to the new-game options and a Tactical Tempo subsection. Checked against `TFTVNewGameOptions.cs`, `TFTVTacticalTempo/*`, `TFTVUI/Common/TFTVOptionsTabRows.cs` and the options localization.

**Harsh Attrition (new)** — explains wound effects, variable Pandorans, research-gated information, Willpower resistance and the empty-arm Arthron return. Checked against `TFTV/TFTVHarshAttrition/*` and `TFTVAIEmptyGunRetreat.cs`.

**Human enemies** — added a concise Tactical AI subsection. Checked against `TFTVHumanEnemies.cs`, `TFTVAIClassSkills.cs`, `TFTVAISquad*.cs`, `TFTVAIBottleTest.cs` and related AI code.

**Pandoran Evolution / Other changes / Appendix** — adds enemy composition limits, Fire, Suppression, Void Omens 20–37 and the new Vanilla tactical/geoscape fixes. Checked against `TFTVFire/*`, `TFTVSuppression/*`, `TFTVVoidOmensExpansion/*`, `TFTVVanillaFixes/*` and the Void Omen localization.

**Aircraft Rework (Beta)** — added an unlock/tier column to all aircraft-module tables and a requirements column to all Drill rows. Checked against `TFTVAircraftRework/AircraftReworkDefs.cs`, `AircraftReworkHelpers.cs` and `TFTVDrills/DrillsUnlock.cs`.

**Revenants** — removed the parenthetical final-mission exclusion from the appearance sentence at the user's request.

## Code vs changelog

Internal beta changelogs were used to find changes; every page assertion was checked against current `master`. Tactical Tempo defaults are taken from `TacticalTempoSettings.cs`, not the earlier beta announcement values.

## Verification

The stored live baseline remains revision 17683. `ledger_check.py` passes against master (0 problems, 0 undispositioned lines and 0 open lines). Local whitespace validation passes. The external-parser phase of `wiki_check.py` is intentionally deferred: it would transmit this unreleased page text to the public wiki API. Run it only after the release is public or after expressly authorizing that disclosure. The ledger identifies ordinary internal bug fixes separately from player-facing rules.

## Publishing this preparation

1. When the release is tagged, re-pin the code to that tag and re-run both checkers.
2. Replace the unreleased header/version with the public release name and date.
3. Check the live revision again; if it changed, rebase this update on the live page.
4. Publish `Terror_from_the_Void.wiki` only after those checks pass.

# Previous public-release update: TFTV 1.1.4.7 (Hotfix 2 for Patch 26), 2026-12-03 — complete (second session)
Based on live revision 17683 (2026-02-09T02:48:43Z). Code: tag v.1.1.4.7 (544028dddce7ee847b1fec2f5ed6b6ca4a63d125).

**Status: complete.** Every ledger item (every release from 1.0 to Hotfix 2 for Patch 26, plus the page's Wiki Pending topics) has a disposition and passes `ledger_check.py`. Items that the release code does not confirm are marked `question` and listed under "Open questions" for the page's authors. Before publishing, upload the images listed in `IMAGES.md`.

**Changelog source:** the Discord bot token was not available in this session, so the changelog items come from the GitHub release notes of Voland163/TFTV, which carry the same patch notes as #announcements. The #open-beta-aircraft-rework design notes were not read.

## How to publish
1. Upload the files in IMAGES.md (Special:Upload, same names).
2. Check nobody edited the page meanwhile: `python3 -I .claude/skills/tftv-wiki-update/scripts/wiki_fetch.py --check-revision wiki/Terror_from_the_Void.wiki.meta.json`
3. Open https://wiki.phoenixpoint.com/index.php?title=Terror_from_the_Void&action=edit, replace the whole text with wiki/Terror_from_the_Void.wiki, Show preview, then save with summary "Update to TFTV 1.1.4.7". (If the editor struggles with the size, paste section by section using each section's edit link.)
4. There are no subpages yet.

## Summary
- Header: last update date, version line v1.1.4.7 (Hotfix 2 for Patch 26), and the Wiki Pending list extended with what this run did not cover.
- New section **Campaign settings**: every option that can be changed at any time (in-game name, default, in-game description), the nine cheat options, the Eldritch difficulty name, and the Choose Deployment Positions phase.
- **Oneiric Delirium**: maximum Delirium is now 4 / 8 / 12 by ODI level for everyone (was a third / half / all of WP); bionics lower it by 4 each; Touched by the Void reinforcements described.
- **Other changes**: goo rules rewritten (no extra movement cost any more), shock rule rewritten, medbay vanilla comparison, acid vest note; new subsections **Other tactical rules** (minimum movement, hacking ends turn, ammo scrap refund) and **Vanilla bug fixes** (about 45 base-game bugs TFTV fixes).
- **Appendix > Reworked Vests**: the four old resistance vests replaced by the Hazmat and Ablative vests with their three research tiers.
- **Technician**: Command Overlay replaces Amplify Pain as the last class skill; Amplify Pain is now a New Jericho Technician faction perk.
- **Pandoran Evolution**: colonies only spawn and stay where a haven or active Phoenix base is in range.
- **Diplomacy**: new Haven recruitment subsection (4-day recruit roll, Haven Recruits panel).
- **Phoenix Rising** credits: Spanish, Polish, Traditional Chinese and Korean translators.
- New section **Aircraft Rework (Beta)** (second session): how to enable it, aircraft modules for every aircraft, vehicle ammunition and laser batteries, all 25 Drills, Personnel and training, base activation and Outposts with the new-game economy options, Incidents, and an Affinities table; beta notes added in Delirium and Air combat.
- New section **Phoenix base defense** (second session): attack stages by time left, deployment, facility shutdown, security guards, consoles and generators, enemy strategies by difficulty, containment breach.
- Smaller fixes (second session): turret ammo and armor, Vidar no longer an Assault Rifle, Venom Torso spike (unlimited ammo, not a handgun for Gun Kata), Nanotech Fieldkit targets, Repair Kit, Evac All, skill-point refund on death, Infiltrator perception circles; translator credit lines confirmed.
- Exploration (ambush skill points, crates), Infestation (objective, extra Living Weapons), Diplomacy (population attrition) (second session).
- New sections **Revenants** (who comes back, Mimic/Dybbuk/Nemesis, class bonuses, Revenant resistance, capture) and **Human enemies** (unit types, ranks by faction, the ten Tactics) (second session).
- **Touched by the Void**: which Pandorans can be touched and how the chance is calculated (second session).
- Experimental treatment research trigger (an operative reaching 5 Delirium), Cyclops Failsafe Protocol, Virophage damage ignoring armor, Myrmidon deployment costs (second session).
- **Campaign settings > Options for a new game** (the 'Special starts' topic: faction background, starting base and squad, scavenging sites, and the other new-game-only options) and **Legacy of the Ancients > Ancient Automata** (powering up, Cyclops defense, self-repair, Tremor Stomp, Failsafe Protocol; the Cyclops reactivation objective) (second session).
- **The Behemoth**: disruption threshold (roamings, Void Omen, SLEEPY BEHEMOTH) and the two-team Behemoth mission (second session).

## By section
**Header** — changed: Last update, version, Wiki Pending. Checked against: `Dist/meta.json`.

**Phoenix Rising** — added: four localization credits (from the Patch 16, 24 and 26 announcements; the Spanish and Polish columns are in the shipped CSVs). Checked against: `Dist/Assets/Localization/*.csv` header. From the changelog only: Traditional Chinese and Korean are separate downloads, so they are not in the release.

**Campaign settings (new)** — added: options table, cheat options table, Choose Deployment Positions. Checked against: `TFTV/TFTVConfig.cs`, `TFTV/TFTVNewGameMenu.cs`, `TFTV/TFTVPlayerDeploymentPhase.cs`, `TFTV_Options_Localization.csv`. Not yet covered: the options that can only be set on a new game (starting squad, base, faction background, scavenging sites, Stronger Pandorans, resource scaling, enemy force settings, …) and the difficulty levels.

**Oneiric Delirium** — changed: Delirium Infection (cap 4/8/12, Void Omen exception), Bionics (−4 per bionic, immunity at 3), Touched by the Void (reinforcement composition, reveal). Checked against: `TFTV/TFTVDelirium.cs`, `TFTV/TFTVTouchedByTheVoid.cs`, `TFTV/TFTVSpecialDifficulties.cs`, `TFTV_VoidOmensAndODI_Localization.csv`.

**Diplomacy** — added: Haven recruitment. Checked against: `TFTV/TFTVDefsInjectedOnlyOnce.cs`, `TFTV/TFTVUI/Geoscape/TFTVHavenRecruitsUI/HavenRecruitsButton.cs`.

**Pandoran Evolution** — added: colony placement and abandonment. Checked against: `TFTV/TFTVPandoranColonyRange.cs`.

**Other changes** — changed: Medbay, Acid, Goo, Shock; added: Other tactical rules, Vanilla bug fixes. Checked against: `TFTV/TFTVVoxels.cs`, `TFTV/TFTVDefsInjectedOnlyOnce.cs`, `TFTV/TFTVMinimumMovement.cs`, `TFTV/TFTVAcid.cs`, `TFTV/VariousAdjustments/VariousAdjustments.cs`, `TFTV/TFTVVanillaFixes/**`, vanilla wiki page "Facilities". From the changelog only: 21 of the vanilla bug fixes have no code citation yet (listed in the ledger as vanilla-fix without [src:]).

**Classes > Technician** — changed: Amplify replaced by Command Overlay. Checked against: `TFTV/SkillModifications/TechnicianSkills.cs`, `TFTV/BCSettings.cs`, `TFTV_AbilitiesEffectsStatusesTactical_Localization.csv`, `PR_BC_Localization.csv`, vanilla wiki page "Classes and Skills" (Psychic Ward is passive; Command Overlay is cloned from it).

**Appendix > Armor > Reworked Vests** — replaced the table. Checked against: `TFTV/TFTVVests.cs`, `TFTV_CharactersItemsFacilities_Localization.csv`, `TFTV_Research_Localization.csv`.

**Aircraft Rework (Beta) (new)** — added after Festering Skies: enabling (new-game prompt, restart, saves remember the mode), Aircraft and modules (basic, Thunderbird, Helios, Tiamat, research that raises tiers), Vehicles and ammunition (vehicle ammo, Scarab racks, Armadillo, Aspida, Junker, laser batteries), Drills (rules and all 25 drills), Personnel (worker slots, sources, training, Training Facility SP, power, healing stacking, Mutoids), Base activation and Outposts (scans, exploration, ransack/outpost/activate, personnel posting, new-game economy options), Incidents, Affinities (table of all benefits). Checked against: `TFTV/TFTVAircraftRework/*`, `TFTV/TFTVBaseRework/*`, `TFTV/TFTVIncidents/*`, `TFTV/TFTVDrills/*`, `TFTV/Vehicles/**`, `TFTV/TFTVLaserWeapons/LaserWeaponsInit.cs`, `TFTV/TFTVNewGameMenu.cs`, `TFTV/TFTVDefsWithConfigDependency.cs`, `TFTV_AircraftRework_Localization.csv`, `TFTV_AbilitiesEffectsStatusesTactical_Localization.csv`, `TFTV_Options_Localization.csv`, `TFTV_Incidents_ANY_Localization.csv`. Also added one-line beta notes in Oneiric Delirium > How to deal with Delirium? (damage bonus only for melee/bash, Mind Crush, Lay Waste; `TFTV/TFTVMeleeDamage.cs:502-504`) and Festering Skies > Air combat.

**Phoenix base defense (new)** — added after Corrupted Horizons: stages by time left, deployment and Access Lift, smaller attacking force and facility shutdown under 12 hours, security guards, consoles, enemy strategies and Secondary Strike Force by difficulty, containment purge and breach. Checked against: `TFTV/TFTVBaseDefenseGeoscape.cs`, `TFTV/TFTVBaseDefenseTactical.cs`, `TFTV/TFTVRevertSGPatchBalance.cs`, `TFTV_HintsGeo_Localization.csv`, `TFTV_HintsTactical_Localization.csv`, `TFTV_Events_Localization.csv`. Not yet covered: the warning when an enemy faction aircraft is at a Phoenix base, Mindfraggers in the Secondary Force arriving with less than 1 AP, and egg spawning in the infestation phase.

**Smaller fixes (second session)** — Appendix > Weapons (Vidar note; Turrets ammo 56/48/40 and armor 10), Appendix > Mutations (Venom Torso), Classes > Berserker > Gun Kata, Classes > Infiltrator (perception circles), Other changes > Acid (Nanotech Fieldkit targets), Other changes > Other tactical rules (Evac All, death refund), Injuries, bionics and mutations (Repair Kit), Exploration (ambush skill points, crates without line of sight), Infestation (search and rescue objective, extra Living Weapons copies), Diplomacy (POPULATION ATTRITION). Also checked: `TFTV/TFTVAmbushes.cs`, `TFTV/TFTVInfestation.cs`, `TFTV_GeoUIElements_Localization.csv`. Checked against: `TFTV/VariousAdjustments/VariousAdjustments.cs`, `TFTV/SkillModifications/AssaultSkills.cs`, `TFTV/SkillModifications/HeavySkills.cs`, `TFTV/TFTVDefsInjectedOnlyOnce.cs`, `TFTV/TFTVHealing.cs`, `TFTV/TFTVEvacAll.cs`, `TFTV/TFTVExperienceDistribution.cs`, `TFTV/TFTVVanillaFixes/Tactical/UICharacterSelectedVanillaFixes.cs`.

**Revenants (new)** — added before the Revenant rewards spoiler section. Checked against: `TFTV/TFTVRevenant.cs`, `TFTV/TFTVHarmonyTactical.cs`, `TFTV_AbilitiesEffectsStatusesTactical_Localization.csv`, `TFTV_HintsTactical_Localization.csv`.

**Oneiric Delirium > Touched by the Void** — added: eligible Pandorans and the chance (Delirium, Void Omens, Harbinger Acherons). Checked against: `TFTV/TFTVTouchedByTheVoid.cs`, `TFTV_AbilitiesEffectsStatusesTactical_Localization.csv`.

**Smaller fixes, continued** — Oneiric Delirium > Experimental treatment, Legacy of the Ancients (Failsafe Protocol), Appendix > Weapons > Viral, Pandoran Evolution (Myrmidon costs). Checked against: `TFTV/TFTVChangesToDLC4Events.cs`, `TFTV/TFTVAncients.cs`, `TFTV/TFTVDefsInjectedOnlyOnce.cs`, `TFTV_Research_Localization.csv`.

**Campaign settings > Options for a new game (new)** — in-game names and descriptions of every option that can only be set on a new game. Checked against: `TFTV/TFTVNewGameMenu.cs:1206-1235`, `TFTV_Options_Localization.csv`. The intro sentence of Campaign settings was adjusted to match.

**Legacy of the Ancients** — added: Cyclops reactivation objective and an Ancient Automata subsection (the Failsafe Protocol line moved there). Checked against: `TFTV/TFTVAncients.cs`, `TFTV_AbilitiesEffectsStatusesTactical_Localization.csv`, `TFTV_Events_Localization.csv`, `TFTV_GeoUIElements_Localization.csv`.

**Festering Skies > The Behemoth** — added: what makes it stay up longer, and the A/B team mission. Checked against: `TFTV/TFTVBehemothAndRaids.cs`, `TFTV_HintsGeo_Localization.csv`, `TFTV_VoidOmensAndODI_Localization.csv`, `TFTV_Options_Localization.csv`.

**Final pass** — Phoenix base defense (eggs in the Infested stage), Classes > Factions (Sower of Change is melee-only), the Revenant rewards spoiler section (Palace gates). Checked against: `TFTV/TFTVBaseDefenseTactical.cs`, `TFTV/SkillModifications/FactionPerks.cs`, `TFTV/TFTVPalaceMission.cs`, `TFTV_HintsTactical_Localization.csv`.

**Human enemies (new)** — added after Haven recruitment. Checked against: `TFTV/TFTVHumanEnemies.cs`, `TFTV/TFTVHumanEnemiesNames.cs`, `TFTV_AbilitiesEffectsStatusesTactical_Localization.csv`. Not covered: the name lists themselves.

## Removed content
- Goo: "moving through goo without goo immunity has 2x movement cost" — the AP drain for crossing goo is no longer called anywhere (`CheckActorTouchingGoo` in `TFTV/TFTVVoxels.cs` has no caller; the movement-cost patch is commented out), as announced in Patch 20.
- Acid: "Acid res vest tech unlocked with Acidworm research" — the acid resistance vest research is removed with the vest rework (`TFTV/TFTVVests.cs:943-951`).
- Reworked Vests table: Hazard Protection Vest, Trauma Response Vest, Acid-Res Vest Module and Nanotech Vest rows — replaced by Hazmat and Ablative (Patch 23; their research projects are removed in `TFTV/TFTVVests.cs`).
- Shock: the paragraph announcing the change "in the next release" — rewritten as the current rule.
- Heading "Amplify" (Technician) is renamed "Command Overlay"; the anchor `#Amplify` is kept on the new heading so old links still land there.
- Weapons: "The Vidar Grenade Launcher is classed as an Assault Rifle" — the code removes its Assault Rifle tag (`TFTV/VariousAdjustments/VariousAdjustments.cs:686-690`); replaced by a note on what it counts as.
- Mutations > Venom Torso: "Ammo increased to 99" — the spike has unlimited ammo (`VariousAdjustments.cs:573`).
- Turrets: Vanilla ammo (160/96/80) and armor (30/30/25) values — replaced by the code's 56/48/40 and 10 (`VariousAdjustments.cs:349-374`).

## Unverified numbers
- Myrmidon vivisection as the research for the Improved Hazmat Vest: the code checks `PX_Alien_LiveSwarmer_ResearchDef`; Swarmer is the internal name of the Myrmidon (`TFTV/TFTVRevertSGPatchBalance.cs`, "Myrmidons not bleeding" fix uses the Swarmer defs). The English research name was not found in the TFTV localization (it is a vanilla text).
- Vest manufacturing costs (Hazmat 30 tech / 45 materials, Ablative 25 / 35) are minimums set with `Math.Max` over the cloned vanilla vests' costs (`TFTV/TFTVVests.cs:314-315, 461-462`); if a source vest cost more, the in-game cost is higher.

## Code vs changelog
- **Show Melee Threat Markers**: Patch 24 says OFF by default; the release code defaults it to ON (`TFTV/TFTVConfig.cs:56`). The page says On.
- **Shock**: Hotfix 1 for Patch 13 says stomper legs +20 and Takedown +50 shock; both lines are commented out in the release (`TFTV/TFTVDefsInjectedOnlyOnce.cs:610-612`). The page does not mention them.
- **Touched by the Void reinforcements**: Patch 26 says "on Legend and above the extra reinforcement is still a Siren"; the code adds 1 Arthron/Triton on every difficulty, a Myrmidon (or Arthron/Triton) on Hero and above, and a Siren (or fallback) on Legend and above. The page follows the code.
- **Amplify Pain**: Patch 21 says it moved to the "7th personal perk row"; in the code it is the second faction perk of New Jericho Technicians (`TFTV/BCSettings.cs:262-268`). The page follows the code.
- **Scarab Ammunition Racks (beta)**: the changelog says reload for 1 AP, side armor and 6 inventory spaces; in the Aircraft Rework the code only gives the racks the standard Reload ability; the extra armor and free reload apply only without the rework (`TFTV/Vehicles/Scarab/AmmunitionRacks.cs:29-44`). The page says the racks give the standard reload.
- **Training Facility in base defense (beta)**: the changelog says "+2 security personnel level"; the code fields Level 2 security guards when the base has a working Training Facility and Security Station (`TFTV/TFTVBaseDefenseGeoscape.cs:2929-2930`). The page follows the code.
- **Outpost upgrade (beta)**: the in-game tutorial says activating a base takes 72 hours with the cost reduced by the Outpost's price; the code makes the upgrade 200 materials, 50 tech, 3 Personnel and 48 hours (`TFTV/TFTVBaseRework/BaseActivation.cs:352`, `536-549`). The page follows the code.
- **Psycho-Sociology haven defense benefit (beta)**: the Affinity summary text says "+50% friendly haven deployment per rank"; the code adds 1 defender per rank (`TFTV/TFTVIncidents/AffinityTacticalEffects.cs:313-318`), as the option text says. The page follows the code.
- **Vehicle starting ammo (beta)**: the changelog says one extra magazine; the code gives 1 to 3 depending on the weapon (`TFTV/Vehicles/Ammo/VehiclesAmmoMain.cs:157, 377-391, 550`). The page gives examples.
- **Ordnance Resupply (beta)**: the description says "Instantly reload a vehicle weapon"; the ability costs 2 AP (`TFTV/TFTVDrills/DrillsDefs.cs:1183`). The page quotes the text and adds the cost.
- **Base exploration time (beta)**: the changelog says exploring takes 4 hours; TFTV does not set the time (it is the site's own exploration time), so the page does not give a duration.
- **Laser weapons (beta)**: the changelog says max charges are halved; the page gives the code's values (`TFTV/TFTVLaserWeapons/LaserWeaponsInit.cs:85-92`) without comparing them to Vanilla, which was not checked.
- **Base defense facility shutdown**: the changelog says everything except the scanner, Security Station and Containment turns off with less than 12 hours left; the code keeps only Security Stations and Containment powered (`TFTV/TFTVBaseDefenseGeoscape.cs:2979-2990`). The page follows the code.
- **Base defense security guards**: the changelog says 3 guards under your control with 12 hours or more left and 1 with less; the code gives 3, then 2 (6 to 12 hours), then 1 (6 hours or less) (`TFTV/TFTVBaseDefenseTactical.cs:2177-2214`). The page follows the code.
- **Myrmidon deployment costs**: the changelog says they were halved; the page gives the code's values (65 / 95 / 105, `TFTV/TFTVDefsInjectedOnlyOnce.cs:1363-1365`) without the Vanilla ones, which were not checked.
- **Base defense eggs**: the changelog says no eggs on higher difficulties without a strategy; in the code, eggs can spawn in the Infested stage on every difficulty, with a higher chance on harder ones (`TFTV/TFTVBaseDefenseTactical.cs:2675-2692`). The page follows the code.
- **Sower of Change**: listed as a beta change, but the melee-only check has no Aircraft Rework condition, so it applies in every campaign (`TFTV/SkillModifications/FactionPerks.cs:860`). The page follows the code.

## Verification
```
      3  done already
     32  done question
      1  done removed-in-code
    123  done section
    171  done skip
      3  done superseded
     50  done vanilla-fix

21 vanilla fixes without a citation (allowed, but cite where you can):
  line 81: Mission briefing opening when buying ability/multiclassing in deploy screen (Vanilla)
  line 84: Mind Control Immunity not restored when head re-enabled (Vanilla)

```
`ledger_check.py` ends in `RESULT: OK`. Spot check: 30 cited lines read (two samples of 15); one wrong citation found and fixed (cheat options pointed at the any-time options block). Second session: two more samples of 15 read (the first with six Aircraft Rework lines; the final one across the whole ledger), all citations match. The live page was still at revision 17683 at the end of the run.

`wiki_check.py` against the live page: the only new problems are the three images in IMAGES.md (not uploaded yet) and the `<b>` / `<span>` balance lines, which show the same imbalance as the live page (35 unclosed `<b>`, 33 unclosed `<span>`) and are reported only because the totals changed. One heading renamed (Amplify → Command Overlay, anchor kept).

## Open questions
- Exalted Psychic Scream AP cost 1 (Patch 26): confirmed in code (`TFTV/TFTVDefsInjectedOnlyOnce.cs:3386`, 0.25 = 1 AP). Which unit is "Exalted", and where on the page should it go?
- Announcement-only details with no clear place on the page, not traced in the code: no Beriths once Abaddons appear and Abaddon chance by difficulty; Lairs and Citadels outcome showing gathered resources; Sentinel surveillance radius shown with "v"; ambush reinforcements per turn and Void Omen ambush deployment; one thief fewer in the Synedrion intro mission.
- Base defense (second session): the enemy-faction aircraft warning, Mindfraggers in the Secondary Strike Force arriving with less than 1 AP, and choosing where Marketplace recruits deploy were not found in the code.
- Fewer missions to unlock the Bionic Fortress (question): the code uses a threshold of 6 on the PU13 variable (`TFTV/TFTVPureAndForsaken.cs:39`); the Vanilla value and the page's place for it are not known.
- Pure AI not casting Electric Reinforcement / Disrupt below 50% WP (Patch 18): worth a line under human enemies?
- Achlys / Achlys Champion arms (Patch 23): is there a Pandoran stats table the page should carry?
- Synedrion "about double training facilities" (Patch 23): the code line that sets Synedrion's starting zones is commented out; is this implemented elsewhere?
- Nanotech Fieldkit on vehicles and Mutoids: confirmed in the second session (the ability has no target-tag restriction, `TFTV/TFTVDefsInjectedOnlyOnce.cs:4627-4633`); now on the page.
- Second session, not found in the release code (marked `question` in the ledger with what was searched): saved-loadout missing-items popup and instant manufacture (the code is commented out), scatter range for parabolic weapons, damage-over-time forecasts, disabled body parts not reducing stats, Ignore Pain and Stamina loss, Manual Control once per unit, Veteran Mercs, Kaos ammo button, Synedrion training facilities and recruits during upgrades. Each may be vanilla behaviour, a different implementation, or removed.
- Second session, also not found in the code (ledger `question`): Revenant capture needing containment space (capture only checks that the Revenant is paralyzed at the end), human enemies with 1 AP multi-shot weapons shooting 2-4 times, scavenger class limits on Veteran and lower, haven defenders exempt from class limits. Acheron husk armor and HP, the Myrmidon stat nerf, Mind Control ending at turn start for lack of WP. Aircraft staying over the destroyed haven after the Hatching. Umbra and fire (both lines): the original fix is commented out in `TFTV/TFTVDefsInjectedOnlyOnce.cs:1553` with a note that it is "implemented differently elsewhere", and that other implementation was not found.
- Starvation/attrition (Patch 21): the page has the rename; the haven food-loss rates set in `TFTV/TFTVDefsInjectedOnlyOnce.cs:342-345` were not compared with Vanilla, so the page doesn't claim a reduction.


## Not covered
No ledger item is open. The page's Wiki Pending line still lists "Exploration and ambush changes": the ambush skill points and crate changes are on the page, but the announced ambush reinforcement changes could not be confirmed in the code (see Open questions).
