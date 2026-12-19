# Ledger: TFTV wiki update to v1.1.4.7 (Hotfix 2 for Patch 26)

Code: tag v.1.1.4.7 (544028dddce7ee847b1fec2f5ed6b6ca4a63d125). Baseline: live revision 17683.
Source of the changelog items: the GitHub release notes of Voland163/TFTV (same patch notes as Discord
#announcements; the Discord bot token was not available in this session). Scope: every public release after
the page's "Last update" (1.0, 2024-04-26), plus the page's "Wiki Pending" topics.

## Wiki Pending (listed at the top of the live page)
- [x] Festering Skies and Behemoth → Festering Skies > The Behemoth [src: TFTV/TFTVBehemothAndRaids.cs:1115-1117] [src: TFTV/TFTVBehemothAndRaids.cs:1128-1130] [src: TFTV/TFTVBehemothAndRaids.cs:1139-1141] [src: TFTV/TFTVBehemothAndRaids.cs:549-559] [loc: TFTV_HintsGeo_Localization.csv:KEY_HINT_BEHEMOTH_DEPLOY_DESCRIPTION] [loc: TFTV_HintsGeo_Localization.csv:KEY_HINT_BEHEMOTH_MISSION_DESCRIPTION] [loc: TFTV_VoidOmensAndODI_Localization.csv:VOID_OMEN_TITLE_11]
- [x] Human Enemies → Human enemies [src: TFTV/TFTVHumanEnemies.cs:722-740] [src: TFTV/TFTVHumanEnemies.cs:400] [src: TFTV/TFTVHumanEnemies.cs:445-500] [src: TFTV/TFTVHumanEnemiesNames.cs:847-877] [loc: TFTV_AbilitiesEffectsStatusesTactical_Localization.csv:KEY_HUMAN_ENEMIES_SIGHTED] [loc: TFTV_AbilitiesEffectsStatusesTactical_Localization.csv:HUMAN_ENEMIES_KEY_TIER_1] [loc: TFTV_AbilitiesEffectsStatusesTactical_Localization.csv:TFTV_HUMAN_ENEMIES_TARGETING_TEXT]
- [x] Revenants → Revenants [src: TFTV/TFTVRevenant.cs:1498-1500] [src: TFTV/TFTVRevenant.cs:1902-1904] [src: TFTV/TFTVRevenant.cs:1543-1570] [src: TFTV/TFTVRevenant.cs:1740-1754] [src: TFTV/TFTVRevenant.cs:727-736] [src: TFTV/TFTVRevenant.cs:1233-1278] [src: TFTV/TFTVRevenant.cs:1314] [loc: TFTV_AbilitiesEffectsStatusesTactical_Localization.csv:KEY_REVENANT_DESCRIPTION_ASSAULT] [loc: TFTV_AbilitiesEffectsStatusesTactical_Localization.csv:KEY_REVENANT_RESISTANCE3] [src: TFTV/TFTVRevenant.cs:2773-2789]
- [x] Special starts → Campaign settings > Options for a new game [src: TFTV/TFTVNewGameMenu.cs:1206-1235] [src: TFTV/TFTVNewGameMenu.cs:725] [src: TFTV/TFTVNewGameMenu.cs:752] [loc: TFTV_Options_Localization.csv:KEY_StartingFaction_DESCRIPTION] [loc: TFTV_Options_Localization.csv:KEY_StartingSquad_DESCRIPTION] [loc: TFTV_Options_Localization.csv:KEY_ScavSites_DESCRIPTION] [loc: TFTV_Options_Localization.csv:KEY_EnemyEscalationSpeed_DESCRIPTION]
- [x] TBTV (Touched by the Void) → Oneiric Delirium > Touched by the Void [src: TFTV/TFTVTouchedByTheVoid.cs:544-579] [loc: TFTV_AbilitiesEffectsStatusesTactical_Localization.csv:TFTV_TBTV_CHANCES_DESC] [loc: TFTV_AbilitiesEffectsStatusesTactical_Localization.csv:TFTV_TBTV_CHANCES_ACHERONS]
- [x] LotA Rework → Legacy of the Ancients > Ancient Automata [src: TFTV/TFTVAncients.cs:1054] [src: TFTV/TFTVAncients.cs:1080] [src: TFTV/TFTVAncients.cs:1606-1628] [src: TFTV/TFTVAncients.cs:2412-2418] [loc: TFTV_AbilitiesEffectsStatusesTactical_Localization.csv:TFTV_KEY_ANCIENTS_RULESET] [loc: TFTV_AbilitiesEffectsStatusesTactical_Localization.csv:HOPLITES_SELF_REPAIR_DESCRIPTION] [loc: TFTV_AbilitiesEffectsStatusesTactical_Localization.csv:CYCLOPS_SCREAM_DESCRIPTION] [loc: TFTV_Events_Localization.csv:CAN_BUILD_CYCLOPS_TEXT] [loc: TFTV_GeoUIElements_Localization.csv:PROTECT_THE_CYCLOPS_OBJECTIVE_GEO_TITLE]

## 2024-05-07 Patch 1 (v1.1.0.1)
- [x] Experimental drugs tactics applied to the Leader instead of lowest tier characters → skip: tftv-bugfix
- [x] Error on Secondary Strike Force deployments in base defense, small base → skip: tftv-bugfix
- [x] Other mods' Mod Settings made invisible → skip: tftv-bugfix
- [x] Typos → skip: not-on-wiki
- [x] Harmless error with Starting Volley tactic → skip: tftv-bugfix
- [x] Rare harmless error when object destroyed → skip: tftv-bugfix
- [x] Alistair and Olena lore not added with Tutorial → skip: tftv-bugfix
- [x] Warning about Tactical Saves option appearing irregularly → skip: tftv-bugfix
- [x] Jetpack Control jump not followed by camera → skip: tftv-bugfix
- [x] Security guards on Base Defense: 3 guards per security station, placement by timing → Phoenix base defense > Security guards [src: TFTV/TFTVBaseDefenseTactical.cs:2177-2190]
- [x] Game starting without warning about missing DLC → skip: tftv-bugfix
- [x] Disable Autostandby mod option off by default → skip: not-on-wiki (a Mod Settings toggle for automatic standby, default off) [src: TFTV/TFTVConfig.cs:47]
- [x] Protect the Cyclops: quit and reload autosave problems → skip: tftv-bugfix
- [x] Hacking console / Convincing VIP action now ends turn → Other changes > Other tactical rules [src: TFTV/TFTVDefsInjectedOnlyOnce.cs:2429-2434]
- [x] Known issues: infested base deploy, Cyclops briefing → skip: not-on-wiki

## 2024-05-10 Patch 2 (v1.1.0.2)
- [x] Killing or capturing [redacted] not unlocking Project [redacted] → skip: tftv-bugfix
- [x] Starting base without vehicle bay → skip: tftv-bugfix
- [x] Reinforcements dropping items despite setting → skip: tftv-bugfix
- [x] Slug able to multiclass into Technician → skip: tftv-bugfix
- [x] Equipment filters and the Slug → skip: tftv-bugfix
- [x] Typos → skip: not-on-wiki
- [x] New background picture and texts for Cyclops mission briefing → skip: not-on-wiki

## 2024-05-18 Patch 3 (v1.1.0.3)
- [x] Softlock aborting Slug multiclassing → skip: tftv-bugfix
- [x] Base defense with containment under construction: Pandorans breaking out → skip: tftv-bugfix
- [x] Purge event not appearing with multiple containments → skip: tftv-bugfix
- [x] Base defense guards/escaped Pandorans spawning issues → skip: tftv-bugfix
- [x] Survive 5 turns objective in Phase III → skip: tftv-bugfix
- [x] Containment breach rolled more than once per hour → skip: tftv-bugfix
- [x] Softlock OW hitting vehicle hulk → skip: tftv-bugfix
- [x] Geoscape log not showing destroyed colony type → skip: tftv-bugfix
- [x] Removed VO effects continuing until reload → skip: tftv-bugfix
- [x] Error on unequip/use loadout weight vs storage → skip: tftv-bugfix
- [x] Error on humanoid enemy info after tactical save → skip: tftv-bugfix
- [x] Behemoth mission wrong player deployment → skip: tftv-bugfix
- [x] Typos → skip: not-on-wiki
- [x] Venom Torso no longer a handgun for Gun Kata and Gunslinger → Classes > Beserker > Gun Kata [src: TFTV/VariousAdjustments/VariousAdjustments.cs:559-573]
- [x] Tooltip over characters in tactical shows more info → skip: not-on-wiki
- [x] Clarified ability descriptions Troublemaker and Return Fire → skip: not-on-wiki
- [x] Fewer missions required to unlock Bionic Fortress → question
- [x] Choose where to deploy recruits from Marketplace / Project [REDACTED] subjects → question [searched: base selection for Marketplace recruits in TFTV/TFTVMarketplace and TFTV/*.cs — only the Aircraft Rework personnel base picker (KEY_TFTV_PERSONNEL_SELECT_BASE) found]

## 2024-05-21 Patch 4 (v1.1.0.4)
- [x] Error on Project [Redacted] delivery → skip: tftv-bugfix
- [x] Tooltip stat rounding → skip: tftv-bugfix
- [x] Acheron legs providing arms for shooting → skip: tftv-bugfix
- [x] Hardcoded infested haven sometimes not appearing → skip: tftv-bugfix
- [x] Investigate infested haven objective and aids to find it → Infestation [src: TFTV/TFTVInfestation.cs:279-292] [src: TFTV/TFTVInfestation.cs:259-265] [loc: TFTV_GeoUIElements_Localization.csv:KEY_INFESTED_HAVEN_OBJECTIVE]

## 2024-05-28 Patch 5 (v1.1.0.5)
- [x] Load loadout button unfiltered items → skip: tftv-bugfix
- [x] Lag on Geoscape → skip: tftv-bugfix
- [x] Behemoth getting stuck → skip: tftv-bugfix
- [x] VIP rescue softlock evacing without objective → skip: tftv-bugfix
- [x] Empty weapons stacked in base inventory confusing numbers → skip: tftv-bugfix
- [x] TFTV breaking other Harmony mods → skip: tftv-bugfix
- [x] Decoy Ares not passthrough for projectiles → skip: tftv-bugfix
- [x] Pure and full bionics not immune to Delirium → skip: tftv-bugfix
- [x] Vidar Assault Grenade Launcher no longer an assault rifle (no Aimed Burst; still Assault proficient) → Appendix > Weapons [src: TFTV/VariousAdjustments/VariousAdjustments.cs:686-690] [src: TFTV/SkillModifications/AssaultSkills.cs:343] [src: TFTV/SkillModifications/HeavySkills.cs:461-470]

## 2024-06-14 Patch 6 (v1.1.0.6) and Hotfix 1 (v1.1.0.7)
- [x] Mission briefing opening when buying ability/multiclassing in deploy screen (Vanilla) → vanilla-fix
- [x] Haven Defense: Gold Shift guards always under player control → skip: tftv-bugfix
- [x] Scroller stuck over scrapable vehicles → skip: tftv-bugfix
- [x] Mind Control Immunity not restored when head re-enabled (Vanilla) → vanilla-fix
- [x] Melee targeting of enemies at much higher elevations (Vanilla) → vanilla-fix
- [x] Disabling Hoplite/Cyclops legs no impact on Speed → skip: tftv-bugfix
- [x] Palace gates save/load → skip: tftv-bugfix
- [x] Palace reinforcements scaling with Geoscape difficulty → skip: tftv-bugfix
- [x] No Beriths once Abaddons appear; Abaddon chance scales with difficulty → question
- [x] Base defense not finishing when last Pandoran mind controlled → skip: tftv-bugfix
- [x] Revenant resistance damage prediction for bursts → skip: tftv-bugfix
- [x] Aspida demolition box → skip: tftv-bugfix
- [x] Missing localization keys, typos → skip: not-on-wiki
- [x] Palace: fewer than 3 humans on South Side leave play when gates close → ***spoilers re Revenant rewards*** [src: TFTV/TFTVPalaceMission.cs:440-456] [loc: TFTV_HintsTactical_Localization.csv:VICTORY_MISSION_SACRIFICE_TEXT]
- [x] Additional Living Weapons copies after clearing 3 infested havens → Infestation [src: TFTV/TFTVInfestation.cs:939-959]
- [x] Revenant Special Resistance: icon, reapplies on player turn → Revenants > Revenant resistance [src: TFTV/TFTVHarmonyTactical.cs:481] [src: TFTV/TFTVRevenant.cs:1383-1408] [loc: TFTV_AbilitiesEffectsStatusesTactical_Localization.csv:KEY_TFTV_REVENANT_ARMOR_STACK_NAME]
- [x] Unable to hit some enemies in melee (Hotfix 1) → skip: tftv-bugfix

## 2024-07-09 Patch 7 (v1.1.0.8), Hotfix 1 (v1.1.0.9), Hotfix 2 (v1.1.1.0)
- [x] Additional Mech Arms created with unequip all/loadout → skip: tftv-bugfix
- [x] Harmless error re Revenant resistance → skip: tftv-bugfix
- [x] AR Targeting with Lucus Officer Mod → skip: tftv-bugfix
- [x] Aircraft list after Hatching → skip: tftv-bugfix
- [x] Walking over goo drains 1 AP per tile → superseded: Patch 20
- [x] Too few human enemies on higher difficulties → skip: tftv-bugfix
- [x] Pandoran Colony warning/visuals for Palace (Vanilla) → vanilla-fix
- [x] Return Fire tactic working after leader dead → skip: tftv-bugfix
- [x] Hyperalgesia subtracting WP without damage → skip: tftv-bugfix
- [x] Armadillo in GTA not trampling worms → skip: tftv-bugfix
- [x] Behemoth softlock poison on Gills → skip: tftv-bugfix
- [x] Can retrieve turrets one floor above (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Tactical/TurretAmmoRefillTacticalVanillaFixes.cs:161-170]
- [x] Base defense paralyzing monster not counting as kill → skip: tftv-bugfix
- [x] Palace harmless error → skip: tftv-bugfix
- [x] Project Osiris with Mercenaries, Slugs, stats, abilities (4 items) → skip: tftv-bugfix
- [x] Starting Volley description → skip: tftv-bugfix
- [x] Friendlies healing Mutoids with medkits → skip: tftv-bugfix
- [x] Error with Secondary Strike Force on multiple bases → skip: tftv-bugfix
- [x] Extra bleed on guards' arms; Scavengers Ignore Pain → skip: tftv-bugfix
- [x] Option to skip air combat tutorial after the Hatching → Campaign settings [src: TFTV/TFTVConfig.cs:51] [loc: TFTV_Options_Localization.csv:KEY_SkipFSTutorial_DESCRIPTION]
- [x] After Hatching aircraft stay over destroyed haven → question [searched: Hatching / PROG_FS0 handling in TFTV/*.cs — only event text changes found (TFTVChangesToDLC3Events.cs:36-37), nothing about aircraft position]
- [x] Custom portraits (option, replace mission renders) → Campaign settings [src: TFTV/TFTVConfig.cs:52] [loc: TFTV_Options_Localization.csv:KEY_CustomPortraits_DESCRIPTION]
- [x] Hotfix 1 and 2 errors → skip: tftv-bugfix

## 2024-07-19 Patch 8 (v1.1.1.1)
- [x] Softlock loading geoscape; loc keys; harmless error → skip: tftv-bugfix
- [x] Shooter Mutation Torso 50% DR vs everything → skip: tftv-bugfix
- [x] A Method to the Carnage event too early → skip: tftv-bugfix
- [x] More portraits, ETERMES warning, promo skins tooltip, VIP Give up text → skip: not-on-wiki

## 2024-08-17 Patch 9 (v1.1.1.2)
- [x] Limited Capture after base defense; night vision pic; Slug/Ghost spawn; loadout unequip; base defense deploy → skip: tftv-bugfix
- [x] Die Hard staying more than 1 turn → skip: tftv-bugfix
- [x] Wrong armor values Merc/Scavenger arms and legs → skip: tftv-bugfix
- [x] Lowered deployment points in Saving Helena on Veteran and lower → skip: not-on-wiki
- [x] Portrait changes → skip: not-on-wiki

## 2024-08-25 Patch 10 (v1.1.1.3)
- [x] Portrait error; Paralyze targeting paralyzed; final mission MC → skip: tftv-bugfix
- [x] Lairs and Citadels mission outcome shows gathered resources → question
- [x] Parabolic weapons show scatter range when aiming → question [searched: "scatter", "ScatterRange", "Parabolic" in TFTV/*.cs — only base defense objectives and the hand grenade scatter option]
- [x] Option: scatter for hand thrown grenades (off by default) → superseded: Patch 25

## 2024-09-26 Patch 11 (v1.1.1.4), Hotfix 1 (v1.1.1.5)
- [x] Facilities offline after base defense; portraits; passenger module scrap; revenant halved damage; grenade spread; diplo autosave error → skip: tftv-bugfix
- [x] Starvation warning and STARVING perk description → skip: not-on-wiki
- [x] Russian localization by Arctur → skip: credits, already on the page (names are not in the release files) [page: "Russian: Arctur"]
- [x] Saved loadouts: missing items popup, instant manufacture; EQUIP ALL button → question [searched: loadout patches in TFTV/TFTVExperimental.cs are inside a commented-out block; KEY_UI_LOADUP_TEXT and KEY_UI_MISSING_LOADOUT_ITEMS_TFTV exist in TFTV_GeoUIElements_Localization.csv but no TFTV code uses them]
- [x] Equip before an Ambush (option, on by default) → Campaign settings [src: TFTV/TFTVConfig.cs:54] [loc: TFTV_Options_Localization.csv:KEY_EquipBeforeAmbush_DESCRIPTION]
- [x] Hotfix 1 localization and security station fixes → skip: tftv-bugfix

## 2024-12-10 Patch 12 (v1.1.1.6) and Hotfixes 1-3 (v1.1.1.7-v1.1.1.9)
- [x] Umbra spawning when host killed by fire (Vanilla): no Umbra while host has fire status → question [searched: Umbra and fire in TFTV/*.cs — the fix FixUmbraFire is commented out at TFTV/TFTVDefsInjectedOnlyOnce.cs:1553 ("implemented differently elsewhere"); the other implementation was not found]
- [x] Rare crash with air combat interception screen (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Geoscape/GeoscapeVanillaFixes.cs:587-600]
- [x] Ambush crates with More Ambushes VO vs non-Pandorans → skip: tftv-bugfix
- [x] Messy deployment UI; typos; RU loc → skip: tftv-bugfix
- [x] Phoenix turrets shooting paralyzed; Mutoid barks; containment error; geosite timer; Osiris dual class; Osiris Slug STR; Equip All error; Lazarus melee → skip: tftv-bugfix
- [x] Chirons Stomp ignoring damage to friendlies; Stomp on MCed units (Vanilla) → vanilla-fix
- [x] Helmet/loadout buttons in Memorial; Equip All reloading Kaos guns; Adaptive Resistance error; Anu Alliance postponing → skip: tftv-bugfix
- [x] Base defense: buildings except scanner, security station, containment turned off with <12 hours left → Phoenix base defense > Stages of the attack [src: TFTV/TFTVBaseDefenseGeoscape.cs:2979-2990] [src: TFTV/TFTVBaseDefenseGeoscape.cs:3376-3380] [src: TFTV/TFTVBaseDefenseGeoscape.cs:2965-2968]
- [x] Base defense: first console use doesn't damage generators → Phoenix base defense > Consoles and generators [src: TFTV/TFTVBaseDefenseTactical.cs:1284-1292]
- [x] Pandoran with TBTV Call Reinforcements revealed to all → Oneiric Delirium > Touched by the Void [src: TFTV/TFTVTouchedByTheVoid.cs:155-161]
- [x] Enemies with 1AP multi-shot weapons shoot 2-4 times at once → question [searched: AI shot-count and ProjectilesPerShot patches in TFTV/*.cs — none found]
- [x] UI changes: Mercenaries augment screen, power-down warning, Delirium widget, resource bar → skip: not-on-wiki
- [x] Warning when enemy faction aircraft is on a PX base → question [searched: enemy aircraft / Phoenix base warnings in TFTV/*.cs and TFTV_*.csv — none found]
- [x] Infiltrator: enemy perception circles visible; "v" toggles all perception circles → Classes > Infiltrator [src: TFTV/TFTVVanillaFixes/Tactical/UICharacterSelectedVanillaFixes.cs:40] [src: TFTV/TFTVVanillaFixes/Tactical/UICharacterSelectedVanillaFixes.cs:70]
- [x] New UI for capture slots, human enemies, Delirium, objectives, base defense, TBTV; icons; backgrounds; colours → skip: not-on-wiki
- [x] Evac all prompt when all units in evac zone; Evac All button → Other changes > Other tactical rules [src: TFTV/TFTVEvacAll.cs:107-123] [src: TFTV/TFTVEvacAll.cs:213-215] [loc: TFTV_AbilitiesEffectsStatusesTactical_Localization.csv:TFTV_EVACUATE_SQUAD]
- [x] Hotfix 1-3 bugfixes (errors, Revenant capture, EVAC ALL, secondary objectives, AP after AI use, ODI tooltip) → skip: tftv-bugfix
- [x] Revenant capture requires containment space → question [searched: containment/prison/capacity checks for Revenants in TFTV/TFTVRevenant.cs and TFTV/*.cs — capture only checks that the Revenant is paralyzed at mission win (TFTVRevenant.cs:2773)]
- [x] Mindfraggers in base defense Secondary Force with less than 1 AP → question [searched: ActionPoints changes in TFTV/TFTVBaseDefenseTactical.cs (Secondary Strike Force spawn at :1965-2030) — none found]

## 2025-01-15 Patch 13 (v1.1.2.0) and Hotfixes 1-2 (v1.1.2.1-v1.1.2.2)
- [x] Base defense timer error; Osiris text/level; repair cost digits; RU; Scylla text; tooltip; Behemoth convo; Impossible Weapons text; TBTV cloud; guard icons; vents warning; UI; models; barks; final mission Revenants; Domovoy text; melee on structures; battle report → skip: tftv-bugfix
- [x] Security guards: 3 under player control in security station when >=12 hours left, 1 if <12; damaged stations spawn none → Phoenix base defense > Security guards [src: TFTV/TFTVBaseDefenseTactical.cs:2177-2214] [src: TFTV/TFTVBaseDefenseTactical.cs:2160-2166]
- [x] No/less XP in missions with rescue objective evacuated last (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Tactical/XPTacticalVanillaFixes.cs:52-60]
- [x] Overwatch less effective at lower animation speed (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Tactical/OWNotTriggeringTacticalVanillaFixes.cs:25-35]
- [x] Revenants golden icon → skip: not-on-wiki
- [x] Virophage damage ignores armor → Appendix > Weapons > Viral [src: TFTV/TFTVDefsInjectedOnlyOnce.cs:660-666]
- [x] Shock damage applies first; shock damage of most weapons increased; stomper legs +20, takedown +50 → Other changes > Shock [src: TFTV/TFTVDefsInjectedOnlyOnce.cs:577-606] (stomper +20 and Takedown +50 are commented out at 610-612: not in the release)
- [x] Sentinel surveillance radius shown with "v" → question
- [x] Drag and drop aircraft order; scrap aircraft button; 1-9 aircraft hotkeys; queue drag and drop; log events clickable; containment panel UI; idle animations; manufacture ammo button → skip: not-on-wiki
- [x] Inconsistent AP reduction through paralysis damage (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Tactical/ParalysisDamageTacticalVanillaFixes.cs:100-110]
- [x] Hotfix bugfixes (paralysis info, drag and drop errors, Automata buffs, civilians icons, capture softlock, ODI tooltip, aircraft name) → skip: tftv-bugfix

## 2025-02-14 Patch 14 (v1.1.2.3) and Hotfixes 1-2 (v1.1.2.4-v1.1.2.5)
- [x] Acheron mid torso preferred target in OW and RF (Vanilla) → vanilla-fix
- [x] XP given to actors other than PX operatives (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Tactical/XPTacticalVanillaFixes.cs:52-60]
- [x] Perception rounding in info panels → skip: tftv-bugfix
- [x] Harmless errors restarting missions, Umbra strat, new item markers → skip: tftv-bugfix
- [x] WP shown as decimals; WP abilities not activating with just enough WP (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Tactical/DecimalWPTacticalVanillaFixes.cs:14-50]
- [x] Mind Control failing when controller WP lower than upkeep (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Tactical/MindControlTacticalVanillaFixes.cs:17-30]
- [x] Fully paralyzed characters performing zero cost actions; Restart mission clearing variables → skip: tftv-bugfix
- [x] Horrible noise when casting frenzy (Vanilla); music too loud in Ancient maps (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Tactical/AudioTacticalVanillaFixes.cs:19-30]
- [x] Ground vehicles as haven recruits appearing with Delirium (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Geoscape/GeoscapeVanillaFixes.cs:693-700]
- [x] Vehicle with Delirium error; resurrected units dropping items → skip: tftv-bugfix
- [x] Captured Pandorans not fulfilling research requirements (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Geoscape/ResearchGeoscapeVanillaFixes.cs:85-95]
- [x] Random start always choosing last start → skip: tftv-bugfix
- [x] Acheron husks: armor 0, HP increased → question [searched: Acheron *_Husk_BodyPartDef changes in TFTV/TFTVDefsInjectedOnlyOnce.cs:6990-7040 — only abilities and goo values found, no armor/HP]
- [x] Mind Control ends for lack of WP at turn start: no upkeep subtracted → question [searched: MindControl upkeep/WP checks in TFTV/*.cs — not traced]
- [x] New UI for Ancients missions, Automata charging → skip: not-on-wiki
- [x] More names for human enemies and haven recruits, per faction; gang names → Human enemies (names are generated per faction; the lists themselves are not on the page) [src: TFTV/TFTVHumanEnemiesNames.cs:31-108]
- [x] Alternative way of getting Experimental Delirium Treatment (operative with 5+ Delirium) → Oneiric Delirium > How to deal with Delirium? > Experimental treatment [src: TFTV/TFTVChangesToDLC4Events.cs:58-72] [src: TFTV/TFTVChangesToDLC4Events.cs:209-228] [loc: TFTV_Research_Localization.csv:PX_PROJECT_OD_TREATMENT_GEO_OBJECTIVE]
- [x] Higher quality rendered portraits → skip: not-on-wiki
- [x] Hotfix 1-2: errors, animation speed, MC upkeep 2WP bug, Ambush tactic, VIP panic → skip: tftv-bugfix

## 2025-03-28 Patch 15 (v1.1.2.6)
- [x] Pure final mission Subject 24 fixes; spiderbots; Story Mode Cyclops; Armadillo flamethrower copies; UW New Game; Taurus shock; Scylla facehuggers → skip: tftv-bugfix
- [x] Armadillo Flamethrower sound looping (Vanilla) → vanilla-fix
- [x] Medbay heals 16 HP per hour (description was 4) → already [page: "Medbay heals 16 HP per hour"] [src: TFTV/TFTVDefsInjectedOnlyOnce.cs:7956-7963]
- [x] Camera stays on target when attacking through context menu → skip: not-on-wiki

## 2025-04-26 Patch 16 (v1.1.2.7) and Hotfixes 1-2 (v1.1.2.8-v1.1.2.9)
- [x] Cheat options: max 3 augmentations, augment Mercenaries, unlimited deployment, vehicles/Mutogs 1 space, multiple vehicles per aircraft, drop all equipment on death, Delirium capped at 4, easy air combat, Behemoth submerges → Campaign settings > Cheat options [src: TFTV/TFTVConfig.cs:62-70] [src: TFTV/TFTVNewGameMenu.cs:1280-1293] [loc: TFTV_Options_Localization.csv:KEY_DeliriumCappedAt4_DESCRIPTION]
- [x] Camera/options UI in base defense; infinite Mind Crush with Killer Instinct; LOS indicator; Cyclops WP; faction names; music volume; AI targeting unrevealed; Final Mission error; Vehicle Bay cost; Science of Madness; Acidworm → skip: tftv-bugfix
- [x] Mutoid daze immunity not working (Vanilla) → vanilla-fix
- [x] Mercenaries special names → skip: not-on-wiki
- [x] Saving disabled in Tutorial combat missions → skip: not-on-wiki
- [x] Custom portraits off by default → Campaign settings [src: TFTV/TFTVConfig.cs:52]
- [x] Traditional Chinese localization by KamiKT (separate download) → skip: credits, already on the page (separate download, not in the release) [page: "Traditional Chinese: KamiKT (separate download, see #useful-links on our Discord)"]
- [x] Hotfix 1-2: cheat option fixes, RU keys, Harder Diplomacy description, deployment errors → skip: tftv-bugfix

## 2025-05-24 Patch 17 (v1.1.3.0)
- [x] Killer Instinct after moving; enemy spawns after restarts; Mist Sentinels capture; Equip All button; battle summary text → skip: tftv-bugfix
- [x] Softlock recruiting a haven defender's turret (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Geoscape/GeoscapeVanillaFixes.cs:451-460]

## 2025-07-04 Patch 18 (v1.1.3.1) and Hotfix 1 (v1.1.3.2)
- [x] RU keys; Die Hard deaths; new game text keys; broken bionics self repair; NJ vests; Mutogs final mission; Berserker Shoot error; Scylla Capture Module pic → skip: tftv-bugfix
- [x] Mindfraggers in some story missions not capturable (Vanilla) → vanilla-fix
- [x] Virophage damage not affecting Anu mutated body parts (Vanilla) → vanilla-fix
- [x] Level 1 faction recruits continue to spawn late (Vanilla) → vanilla-fix
- [x] Pure AI won't cast Electric Reinforcement or Disrupt below 50% WP → question
- [x] Ignore Pain no longer prevents Stamina loss from broken limb → question [searched: IgnorePain in TFTV/*.cs — TFTVStamina.cs:112 still skips the Venom arm break while Ignore Pain is active; BerserkerSkills.cs only removes Ignore Pain from Mind Control conditions]
- [x] Veteran Mercs: Level 5, more expensive, from around end of January → question [searched: mercenary level and price changes in TFTV/*.cs and TFTVMarketplace — none found]

## 2025-08-11 Patch 19 (v1.1.3.3)
- [x] Air weapon info; Mutogs neutral in final mission; MC Fire Discipline; portraits → skip: tftv-bugfix
- [x] Byzantium mission items auto recovered (Vanilla) → vanilla-fix
### Aircraft Rework Beta
- [x] Final mission error; Mist repelling aircraft; multiple vehicles warning; Sanctum of the Veil error → skip: tftv-bugfix

## 2025-09-02 Patch 20 (v1.1.3.5)
- [x] Node story panel error; goo slowing passengers; AI MC paralyzed; intro panel; Olena background; limb error; Confusion slowing non-organics; Slow stacking → skip: tftv-bugfix
- [x] New goo ruleset: hit by goo or start turn in goo = Slowed; crossing goo no movement penalty → Other changes > Goo [src: TFTV/TFTVVoxels.cs:372-397] [src: TFTV/TFTVVoxels.cs:320-338] [src: TFTV/TFTVVoxels.cs:476-490]
- [x] New Mark of the Void icon → skip: not-on-wiki
### Aircraft Rework Beta
- [x] Salvage Drones resource packs; Signal Harvester 50% of POIs; Conservatory frenzy; keys; Lightning Strike UI; scanner icon; icons → skip: tftv-bugfix

## 2025-11-07 Patch 21 (v1.1.3.6) and Hotfix 1 (v1.1.3.7)
- [x] Acid resistance applied twice to global HP → skip: tftv-bugfix
- [x] Paralyzing Revenant evac XP; unpowered UI error; dismantle button; Delirium tooltip/stat; Osiris key; Revenant resistance description; scrap button → skip: tftv-bugfix
- [x] Loading tactical saves causing enemies to miss their turn (Vanilla) → vanilla-fix
- [x] Scrapping ground vehicles doesn't empty equipment first (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Geoscape/GeoscapeVanillaFixes.cs:117-125]
- [x] Training Facilities not giving 1 SP for the common pool (Vanilla) → vanilla-fix
- [x] Overwatch failing for no reason (Vanilla, maybe) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Tactical/OWNotTriggeringTacticalVanillaFixes.cs:25-35]
- [x] AI taking long detours to avoid fire (Vanilla, maybe) → removed-in-code [searched: fire detour fix disabled in Hotfix 1 for Patch 21; replaced by a capped fire path cost in Patch 26, TFTV/TFTVVanillaFixes/Tactical/FirePathCostTacticalVanillaFixes.cs]
- [x] Scylla Xenagos never rolling (50% as first Scylla) → skip: tftv-bugfix
- [x] Nanokit can be used on Vehicles → Other changes > Acid [src: TFTV/TFTVDefsInjectedOnlyOnce.cs:4627-4633] [src: TFTV/TFTVHealing.cs:76-96]
- [x] Turret ammo: basic 40 (80), piercing 48 (96), laser 56 (160) → Appendix > Weapons > Turrets [src: TFTV/VariousAdjustments/VariousAdjustments.cs:349-374] [src: TFTV/VariousAdjustments/VariousAdjustments.cs:58]
- [x] Operative death: SP for common pool = missions × half SP per mission → Other changes > Other tactical rules [src: TFTV/TFTVExperienceDistribution.cs:73-87] [src: TFTV/TFTVExperienceDistribution.cs:58-63]
- [x] Manual Control once per Vehicle/Drone/Turret → question [searched: ManualControl uses/charges limits in TFTV/*.cs — none found]
- [x] Disabled body parts with HP above 0 no longer reduce stats → question [searched: disabled body part stat patches in TFTV/*.cs and TFTVStamina.cs — only Stamina tracking found]
- [x] AR Targeting replaced by Command Overlay (+20% Accuracy within 10 tiles, share highest Perception), first row 7th; Amplify Pain to 7th personal perk row → Classes > Technician > Command Overlay [src: TFTV/SkillModifications/TechnicianSkills.cs:269-283] [src: TFTV/SkillModifications/TechnicianSkills.cs:308-335] [src: TFTV/BCSettings.cs:80-89] [src: TFTV/BCSettings.cs:262-268] [loc: TFTV_AbilitiesEffectsStatusesTactical_Localization.csv:TFTV_TECH7_COMMANDOVERLAY_DESC] [loc: PR_BC_Localization.csv:PR_BC_AMPLIFY_PAIN_DESC]
- [x] Optimized loading and agenda → skip: not-on-wiki
- [x] Haven Recruits panel after Haven Recruitment research → Diplomacy > Haven recruitment [src: TFTV/TFTVUI/Geoscape/TFTVHavenRecruitsUI/HavenRecruitsButton.cs:524-527]
- [x] Suppression mechanic (option): 6/10/16 projectiles = -0.5/-1/-1.5 AP → Campaign settings [src: TFTV/TFTVConfig.cs:55] [loc: TFTV_Options_Localization.csv:KEY_TFTVSuppression_DESCRIPTION]
### Aircraft Rework Beta
- [x] Salvage drones crates; Conservatory frenzy; Hephaestus acid error → skip: tftv-bugfix
- [x] NJ Thunderstrike module projectiles from above → Aircraft Rework (Beta) > Aircraft and modules [src: TFTV/TFTVAircraftRework/AWOffMapBombardmentAbility.cs:52] [loc: TFTV_AircraftRework_Localization.csv:TFTV_THUNDERBIRD_GROUNDATTACK_MODULE_DESCRIPTION]
- [x] Slug benefits from Conservatory of Transmutation → Aircraft Rework (Beta) > Aircraft and modules [src: TFTV/TFTVAircraftRework/Healing.cs:121-124]
- [x] Helios: Aspida cost -2 with Aspida research; +2 seats with Moon Mission Preparation → Aircraft Rework (Beta) > Aircraft and modules [src: TFTV/TFTVAircraftRework/VehiclesAndMutogs.cs:101-104] [src: TFTV/TFTVAircraftRework/PassengerModules.cs:56-59] [loc: TFTV_AircraftRework_Localization.csv:SYN_MOONMISSION_RESEARCHDEF_BENEFITS_AIRCRAFT_REWORK]
- [x] Ezekiel's Dream reduces vehicle carry cost by 1, cumulative → Aircraft Rework (Beta) > Aircraft and modules [src: TFTV/TFTVAircraftRework/VehiclesAndMutogs.cs:91-99] [loc: TFTV_AircraftRework_Localization.csv:TFTV_VEHICLE_HARNESS_MODULE_DESCRIPTION]
- [x] Blimp can't carry ground vehicles → Aircraft Rework (Beta) > Aircraft and modules [src: TFTV/TFTVAircraftRework/PassengerModules.cs:183-190]
- [x] Delirium only increases Melee/Bash, Mind Crush and Lay Waste damage (beta new games) → Oneiric Delirium > How to deal with Delirium? [src: TFTV/TFTVMeleeDamage.cs:502-504] [src: TFTV/TFTVMeleeDamage.cs:538]
- [x] Sower of Change triggers only on Melee damage (beta) → Classes > Factions (applies in every campaign, not only the beta) [src: TFTV/SkillModifications/FactionPerks.cs:860-863] [src: TFTV/SkillModifications/FactionPerks.cs:872]
- [x] Training Facilities: no XP, 4 SP per day, +2 security personnel level in base defense, Drills (beta) → Aircraft Rework (Beta) > Personnel [src: TFTV/TFTVDefsWithConfigDependency.cs:123-125] [src: TFTV/TFTVBaseDefenseGeoscape.cs:2929-2930]
- [x] Mutoids cost 500 Mutagens, LVL5 with 0 Stamina (beta) → Aircraft Rework (Beta) > Personnel [src: TFTV/TFTVDefsWithConfigDependency.cs:127-128] [src: TFTV/TFTVDrills/DrillsHarmony.cs:89-97]
- [x] Drills: replace any 3rd row ability, 10 SP, Stamina to 0; 24 drills listed → Aircraft Rework (Beta) > Drills [src: TFTV/TFTVDrills/DrillsUI.Patches.cs:61-85] [src: TFTV/TFTVDrills/DrillsUI.cs:9] [src: TFTV/TFTVDrills/DrillSwapUI.cs:382] [src: TFTV/TFTVDrills/DrillsUI.Helpers.cs:348-350] [src: TFTV/TFTVDrills/DrillSwapUI.cs:233-238] [loc: TFTV_AbilitiesEffectsStatusesTactical_Localization.csv:TFTV_DRILLS_UI_STAMINA_WARNING]
- [x] Hotfix 1: melee Pandorans failing to attack (fire detour fix disabled) → skip: tftv-bugfix
- [x] Hotfix 1: non-beta players getting new training facilities → skip: tftv-bugfix
- [x] The duplication bug (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Tactical/InventoryDupeTacticalVanillaFixes.cs:18-28]

## 2025-12-11 Patch 22 (v1.1.3.8) and Hotfixes 1-2 (v1.1.3.9-v1.1.4.0)
Vanilla 1.3 (Firebird) changes that TFTV keeps; most other vanilla balance changes are reverted (TFTVRevertSGPatchBalance.cs).
- [x] Myrmidons nerf kept: advanced types same stats as basic, speed reduced, flight distance increased → question [searched: Swarmer stat, speed and flight changes in TFTV/*.cs — only deployment costs found (TFTVDefsInjectedOnlyOnce.cs:1363-1365)]
- [x] Umbra die instantly from fire → question [searched: Umbra and fire/burning in TFTV/*.cs — no match]
- [x] Havens higher defense values (vanilla 1.3, kept) → skip: not-on-wiki
- [x] Goo duration 2 turns (from 3) → skip: not-on-wiki (Vanilla 1.3 value; TFTV leaves goo duration unchanged) [searched: "goo" in TFTV/TFTVRevertSGPatchBalance.cs and TFTV/]
- [x] Abbadons and Beriths fewer weapons (vanilla 1.3, kept) → skip: not-on-wiki
- [x] Scylla scream 2 AP and 10 WP (vanilla 1.3, kept) → skip: not-on-wiki
- [x] Final faction buildings built faster (vanilla 1.3, kept) → skip: not-on-wiki
- [x] Ambushes give 4 x SP per mission by difficulty (Vanilla 1.3: flat 120) → Exploration [src: TFTV/TFTVAmbushes.cs:651] [src: TFTV/TFTVAmbushes.cs:674-675]
- [x] Ambush reinforcements per turn slightly decreased; VO ambushes initial deployment increased → question
- [x] Faction aircraft info UI kept for main branch only → skip: not-on-wiki
- [x] Scorpion damage prediction; Haven Recruits scrolling; base defense evac broken state → skip: tftv-bugfix
- [x] Access lift construction 2 days (from 0) → Phoenix base defense > Stages of the attack [src: TFTV/TFTVRevertSGPatchBalance.cs:357]
### Aircraft Rework Beta
- [x] Neural link on non-humans; missing keys; Barracuda Berths passengers; Argus Array 2500% → skip: tftv-bugfix
- [x] New drill icons → skip: not-on-wiki
- [x] Neural Link drill requires Remote Control → Aircraft Rework (Beta) > Drills [src: TFTV/TFTVDrills/DrillsUnlock.cs:615-622] [loc: TFTV_AbilitiesEffectsStatusesTactical_Localization.csv:TFTV_DRILL_neurallink_DESC]
- [x] Third row abilities that are requirements for acquired drills can't be replaced → Aircraft Rework (Beta) > Drills [loc: TFTV_AbilitiesEffectsStatusesTactical_Localization.csv:TFTV_DRILLS_UI_CANNOT_REPLACE_ACQUIRED]
- [x] Hotfix 1-2: VO error; too few Ambushes; Technician repair; ancient sites missions; Priest armor; Mephistopheles; decimals; red icons; module Stamina; goo launcher error → skip: tftv-bugfix
- [x] Hotfix 2 beta: Aimed Burst after Bullet Hell; Adaptive Resistance Bazaar modules; stunned Return Fire → skip: tftv-bugfix

## 2026-02-05 Patch 23 (v1.1.4.1)
- [x] Localizations: updated RU (Arctur), added German (Bartleby, Mar.Sch), updated French (ArLn) → skip: credits, already on the page (names are not in the release files) [page: "German: Bartleby, with testing by mar.sch"] [page: "French: first Brainkiller in 2022, massively updated by ArLn in 2026"]
- [x] Starting base location; ancient site generation; error; Priest armor cost; Impossible Shotgun errors; Myrmidon bleeding; Slug repair; Osiris names/refunds; harvesting errors; Acheron abilities; goo; stamina on load; cheat option vehicles; Behemoth variable; security guards; base defense cancel errors; Pure Delirium → skip: tftv-bugfix
- [x] Mutoids double perception shown as triple (Vanilla) → vanilla-fix
- [x] Rescue missions no XP if last to evac and player turrets left (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Tactical/XPTacticalVanillaFixes.cs:52-60]
- [x] Crate icon taking over spotted targets bar (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Tactical/UITacticalVanillaFixes.cs:128-140]
- [x] Pandorans stop researching; intel shows only eggs and worms (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Geoscape/ResearchGeoscapeVanillaFixes.cs:20-30]
- [x] Synedrion about double training facilities (new games) → question [searched: Synedrion haven training facility zones in TFTV/TFTVDefsInjectedOnlyOnce.cs and TFTVDefsWithConfigDependency.cs — none found]
- [x] Recruits generated while training facilities upgrade → question [searched: haven recruit generation tied to training facility upgrades in TFTV/*.cs — none found]
- [x] Recruits roll every 4 days (from 7) → Diplomacy > Haven recruitment [src: TFTV/TFTVDefsInjectedOnlyOnce.cs:328-334]
- [x] Starvation renamed attrition; population loss from lack of food reduced → Diplomacy (rename only; the size of the reduction was not checked, see CHANGES.md) [loc: TFTV_GeoUIElements_Localization.csv:KEY_HAVEN_INFO_STARVATION_PER_DAY] [src: TFTV/TFTVDefsInjectedOnlyOnce.cs:342-345]
- [x] Synedrion intro mission one thief fewer (2/4/5/6 enemies) → question
- [x] Madmen in NJ intro mission no Return Fire → skip: not-on-wiki
- [x] Veteran and lower: grenade/heavy/sniper scavengers limited 1 per mission; all difficulties max 2 on map; heavy scavengers delayed → question [searched: scavenger class limits in TFTV/TFTVScavengers.cs — deploy limits there are 0-1000; one difficulty-specific Amount at :1454-1456 not traced further]
- [x] Base defense easier below Legend: reinforcement waves later, not repeated, fewer enemies → Phoenix base defense > Enemy strategies [src: TFTV/TFTVBaseDefenseTactical.cs:3403-3405] [src: TFTV/TFTVBaseDefenseTactical.cs:3474] [src: TFTV/TFTVBaseDefenseTactical.cs:4199-4209] [src: TFTV/TFTVBaseDefenseGeoscape.cs:2412-2419]
- [x] Base defense before 6 hours left: only 1 of 3 guards mindfragged → Phoenix base defense > Security guards [src: TFTV/TFTVBaseDefenseGeoscape.cs:2290-2306]
- [x] Myrmidon deployment costs halved → Pandoran Evolution [src: TFTV/TFTVDefsInjectedOnlyOnce.cs:1514-1521]
- [x] Vests reworked: Hazmat and Ablative, unlocked by Pandoran Evolution, tiers with vivisections → Appendix > Armor > Reworked Vests for body armor [src: TFTV/TFTVVests.cs:962-1022] [src: TFTV/TFTVVests.cs:483-512] [src: TFTV/TFTVVests.cs:943-951] [loc: TFTV_CharactersItemsFacilities_Localization.csv:TFTV_HAZMATVEST_RES_DESC] [loc: TFTV_CharactersItemsFacilities_Localization.csv:TFTV_ABLATIVEVEST_RES_DESC]
- [x] No perception check for looking inside crates → Exploration [src: TFTV/TFTVDefsInjectedOnlyOnce.cs:1620-1622]
- [x] Achlys/Achlys Champion arms: goo 4 and 7 (from 10); Achlys -10 Poison and Acid → question
- [x] Scaled up UI widgets → skip: not-on-wiki
- [x] Kaos Gun ammo bought from personnel screen + ammo button → question [searched: Kaos ammo button in TFTV/*.cs and TFTV/TFTVMarketplace — none found]
- [x] Updated Phoenixpaedia; tactical saves warnings removed → skip: not-on-wiki
- [x] ETERMES renamed ELDRITCH → Campaign settings [loc: TFTV_Options_Localization.csv:TFTV_DIFFICULTY_ETERMES_TITLE] [src: TFTV/TFTVNewGameMenu.cs:95-97]
### Aircraft Rework Beta
- [x] Neural Link Remote Control removal/hue; drill SP loss; Osiris Drawfire; Shockdrop; Blimp vehicles; Shock Discipline; lvl2 guards; aircraft tab; speed update; Bullet Hell; cold save; Scavenger drones; Draw fire; Helios stealth 3 turns → skip: tftv-bugfix
- [x] Ground vehicle weapons use ammo (Marketplace or manufacture), reload 3 AP, one extra mag at start → Aircraft Rework (Beta) > Vehicles and ammunition [src: TFTV/Vehicles/Ammo/VehiclesAmmoMain.cs:75-83] [src: TFTV/Vehicles/Ammo/VehiclesAmmoMain.cs:143-157] [src: TFTV/Vehicles/Ammo/VehiclesAmmoMain.cs:539-550]
- [x] Ordnance Resupply drill: reload selected vehicle weapon for 2 AP → Aircraft Rework (Beta) > Drills [src: TFTV/TFTVDrills/DrillsDefs.cs:1183] [loc: TFTV_AbilitiesEffectsStatusesTactical_Localization.csv:TFTV_DRILL_ordnanceresupply_DESC]
- [x] Scarab ammo racks: reload 1 AP, side armor, 6 inventory spaces → Aircraft Rework (Beta) > Vehicles and ammunition [src: TFTV/Vehicles/Scarab/AmmunitionRacks.cs:29-35]
- [x] Themis Aspida weapon unlocked with advanced paralyzing weapons → Aircraft Rework (Beta) > Vehicles and ammunition [src: TFTV/Vehicles/Ammo/VehiclesAmmoMain.cs:227-243]
- [x] Mephistopheles: no Obliterator mode, 50 fire damage, NJ Fire tech → Aircraft Rework (Beta) > Vehicles and ammunition [src: TFTV/Vehicles/Armadillo/Mephistopheles.cs:42-72] [src: TFTV/Vehicles/Ammo/VehiclesAmmoMain.cs:552-567]
- [x] Aspida Laser Cannons 12 per mag, use a laser battery → Aircraft Rework (Beta) > Vehicles and ammunition [src: TFTV/TFTVLaserWeapons/LaserWeaponsInit.cs:92] [src: TFTV/TFTVLaserWeapons/LaserWeaponsInit.cs:124-125]
- [x] Laser weapons: max charges halved; Laser Battery Pack 6 charges; pistol 1, AR/PDW 2, sniper/Destiny 3, Aspida 6 → Aircraft Rework (Beta) > Vehicles and ammunition [src: TFTV/TFTVLaserWeapons/LaserWeaponsInit.cs:85-92] [src: TFTV/TFTVLaserWeapons/LaserWeaponsInit.cs:114-125] [src: TFTV/TFTVLaserWeapons/LaserWeaponsInit.cs:248-253] [loc: TFTV_CharactersItemsFacilities_Localization.csv:TFTV_LASER_BATTERY_NAME]
- [x] Module tooltips; tactical module tooltip → skip: not-on-wiki
- [x] Panacea Nexus / Hephaestus Workshop research reshuffle → Aircraft Rework (Beta) > Aircraft and modules [loc: TFTV_AircraftRework_Localization.csv:SYN_NANOTECH_RESEARCHDEF_BENEFITS_AIRCRAFT_REWORK] [loc: TFTV_AircraftRework_Localization.csv:NJ_BIONICS2_RESEARCHDEF_BENEFITS_AIRCRAFT_REWORK] [loc: TFTV_AircraftRework_Localization.csv:SYN_BIONICS3_RESEARCHDEF_BENEFITS_AIRCRAFT_REWORK]
- [x] Training facilities SP per day by difficulty: 6 Story Mode … 1 Eldritch → Aircraft Rework (Beta) > Personnel [src: TFTV/TFTVDrills/DrillsHarmony.cs:58-66]
- [x] Shock Discipline: lose 1 AP instead of being stunned → Aircraft Rework (Beta) > Drills [loc: TFTV_AbilitiesEffectsStatusesTactical_Localization.csv:TFTV_DRILL_shockdiscipline_DESC]
- [x] Lucky Shot: explosion twice damage, 50% more range → Aircraft Rework (Beta) > Drills [loc: TFTV_AbilitiesEffectsStatusesTactical_Localization.csv:TFTV_DRILL_explosiveshot_DESC]

## 2026-05-08 Patch 24 (v1.1.4.2; GitHub title says "PATCH 22")
- [x] Extra MFed guard in second phase; aircraft order on load; haven recruits during upgrade; extra XP/SP from Secondary Objectives; vests upgrading; Osiris always; Archaeology lab after Time Vault; purge containment; Guardian head softlock → skip: tftv-bugfix
- [x] Worms and eggs with double HP in intel reports (old Vanilla) → vanilla-fix
- [x] Softlock when neutral under Mindfragger MC dies (old Vanilla) → vanilla-fix
- [x] New characters with wrong customization tags (old Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Geoscape/GeoscapeVanillaFixes.cs:209-220]
- [x] Max Delirium 4/8/12 instead of relative to WP → Oneiric Delirium > Delirium Infection [src: TFTV/TFTVDelirium.cs:323-347] [loc: TFTV_VoidOmensAndODI_Localization.csv:VOID_OMEN_TITLE_10]
- [x] Nanotech fieldkit usable on Vehicles and Mutoids → Other changes > Acid [src: TFTV/TFTVDefsInjectedOnlyOnce.cs:4627-4633] [loc: TFTV_CharactersItemsFacilities_Localization.csv:KEY_NANOTECH_KIT_DESCRIPTION]
- [x] Repair kit (repairs vehicle and bionic body parts), after any Bionics research → Injuries, bionics and mutations [src: TFTV/TFTVDefsInjectedOnlyOnce.cs:4616-4623] [loc: TFTV_CharactersItemsFacilities_Localization.csv:KEY_REPAIR_KIT_DESCRIPTION]
- [x] Spanish and Polish localization (R, Tom Wa) → skip: credits, already on the page (Spanish and Polish columns are in the shipped CSVs) [page: "Spanish: R"] [page: "Polish: Tom Wa"]
- [x] Melee Threat Markers option (off by default) → Campaign settings (code default is ON, see CHANGES.md) [src: TFTV/TFTVConfig.cs:56] [loc: TFTV_Options_Localization.csv:KEY_ShowMeleeThreatMarkers_DESCRIPTION]
- [x] Aircraft Rework Beta Tutorial Panels option (on by default) → Campaign settings [src: TFTV/TFTVConfig.cs:57] [loc: TFTV_Options_Localization.csv:KEY_ShowBaseReworkHints_DESCRIPTION]
### Aircraft Rework Beta
- [x] Junker free reload; Thunderbird module removal; Laser Sniper 2 charges; Overdrive error; Junker replenish; Helios Mist Repeller; Helios base defense turns; single vehicle warning; Shock Discipline 2AP → skip: tftv-bugfix
- [x] Laser Sniper Rifle max ammo 9 → Aircraft Rework (Beta) > Vehicles and ammunition [src: TFTV/TFTVLaserWeapons/LaserWeaponsInit.cs:88]
- [x] Armadillo machinegun ammo 48 → Aircraft Rework (Beta) > Vehicles and ammunition [src: TFTV/Vehicles/Armadillo/GaussTurret.cs:21-26]
- [x] Spider drone launcher explosive tag (Lucky Shot) → Aircraft Rework (Beta) > Drills [src: TFTV/TFTVDrills/DrillsDefs.cs:519-532]
- [x] Scan ability removed from site context menu → skip: not-on-wiki
- [x] Personnel: research labs/manufacturing 2 points + worker slot (4 per Personnel); starting Personnel by difficulty; deploy as lvl1 or train; dismissed operatives become Personnel; Just a Grunt; periodic Personnel by difficulty → Aircraft Rework (Beta) > Personnel [src: TFTV/TFTVBaseRework/ResearchAndManufacturing.cs:22-24] [src: TFTV/TFTVBaseRework/Workers.cs:213] [loc: TFTV_AircraftRework_Localization.csv:TUTORIAL_PERSONNEL_TEXT0] [loc: TFTV_AircraftRework_Localization.csv:TUTORIAL_PERSONNEL_TEXT1] [loc: TFTV_Options_Localization.csv:KEY_PersonnelInfluxLevel_DESCRIPTION]
- [x] Base Activation: no remote activation; scan from inactive base; loot on arrival; Ransack / Outpost (200 mat, 50 tech, 1 Personnel, 24h) / Activate (400 mat, 100 tech, 4 Personnel, 72h) → Aircraft Rework (Beta) > Base activation and Outposts [src: TFTV/TFTVBaseRework/BaseActivation.cs:244-254] [src: TFTV/TFTVBaseRework/BaseActivation.cs:426-436] [src: TFTV/TFTVBaseRework/BaseActivation.cs:536-549] [loc: TFTV_AircraftRework_Localization.csv:TUTORIAL_ADDITIONAL_BASES_TEXT0]
- [x] Living Quarters and Medical Facilities healing don't stack (beta) → Aircraft Rework (Beta) > Personnel [src: TFTV/TFTVBaseRework/LivingQuarters.cs:113-129]
- [x] Incidents: every 4-6 days at visited haven, 5 days to resolve, approaches, leader, time 24h - 2 per operative, rewards → Aircraft Rework (Beta) > Incidents [src: TFTV/TFTVIncidents/Roll.cs:23-24] [src: TFTV/TFTVIncidents/Resolution.cs:169-172] [loc: TFTV_AircraftRework_Localization.csv:TUTORIAL_INCIDENTS_TEXT0] [loc: TFTV_AircraftRework_Localization.csv:TUTORIAL_INCIDENTS_TEXT1]
- [x] Affinities: 6, three ranks, geo and tactical benefit each chosen from two, highest rank applies, one per character → Aircraft Rework (Beta) > Affinities [loc: TFTV_AircraftRework_Localization.csv:TUTORIAL_AFFINITIES_TEXT0]
- [x] Air combat removed; deploy from one aircraft only (except base defense) → Aircraft Rework (Beta) [src: TFTV/TFTVAircraftRework/AircraftReworkRemovingFS.cs:28-33] [src: TFTV/TFTVAircraftRework/AircraftReworkMissionDeployment.cs:207-224]
- [x] Behemoth not in the Aircraft Rework → Aircraft Rework (Beta) [src: TFTV/TFTVAircraftRework/AircraftReworkRemovingFS.cs:28-33]
- [x] Design notes, plans, timeline, FAQ → skip: not-on-wiki

## 2026-06-24 Patch 25 (v1.1.4.3) and Hotfix 1 (v1.1.4.4)
- [x] Shred from armor break twice; bad worm template softlock; missing captured Revenant → skip: tftv-bugfix
- [x] Capturing alien before revealing research not counting (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Geoscape/ResearchGeoscapeVanillaFixes.cs:202-212]
- [x] Ammo magazine scrap value: Vanilla value, proportional to ammo left → Other changes > Other tactical rules [src: TFTV/TFTVVanillaFixes/Geoscape/GeoscapeVanillaFixes.cs:188-195]
- [x] Updated backgrounds/pictures → skip: not-on-wiki
- [x] Grenade scatter on by default, Vanilla UI and values → Campaign settings [src: TFTV/TFTVConfig.cs:53] [loc: TFTV_Options_Localization.csv:KEY_HandGrenadeScatter_DESCRIPTION]
- [x] Globe of Death: Geoscape with no UI (Vanilla) → vanilla-fix
- [x] Hotfix 1: final missions; agenda; Fullstop error; infestation briefing → skip: tftv-bugfix
### Aircraft Rework Beta
- [x] Junker reload; Outposts attacked; operatives during Incident; Living Quarters full; Outpost facilities; hostile haven defenders; vehicle ammo + button; duped new game options → skip: tftv-bugfix
- [x] Abandoned base scans: first 30 mat 5 tech, increasing; aircraft within 4000 km → Aircraft Rework (Beta) > Base activation and Outposts [src: TFTV/TFTVBaseRework/BaseLowQualityScanning.cs:16-18]
- [x] Base exploration: 4 hours, ambush chance 10% / 20% in Mist → Aircraft Rework (Beta) > Base activation and Outposts [src: TFTV/TFTVBaseRework/BaseExploration.cs:27] [src: TFTV/TFTVBaseRework/BaseExploration.cs:187-191]
- [x] Outposts help Pandoran Colony discovery (50% of Uplink) → Aircraft Rework (Beta) > Base activation and Outposts [src: TFTV/TFTVAircraftRework/AircraftReworkGeoscape.Scanning.cs:855-859]
- [x] Economy sliders on new game: ransack resources, free personnel, loot items, free Manticores/Scarabs → Aircraft Rework (Beta) > Base activation and Outposts [src: TFTV/TFTVNewGameMenu.cs:1237-1243] [loc: TFTV_Options_Localization.csv:KEY_InitialLootLevel_DESCRIPTION] [loc: TFTV_Options_Localization.csv:KEY_InitialManticoreLimit_DESCRIPTION]
- [x] Ransack 100% demolition value on Veteran; free vehicles by difficulty → Aircraft Rework (Beta) > Base activation and Outposts [src: TFTV/TFTVNewGameMenu.cs:315-327] [src: TFTV/TFTVNewGameMenu.cs:337-372] [loc: TFTV_Options_Localization.csv:KEY_RansackResources_DESCRIPTION]
- [x] Affinity benefit changes (Exploration, Parapsychology, Biotech) → Aircraft Rework (Beta) > Affinities [loc: TFTV_AircraftRework_Localization.csv:KEY_AFFINITY_EXPLORATION_ALL_BENEFITS] [loc: TFTV_AircraftRework_Localization.csv:KEY_AFFINITY_OCCULT_ALL_BENEFITS] [loc: TFTV_AircraftRework_Localization.csv:KEY_AFFINITY_BIOTECH_ALL_BENEFITS]
- [x] Braced Shot requirements; Mentor Protocol new text → Aircraft Rework (Beta) > Drills [src: TFTV/TFTVDrills/DrillsDefs.cs:348-359] [loc: TFTV_AbilitiesEffectsStatusesTactical_Localization.csv:TFTV_DRILL_heavysharpshot_DESC] [loc: TFTV_AbilitiesEffectsStatusesTactical_Localization.csv:TFTV_DRILL_mentorprotocol_DESC]
- [x] Power Facility 15 power; Synedrion research +5 power (beta new games) → Aircraft Rework (Beta) > Personnel [src: TFTV/TFTVDefsWithConfigDependency.cs:1545-1547]
- [x] Training: dismissed personnel; choose level up to 4, 10 SP per level; 2 days per level; +2 STR +1 WP +1 SPD; NJ Training and Antediluvian Protocivilization -25% → Aircraft Rework (Beta) > Personnel [src: TFTV/TFTVBaseRework/TrainingFacilityRework.cs:25-48]

## 2026-09-27 Patch 26 (v1.1.4.5)
- [x] Korean localization by Udaruda (separate Workshop items) → skip: credits, already on the page (separate Workshop items, not in the release) [page: "Korean: Udaruda (separate Steam Workshop items)"]
- [x] No separate beta DLL: new-game prompt starts the Aircraft Rework, game restarts; saves detect mode → Aircraft Rework (Beta) [loc: TFTV_Options_Localization.csv:TFTV_AIRCRAFT_REWORK_NEW_GAME_PROMPT] [loc: TFTV_Options_Localization.csv:TFTV_AIRCRAFT_REWORK_SAVE_NEEDS_ON]
- [x] Revenant research trigger; item duplication on unequip (new Vanilla); Geoscape breaking with unique haven buildings; Close Quarters vs melee; paralyzed panicked units; suppression with stun; melee markers; Fast Entry; AI evaluation errors; agenda; Mercenary augment screen; detection circles; infestation hint; base defense widget; recruit names; deployment sun; beta texts; controller; achievements; Cyclops resistance; Failsafe Protocol; mindfragged guards; purge prompt; under-attack warning; Scylla error; capture carry-over; capture objectives; capture widget; interception rewards; Marketplace restock; Citadel crate farming; diplomatic penalties; Rookie VO2; difficulty carry-over; Pure events; TBTV roll 37; VO reroll; log entry; Hoplite beams; Rookie/Eldritch protection vs melee; Revenant tiers and descriptions; Osiris; gang leader ranks; Crabman AI; special enemies caps; enemy burst changing weapon AP; harvest screen; music; briefing skip; Alistair question; final mission consoles; base layouts; goo research; Missionary centers; tooltips; power warning; log chasing; Haven Recruits SP cost; secondary objectives; anniversary bionics; legacy vests stack; save growth; refugee count; rare errors; destroyed bases before 1.30.3 → skip: tftv-bugfix
- [x] Equip loadout doing nothing with 2+ copies of an item (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Geoscape/TemporaryGeoscapeVanillaFixes.cs:145-155]
- [x] Bases/Personnel/Air Force bar unclickable after backing out of infiltration deployment (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Geoscape/UIGeoscapeVanillaFixes.cs:192-200]
- [x] Opening crate on a vehicle wreck freezing UI and re-awarding WP (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Tactical/VehicleHulkCrateTacticalVanillaFixes.cs:32-45]
- [x] Structures targeted by Mutoid Goo Spit (Vanilla) → vanilla-fix
- [x] Mist reducing WP on the first turn (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Tactical/WPtoMistLossTacticalVanillaFixes.cs:13-22]
- [x] Raising stats then buying an ability cancels the stat raise (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Geoscape/UIGeoscapeVanillaFixes.cs:23-35]
- [x] Tactical portraits ignoring armor pattern/color (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Tactical/PortraitsTacticalVanillaFixes.cs:223-235]
- [x] Achievement progress wiped on restart, incl. vanilla All Class Combo and Use All Abilities (Vanilla) → vanilla-fix
- [x] Humanoid AI unable to Bash or use Spider Drone Launchers (Vanilla) → vanilla-fix
- [x] Cyclops Failsafe Protocol: surviving Hoplites self-destruct when Cyclops destroyed → Legacy of the Ancients [src: TFTV/TFTVAncients.cs:2048-2074] [src: TFTV/TFTVAncients.cs:1718-1720]
- [x] Base Defense: containment breach takes 12 hours off remaining time, never less than 4 → Phoenix base defense > Containment [src: TFTV/TFTVBaseDefenseGeoscape.cs:768-778] [loc: TFTV_Events_Localization.csv:BASEDEFENSE_PURGE_TEXT]
- [x] Exalted Psychic Scream AP cost 1 (from 3) → question
- [x] Extended Agenda order by ETA → skip: not-on-wiki
- [x] Base defense infestation phase: no eggs on higher difficulties without a strat; Phase I strats not guaranteed → Phoenix base defense > Stages of the attack (eggs spawn on every difficulty, see CHANGES.md) [src: TFTV/TFTVBaseDefenseTactical.cs:2675-2692] [src: TFTV/TFTVBaseDefenseTactical.cs:2313-2317]
- [x] Marketplace button next to Bases → skip: not-on-wiki
- [x] Mission deployment backgrounds → skip: not-on-wiki
- [x] Damage-over-time forecasts on status hover; warning icons → question [searched: DoT/DamageOverTime forecast, tooltip and hover patches in TFTV/*.cs — none found]
- [x] Haven Recruits portrait; Food tooltip; controller widgets; localisation keys; RU; performance; exotic materials counters; base defense countdown; patch loading resilience; icons; research backgrounds → skip: not-on-wiki
- [x] AI doesn't attack a soldier its mind controller is about to take over → skip: not-on-wiki
- [x] Fire pathing cost capped (no huge detours around one burning tile) → skip: not-on-wiki
- [x] TBTV reinforcements Arthrons or Tritons at random; Siren on Legend and above → Oneiric Delirium > Touched by the Void [src: TFTV/TFTVTouchedByTheVoid.cs:859-870] [src: TFTV/TFTVTouchedByTheVoid.cs:871-899] [src: TFTV/TFTVTouchedByTheVoid.cs:915-930] [src: TFTV/TFTVSpecialDifficulties.cs:268-280]
### Aircraft Rework Beta
- [x] Phoenix Shield animation; Draw Fire through MC; Bullet Hell free attacks; drill indicator; Override permanent control; final missions path; training; controller; Junker reload; Just a Grunt for activation; module fixes (Argus, Hephaestus, Proteus); tutorial panels; empty aircraft error; Capture Drones loot; Bioflux; old saves; Conservatory label; Outpost free; training stats; affinity choices carrying over; starving haven incident; Overdrive vs melee; Junker partial ammo; laser battery fixes; drill tooltips; hints toggle → skip: tftv-bugfix
- [x] Snap Brace: deploying shield costs no AP (description fixed) → Aircraft Rework (Beta) > Drills [loc: TFTV_AbilitiesEffectsStatusesTactical_Localization.csv:TFTV_DRILL_snapbrace_DESC] [src: TFTV/TFTVDrills/DrillsDefs.cs:1859]
- [x] Affinity base duty benefits: research/fabrication output per slot by affinity; training caps level 5/6; Psycho-Sociology counts as 3 for activation → Aircraft Rework (Beta) > Affinities [src: TFTV/TFTVBaseRework/ResearchAndManufacturing.cs:22-24] [src: TFTV/TFTVBaseRework/TrainingFacilityRework.cs:47-48] [src: TFTV/TFTVBaseRework/Data.cs:435]
- [x] Compute Mounted Driver: operative in vehicle gets vehicle's mission contribution → Aircraft Rework (Beta) > Affinities [src: TFTV/TFTVExperienceDistribution.cs:173-178] [loc: TFTV_GeoUIElements_Localization.csv:KEY_TFTV_MOUNTED_DRIVER_DESC]
- [x] Incident recruits inherit leader's Affinity (rank 2: first recruit rank 1; rank 3: second recruit random) → Aircraft Rework (Beta) > Incidents [loc: TFTV_AircraftRework_Localization.csv:TUTORIAL_PERSONNEL_TEXT1]
- [x] Outpost/Base activation personnel picker; posted personnel cannot normally be recovered → Aircraft Rework (Beta) > Base activation and Outposts [loc: TFTV_AircraftRework_Localization.csv:KEY_BASE_PERSONNEL_SELECT_WARNING] [src: TFTV/TFTVBaseRework/BaseActivation.cs:362-375]
- [x] Affinity badge on assignments screen; tooltips corrected; assignment screen rebuilt; affinity icon colour → skip: not-on-wiki
- [x] Unassigned Personnel do not consume food → Aircraft Rework (Beta) > Personnel [src: TFTV/TFTVBaseRework/FoodAndLivingSpacePolicy.cs:107-119]
- [x] Psycho-Sociology second geoscape benefit 3 Stamina per rank → superseded: Patch 25
- [x] Three new faction-agnostic incidents; incident screen rebuilt → Aircraft Rework (Beta) > Incidents [loc: TFTV_Incidents_ANY_Localization.csv:TFTV_INCIDENT_45_TITLE_ANY] [loc: TFTV_Incidents_ANY_Localization.csv:TFTV_INCIDENT_46_TITLE_ANY] [loc: TFTV_Incidents_ANY_Localization.csv:TFTV_INCIDENT_47_TITLE_ANY]
- [x] Aircraft rework texts audited; 12 loading tips; research backgrounds → skip: not-on-wiki
- [x] Junker ammo bought on replenish screen at cheapest price; Fullstop/Screamer ammo restocks every rotation → Aircraft Rework (Beta) > Vehicles and ammunition [src: TFTV/Vehicles/Ammo/MissionEndReplenish.cs:402-425] [src: TFTV/TFTVMarketplace/TFTVMarketPlaceGenerateOffers.cs:410-413] [src: TFTV/TFTVMarketplace/TFTVMarketPlaceGenerateOffers.cs:642-665]

## 2026-10-01 Hotfix 1 for Patch 26 (v1.1.4.6)
- [x] Missing text on main branch; errors in battle summary; last base lost error → skip: tftv-bugfix
- [x] Locate base button doing nothing (new Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Geoscape/TemporaryGeoscapeVanillaFixes.cs:402-410]
- [x] Units panicking after acting during own faction's turn losing two turns (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Tactical/PanicTacticalVanillaFixes.cs:25-35]
### Aircraft Rework Beta
- [x] Incident selection on regular events; Snap Brace first turn; personnel as base defenders; personnel as security; defeat screen → skip: tftv-bugfix
- [x] Ransacking an Outpost destroys it, personnel return as Unassigned → Aircraft Rework (Beta) > Base activation and Outposts [src: TFTV/TFTVBaseRework/BaseRansack.cs:150] [src: TFTV/TFTVBaseRework/Data.cs:650-655]
- [x] Psycho-Sociology Haven Defense benefit: 1 extra friendly haven defender per rank → Aircraft Rework (Beta) > Affinities [src: TFTV/TFTVIncidents/AffinityTacticalEffects.cs:313-318] [loc: TFTV_AircraftRework_Localization.csv:KEY_AFFINITY_TAC_DESC_PSYCHO_SOCIOLOGY_OPTION_2]

## 2026-10-09 Hotfix 2 for Patch 26 (v1.1.4.7)
- [x] Choose Deployment Positions option (off by default): deployment phase, reserve, base defense zones, not in tutorial or when loading → Campaign settings > Choose Deployment Positions [src: TFTV/TFTVConfig.cs:58] [src: TFTV/TFTVPlayerDeploymentPhase.cs:144-149] [src: TFTV/TFTVPlayerDeploymentPhase.cs:76-79] [src: TFTV/TFTVPlayerDeploymentPhase.cs:119-123] [loc: TFTV_Options_Localization.csv:KEY_PlayerDeploymentPhase_DESCRIPTION]
- [x] Burning forecast info view; left/right labels → skip: not-on-wiki
- [x] Pandoran colonies only spawn with a haven or active Phoenix base in range; abandoned after 4 days with nothing in range; Palace exempt → Pandoran Evolution [src: TFTV/TFTVPandoranColonyRange.cs:32-46] [src: TFTV/TFTVPandoranColonyRange.cs:110-129]
- [x] Units always move at least 1 tile per AP (1 per turn when Slowed) regardless of leg damage; Ancient guardians excluded → Other changes > Other tactical rules [src: TFTV/TFTVMinimumMovement.cs:20-28] [src: TFTV/TFTVMinimumMovement.cs:53-70]
- [x] Friendly haven defenders not subject to special enemy class limits → question [searched: class limit code for haven defenders in TFTV/*.cs — none found]
- [x] Agenda swapping; shield retracting on load; shield in hand; delirium pop-up lag; Purgatory fire tiles; allied AI attacking paralysed Pandorans; missing name key; acid on leg armor in other languages → skip: tftv-bugfix
- [x] Some tactical saves failing to load, e.g. Scylla with Mist Launcher (Vanilla) → vanilla-fix [src: TFTV/TFTVVanillaFixes/Tactical/ShootOriginsTacticalVanillaFixes.cs:25-35]
### Aircraft Rework Beta
- [x] Compute haven attack warning 12 hours per rank (was 4) → Aircraft Rework (Beta) > Affinities [src: TFTV/TFTVIncidents/AffinityGeoscapeEffects.cs:573] [loc: TFTV_AircraftRework_Localization.csv:KEY_AFFINITY_COMPUTE_ALL_BENEFITS]
- [x] Aircraft bar modules; controller incident fixes; training shortening; Snap Brace AP display; training saves; replenish list; training stat caps; warning markers; black box; haven defenders vehicles → skip: tftv-bugfix

## Found in code — Other changes
- [x] Poison: -50% accuracy (Trembling) and -3 WP per turn, as the page says → already [page: "Poison reduces accuracy by 50% and subtracts 3 WP each turn"] [src: TFTV/VariousAdjustments/VariousAdjustments.cs:200-226]
- [x] Acid disables electronic (bionic/vehicle) slots it damages → already [page: "it disables it for a turn"] [src: TFTV/TFTVAcid.cs:515-535]
- [x] Acid res vest from Acidworm research is gone (vest rework) → Other changes > Acid [src: TFTV/TFTVVests.cs:943-951] [loc: TFTV_CharactersItemsFacilities_Localization.csv:TFTV_HAZMATVEST_RES_DESC]
- [x] Goo does not affect actors mounted in a vehicle → Other changes > Goo [src: TFTV/TFTVVoxels.cs:387]
- [x] Vanilla medbay heals 4 HP per hour per facility → Other changes > Medbay [src: TFTV/TFTVDefsInjectedOnlyOnce.cs:7960-7963] [searched: vanilla wiki page "Facilities", Medical Bay row]
- [x] Vests only for organic characters → Appendix > Armor > Reworked Vests for body armor [src: TFTV/TFTVVests.cs:800-806]

## Found in code — Oneiric Delirium
- [x] Each bionic lowers max Delirium by 4 and removes 4 Delirium; 3+ bionics: no Delirium (page said "a third") → Oneiric Delirium > How to deal with Delirium? > Bionics [src: TFTV/TFTVDelirium.cs:347-356] [src: TFTV/TFTVDelirium.cs:830-839]

## Found in code — Campaign settings
- [x] Options that can be changed any time (list, defaults, texts); FAR-M stamina and air combat tutorial options hidden with the Aircraft Rework → Campaign settings [src: TFTV/TFTVConfig.cs:30-58] [src: TFTV/TFTVNewGameMenu.cs:1247-1264] [loc: TFTV_Options_Localization.csv:KEY_NoDropReinforcements_DESCRIPTION] [loc: TFTV_Options_Localization.csv:KEY_LimitedRaiding_DESCRIPTION]

## Found in code — Vanilla bug fixes
- [x] Vanilla bug fixes list added as a new subsection of Other changes (one line per (Vanilla) item above) → Other changes > Vanilla bug fixes [src: TFTV/TFTVVanillaFixes/Geoscape/GeoscapeVanillaFixes.cs:117-125]

## Found in code — Appendix
- [x] Turret armor set to 10 for all three auto turrets (page said 30/30/25) → Appendix > Weapons > Turrets [src: TFTV/VariousAdjustments/VariousAdjustments.cs:351-374]
- [x] Venom Torso spike: unlimited ammo and no range limit (page said "Ammo increased to 99"); 2-handed weapons still blocked (that change is commented out) → Appendix > Mutations [src: TFTV/VariousAdjustments/VariousAdjustments.cs:571-573] [searched: removal of UnusableLeftHand in Change_VenomTorso, VariousAdjustments.cs — only in a commented-out block]

## Unreleased master after v1.1.4.7 (Internal Betas 1.1.4.8–1.1.4.45)

Scope: current master `cea046c7e49c441ed59300b6db5955bfafed2f66` (Dist version 1.1.4.45), at the user's request. Source: the internal-beta changelogs and the merged code; the user confirmed there are no new Discord announcements.

- [x] Harsh Attrition experimental new-game option: wounds, Pandoran variance and research-gated tactical information → Campaign settings > Options for a new game; Harsh Attrition [src: TFTV/TFTVNewGameOptions.cs:121-122] [src: TFTV/TFTVNewGameOptions.cs:351] [loc: TFTV_Options_Localization.csv:KEY_HarshAttrition_DESCRIPTION]
- [x] Harsh Attrition wounds, individual Pandoran rolls and autopsy/vivisection knowledge → Harsh Attrition [src: TFTV/TFTVHarshAttrition/PandoranVariance.cs:302-312] [src: TFTV/TFTVHarshAttrition/PandoranVariance.cs:1119-1142]
- [x] Harsh Attrition Willpower resistance against unknown Pandorans and one-time retreat/return of empty-armed Arthrons → Harsh Attrition [src: TFTV/TFTVHarshAttrition/WillpowerResistance.cs:15-26] [src: TFTV/TFTVHarshAttrition/DisarmedReturn.cs:247-284]
- [x] Void Omens 20–37 → Appendix > Void Omens [loc: TFTV_VoidOmensAndODI_Localization.csv:VOID_OMEN_TITLE_20] [loc: TFTV_VoidOmensAndODI_Localization.csv:VOID_OMEN_TITLE_37]
- [x] Void Omen 36: disabled-body-part returnees can gain a Delirium perk → Appendix > Void Omens [src: TFTV/TFTVVoidOmensExpansion/GeoscapeOmens.cs:70-103]
- [x] Void Omen 25 scavenging sites and Void Omen 31 Mist exploration multiplier → Appendix > Void Omens [src: TFTV/TFTVVoidOmensExpansion/WorldOmens.cs:90-141] [src: TFTV/TFTVVoidOmensExpansion/WorldOmens.cs:527-537]
- [x] Fire rework: ground fire, body-part burning, extinguishing and fire-aware pathfinding → Other changes > Fire [src: TFTV/TFTVFire/TFTVFireRework.cs:132-173] [src: TFTV/TFTVFire/TFTVFireRework.cs:371-439] [src: TFTV/TFTVVanillaFixes/Tactical/FirePathCostTacticalVanillaFixes.cs:13-31]
- [x] Tactical Tempo controls: concurrent moves, aiming freeze, reactions and action cameras → Campaign settings > Tactical Tempo [src: TFTV/TFTVTacticalTempo/TacticalTempoSettings.cs:16-51] [src: TFTV/TFTVTacticalTempo/IdleFreeze.cs:123-145]
- [x] Enemy class skills, coordinated squads, cover behaviour and routs → Human enemies > Tactical AI [src: TFTV/TFTVHumanEnemies.cs:1422-1461] [src: TFTV/TFTVAISquad.cs:23-57]
- [x] Enemy AI applies Instil Frenzy selectively and de-prioritizes stunned or substantially paralysed targets → Human enemies > Tactical AI [src: TFTV/TFTVAIClassSkills.cs:118-137] [src: TFTV/TFTVAILowThreatTargets.cs:53-89]
- [x] Suppression: bullets near a target count; moderate suppression cancels Overwatch and Return Fire → Other changes > Suppression [src: TFTV/TFTVSuppression/TFTVSuppression.cs:113-166] [src: TFTV/TFTVSuppression/TFTVSuppression.cs:733-770]
- [x] Acheron and Chiron composition caps, and one Citadel Scylla per haven-attack wave → Pandoran Evolution [src: TFTV/TFTVTacticalDeploymentEnemies.cs:160-166] [src: TFTV/TFTVTacticalDeploymentEnemies.cs:279-310] [src: TFTV/TFTVColonyUnitsOneAttack.cs:120-134]
- [x] Mindfragger rider's health follows its host head → Other changes > Vanilla bug fixes > Tactical [src: TFTV/TFTVMindfraggerHeadHealth.cs:132-136] [src: TFTV/TFTVMindfraggerHeadHealth.cs:183-213]
- [x] Pandoran Physiology research speed and research-complete pause → Other changes > Vanilla bug fixes > Geoscape [src: TFTV/TFTVVanillaFixes/Geoscape/ResearchGeoscapeVanillaFixes.cs:53-70] [src: TFTV/TFTVVanillaFixes/Geoscape/ResearchGeoscapeVanillaFixes.cs:400-427]
- [x] Tactical collision, free-aim, ladder and corpse-load Vanilla fixes → Other changes > Vanilla bug fixes > Tactical [src: TFTV/TFTVVanillaFixes/Tactical/ReachAndBlastTacticalVanillaFixes.cs:94-159] [src: TFTV/TFTVVanillaFixes/Tactical/FreeAimStepoutTacticalVanillaFixes.cs:270-303] [src: TFTV/TFTVVanillaFixes/Tactical/CutoutShots.cs:429-470]
- [x] Mesh hitboxes while Freeze Idles While Aiming is enabled → Other changes > Vanilla bug fixes > Tactical [src: TFTV/TFTVVanillaFixes/Tactical/MeshHitboxesTacticalVanillaFixes.cs:40-60] [src: TFTV/TFTVVanillaFixes/Tactical/MeshHitboxesTacticalVanillaFixes.cs:1086-1155]
### Aircraft Rework Beta
- [x] Incident rolls retry after 24 hours when no incident is eligible → Aircraft Rework (Beta) > Incidents [src: TFTV/TFTVIncidents/Roll.cs:62-64]
- [x] Salvage/capture drones recover player-dropped ground items; spawned laser weapons receive their full ammunition → Aircraft Rework (Beta) > Vehicles and ammunition [src: TFTV/TFTVAircraftRework/AircraftReworkTacticalModules.cs:1793-1813] [src: TFTV/TFTVLaserWeapons/LaserWeaponsMain.cs:363-397]
- [x] Bionics Lab research contribution, Automata load sync, scanner-button restoration and current localization updates → skip: tftv-bugfix
- [x] AI stalls, save/load errors, spawn, animation, tooltip, controller and visual polish across the internal betas → skip: tftv-bugfix
- [x] Aircraft Rework: documented every module's unlock research and every tier's research → Aircraft Rework (Beta) > Aircraft and modules [src: TFTV/TFTVAircraftRework/AircraftReworkDefs.cs:1419-1449] [src: TFTV/TFTVAircraftRework/AircraftReworkDefs.cs:1538-1609] [src: TFTV/TFTVAircraftRework/AircraftReworkDefs.cs:1614-1650] [src: TFTV/TFTVAircraftRework/AircraftReworkDefs.cs:1677-1699] [src: TFTV/TFTVAircraftRework/AircraftReworkDefs.cs:1732-1800] [src: TFTV/TFTVAircraftRework/AircraftReworkDefs.cs:1812-1875] [src: TFTV/TFTVAircraftRework/AircraftReworkDefs.cs:1909-1960] [src: TFTV/TFTVAircraftRework/AircraftReworkHelpers.cs:442-510] [src: TFTV/TFTVAircraftRework/AircraftReworkHelpers.cs:527-540]
- [x] Aircraft Rework: documented all drill class-level, proficiency and research requirements → Aircraft Rework (Beta) > Drills [src: TFTV/TFTVDrills/DrillsUnlock.cs:545-620] [src: TFTV/TFTVDrills/DrillsUnlock.cs:621-680] [src: TFTV/TFTVDrills/DrillsUnlock.cs:683-733] [src: TFTV/TFTVDrills/DrillsUnlock.cs:736-806]
- [x] Removed the final-mission qualification from the Revenant appearance line at the user's request → Revenants [page: "A Revenant can appear in a mission against Pandorans, at most once every 3 days."] [src: TFTV/TFTVRevenant.cs:1498-1500]
