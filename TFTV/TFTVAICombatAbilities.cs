using Base.AI;
using Base.AI.Defs;
using Base.Defs;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Entities;
using PhoenixPoint.Common.Entities.GameTags;
using PhoenixPoint.Common.Utils;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.AI.Actions;
using PhoenixPoint.Tactical.AI.Considerations;
using PhoenixPoint.Tactical.AI.TargetGenerators;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.Effects;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Entities.Statuses;
using PhoenixPoint.Tactical.Entities.Weapons;
using PhoenixPoint.Tactical.Levels;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TFTV
{
    /// <summary>
    /// Five additions to the tactical AI:
    ///
    /// 1. Spider drone launcher. The launcher deals (next to) no damage - it drops friendly drones -
    ///    so AIAttackPositionConsideration always scores it 0 and no AI ever fires one. We give the
    ///    launcher its own MoveAndShoot-derived action with its own equipment target generator and
    ///    score the shot by what is standing around the impact point instead of by damage.
    ///
    /// 2. Bash. AIActionMoveAndAttack only reaches a BashAbility when the target weapon's payload is
    ///    Melee, so a humanoid holding a gun never bashes. We add a MoveAndStrike-derived action that
    ///    generates targets from the gun the actor is holding but executes the actor's own
    ///    "bash with whatever you can" ability - the same attack the player gets on the weapon.
    ///
    /// 3. Mind control reservations. At the start of an AI faction turn we predict which enemy each
    ///    mind controller is going to take; the squad planner (TFTVAISquadPlanner) then stops the rest
    ///    of the faction from spending its turn shooting that enemy.
    ///
    /// 4. Peek and fall back. Human gunners take a short step, shoot, and step back out of sight
    ///    instead of standing in the open or walking further in.
    ///
    /// 5. Stances (TFTVAIStances.cs). Human factions the player has to wipe out scout with one or two
    ///    soldiers and hold positions until they have the upper hand. Switched off (Stances.Enabled).
    ///
    /// See TFTVArtOfCrab for the rest of the AI work; this file only holds the five features above.
    /// </summary>
    internal partial class TFTVAICombatAbilities
    {
        private static readonly DefCache DefCache = TFTVMain.Main.DefCache;

        /// <summary>Def name of the AI action template used by human and humanoid actors.</summary>
        private const string SoldierAITemplate = "AIActionsTemplateDef";

        /// <summary>Called once from TFTVDefsInjectedOnlyOnce.ChangesToAI.</summary>
        public static void CreateAIActionDefs()
        {
            SpiderDroneLauncherAI.CreateDefs();
            BashAI.CreateDefs();
            PeekAndFallBackAI.CreateDefs();
            Stances.CreateDefs();
            MistSeeking.CreateDefs();
            Scavenging.CreateDefs();
            SuppressAI.CreateDefs();
            BottleTest.CreateDefs();
            NestAndAmbush.CreateDefs();
            Stalking.CreateDefs();
            DashUse.CreateDefs();
            TFTVAIDashShots.CreateDefs();
            FiringLine.CreateDefs();
            Rescuees.CreateDefs();
            EmptyGunRetreat.CreateDefs();
            ClassSkillsAI.CreateDefs();
            Scavenging.CreatePickUpDefs();
            TFTVAIMindfraggerMove.CreateDefs();

            // Last: swaps a consideration in the plain advances, so clones made above keep their own copy.
            TFTVAIClosestPath.CreateDefs();
        }

        #region shared def surgery helpers

        /// <summary>
        /// Adds an action to an AI actions template, unless it is already there.
        /// </summary>
        private static void AddActionToTemplate(string templateName, AIActionDef actionDef)
        {
            AIActionsTemplateDef template = DefCache.GetDef<AIActionsTemplateDef>(templateName);

            if (template.ActionDefs.Contains(actionDef))
            {
                return;
            }

            template.ActionDefs = template.ActionDefs.Append(actionDef).ToArray();
            TFTVLogger.Always($"TFTV AI: added {actionDef.name} (weight {actionDef.Weight}) to {templateName}");
        }

        /// <summary>
        /// Points every equipment target generator of an action at <paramref name="replacement"/>.
        /// The generator decides which of the actor's items the action gets to attack with, so this
        /// is what confines a cloned action to one weapon.
        /// </summary>
        private static void ReplaceEquipmentGenerator(AIActionDef actionDef, AIActorEquipmentTargetGeneratorDef replacement)
        {
            int replaced = 0;

            foreach (AITargetEvaluation evaluation in actionDef.Evaluations)
            {
                if (evaluation.TargetGeneratorDef is AIActorEquipmentTargetGeneratorDef)
                {
                    evaluation.TargetGeneratorDef = replacement;
                    replaced++;
                }

                if (evaluation.FallbackTargetGeneratorDef is AIActorEquipmentTargetGeneratorDef)
                {
                    evaluation.FallbackTargetGeneratorDef = replacement;
                    replaced++;
                }
            }

            if (replaced == 0)
            {
                TFTVLogger.Always($"TFTV AI WARNING: {actionDef.name} has no equipment target generator to replace with {replacement.name}");
            }
        }

        /// <summary>
        /// Swaps every AIAttackPositionConsiderationDef of an action for a private clone and returns it,
        /// so that the scoring patch below can tell our considerations apart from the shared ones.
        /// </summary>
        private static AIAttackPositionConsiderationDef ClonePrivateAttackPositionConsideration(AIActionDef actionDef, string guid, string name)
        {
            AIAttackPositionConsiderationDef clone = null;

            foreach (AITargetEvaluation evaluation in actionDef.Evaluations)
            {
                for (int i = 0; i < evaluation.Considerations.Length; i++)
                {
                    if (evaluation.Considerations[i].Consideration is AIAttackPositionConsiderationDef attackPosition)
                    {
                        if (clone == null)
                        {
                            clone = Helper.CreateDefFromClone(attackPosition, guid, name);
                        }

                        evaluation.Considerations[i].Consideration = clone;
                    }
                }
            }

            if (clone == null)
            {
                TFTVLogger.Always($"TFTV AI WARNING: {actionDef.name} has no attack position consideration to clone");
            }

            return clone;
        }

        /// <summary>
        /// Drops considerations of the given def types from an action, early exits included. Used to
        /// strip the melee-equipment gates off the cloned bash action.
        /// </summary>
        private static void RemoveConsiderations(AIActionDef actionDef, params Type[] considerationDefTypes)
        {
            bool Keep(AIAdjustedConsideration adjusted)
            {
                return adjusted.Consideration != null
                    && !considerationDefTypes.Any(t => t.IsInstanceOfType(adjusted.Consideration));
            }

            actionDef.EarlyExitConsiderations = actionDef.EarlyExitConsiderations.Where(Keep).ToArray();

            foreach (AITargetEvaluation evaluation in actionDef.Evaluations)
            {
                evaluation.Considerations = evaluation.Considerations.Where(Keep).ToArray();
            }
        }

        #endregion

        #region 1. spider drone launcher

        internal static class SpiderDroneLauncherAI
        {
            private const string LauncherWeaponDefName = "SY_SpiderDroneLauncher_WeaponDef";

            /// <summary>
            /// The drones land where the shot lands, and all they can do on the turn after that is walk
            /// up to something and detonate. Dropped in an enemy's lap they are just a free kill, so the
            /// shot is aimed short of the target - back along the line towards the shooter - leaving the
            /// drones this much room to work with. First distance that clears both this and
            /// MinShooterClearance wins.
            /// </summary>
            private static readonly float[] StandOffDistances = { 6f, 5f, 4f, 7f, 8f };

            /// <summary>
            /// Directions tried around the target, in degrees off the line back towards the shooter.
            /// Straight back is preferred - the drones land on our side of the gap and the shot is
            /// short - but once the shooter has closed in, that direction lands them at its own feet,
            /// and a drop out to the flank is the only one left.
            /// </summary>
            private static readonly float[] DropDirections = { 0f, 40f, -40f, 80f, -80f, 120f, -120f, 160f };

            /// <summary>No drone is dropped closer than this to any enemy, target or not.</summary>
            private const float MinStandOff = 4f;

            /// <summary>...and not in the shooter's own lap either.</summary>
            private const float MinShooterClearance = 3f;

            /// <summary>How far a drone is expected to travel before detonating on the following turn.</summary>
            private const float DroneStrikeRange = 10f;

            /// <summary>
            /// Score for dropping drones next to a single enemy, and what each further enemy in the
            /// blast adds. A stock shoot score is damage/MaxDamage, i.e. roughly 0.3-0.5 for a decent
            /// burst, so these keep the launcher below an ordinary shot at a lone target and ahead of a
            /// poor one at a crowd.
            /// </summary>
            private const float LoneEnemyScore = 0.25f;
            private const float ScorePerExtraEnemy = 0.15f;
            private const float MaxCoverageScore = 0.6f;

            internal static AIActionMoveAndAttackDef ActionDef;
            internal static AIAttackPositionConsiderationDef ConsiderationDef;

            private static WeaponDef _launcher;

            /// <summary>
            /// Spider Drone Pack, which level 6 infiltrators get: up to three launches for 3 AP and 3 WP, against 2 AP for one.
            /// It is the same launch, so it only takes over at the shot, and positions that leave the AP for it score higher.
            /// </summary>
            private static ShootAbilityDef _pack;
            private const float PackWorth = 1.5f;
            private const float PackWillPointReserve = 0.5f;

            // Why the launcher went unused, tallied over one actor's turn and flushed by
            // LogTurnDiagnostics. Fired once and then three turns of nothing is very hard to explain
            // from the outside, so the AI says which check it tripped over.
            private static int _evaluations;
            private static int _outOfAmmo;
            private static int _abilityUnavailable;
            private static int _noDropPosition;
            private static int _noLineOfFire;
            private static float _bestScore;
            private static TacticalActor _diagnosticsActor;

            internal static void CreateDefs()
            {
                try
                {
                    _launcher = DefCache.GetDef<WeaponDef>(LauncherWeaponDefName);
                    _pack = DefCache.GetDef<ShootAbilityDef>("DeployDronePack_ShootAbilityDef");

                    // The launcher isn't reachable through the stock gun generator, and giving it
                    // GunWeapon_TagDef would drag it into overwatch/return fire/suppression weapon
                    // choice, so it gets a tag of its own.
                    GameTagDef launcherTag = TFTVCommonMethods.CreateNewTag(
                        "TFTV_SpiderDroneLauncher", "9c1f4a70-2b3e-4d51-8a6f-1e2c7b90d411");

                    if (!_launcher.Tags.Contains(launcherTag))
                    {
                        _launcher.Tags.Add(launcherTag);
                    }

                    AIActionMoveAndAttackDef moveAndShoot = DefCache.GetDef<AIActionMoveAndAttackDef>("MoveAndShoot_AIActionDef");

                    ActionDef = Helper.CreateDefFromClone(
                        moveAndShoot,
                        "3e8b5c21-77d4-4a0e-9b13-5f6a2d84c902",
                        "TFTV_MoveAndLaunchSpiderDrone_AIActionDef");

                    AIActorEquipmentTargetGeneratorDef launcherGenerator = Helper.CreateDefFromClone(
                        DefCache.GetDef<AIActorEquipmentTargetGeneratorDef>("Gun_AITargetGeneratorDef"),
                        "5a2d9f13-0c46-4e78-b2a1-8d3e7c15f460",
                        "TFTV_SpiderDroneLauncher_AITargetGeneratorDef");
                    launcherGenerator.EquipmentTags = new GameTagDef[] { launcherTag };

                    ReplaceEquipmentGenerator(ActionDef, launcherGenerator);

                    // The generator above already guarantees a usable launcher, and the gun-tag gates
                    // inherited from MoveAndShoot would veto the action for an actor carrying nothing else.
                    RemoveConsiderations(ActionDef, typeof(AICanUseEquipmentConsiderationDef), typeof(AIHasEquipmentConsiderationDef));

                    ConsiderationDef = ClonePrivateAttackPositionConsideration(
                        ActionDef,
                        "7b4e1c88-9a52-4f30-86d7-c1e0b93a2f55",
                        "TFTV_SpiderDroneLauncherAttackPosition_AIConsiderationDef");

                    AddActionToTemplate(SoldierAITemplate, ActionDef);

                    // Reload_AIActionDef is fed by the same gun-tagged equipment generator, so an
                    // infiltrator whose entire loadout is a launcher and one spare clip fires once and
                    // then has nothing to do for the rest of the mission. The reload machinery itself is
                    // weapon-agnostic; it just needs to be pointed at the launcher.
                    AIActionReloadDef reload = DefCache.GetDef<AIActionReloadDef>("Reload_AIActionDef");

                    AIActionReloadDef launcherReload = Helper.CreateDefFromClone(
                        reload,
                        "4c93a6e1-58bd-4207-9f3a-2e7c15d80b64",
                        "TFTV_ReloadSpiderDroneLauncher_AIActionDef");

                    ReplaceEquipmentGenerator(launcherReload, launcherGenerator);
                    RemoveConsiderations(launcherReload, typeof(AICanUseEquipmentConsiderationDef), typeof(AIHasEquipmentConsiderationDef));

                    AddActionToTemplate(SoldierAITemplate, launcherReload);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            /// <summary>
            /// Damage-free replacement for AIAttackPositionConsideration.EvaluateWithShootAbility:
            /// the launcher is worth firing when the drones land in a crowd, not when they hurt.
            /// </summary>
            internal static float Score(TacticalActor actor, TacAITarget aiTarget)
            {
                try
                {
                    if (_launcher == null || !(aiTarget.Equipment is Weapon weapon) || weapon.WeaponDef != _launcher)
                    {
                        return 0f;
                    }

                    _evaluations++;
                    _diagnosticsActor = actor;

                    if (!weapon.IsUsable || !weapon.HasCharges)
                    {
                        _outOfAmmo++;
                        return 0f;
                    }

                    ShootAbility shootAbility = weapon.DefaultShootAbility;

                    if (shootAbility == null
                        || !shootAbility.IsEnabled(IgnoredAbilityDisabledStatesFilter.IgnoreNoValidTargetsEquipmentNotSelectedAndNotEnoughActionPoints))
                    {
                        _abilityUnavailable++;
                        return 0f;
                    }

                    TacticalActorBase targetActor = aiTarget.Actor;

                    if (targetActor == null || !targetActor.IsAlive || actor.RelationTo(targetActor) != FactionRelation.Enemy
                        || TFTVAILowThreatTargets.LeftAlone(actor.TacticalFaction, targetActor))
                    {
                        return 0f;
                    }

                    // No room to land the drones anywhere near this enemy means no shot worth taking.
                    Vector3? dropPosition = FindDropPosition(actor, weapon, aiTarget.Pos, targetActor,
                        out TacticalAbilityTarget shootTarget, out bool anyCandidateStood);

                    if (dropPosition == null)
                    {
                        if (anyCandidateStood)
                        {
                            _noLineOfFire++;
                        }
                        else
                        {
                            _noDropPosition++;
                        }

                        return 0f;
                    }

                    // Hand the executing action the exact shot this score is for, the way
                    // AIAccurateWeaponAttackPositionConsideration does. Recomputing it at execution time
                    // instead let the two disagree: the drones went to whatever the vanilla fallback
                    // aimed at - the enemy - or the shot came out null and ended the actor's turn.
                    aiTarget.TacticalAbilityTarget = shootTarget;

                    int enemiesInReach = CountEnemiesWithin(actor, dropPosition.Value, DroneStrikeRange);
                    float coverage = Mathf.Clamp(LoneEnemyScore + ScorePerExtraEnemy * (enemiesInReach - 1), 0f, MaxCoverageScore);
                    float score = Mathf.Clamp(coverage * AIUtil.GetEnemyWeight(actor.TacticalFaction.AIBlackboard, targetActor), 0f, 1f);

                    if (score > 0f && Pack(actor, weapon, (float)actor.CharacterStats.ActionPoints - aiTarget.PathLength) != null)
                    {
                        score = Mathf.Min(1f, score * PackWorth);
                    }

                    if (score > _bestScore)
                    {
                        _bestScore = score;
                    }

                    return score;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            /// <summary>The unit's Spider Drone Pack if it can pay for it with that much AP and has two drones or more to launch.</summary>
            private static ShootAbility Pack(TacticalActor actor, Weapon launcher, float ap)
            {
                ShootAbility pack = _pack == null ? null : actor.GetAbilityWithDef<ShootAbility>(_pack);

                if (pack == null || pack.ActionPointCost > ap + 0.01f
                    || launcher.GetNumberOfShots(_pack.AttackType, _pack.ExecutionsCount) < 2)
                {
                    return null;
                }

                float willPoints = actor.CharacterStats.WillPoints;
                return willPoints - pack.WillPointCost >= (float)actor.CharacterStats.WillPoints.Max * PackWillPointReserve - 0.01f ? pack : null;
            }

            /// <summary>Asked once the unit has walked to where it launches from.</summary>
            [HarmonyPatch(typeof(AIActionMoveAndAttack), "GetAttackAbility")]
            internal static class AIActionMoveAndAttack_GetAttackAbility_DronePack_patch
            {
                public static void Postfix(AIActionMoveAndAttack __instance, TacticalActorBase actor, TacAITarget aiTarget, ref TacticalAbility __result)
                {
                    try
                    {
                        if (ActionDef == null || __instance.BaseDef != ActionDef || !(actor is TacticalActor infiltrator)
                            || !(aiTarget?.Equipment is Weapon launcher) || !IsLauncher(launcher))
                        {
                            return;
                        }

                        ShootAbility pack = Pack(infiltrator, launcher, infiltrator.CharacterStats.ActionPoints);

                        if (pack == null)
                        {
                            return;
                        }

                        // The pack is the unit's own ability: it fires whatever launcher is in hand.
                        if (infiltrator.Equipments.SelectedEquipment != launcher)
                        {
                            infiltrator.Equipments.SetSelectedEquipment(launcher);
                        }

                        if (pack.IsEnabled(IgnoredAbilityDisabledStatesFilter.IgnoreNoValidTargetsAndEquipmentNotSelected))
                        {
                            TFTVLogger.Always($"TFTV AI: {actor.DisplayName} uses Spider Drone Pack, "
                                + $"{launcher.GetNumberOfShots(_pack.AttackType, _pack.ExecutionsCount)} launches");
                            __result = pack;
                        }
                        else
                        {
                            TFTVLogger.Always($"TFTV AI: {actor.DisplayName} can't use Spider Drone Pack: {pack.GetDisabledState()}");
                        }
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }
            }

            /// <summary>
            /// Reports why the launcher went unused this turn, then resets the tally. Called from the
            /// TacAIActor.EndTurn patch in TFTVArtOfCrab; silent for actors that carry no launcher.
            /// </summary>
            internal static void LogTurnDiagnostics(TacticalActor actor)
            {
                if (_evaluations == 0)
                {
                    return;
                }

                // The counters are global, so they belong to whoever was scoring, not to whichever actor
                // happens to be ending its turn.
                TFTVLogger.Always($"TFTV AI: {_diagnosticsActor?.DisplayName} launcher evaluated {_evaluations}x - " +
                    $"out of ammo {_outOfAmmo}, ability unavailable {_abilityUnavailable}, " +
                    $"no drop position {_noDropPosition}, no line of fire {_noLineOfFire}, best score {_bestScore:f2}");

                _evaluations = 0;
                _outOfAmmo = 0;
                _abilityUnavailable = 0;
                _noDropPosition = 0;
                _noLineOfFire = 0;
                _bestScore = 0f;
                _diagnosticsActor = null;
            }

            /// <summary>
            /// Where the drones should actually land: back along the line from the target towards the
            /// shooter, at the first stand-off distance that leaves room from every enemy, stays clear
            /// of the shooter, and lands somewhere a unit can stand. Null when the target is too close
            /// for a drone to fit in between.
            /// </summary>
            /// <summary>
            /// Raycast-and-shot checks the drop search may spend per firing position per enemy. Scoring
            /// runs it across the whole movement zone, so an unbounded ring search would be felt in the
            /// AI turn time. The first candidate is the one that normally answers.
            /// </summary>
            private const int MaxDropChecks = 4;

            /// <summary>
            /// The shot is aimed slightly above the drop point rather than at the floor itself, which
            /// the weapon's shoot-position check deals with poorly. SpawnActorEffect snaps the impact
            /// back down to the floor, and staying under its 0.4m "spawn in the air and fall" threshold
            /// keeps the drones landing on the spot rather than being dropped onto it.
            /// </summary>
            private const float DropAimHeight = 0.35f;
            /// <summary>
            /// Picks where the drones should land and the shot that puts them there, both worked out
            /// from the position the shot would be fired from. Whether the shot can reach the drop point
            /// is decided inside the search rather than after it - a point the weapon can't hit is not a
            /// candidate at all, it just means trying the next direction.
            ///
            /// Candidates are the ring around the target at each stand-off distance, straight back
            /// towards the shooter first, so the usual answer is the first one tried and the search
            /// costs one raycast and one shot check. The budget caps the pathological case.
            /// </summary>
            private static Vector3? FindDropPosition(TacticalActor actor, Weapon weapon, Vector3 shootFromPos,
                TacticalActorBase targetActor, out TacticalAbilityTarget shootTarget, out bool anyCandidateStood)
            {
                shootTarget = null;
                anyCandidateStood = false;

                Vector3 towardsShooter = shootFromPos - targetActor.Pos;
                towardsShooter.y = 0f;

                Vector3 baseDirection = towardsShooter.sqrMagnitude > 0.01f ? towardsShooter.normalized : Vector3.forward;
                TacticalMap map = actor.Map;
                int checksSpent = 0;

                foreach (float standOff in StandOffDistances)
                {
                    foreach (float degrees in DropDirections)
                    {
                        Vector3 direction = Quaternion.AngleAxis(degrees, Vector3.up) * baseDirection;
                        Vector3 candidate = targetActor.Pos + direction * standOff;

                        // Cheap rejections before the raycast and the navmesh query.
                        if ((candidate - shootFromPos).magnitude < MinShooterClearance
                            || !IsClearOfEnemies(actor, candidate))
                        {
                            continue;
                        }

                        if (++checksSpent > MaxDropChecks)
                        {
                            return null;
                        }

                        candidate = map.SnapXYZ(TacticalMap.SnapXZToGrid(candidate),
                            UnityLayers.FloorAllMask, 0.5f, snapToBottomOnInvalidCast: true);

                        // A spider drone is smaller than the shooter, so anywhere the shooter fits does.
                        if (!actor.NavigationComponent.INavMesh.ValidPosition(
                            candidate, actor.NavigationComponent.NavAreas, 0.25f, ignoreObstacles: true))
                        {
                            continue;
                        }

                        anyCandidateStood = true;

                        // Let the weapon build the target, so range, line of fire, and ShootFromPos are
                        // all settled by the code that will actually fire the shot.
                        shootTarget = weapon.TryGetShootTarget(
                            new TacticalAbilityTarget(candidate + DropAimHeight * Vector3.up), shootFromPos);

                        if (shootTarget != null)
                        {
                            return candidate;
                        }
                    }
                }

                return null;
            }

            /// <summary>The drop point has to give the drones room from every enemy, not just the target.</summary>
            private static bool IsClearOfEnemies(TacticalActor actor, Vector3 position)
            {
                foreach (TacticalActorBase enemy in actor.TacticalFaction.AIBlackboard.GetEnemies(actor.AIActor.GetEnemyMask(ActorType.All)))
                {
                    if (enemy != null && enemy.IsAlive && (enemy.Pos - position).magnitude < MinStandOff)
                    {
                        return false;
                    }
                }

                return true;
            }

            internal static bool IsLauncher(Weapon weapon) => _launcher != null && weapon.WeaponDef == _launcher;

            /// <summary>It carries drones it can launch now: they come before anything else it could fire.</summary>
            internal static bool DronesReady(TacticalActor actor)
            {
                return _launcher != null && actor?.Equipments != null && actor.Equipments.GetWeapons().Any(w => w != null && w.WeaponDef == _launcher
                    && w.IsUsable && w.HasCharges && (float)actor.CharacterStats.ActionPoints >= Stances.ShotCostNow(actor, w) - 0.01f);
            }

            /// <summary>
            /// At the final pick: a launch comes before other shots, watching and moving, and before reloading something else.
            /// Zemira reloaded the crossbow with a launch on offer, and had no AP left to walk to it (playtest 2026-12-24).
            /// </summary>
            internal static void DronesFirst(List<AIScoredTarget> options)
            {
                if (ActionDef == null || !options.Any(o => o.Action?.ActionDef == ActionDef))
                {
                    return;
                }

                options.RemoveAll(o =>
                {
                    AIActionDef def = o.Action?.ActionDef;
                    Weapon weapon = (o.Target as TacAITarget)?.Equipment as Weapon;

                    return def != ActionDef && (def is AIActionOverwatchDef || def is AIActionMoveToPositionDef
                        || (def is AIActionReloadDef && weapon?.WeaponDef != _launcher)
                        || (def is AIActionMoveAndAttackDef && !TFTVAILowThreatTargets.ExpectsKill(weapon, (o.Target as TacAITarget)?.Actor)));
                });
            }

            private static int CountEnemiesWithin(TacticalActor actor, Vector3 position, float radius)
            {
                int count = 0;

                foreach (TacticalActorBase enemy in actor.TacticalFaction.AIBlackboard.GetEnemies(actor.AIActor.GetEnemyMask(ActorType.All)))
                {
                    if (enemy != null && enemy.IsAlive && (enemy.Pos - position).magnitude <= radius)
                    {
                        count++;
                    }
                }

                return count;
            }

            /// <summary>
            /// Redirects the shot from the enemy to the drone drop point. Called from the
            /// AIActionMoveAndAttack.GetAttackTarget prefix in TFTVArtOfCrab, which owns that method.
            /// Returns null for anything that isn't our launch action, and also when no drop point can
            /// be found from where the actor ended up - the caller then aims at the enemy as usual.
            /// </summary>
            internal static TacticalAbilityTarget TryGetLaunchTarget(AIActionMoveAndAttack action, TacticalAbility ability, TacAITarget aiTarget)
            {
                try
                {
                    if (ActionDef == null || action.BaseDef != ActionDef
                        || !(ability is ShootAbility shootAbility) || aiTarget?.Actor == null)
                    {
                        return null;
                    }

                    TacticalActor actor = shootAbility.TacticalActor;

                    if (actor == null)
                    {
                        return null;
                    }

                    if (shootAbility.Weapon == null)
                    {
                        return null;
                    }

                    // Normally the shot the score was for, carried over from Score. The recompute is
                    // only for targets that reached execution without having been scored by us.
                    TacticalAbilityTarget launchTarget = aiTarget.TacticalAbilityTarget;

                    if (launchTarget == null)
                    {
                        FindDropPosition(actor, shootAbility.Weapon, actor.Pos, aiTarget.Actor, out launchTarget, out _);
                    }

                    if (launchTarget == null)
                    {
                        TFTVLogger.Always($"TFTV AI: {actor.DisplayName} has no drone drop point from {actor.Pos}; " +
                            $"falling back to aiming at {aiTarget.Actor.DisplayName}");
                        return null;
                    }

                    Vector3 dropPosition = launchTarget.GetWorkingPosition();

                    TFTVLogger.Always($"TFTV AI: {actor.DisplayName} is launching spider drones at " +
                        $"{dropPosition}, {(dropPosition - aiTarget.Actor.Pos).magnitude:f1} from {aiTarget.Actor.DisplayName}");

                    return launchTarget;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    return null;
                }
            }
        }

        #endregion

        #region 2. bash

        internal static class BashAI
        {
            /// <summary>
            /// The same as shooting: both are scored by the damage they do for the same AP (user, 2026-12-26). At half of it a
            /// Heavy next to somebody in armour would have gone on firing.
            /// </summary>
            private const float WeightFractionOfShooting = 1f;

            /// <summary>
            /// Shock is most of a bash's payload and armour does not stop it, so counting it in full is
            /// what had infiltrators clubbing Armadillos for 0 HP + 0 ARM instead of firing. A dazed
            /// target is worth having, but nothing like a dead one.
            /// </summary>
            private const float StunScoreWeight = 0.25f;

            /// <summary>
            /// Below this the bash isn't worth an action point. Same cutoff vanilla applies to melee in
            /// AIAttackPositionConsideration.EvaluateWithBashAbility.
            /// </summary>
            private const float MinUsefulDamage = 10f;

            internal static AIActionMoveAndAttackDef ActionDef;
            internal static AIAttackPositionConsiderationDef ConsiderationDef;

            /// <summary>The one on foot and those that jump first (ClassSkillsAI.CreateJumps).</summary>
            internal static readonly HashSet<BaseDef> ActionDefs = new HashSet<BaseDef>();

            internal static void CreateDefs()
            {
                try
                {
                    AIActionMoveAndAttackDef moveAndStrike = DefCache.GetDef<AIActionMoveAndAttackDef>("MoveAndStrike_AIActionDef");
                    AIActionMoveAndAttackDef moveAndShoot = DefCache.GetDef<AIActionMoveAndAttackDef>("MoveAndShoot_AIActionDef");

                    // MoveAndStrike is the closest thing to a bash the game has: same reach, same
                    // move-then-hit execution, and AIActionMoveAndAttack.GetAttackTarget already knows
                    // how to turn a BashAbility into a target.
                    ActionDef = Helper.CreateDefFromClone(
                        moveAndStrike,
                        "2f6a3d95-4c17-4b82-9e05-a7d81c460b37",
                        "TFTV_MoveAndBash_AIActionDef");

                    ActionDef.Weight = moveAndShoot.Weight * WeightFractionOfShooting;

                    // The stock melee chain runs the equipment generator first and the strike zone
                    // second, and AIActorRangeZoneTargetGenerator throws away any equipment whose
                    // WeaponDef carries no BashAbilityDef - that is every gun, so chained like that the
                    // action would never produce a single target. Bash doesn't need the AI target's
                    // equipment anyway (it hits with whatever is selected), so the action is rebuilt
                    // around the strike zone on its own, where the generator takes its prevGen == null
                    // path and just offers up the positions next to an enemy.
                    AITargetEvaluation sourceEvaluation = moveAndStrike.Evaluations.FirstOrDefault(
                        e => e.Considerations.Any(c => c.Consideration is AIAttackPositionConsiderationDef));

                    if (sourceEvaluation == null)
                    {
                        TFTVLogger.Always("TFTV AI WARNING: MoveAndStrike_AIActionDef has no attack position evaluation; bash AI not installed");
                        ActionDef = null;
                        return;
                    }

                    AIAdjustedConsideration sourceConsideration = sourceEvaluation.Considerations.First(
                        c => c.Consideration is AIAttackPositionConsiderationDef);

                    ConsiderationDef = Helper.CreateDefFromClone(
                        (AIAttackPositionConsiderationDef)sourceConsideration.Consideration,
                        "8d0c7e42-1b93-4a65-bf28-63e5a09d7c14",
                        "TFTV_BashAttackPosition_AIConsiderationDef");

                    ActionDef.Evaluations = new AITargetEvaluation[]
                    {
                        new AITargetEvaluation
                        {
                            TargetGeneratorDef = DefCache.GetDef<AITargetGeneratorDef>("StrikeAbilityZone_AITargetGeneratorDef"),
                            FallbackTargetGeneratorDef = null,
                            Considerations = new AIAdjustedConsideration[]
                            {
                                new AIAdjustedConsideration
                                {
                                    ScoreCurve = sourceConsideration.ScoreCurve,
                                    Consideration = ConsiderationDef
                                }
                            },
                            TopScoresToConsiderPerc = sourceEvaluation.TopScoresToConsiderPerc,
                            MinNumberOfTargetsPerc = sourceEvaluation.MinNumberOfTargetsPerc,
                            MaxNumberOfTargetsPerc = sourceEvaluation.MaxNumberOfTargetsPerc,
                            MinNumberOfTargets = sourceEvaluation.MinNumberOfTargets
                        }
                    };

                    // Without an equipment generator the melee-equipment early exits inherited from
                    // MoveAndStrike would veto the action outright.
                    RemoveConsiderations(ActionDef, typeof(AICanUseEquipmentConsiderationDef), typeof(AIHasEquipmentConsiderationDef));

                    ActionDefs.Add(ActionDef);
                    AddActionToTemplate(SoldierAITemplate, ActionDef);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            /// <summary>
            /// The player's own bash: whatever is in hand, or bare hands when there is nothing.
            /// Picks up replacements too - BetterClasses' Takedown swaps the def but not the kind.
            /// </summary>
            internal static BashAbility GetBashAbility(TacticalActor actor)
            {
                return actor?.GetAbilities<BashAbility>().FirstOrDefault(
                    b => b.BashAbilityDef != null
                    && b.BashAbilityDef.BashWith == BashAbilityDef.BashingWith.SelectedEquipmentOrBareHands);
            }

            /// <summary>Whether the AI could hit somebody with this: in its hands and not a mount, a melee weapon has its own strike.</summary>
            private static bool CanBashWith(TacticalActor actor, BashAbility bash, Equipment item)
            {
                return item != null && item.IsUsable && !item.GameTags.Contains(actor.TacticalLevel.SharedData.SharedGameTags.MountedTag)
                    && !TFTVLimbHitMalus.IsMeleeWeapon(item as Weapon) && item.HasEnoughHandsToUse()
                    && (item.HandsToUse <= 1 || item.FindTransform(bash.BashAbilityDef.BashPoint) != null);
            }

            /// <summary>
            /// The damage of an ordinary bash before armour. It isn't on the payload, whose keyword list is empty: the game works
            /// it out from Endurance and the weight of what is in hand as the blow lands. Read off the payload every bash came
            /// to 0, so in a hundred battles no unit ever used one (found 2026-12-26). Null for a bash with damage of its own,
            /// such as Takedown's.
            /// </summary>
            private static float? DamageWith(TacticalActor actor, BashAbility bash, Equipment item, out MeleeBashDamageEffectDef effect)
            {
                effect = bash.GetDamagePayload().TryGetDamageEffectDef() as MeleeBashDamageEffectDef;

                return effect == null ? (float?)null
                    : MeleeBashDamageEffect.GetDamageValue(actor, item, effect.EnduranceToDamageCoefficient, effect.MeleeWeaponTagDef)
                        * TFTVLimbHitMalus.GetMeleeDamageMultiplier(actor, item);
            }

            /// <summary>How many blows it takes without breaking: it loses a share of the damage each time.</summary>
            private static int BlowsLeft(Equipment item, float damage, MeleeBashDamageEffectDef effect)
            {
                float loss = Mathf.Floor(damage * effect.DamageAmountForTheEquipment) - (float)item.GetArmor();
                return loss <= 0f ? 99 : Mathf.FloorToInt(((float)item.GetHealth() - 1f) / loss);
            }

            private sealed class Club
            {
                internal Equipment Item;
                internal float Damage;
                internal int Blows;
            }

            private static int _clubFrame = -1;
            private static readonly Dictionary<TacticalActor, Club> Clubs = new Dictionary<TacticalActor, Club>();

            /// <summary>What it hits hardest with, of what a blow wouldn't break; null if nothing. Damage 0 for a bash with its own.</summary>
            private static Club BestClub(TacticalActor actor, BashAbility bash)
            {
                if (_clubFrame != Time.frameCount)
                {
                    _clubFrame = Time.frameCount;
                    Clubs.Clear();
                }

                if (Clubs.TryGetValue(actor, out Club best))
                {
                    return best;
                }

                foreach (Equipment item in actor.Equipments.GetWeapons().Cast<Equipment>().Append(actor.Equipments.SelectedEquipment).Where(e => CanBashWith(actor, bash, e)))
                {
                    float? damage = DamageWith(actor, bash, item, out MeleeBashDamageEffectDef effect);
                    int blows = damage.HasValue ? BlowsLeft(item, damage.Value, effect) : 99;

                    // What it holds already, if it makes no difference.
                    if (blows > 0 && (best == null || damage.GetValueOrDefault() > best.Damage
                        || (damage.GetValueOrDefault() == best.Damage && item == actor.Equipments.SelectedEquipment)))
                    {
                        best = new Club { Item = item, Damage = damage.GetValueOrDefault(), Blows = blows };
                    }
                }

                Clubs[actor] = best;
                return best;
            }

            /// <summary>
            /// What one blow takes off this target. The part it lands on is picked at random, and its armour counts once.
            /// </summary>
            private static float EstimateBlow(TacticalActor actor, BashAbility bash, Club club, TacticalActorBase target)
            {
                if (club.Damage <= 0f)
                {
                    return EstimateDamage(bash, target);
                }

                DamagePayload payload = bash.GetDamagePayload();
                float damage = club.Damage * (payload.DamageType != null ? target.GetDamageMultiplierFor(payload.DamageType, payload) : 1f);
                List<ItemSlot> parts = (target as TacticalActor)?.BodyState?.GetHealthSlots().ToList();

                return parts != null && parts.Count > 0
                    ? parts.Average(p => Mathf.Max(0f, damage - (float)p.GetArmor()))
                    : Mathf.Max(0f, damage - (float)target.GetArmor());
            }

            /// <summary>The blows that cost as much as one attack with its gun: what a shot's score is for.</summary>
            private static int BlowsPerShot(TacticalActor actor, float cost)
            {
                List<Weapon> guns = actor.Equipments.GetWeapons().Where(w => w?.WeaponDef != null && SuppressAI.CanFire(w)).ToList();
                return guns.Count == 0 ? 3 : Mathf.Max(1, Mathf.RoundToInt(guns.Min(w => actor.Equipments.GetAPToUseEquipment(w)) / cost));
            }

            /// <summary>Those that fight from where they are don't go out for it.</summary>
            private const float StepAside = 2f;

            private static bool StaysBack(TacticalActor actor)
            {
                return NestAndAmbush.IsSniper(actor) || NestAndAmbush.IsNested(actor) || Stances.HoldsPosition(actor) || Rescuees.IsDefending(actor);
            }

            /// <summary>
            /// Scored as a shot is, so that the two can be told apart: damage out of the same 500, for the AP of one attack with
            /// the gun, by how much the enemy is worth. Then the spot: it ends its move next to an enemy.
            /// </summary>
            internal static float Score(TacticalActor actor, TacAITarget aiTarget, AIAttackPositionConsiderationDef considerationDef)
            {
                try
                {
                    TacticalActorBase targetActor = aiTarget.Actor;

                    if (targetActor == null || !targetActor.IsAlive || actor.Equipments == null || actor.RelationTo(targetActor) != FactionRelation.Enemy
                        || NestAndAmbush.HasStoodOff(actor))
                    {
                        return 0f;
                    }

                    BashAbility bashAbility = GetBashAbility(actor);
                    Club club = bashAbility != null ? BestClub(actor, bashAbility) : null;

                    // With a rocket pack selected a bash is off, but it will have the gun in hand by then.
                    if (club == null || (!bashAbility.IsEnabled(IgnoredAbilityDisabledStatesFilter.IgnoreNoValidTargetsAndEquipmentNotSelected)
                        && CanBashWith(actor, bashAbility, actor.Equipments.SelectedEquipment)))
                    {
                        return 0f;
                    }

                    bool jumps = aiTarget.MoveAbility is JetJumpAbility;
                    float path = Stances.IsOwnTile(actor, aiTarget.Pos) ? 0f : aiTarget.PathLength;
                    float factor = aiTarget.MoveAbility?.DistanceToAPFactor ?? actor.TacticalNav.DistanceToAPFactor;
                    float walk = factor > 0f ? path / factor : path;
                    float cost = Mathf.Max(0.1f, bashAbility.ActionPointCost);
                    int blows = Mathf.Min(club.Blows, Mathf.FloorToInt((AP(actor) - walk) / cost + 0.01f));

                    if (blows <= 0 || (StaysBack(actor) && (jumps || path > StepAside)) || TFTVAILowThreatTargets.HadItsShare(actor, targetActor))
                    {
                        return 0f;
                    }

                    float blow = EstimateBlow(actor, bashAbility, club, targetActor);

                    if (blow < MinUsefulDamage || !bashAbility.GetTargetsAt(aiTarget.Pos).Any(t => t.Actor == targetActor))
                    {
                        return 0f;
                    }

                    float damage = blow * Mathf.Min(blows, BlowsPerShot(actor, cost));
                    float shooting = BetterShooting(actor, targetActor as TacticalActor, aiTarget.Pos, AP(actor) - walk, blow * blows);

                    if (damage >= (float)targetActor.GetHealth())
                    {
                        damage = Mathf.Max(damage, targetActor.GetHealth().IntMax);
                    }

                    float spot = TFTVAICrowdedSpots.Factor(actor, targetActor, aiTarget.Pos)
                        * Mathf.Lerp(0.8f, 1f, Mathf.Clamp01(Stances.CoverAt(actor, aiTarget.Pos)))
                        * (1f - 0.1f * Mathf.Clamp01(walk / Mathf.Max(1f, actor.CharacterStats.ActionPoints.Max)))
                        * (Stances.CrossesOverwatch(actor, aiTarget.Pos) ? OverwatchFactor : 1f);

                    return Mathf.Clamp01(Mathf.Min(damage, considerationDef.MaxDamage) / considerationDef.MaxDamage
                        * AIUtil.GetEnemyWeight(actor.TacticalFaction.AIBlackboard, targetActor) * spot * shooting);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            private const float OverwatchFactor = 0.4f;

            /// <summary>A bash that does as much as shooting would keeps this much of its score, one that does less in proportion.</summary>
            private const float WhenShootingIsBetter = 0.5f;

            private static readonly HashSet<string> ShootingLogged = new HashSet<string>();
            private static int _shootingLoggedTurn = -1;

            /// <summary>
            /// 1, unless a gun fired from the same spot with the same AP should do more. A shot's score also goes down for the
            /// spot, how close others stand and the attacks the walk costs, and a bash's doesn't, so the two can't be told apart
            /// by score alone: an infiltrator hit a spider drone twice for 16 HP with a pistol that would have destroyed it in
            /// two shots (Blathergut's battle, 2026-12-27). What goes past the target's health counts for neither.
            /// </summary>
            private static float BetterShooting(TacticalActor actor, TacticalActor target, Vector3 pos, float ap, float bashing)
            {
                if (target == null)
                {
                    return 1f;
                }

                float health = Mathf.Max(1f, target.CharacterStats.Health);
                bashing = Mathf.Min(bashing, health);
                float best = Mathf.Min(health, BestShooting(actor, target, pos, ap, out Weapon with));

                // Or from where it stands, with the AP of the walk as well.
                if (!Stances.IsOwnTile(actor, pos) && best < health)
                {
                    float here = Mathf.Min(health, BestShooting(actor, target, actor.Pos, AP(actor), out Weapon withHere));

                    if (here > best)
                    {
                        best = here;
                        with = withHere;
                    }
                }

                if (best <= bashing * 1.05f)
                {
                    return 1f;
                }

                int turn = actor.TacticalFaction?.TurnNumber ?? -1;

                if (turn != _shootingLoggedTurn)
                {
                    _shootingLoggedTurn = turn;
                    ShootingLogged.Clear();
                }

                if (ShootingLogged.Add(actor.name + "|" + target.name))
                {
                    TFTVLogger.Always($"[AI bash] {actor.DisplayName} had better shoot {target.DisplayName} than bash it: " +
                        $"{with.WeaponDef.name} about {best:0} HP this turn, bashing {bashing:0}, of its {health:0}");
                }

                return WhenShootingIsBetter * bashing / best;
            }

            /// <summary>The most any of its guns should do to the target this turn, fired from that spot with that much AP.</summary>
            private static float BestShooting(TacticalActor actor, TacticalActor target, Vector3 pos, float ap, out Weapon with)
            {
                float best = 0f;
                with = null;

                foreach (Weapon gun in actor.Equipments.GetWeapons())
                {
                    if (gun?.WeaponDef == null || !SuppressAI.CanFire(gun) || !TFTVAIHitChance.Covers(gun))
                    {
                        continue;
                    }

                    int shots = Mathf.FloorToInt(ap / Mathf.Max(0.1f, actor.Equipments.GetAPToUseEquipment(gun)) + 0.01f);
                    float damage = shots > 0 ? TFTVAIHitChance.ExpectedFrom(gun, target, pos) * shots : 0f;

                    if (damage > best)
                    {
                        best = damage;
                        with = gun;
                    }
                }

                return best;
            }

            private static bool IsBash(AIScoredTarget option) => option?.Action?.ActionDef is AIActionDef def && ActionDefs.Contains(def);

            /// <summary>
            /// Out of the last few options: the bashes at somebody the unit has a shot at too, when shooting should do more. The
            /// game picks among options that score about the same, so a lower score alone still let one through (test battles
            /// 2026-12-27). Without a shot on the list the bash stays.
            /// </summary>
            internal static int NotInsteadOfShooting(TacticalActor actor, List<AIScoredTarget> options)
            {
                if (!options.Any(IsBash))
                {
                    return 0;
                }

                HashSet<TacticalActorBase> shotAt = new HashSet<TacticalActorBase>(options
                    .Where(o => !IsBash(o) && o.Score > 0f && o.Action?.ActionDef is AIActionMoveAndAttackDef && (o.Target as TacAITarget)?.Equipment is Weapon gun && TFTVAIHitChance.Covers(gun))
                    .Select(o => ((TacAITarget)o.Target).Actor));

                return options.RemoveAll(o => IsBash(o) && o.Target is TacAITarget to && to.Actor is TacticalActor target && shotAt.Contains(target)
                    && Outshot(actor, target, to));
            }

            private static bool Outshot(TacticalActor actor, TacticalActor target, TacAITarget to)
            {
                BashAbility bash = GetBashAbility(actor);
                Club club = bash != null ? BestClub(actor, bash) : null;

                if (club == null)
                {
                    return false;
                }

                float factor = to.MoveAbility?.DistanceToAPFactor ?? actor.TacticalNav.DistanceToAPFactor;
                float path = Stances.IsOwnTile(actor, to.Pos) ? 0f : to.PathLength;
                float ap = AP(actor) - (factor > 0f ? path / factor : path);
                int blows = Mathf.Min(club.Blows, Mathf.FloorToInt(ap / Mathf.Max(0.1f, bash.ActionPointCost) + 0.01f));

                return BetterShooting(actor, target, to.Pos, ap, EstimateBlow(actor, bash, club, target) * blows) < 1f;
            }

            /// <summary>
            /// For the plan: the blows it could land on this enemy this turn, walking there first, and what each takes off it.
            /// The plan knew nothing of them, so it sent units at somebody far off while they went and bashed the one next to
            /// them (2026-12-26).
            /// </summary>
            internal static bool TryExpect(TacticalActor actor, TacticalActor target, float ap, out float blow, out int blows, out float path)
            {
                blow = path = 0f;
                blows = 0;

                if (ActionDef == null || actor.Equipments == null || NestAndAmbush.HasStoodOff(actor)
                    || ((IAIActor)actor).ActionsTemplateDef?.ActionDefs.Contains(ActionDef) != true)
                {
                    return false;
                }

                BashAbility bash = GetBashAbility(actor);
                Club club = bash != null ? BestClub(actor, bash) : null;

                if (club == null || (!bash.IsEnabled(IgnoredAbilityDisabledStatesFilter.IgnoreNoValidTargetsAndEquipmentNotSelected)
                    && CanBashWith(actor, bash, actor.Equipments.SelectedEquipment)))
                {
                    return false;
                }

                path = MeleeReach.PathCost(actor, target);

                if (float.IsInfinity(path) || float.IsNaN(path) || (StaysBack(actor) && path > StepAside))
                {
                    return false;
                }

                blows = Mathf.Min(club.Blows, Mathf.FloorToInt((ap - path / Mathf.Max(0.01f, actor.TacticalNav.DistanceToAPFactor)) / Mathf.Max(0.1f, bash.ActionPointCost) + 0.01f));
                blow = blows > 0 ? EstimateBlow(actor, bash, club, target) : 0f;
                return blow >= MinUsefulDamage;
            }

            /// <summary>Whether an enemy it knows of is near enough to jump next to, before every landing spot is worked out.</summary>
            internal static bool EnemyInJumpReach(TacticalActor actor, float range)
            {
                return !StaysBack(actor) && Stances.KnownEnemies(actor).Any(e => Stances.FlatDistance(actor.Pos, e.Pos) <= range + 2f);
            }

            private static float AP(TacticalActor actor) => actor.CharacterStats.ActionPoints;

            /// <summary>
            /// What the bash would actually do to this target. Unlike GetPayloadAiDamageScore, which
            /// adds up every keyword on the payload, CalculateDamageResultForAiTarget only counts the
            /// keywords marked for the AI vulnerability check and takes the target's best armour (less
            /// the payload's piercing) off the top - so a bash that armour swallows whole scores zero.
            /// </summary>
            private static float EstimateDamage(BashAbility bashAbility, TacticalActorBase targetActor)
            {
                DamageResult damageResult = default(DamageResult);

                bashAbility.GetDamagePayload().CalculateDamageResultForAiTarget(targetActor, targetActor, ref damageResult);

                return damageResult.HealthDamage + damageResult.ArmorDamage + StunScoreWeight * damageResult.StunValue;
            }

            /// <summary>
            /// AIActionMoveAndAttack derives the attack ability from the AI target's weapon, which for a
            /// gun is always the shoot ability. For our action it is the actor's bash instead.
            /// AIActionMoveAndAttack.GetAttackTarget already knows what to do with a BashAbility
            /// (see TFTVArtOfCrab.SingleAPWeaponsMultipleShots).
            /// </summary>
            [HarmonyPatch(typeof(AIActionMoveAndAttack), "GetAttackAbility")]
            internal static class TFTV_AIActionMoveAndAttack_GetAttackAbility_patch
            {
                public static bool Prefix(AIActionMoveAndAttack __instance, TacticalActorBase actor, TacAITarget aiTarget, ref TacticalAbility __result)
                {
                    try
                    {
                        if (!ActionDefs.Contains(__instance.BaseDef))
                        {
                            return true;
                        }

                        TacticalActor basher = actor as TacticalActor;
                        BashAbility bashAbility = GetBashAbility(basher);
                        __result = bashAbility;

                        if (bashAbility != null && aiTarget?.Actor != null && BestClub(basher, bashAbility) is Club club)
                        {
                            if (basher.Equipments.SelectedEquipment != club.Item)
                            {
                                basher.Equipments.SetSelectedEquipment(club.Item);
                            }

                            TFTVLogger.Always($"[AI bash] {actor.DisplayName} bashes {aiTarget.Actor.DisplayName} with {club.Item.TacticalItemDef.name}: " +
                                $"{club.Damage:0} damage, about {EstimateBlow(basher, bashAbility, club, aiTarget.Actor):0} past armour; " +
                                $"the gun has {(float)club.Item.GetHealth():0} HP, good for {club.Blows} such blows");
                        }

                        return false;
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                        throw;
                    }
                }
            }
        }

        #endregion

        #region 3. don't shoot what we are about to mind control

        /// <summary>
        /// A mind controller acts somewhere in the middle of the faction's turn; everything that acts
        /// before it happily empties a magazine into the soldier it was going to take over. At the top
        /// of the turn we work out which enemy each controller is going to go for and take that enemy
        /// off the table for the rest of the faction until the controller has had its go.
        /// </summary>
        internal static class MindControlReservations
        {
            private class Reservation
            {
                internal TacticalActor Controller;
                internal TacticalActorBase Target;
            }

            private static readonly List<Reservation> _reservations = new List<Reservation>();

            /// <summary>This turn's actors in acting order, kept so the prediction can be redone before each one acts.</summary>
            private static List<TacticalActor> _turnActors = new List<TacticalActor>();

            /// <summary>Why a controller got no reservation, logged once per controller and reason each turn.</summary>
            private static readonly HashSet<string> _explained = new HashSet<string>();

            /// <summary>Each controller's candidates at its last prediction: will points and score parts (for the log).</summary>
            private static readonly Dictionary<TacticalActor, string> _scores = new Dictionary<TacticalActor, string>();

            private static string Scores(TacticalActor controller)
            {
                return _scores.TryGetValue(controller, out string scores) && !string.IsNullOrEmpty(scores) ? $" [{scores}]" : "";
            }

            internal static void Clear()
            {
                _reservations.Clear();
                _turnActors.Clear();
                _explained.Clear();
                _scores.Clear();
            }

            /// <summary>Whether <paramref name="controller"/> is still due to mind control <paramref name="target"/> this turn.</summary>
            internal static bool IsPending(TacticalActor controller, TacticalActorBase target)
            {
                foreach (Reservation reservation in _reservations)
                {
                    if (reservation.Controller == controller && reservation.Target == target)
                    {
                        return IsStillPending(reservation);
                    }
                }

                return false;
            }

            /// <summary>The mind controllers still due to act this turn, each with the enemy it is expected to take.</summary>
            internal static List<KeyValuePair<TacticalActor, TacticalActorBase>> Pending()
            {
                return _reservations.Where(IsStillPending)
                    .Select(r => new KeyValuePair<TacticalActor, TacticalActorBase>(r.Controller, r.Target))
                    .ToList();
            }

            /// <summary>
            /// Called once per AI faction turn, by the squad planner's mind control hold pass, with the
            /// faction's actors already in the order they will act in.
            /// </summary>
            internal static void PredictMindControlTargets(List<TacticalActor> sortedAIActors)
            {
                try
                {
                    _reservations.Clear();
                    _explained.Clear();
                    _turnActors = sortedAIActors?.Where(a => a != null).ToList() ?? new List<TacticalActor>();

                    Predict();

                    foreach (Reservation reservation in _reservations)
                    {
                        TFTVLogger.Always($"TFTV AI: {reservation.Controller.DisplayName} is expected to mind control " +
                            $"{reservation.Target.DisplayName}; the rest of the faction will leave it alone until then{Scores(reservation.Controller)}");
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            /// <summary>
            /// Redoes the prediction for the controllers still due to act, with the board as it is now: called each time
            /// another actor of the side starts acting. The turn-start prediction can miss, because the turn's action
            /// points may not be in yet when it runs (a controller that ended last turn on overwatch then looks unable to
            /// move or act) and because shots earlier in the turn change will points, health and positions. Returns
            /// whether any reservation changed, so the hold weights can be rewritten.
            /// </summary>
            internal static bool Refresh()
            {
                try
                {
                    if (_turnActors.Count == 0)
                    {
                        return false;
                    }

                    List<Reservation> before = _reservations.Where(IsStillPending).ToList();

                    Predict();

                    List<Reservation> after = _reservations.ToList();
                    bool changed = false;

                    foreach (Reservation now in after)
                    {
                        Reservation was = before.FirstOrDefault(r => r.Controller == now.Controller);

                        if (was == null || was.Target != now.Target)
                        {
                            changed = true;
                            TFTVLogger.Always($"TFTV AI: {now.Controller.DisplayName} is now expected to mind control {now.Target.DisplayName}" +
                                $"{(was != null ? $" (instead of {was.Target.DisplayName})" : "")}; the rest of the faction will leave it alone until then{Scores(now.Controller)}");
                        }
                    }

                    foreach (Reservation was in before)
                    {
                        if (!after.Any(r => r.Controller == was.Controller))
                        {
                            changed = true;
                            TFTVLogger.Always($"TFTV AI: {was.Controller.DisplayName} is no longer expected to mind control {was.Target.DisplayName}");
                        }
                    }

                    return changed;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    return false;
                }
            }

            private static void Predict()
            {
                _reservations.Clear();

                AIBlackboard blackboard = _turnActors.FirstOrDefault()?.TacticalFaction?.AIBlackboard;

                if (blackboard == null)
                {
                    return;
                }

                HashSet<TacticalActorBase> alreadyReserved = new HashSet<TacticalActorBase>();

                foreach (TacticalActor controller in _turnActors)
                {
                    MindControlAbility mindControl = controller.GetAbility<MindControlAbility>();

                    if (mindControl == null || !IsDue(controller, mindControl))
                    {
                        continue;
                    }

                    if (!mindControl.IsEnabled(IgnoredAbilityDisabledStatesFilter.IgnoreNoValidTargetsAndEquipmentNotSelected))
                    {
                        Explain(controller, $"its mind control can't be used now (AP {(float)controller.CharacterStats.ActionPoints:0.#}/" +
                            $"{controller.CharacterStats.ActionPoints.Max:0}, WP {(float)controller.CharacterStats.WillPoints:0.#})");
                        continue;
                    }

                    TacticalActorBase predictedTarget = PredictTarget(controller, mindControl, blackboard, alreadyReserved, out string why);

                    if (predictedTarget == null)
                    {
                        Explain(controller, why);
                        continue;
                    }

                    alreadyReserved.Add(predictedTarget);
                    _reservations.Add(new Reservation { Controller = controller, Target = predictedTarget });
                }
            }

            /// <summary>Still to take its turn, with its mind control unspent.</summary>
            private static bool IsDue(TacticalActor controller, MindControlAbility mindControl)
            {
                if (!controller.IsAlive || controller.IsDisabled || !controller.IsActive || mindControl.UsesThisTurn > 0)
                {
                    return false;
                }

                EndTurnAbility endTurn = controller.GetAbility<EndTurnAbility>();

                return endTurn == null || endTurn.UsesThisTurn == 0;
            }

            private static void Explain(TacticalActor controller, string why)
            {
                if (_explained.Add($"{controller.GetHashCode()}|{why}"))
                {
                    TFTVLogger.Always($"TFTV AI: {controller.DisplayName} has mind control but no reserved target: {why}");
                }
            }

            /// <summary>
            /// Mirrors the target the (TFTV-patched) AIMindControlPickAvailableTargetConsideration would
            /// settle on: highest enemy weight, scaled by the will point margin and by how battered the
            /// target's arms and legs are.
            /// </summary>
            private static TacticalActorBase PredictTarget(TacticalActor controller, MindControlAbility mindControl,
                AIBlackboard blackboard, HashSet<TacticalActorBase> alreadyReserved, out string why)
            {
                // Walk, then cast from up to the ability's range: the walk alone (GetMaxMoveAndActRange) left a priest 13 m
                // from a soldier it then took from 9 m after a 4 m walk unreserved, so two allies shot that soldier first
                // (2026-12-16 A/B log, 5 of 6 runs).
                float move = controller.GetMaxMoveAndActRange(mindControl);
                float range = mindControl.OriginTargetData?.Range ?? 0f;
                float reach = move + range;
                float bestScore = 0f;
                TacticalActorBase bestTarget = null;

                int candidates = 0, outOfReach = 0, noWalk = 0, lowWill = 0, noScore = 0;
                float nearest = float.MaxValue;
                List<string> scored = new List<string>();

                foreach (TacticalActorBase enemyBase in KnownEnemies(controller, blackboard))
                {
                    if (!(enemyBase is TacticalActor enemy) || !enemy.IsAlive || enemy.IsDisabled || alreadyReserved.Contains(enemy))
                    {
                        continue;
                    }

                    if (!enemy.HasGameTags(mindControl.OriginTargetData.TargetTags))
                    {
                        continue;
                    }

                    if (!(enemy.Status.GetStatus<MindControlStatus>()?.MindControlStatusDef.CanBeOverridden ?? true))
                    {
                        continue;
                    }

                    candidates++;
                    float distance = (enemy.Pos - controller.Pos).magnitude;

                    if (distance > reach)
                    {
                        outOfReach++;
                        nearest = Mathf.Min(nearest, distance);
                        continue;
                    }

                    // In reach by straight line isn't enough: a Mindfragger reserved a soldier it had no walk to, the
                    // rest of its side left that soldier alone, and its turn offered no mind control at all (2026-11-19).
                    float walk = WalkTo(controller, enemy, range, distance);

                    if (walk < 0f || walk > move)
                    {
                        noWalk++;
                        nearest = Mathf.Min(nearest, walk < 0f ? distance : walk);
                        continue;
                    }

                    float willFactor = WillPointFactor(controller, enemy, mindControl);

                    if (willFactor <= 0f)
                    {
                        lowWill++;
                        scored.Add($"{enemy.DisplayName} WP {(float)enemy.CharacterStats.WillPoints:0.#}: too many");
                        continue;
                    }

                    float weight = AIUtil.GetEnemyWeight(blackboard, enemy);
                    float suitability = TFTVArtOfCrab.TargetCulling.MindControl.AIMindControlPickAvailableTargetConsideration_Evaluate_patch.CheckActorSuitability(enemy);
                    float score = weight * willFactor * suitability;
                    scored.Add($"{enemy.DisplayName} WP {(float)enemy.CharacterStats.WillPoints:0.#} (worth {enemy.TacticalActorDef.WillPointWorth:0.#}): " +
                        $"weight {weight:0.##} x will {willFactor:0.##} x limbs {suitability:0.##} = {score:0.##}");

                    if (score <= 0f)
                    {
                        noScore++;
                    }

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestTarget = enemy;
                    }
                }

                _scores[controller] = $"its WP {(float)controller.CharacterStats.WillPoints:0.#} of willpower {(float)controller.CharacterStats.Willpower:0.#}; " + string.Join("; ", scored);

                why = candidates == 0 ? "no enemy it could take"
                    : $"reach {reach:0.#}m ({move:0.#}m walk on {(float)controller.CharacterStats.ActionPoints:0.#} AP + {range:0.#}m range); of {candidates} enemies {outOfReach} out of reach" +
                      $"{(outOfReach + noWalk > 0 ? $" (nearest {nearest:0.#}m)" : "")}, {noWalk} with no walk in reach, {lowWill} with too many will points " +
                      $"(its WP {(float)controller.CharacterStats.WillPoints:0.#}), {noScore} scored 0";

                return bestTarget;
            }

            /// <summary>
            /// The enemies the side knows of: its revealed enemies, as the squad planner sees them, plus the blackboard's.
            /// At the top of the turn the blackboard can still be empty: the turn-start prediction found "no enemy it could
            /// take" for both priests while the planner saw 4 enemies (2026-12-16 A/B log).
            /// </summary>
            private static IEnumerable<TacticalActorBase> KnownEnemies(TacticalActor controller, AIBlackboard blackboard)
            {
                HashSet<TacticalActorBase> enemies = new HashSet<TacticalActorBase>(
                    blackboard.GetEnemies(controller.AIActor.GetEnemyMask(ActorType.All)) ?? Enumerable.Empty<TacticalActorBase>());

                try
                {
                    foreach (TacticalActorBase known in controller.TacticalFaction.Vision.GetKnownActors(KnownState.Revealed, FactionRelation.Enemy, false))
                    {
                        if (!(known is TacticalActor soldier && TFTVArtOfCrab.TargetCulling.BadTargets.ParalysedCaptureTargets.IgnoresParalysed(controller.TacticalFaction, soldier)))
                        {
                            enemies.Add(known);
                        }
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }

                return enemies;
            }

            /// <summary>Distance to the enemy along the AI's walk (to within a step of it), or -1 when there is no complete path.</summary>
            private static float WalkTo(TacticalActor controller, TacticalActor enemy, float range, float distance)
            {
                if (controller.AIActor == null || controller.TacticalLevel == null)
                {
                    return -1f;
                }

                // The walk to a cast spot (within the mind control's range of the soldier), not to the soldier: with only a
                // 1.5 m stop radius and the AI's path cap (which can still be last turn's when the turn starts), every
                // walk came back incomplete, "3 with no walk in reach", while the priest then walked 4 m and took the
                // heavy from 9 m (2026-12-16 log).
                float cap = Mathf.Max(controller.AIActor.MaxPathLength, distance * 1.5f + 2f);
                TacticalPathRequest request = controller.TacticalLevel.GetAiPathRequest(controller, cap);
                request.Src = controller.Pos;
                request.Dst = enemy.Pos;
                request.UseAStar = true;
                request.DestinationRadius = Mathf.Max(MindControlStepRadius, range - 0.5f);
                request.Calculate();

                return request.Status == Base.Levels.PathStatus.Complete ? request.Length : -1f;
            }

            /// <summary>The leap ends next to the target: a walk that gets this close counts.</summary>
            private const float MindControlStepRadius = 1.5f;

            private static float WillPointFactor(TacticalActor controller, TacticalActor enemy, MindControlAbility mindControl)
            {
                // Mindfraggers: will points are no factor (their control never breaks over them).
                if (TFTVVanillaFixes.Tactical.MindControlTacticalVanillaFixes.IsMindfragger(controller))
                {
                    return 1f;
                }

                int willpower = (int)(float)controller.CharacterStats.Willpower;

                if (willpower == 0)
                {
                    return mindControl.MindControlAbilityDef.CheckAgainstTargetWillPoints ? 0f : 1f;
                }

                return Mathf.Clamp(
                    ((float)controller.CharacterStats.WillPoints - (float)enemy.CharacterStats.WillPoints - enemy.TacticalActorDef.WillPointWorth) / willpower,
                    0f, 1f);
            }

            // The hold itself is a 0 weight written by the squad planner's mind control hold pass
            // (TFTVAISquadFocus.cs), exempting the controller and lapsing through IsPending.

            /// <summary>
            /// A reservation only lasts until the controller has taken its turn - or has been killed,
            /// disabled, or has spent its mind control on something else.
            /// </summary>
            /// <summary>Whether <paramref name="controller"/> still has a mind control target reserved this turn.</summary>
            internal static bool IsPendingController(TacticalActor controller)
            {
                foreach (Reservation reservation in _reservations)
                {
                    if (reservation.Controller == controller && IsStillPending(reservation))
                    {
                        return true;
                    }
                }

                return false;
            }

            private static bool IsStillPending(Reservation reservation)
            {
                TacticalActor controller = reservation.Controller;

                if (controller == null || !controller.IsAlive || controller.IsDisabled || !controller.IsActive)
                {
                    return false;
                }

                if (reservation.Target == null || !reservation.Target.IsAlive)
                {
                    return false;
                }

                MindControlAbility mindControl = controller.GetAbility<MindControlAbility>();

                if (mindControl == null || mindControl.UsesThisTurn > 0)
                {
                    return false;
                }

                EndTurnAbility endTurn = controller.GetAbility<EndTurnAbility>();

                return endTurn == null || endTurn.UsesThisTurn == 0;
            }
        }

        #endregion

        #region 4. peek and fall back

        /// <summary>
        /// Long-range human gunners shoot and get out of sight again. Two actions do this:
        ///
        /// Peek is MoveAndShoot limited to a short step, and only to spots from which the actor still
        /// has the AP to walk the same distance back after firing.
        ///
        /// Fall back fires after a shot from a long-range gun if an enemy can see the actor and it can't
        /// fire that gun again from where it stands (not enough AP, or nothing in its sights worth a shot:
        /// ClassSkillsAI.ShotWorthIt, a fifth of the target's health after armour). It outranks
        /// any other action, so an actor with a hiding spot in reach always takes it; one without stays.
        /// Afterwards every other plain move is off for the turn, or the leftover AP would walk the actor
        /// straight back out through Advance or Dash.
        ///
        /// Until 2026-12-14 it fired after the first shot: a Forsaken berserker whose poison spike costs a
        /// quarter of its AP shot once and ran, two shots unfired. It also ran 13 m: among hidden, covered
        /// spots the one farthest from the enemy won. Now the shortest walk wins.
        ///
        /// Pistols are left out of the peek: AIActionMoveAndAttack spends all of a 1 AP weapon's AP on
        /// one burst (TFTVArtOfCrab.SingleAPWeaponsMultipleShots), so nothing would be left to step back.
        /// Shotguns are left out of both by range, and keep rushing.
        /// </summary>
        internal static class PeekAndFallBackAI
        {
            /// <summary>Share of the actor's full move. Peek shares MoveAndShoot's 0.5 otherwise.</summary>
            private const float PeekZoneRange = 0.25f;

            /// <summary>Above MoveAndShoot by more than AISettingsDef's 0.75 cut, so peek replaces it where both work.</summary>
            private const float PeekWeight = 120f;

            /// <summary>Above Reload (1000) and any shot, below Flee (9999).</summary>
            private const float FallBackWeight = 1500f;

            /// <summary>TFTV's shotguns sit at 13; 17 keeps the indie assault rifle in.</summary>
            private const int MinEffectiveRange = 17;

            private const int SingleAPWeaponPerc = 25;

            internal static AIActionMoveToPositionDef FallBackActionDef;

            private static AIActionMoveAndAttackDef _peekActionDef;
            private static AINumberOfAttacksConsiderationDef _canStepBackConsiderationDef;
            private static AIHasEquipmentConsiderationDef _shouldFallBackConsiderationDef;
            private static AIHasEquipmentConsiderationDef _hasNotFallenBackConsiderationDef;
            private static AINumberOfAttacksConsiderationDef _shortWalkConsiderationDef;
            private static GameTagDef _gunTag;

            /// <summary>Fall back's score at a spot a full move away, against 1 for a spot next to the actor.</summary>
            private const float FarthestSpotScore = 0.85f;

            internal static AIHasEquipmentConsiderationDef HasNotFallenBackConsiderationDef => _hasNotFallenBackConsiderationDef;

            internal static AIActionMoveAndAttackDef PeekActionDef => _peekActionDef;

            /// <summary>The long-range gun each actor last fired this turn.</summary>
            private static readonly Dictionary<TacticalActor, Weapon> ShotThisTurn = new Dictionary<TacticalActor, Weapon>();
            private static readonly HashSet<TacticalActor> FellBackThisTurn = new HashSet<TacticalActor>();

            /// <summary>Everyone who has shot or thrown anything this turn.</summary>
            private static readonly HashSet<TacticalActor> AttackedThisTurn = new HashSet<TacticalActor>();

            /// <summary>Whom each of them attacked last this turn.</summary>
            private static readonly Dictionary<TacticalActor, TacticalActorBase> LastTarget = new Dictionary<TacticalActor, TacticalActorBase>();
            private static readonly HashSet<string> FallBackLogged = new HashSet<string>();

            internal static void CreateDefs()
            {
                try
                {
                    _gunTag = DefCache.GetDef<GameTagDef>("GunWeapon_TagDef");

                    AIHasEquipmentConsiderationDef hasGun = DefCache.GetDef<AIHasEquipmentConsiderationDef>("HasGun_AIConsiderationDef");

                    _shouldFallBackConsiderationDef = Helper.CreateDefFromClone(hasGun, "d1da5bb3-2494-4201-abeb-1d8ff74aa3ce", "TFTV_ShouldFallBack_AIConsiderationDef");
                    _hasNotFallenBackConsiderationDef = Helper.CreateDefFromClone(hasGun, "e8a5a747-25d6-4ddb-89bd-f01abc81ab6c", "TFTV_HasNotFallenBack_AIConsiderationDef");

                    _canStepBackConsiderationDef = Helper.CreateDefFromClone(
                        DefCache.GetDef<AINumberOfAttacksConsiderationDef>("NumberOfAttacks_AIConsiderationDef"),
                        "270bfc4d-760b-4082-8635-6f2232062474",
                        "TFTV_CanStepBack_AIConsiderationDef");

                    _shortWalkConsiderationDef = Helper.CreateDefFromClone(
                        DefCache.GetDef<AINumberOfAttacksConsiderationDef>("NumberOfAttacks_AIConsiderationDef"),
                        "6349c8d7-f742-4341-8357-eec4430f0120",
                        "TFTV_FallBackShortWalk_AIConsiderationDef");

                    CreatePeek();
                    CreateFallBack();

                    foreach (AIActionMoveToPositionDef move in DefCache.GetDef<AIActionsTemplateDef>(SoldierAITemplate).ActionDefs.OfType<AIActionMoveToPositionDef>())
                    {
                        if (move != FallBackActionDef)
                        {
                            AddEarlyExit(move, _hasNotFallenBackConsiderationDef);
                        }
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            private static void CreatePeek()
            {
                _peekActionDef = Helper.CreateDefFromClone(
                    DefCache.GetDef<AIActionMoveAndAttackDef>("MoveAndShoot_AIActionDef"),
                    "9c0dc570-a876-47cf-8462-833128f07e4e",
                    "TFTV_PeekAndShoot_AIActionDef");

                _peekActionDef.Weight = PeekWeight;

                // NumberOfAttacks halves any move that costs a second shot, and giving that shot up is
                // the whole point here.
                RemoveConsiderations(_peekActionDef, typeof(AINumberOfAttacksConsiderationDef));

                AITargetEvaluation positions = _peekActionDef.Evaluations.First(e => e.TargetGeneratorDef is AIActorMovementZoneTargetGeneratorDef);

                AIActorMovementZoneTargetGeneratorDef zone = Helper.CreateDefFromClone(
                    (AIActorMovementZoneTargetGeneratorDef)positions.TargetGeneratorDef,
                    "92b2f5b9-b10f-4f81-97be-2d050c8da7c3",
                    "TFTV_PeekZone_AITargetGeneratorDef");

                zone.ZoneRange = PeekZoneRange;

                positions.TargetGeneratorDef = zone;
                positions.Considerations = positions.Considerations.AddToArray(new AIAdjustedConsideration
                {
                    Consideration = _canStepBackConsiderationDef,
                    ScoreCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f)
                });

                AddActionToTemplate(SoldierAITemplate, _peekActionDef);
            }

            private static void CreateFallBack()
            {
                FallBackActionDef = Helper.CreateDefFromClone(
                    DefCache.GetDef<AIActionMoveToPositionDef>("MoveToSafePosition_AIActionDef"),
                    "bbdc08f8-10ab-4524-80b4-a8b54667c674",
                    "TFTV_FallBack_AIActionDef");

                FallBackActionDef.Weight = FallBackWeight;

                AddEarlyExit(FallBackActionDef, _shouldFallBackConsiderationDef);

                AITargetEvaluation positions = FallBackActionDef.Evaluations[0];

                AIActorMovementZoneTargetGeneratorDef zone = Helper.CreateDefFromClone(
                    (AIActorMovementZoneTargetGeneratorDef)positions.TargetGeneratorDef,
                    "c7be7f07-3e91-4bb1-8a26-0f43b6d1e5a9",
                    "TFTV_FallBackZone_AITargetGeneratorDef");

                zone.IncludeSelfActorPosition = false;

                positions.TargetGeneratorDef = zone;

                // MoveToSafePosition's strategic position reads the true enemy positions, so it goes.
                // Spots mostly in view score nothing; among the rest, Stances adds cover toward the
                // enemy, and the walk breaks ties: get behind the nearest thing, don't run back.
                // (Distance from the enemy did that job until 2026-12-14, and sent units to the far
                // edge of their move: every hidden, covered spot tied, so the farthest won.)
                positions.Considerations = new AIAdjustedConsideration[]
                {
                    new AIAdjustedConsideration
                    {
                        Consideration = DefCache.GetDef<AILineOfSightToEnemiesConsiderationDef>("NoLineofSight_AIConsiderationDef"),
                        ScoreCurve = AnimationCurve.Linear(0.5f, 0f, 1f, 1f)
                    },
                    new AIAdjustedConsideration
                    {
                        Consideration = _shortWalkConsiderationDef,
                        ScoreCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f)
                    },
                    positions.Considerations.First(c => c.Consideration is AISpreadConsiderationDef)
                };

                AddActionToTemplate(SoldierAITemplate, FallBackActionDef);
            }

            internal static void AddEarlyExit(AIActionDef actionDef, AIConsiderationDef considerationDef)
            {
                actionDef.EarlyExitConsiderations = actionDef.EarlyExitConsiderations.AddToArray(new AIAdjustedConsideration
                {
                    Consideration = considerationDef,
                    ScoreCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f)
                });
            }

            /// <summary>Same exclusions as TFTVArtOfCrab.StepOutOfCoverFix: big actors and the panicked.</summary>
            internal static bool IsRegularSoldier(TacticalActor actor)
            {
                return actor.NavigationComponent.AgentNavSettings.AgentRadius < TacticalMap.HalfTileSize
                    && (actor.Status == null || !actor.Status.HasStatus<PanicStatus>());
            }

            internal static bool IsGun(Weapon weapon)
            {
                return weapon.WeaponDef.Tags.Contains(_gunTag);
            }

            internal static bool IsLongRangeGun(Weapon weapon)
            {
                return weapon.WeaponDef.Tags.Contains(_gunTag) && weapon.WeaponDef.EffectiveRange >= MinEffectiveRange;
            }

            internal static bool IsCanStepBackConsideration(BaseDef def)
            {
                return _canStepBackConsiderationDef != null && def == _canStepBackConsiderationDef;
            }

            internal static bool IsShortWalkConsideration(BaseDef def)
            {
                return _shortWalkConsiderationDef != null && def == _shortWalkConsiderationDef;
            }

            /// <summary>1 for a spot next to the actor, down to FarthestSpotScore for one its whole AP away.</summary>
            internal static float ShortWalk(TacticalActor actor, TacAITarget target)
            {
                float ap = Mathf.Max(1f, (float)actor.CharacterStats.ActionPoints);
                return Mathf.Lerp(1f, FarthestSpotScore, Mathf.Clamp01(target.PathLength / ap));
            }

            /// <summary>Whether, after walking to the target and firing, there is AP left to walk back.</summary>
            internal static bool CanStepBack(TacticalActor actor, TacAITarget target)
            {
                if (!(target.Equipment is Weapon weapon)
                    || weapon.WeaponDef.APToUsePerc <= SingleAPWeaponPerc
                    || !IsLongRangeGun(weapon)
                    || !IsRegularSoldier(actor))
                {
                    return false;
                }

                // The shot's real cost: Quick Aim makes the next one cheaper than the weapon's own cost.
                float shotCost = actor.Equipments.GetAPToUseEquipment(weapon);
                ShootAbility shoot = weapon.DefaultShootAbility;

                if (shoot != null)
                {
                    shotCost = Mathf.Min(shotCost, shoot.ActionPointCost);
                }

                float apAfterShot = actor.CharacterStats.ActionPoints - target.PathLength - shotCost;

                return apAfterShot >= target.PathLength;
            }

            /// <summary>The two early exits are clones of HasGun; returns false for any other def.</summary>
            internal static bool TryScoreGate(BaseDef def, TacticalActor actor, out float score)
            {
                score = 0f;

                if (actor == null)
                {
                    return false;
                }

                if (_hasNotFallenBackConsiderationDef != null && def == _hasNotFallenBackConsiderationDef)
                {
                    score = FellBackThisTurn.Contains(actor) ? 0f : 1f;
                    return true;
                }

                if (_shouldFallBackConsiderationDef != null && def == _shouldFallBackConsiderationDef)
                {
                    bool shot = ShotThisTurn.TryGetValue(actor, out Weapon weapon);
                    bool regular = IsRegularSoldier(actor);
                    bool seen = shot && regular && IsSeen(actor);
                    string again = shot && regular && seen && !FellBackThisTurn.Contains(actor) ? CanShootAgain(actor, weapon) : null;

                    score = shot && !FellBackThisTurn.Contains(actor) && regular && seen && again == null ? 1f : 0f;

                    // Once per shooter, turn and reason: why it will or won't look for a hiding spot.
                    if (shot && FallBackLogged.Add($"{actor.GetHashCode()}|{again}"))
                    {
                        TFTVLogger.Always($"TFTV AI fall back: {actor.DisplayName} shot this turn; regular {regular}, seen by an enemy {seen}, " +
                            $"AP left {(float)actor.CharacterStats.ActionPoints:0.##} of {actor.CharacterStats.ActionPoints.Max:0.##}" +
                            (again != null ? $"; holds off: {again}" : ""));
                    }

                    return true;
                }

                return false;
            }

            /// <summary>Why the actor can fire the gun it last used again from where it stands, or null.</summary>
            private static string CanShootAgain(TacticalActor actor, Weapon weapon)
            {
                try
                {
                    if (weapon == null || weapon.TacticalActor != actor)
                    {
                        return null;
                    }

                    ShootAbility shoot = weapon.DefaultShootAbility;
                    float cost = shoot != null ? Mathf.Min(shoot.ActionPointCost, actor.Equipments.GetAPToUseEquipment(weapon))
                        : actor.Equipments.GetAPToUseEquipment(weapon);

                    // A free shot (Starting Volley) counts too.
                    if (shoot == null || actor.CharacterStats.ActionPoints < cost - 0.01f
                        || !shoot.IsEnabled(IgnoredAbilityDisabledStatesFilter.IgnoreNoValidTargetsFilter))
                    {
                        return null;
                    }

                    // Only for a shot worth taking: one at an Armadillo it barely scratches kept a berserker from falling
                    // back, and it walked into the open to shoot someone else instead (playtest 2026-12-14).
                    TacticalActorBase target = Stances.ShotTargetsFromHere(actor, weapon).FirstOrDefault(t => ClassSkillsAI.ShotWorthIt(weapon, t));
                    return target != null ? $"another {weapon.WeaponDef.name.Replace("_WeaponDef", "")} shot ({cost:0.#} AP) at {target.DisplayName}" : null;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    return null;
                }
            }

            internal static bool IsSeen(TacticalActor actor)
            {
                float perception = actor.GetAdjustedPerceptionValue();
                float perceptionRange = perception * perception;

                foreach (TacticalActorBase enemy in actor.TacticalFaction.AIBlackboard.GetEnemies(actor.AIActor.GetEnemyMask(ActorType.Combatant), true))
                {
                    if ((actor.Pos - enemy.Pos).sqrMagnitude < perceptionRange
                        && TacticalFactionVision.CheckVisibleLineBetweenActors(enemy, enemy.Pos, actor, checkAllPoints: true, actor.Pos))
                    {
                        return true;
                    }
                }

                return false;
            }

            /// <summary>Goes up with every shot of the side on the move.</summary>
            internal static int ShotsFired { get; private set; }

            internal static void RecordShot(ShootAbility ability, TacticalActorBase target)
            {
                TacticalActor actor = ability.TacticalActor;

                if (actor?.TacticalFaction != null && actor.TacticalFaction.IsPlayingTurn)
                {
                    AttackedThisTurn.Add(actor);
                    ShotsFired++;

                    if (target != null)
                    {
                        LastTarget[actor] = target;
                    }
                }

                // Overwatch shots land on the enemy's turn and don't count.
                if (actor?.TacticalFaction != null && actor.TacticalFaction.IsPlayingTurn && ability.Weapon != null && IsLongRangeGun(ability.Weapon))
                {
                    ShotThisTurn[actor] = ability.Weapon;
                }
            }

            internal static bool HasShotThisTurn(TacticalActor actor) => ShotThisTurn.ContainsKey(actor);

            /// <summary>The long-range gun it last fired this turn, or null.</summary>
            internal static Weapon LastGunFired(TacticalActor actor) => ShotThisTurn.TryGetValue(actor, out Weapon weapon) ? weapon : null;

            private const float CoverGainWorthAWalk = 0.2f;
            private const float ShuffleDistance = 3f;

            /// <summary>
            /// A gunner that has attacked this turn only spends its leftover AP on a plain advance to reach clearly better
            /// cover. It used to fire and then walk two metres nearer, behind something it could just as well have fired
            /// from, or out into the open (user, 2026-12-24). Units without a long-range gun still close in, but not by a tile
            /// or two: a flamethrower's owner took three separate one-tile walks after its rocket (playtest 2026-12-24).
            /// Never nearer to whom it fired at, better cover or not: Theia fired at Infinity from 38 m and then walked 6 m up to
            /// it, where it could have gone first and fired from (user, 2026-12-26).
            /// </summary>
            internal static bool AdvancesForNothing(TacticalActor actor, Vector3 pos)
            {
                return AttackedThisTurn.Contains(actor)
                    && actor.Equipments != null
                    && (Stances.FlatDistance(actor.Pos, pos) < ShuffleDistance
                        || actor.Equipments.GetWeapons().Any(w => w?.WeaponDef != null && w.IsUsable && IsLongRangeGun(w)))
                    && (ComesNearer(actor, pos) || Stances.CoverAt(actor, pos) < Stances.CoverHere(actor) + CoverGainWorthAWalk);
            }

            private const float Nearer = 1f;

            private static int _nearestFrame = -1;
            private static TacticalActor _nearestOf;
            private static readonly List<Vector3> KnownPositions = new List<Vector3>();

            /// <summary>The spot is nearer to its last target, or nearer to the nearest enemy it knows of, than where it stands.</summary>
            private static bool ComesNearer(TacticalActor actor, Vector3 pos)
            {
                if (LastTarget.TryGetValue(actor, out TacticalActorBase target) && target != null && target.IsAlive
                    && Stances.FlatDistance(pos, target.Pos) < Stances.FlatDistance(actor.Pos, target.Pos) - Nearer)
                {
                    return true;
                }

                if (_nearestFrame != Time.frameCount || _nearestOf != actor)
                {
                    _nearestFrame = Time.frameCount;
                    _nearestOf = actor;
                    KnownPositions.Clear();
                    KnownPositions.AddRange(Stances.KnownEnemies(actor).Where(e => !TFTVAILowThreatTargets.IsLowThreat(e)).Select(e => e.Pos));
                }

                return KnownPositions.Count > 0
                    && KnownPositions.Min(p => Stances.FlatDistance(p, pos)) < KnownPositions.Min(p => Stances.FlatDistance(p, actor.Pos)) - Nearer;
            }

            internal static bool HasAttackedThisTurn(TacticalActor actor) => AttackedThisTurn.Contains(actor);

            internal static bool HasFallenBackThisTurn(TacticalActor actor) => FellBackThisTurn.Contains(actor);

            /// <summary>Counts as this turn's fall back, so no other move follows it (Rescuees' return).</summary>
            internal static void MarkFellBack(TacticalActor actor) => FellBackThisTurn.Add(actor);

            internal static void RecordFallBack(TacticalActor actor, TacAITarget target)
            {
                FellBackThisTurn.Add(actor);
                TFTVLogger.Always($"TFTV AI fall back: {actor.DisplayName} moves {Vector3.Distance(actor.Pos, target.Pos):0.0}m out of sight to {target.Pos}, " +
                    $"cover {Stances.DescribeCover(actor, target.Pos)}");
            }

            /// <summary>Called at the start of every faction's turn.</summary>
            internal static void Clear()
            {
                ShotThisTurn.Clear();
                FellBackThisTurn.Clear();
                AttackedThisTurn.Clear();
                LastTarget.Clear();
                FallBackLogged.Clear();
                Stances.ClearTurn();
                MistSeeking.ClearTurn();
                Scavenging.ClearTurn();
                NestAndAmbush.ClearTurn();
                Stalking.ClearTurn();
                FiringLine.ClearTurn();
                Rescuees.ClearTurn();
                ClassSkillsAI.ClearTurn();
                ScyllaGunsAI.ClearTurn();
                TFTVAIClosestPath.ClearTurn();
                TFTVAIVehicleTargets.ClearTurn();
                TFTVAILowThreatTargets.ClearTurn();
            }
        }

        #endregion

        #region scoring patches

        [HarmonyPatch(typeof(ShootAbility), nameof(ShootAbility.Activate))]
        internal static class TFTV_ShootAbility_Activate_patch
        {
            public static void Prefix(ShootAbility __instance, object parameter)
            {
                try
                {
                    PeekAndFallBackAI.RecordShot(__instance, (parameter as TacticalAbilityTarget)?.GetTargetActor());
                    TFTVAISquadPlanner.OnAttack(__instance.TacticalActor, parameter as TacticalAbilityTarget);
                    SuppressAI.LogBurst(__instance, parameter as TacticalAbilityTarget);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }
        }

        [HarmonyPatch(typeof(AIHasEquipmentConsideration), nameof(AIHasEquipmentConsideration.Evaluate))]
        internal static class TFTV_AIHasEquipmentConsideration_Evaluate_patch
        {
            public static bool Prefix(AIHasEquipmentConsideration __instance, IAIActor actor, ref float __result)
            {
                try
                {
                    if (PeekAndFallBackAI.TryScoreGate(__instance.BaseDef, actor as TacticalActor, out float score)
                        || Stances.TryScoreGate(__instance.BaseDef, actor as TacticalActor, out score)
                        || MistSeeking.TryScoreGate(__instance.BaseDef, actor as TacticalActor, out score)
                        || Scavenging.TryScoreGate(__instance.BaseDef, actor as TacticalActor, out score)
                        || SuppressAI.TryScoreGate(__instance.BaseDef, actor as TacticalActor, out score)
                        || BottleTest.TryScoreGate(__instance.BaseDef, actor as TacticalActor, out score)
                        || NestAndAmbush.TryScoreGate(__instance.BaseDef, actor as TacticalActor, out score)
                        || ClassSkillsAI.TryScoreGate(__instance.BaseDef, actor as TacticalActor, out score)
                        || Rescuees.TryScoreGate(__instance.BaseDef, actor as TacticalActor, out score)
                        || EmptyGunRetreat.TryScoreGate(__instance.BaseDef, actor as TacticalActor, out score)
                        || DashUse.TryScoreGate(__instance.BaseDef, actor as TacticalActor, out score))
                    {
                        __result = score;
                        return false;
                    }

                    return true;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }
        }

        /// <summary>
        /// Quick Aim made the AI's next shot cheaper, but no shot followed. Stock NumberOfAttacks (on every shot action)
        /// counts the shots the unit's AP buys at the weapon's full cost (Equipment.ApToUse), so a boss with 6.3 AP and an
        /// 11 AP rifle, Quick Aim on (next shot 5.5), counted none and set Overwatch instead - every time Quick Aim was used
        /// after acting, which is when it pays (2026-11-19). With a discount on the next shot (the default shoot ability's
        /// cost below the weapon's), the first shot is counted at its real cost and the rest at full cost; otherwise stock.
        /// </summary>
        internal static class DiscountedAttacks
        {
            internal static bool TryScore(TacticalActor actor, TacAITarget target, ref float score)
            {
                if (actor == null || target == null || !(target.Equipment is Weapon weapon) || actor.Equipments == null)
                {
                    return false;
                }

                ShootAbility shoot = weapon.DefaultShootAbility;

                if (shoot == null)
                {
                    return false;
                }

                float full = actor.Equipments.GetAPToUseEquipment(weapon);
                float first = shoot.ActionPointCost;

                if (full <= 0f || first >= full - 0.01f)
                {
                    return false;
                }

                float ap = actor.CharacterStats.ActionPoints;
                int fromHere = Attacks(ap, first, full);
                int afterMove = Attacks(ap - target.PathLength, first, full);

                if (shoot.UsesPerTurn > 0)
                {
                    int left = shoot.UsesPerTurn - shoot.UsesThisTurn;
                    fromHere = Mathf.Min(fromHere, left);
                    afterMove = Mathf.Min(afterMove, left);
                }

                score = fromHere <= 0 ? 0f : Mathf.Clamp01((float)afterMove / fromHere);
                return true;
            }

            private static int Attacks(float ap, float first, float full)
            {
                if (ap + 0.01f < first)
                {
                    return 0;
                }

                return 1 + (int)((ap - first + 0.01f) / full);
            }
        }

        [HarmonyPatch(typeof(AINumberOfAttacksConsideration), nameof(AINumberOfAttacksConsideration.Evaluate))]
        internal static class TFTV_AINumberOfAttacksConsideration_Evaluate_patch
        {
            public static bool Prefix(AINumberOfAttacksConsideration __instance, IAIActor actor, IAITarget target, ref float __result)
            {
                try
                {
                    if (PeekAndFallBackAI.IsCanStepBackConsideration(__instance.BaseDef))
                    {
                        __result = PeekAndFallBackAI.CanStepBack((TacticalActor)actor, (TacAITarget)target) ? 1f : 0f;
                        return false;
                    }

                    if (PeekAndFallBackAI.IsShortWalkConsideration(__instance.BaseDef))
                    {
                        __result = PeekAndFallBackAI.ShortWalk((TacticalActor)actor, (TacAITarget)target);
                        return false;
                    }

                    return !DiscountedAttacks.TryScore(actor as TacticalActor, target as TacAITarget, ref __result);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }
        }

        /// <summary>
        /// One entry point for all three features: the reservation veto, and the two custom scores for
        /// the considerations cloned above. Everything else falls through to the stock evaluation.
        /// </summary>
        [HarmonyPatch(typeof(AIAttackPositionConsideration), nameof(AIAttackPositionConsideration.Evaluate))]
        internal static class TFTV_AIAttackPositionConsideration_Evaluate_patch
        {
            public static bool Prefix(AIAttackPositionConsideration __instance, IAIActor actor, IAITarget target, ref float __result)
            {
                try
                {
                    TacticalActor tacticalActor = actor as TacticalActor;
                    TacAITarget tacAITarget = target as TacAITarget;

                    if (tacticalActor == null || tacAITarget == null)
                    {
                        return true;
                    }

                    // A 0 weight from the squad planner (mind control hold): skip the scoring altogether.
                    if (TFTVAISquadPlanner.TargetMultiplier(tacticalActor, tacAITarget.Actor) <= 0f)
                    {
                        __result = 0f;
                        return false;
                    }

                    if (__instance.Def != null && __instance.Def.IsOverwatch && Stances.HasBetterGunToWatchWith(tacticalActor, tacAITarget))
                    {
                        __result = 0f;
                        return false;
                    }

                    if (SpiderDroneLauncherAI.ConsiderationDef != null && __instance.BaseDef == SpiderDroneLauncherAI.ConsiderationDef)
                    {
                        __result = SpiderDroneLauncherAI.Score(tacticalActor, tacAITarget);
                        return false;
                    }

                    if (SuppressAI.ConsiderationDef != null && __instance.BaseDef == SuppressAI.ConsiderationDef)
                    {
                        __result = SuppressAI.Score(tacticalActor, tacAITarget);
                        return false;
                    }

                    if (BashAI.ConsiderationDef != null && __instance.BaseDef == BashAI.ConsiderationDef)
                    {
                        __result = BashAI.Score(tacticalActor, tacAITarget, BashAI.ConsiderationDef);
                        return false;
                    }

                    if (Stances.TryScoreWatchTarget(__instance.BaseDef, tacticalActor, tacAITarget, out float watchScore))
                    {
                        __result = watchScore;
                        return false;
                    }

                    return true;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }
        }

        /// <summary>
        /// Paralysing and goo weapons score through their own consideration, so the reservation has to
        /// be honoured here too - paralysing the soldier we are about to take over is just as wasteful.
        /// </summary>
        [HarmonyPatch(typeof(AINonHealthDamageAttackPositionConsideration), nameof(AINonHealthDamageAttackPositionConsideration.Evaluate))]
        internal static class TFTV_AINonHealthDamageAttackPositionConsideration_Evaluate_patch
        {
            public static bool Prefix(IAIActor actor, IAITarget target, ref float __result)
            {
                try
                {
                    if (actor is TacticalActor tacticalActor && target is TacAITarget tacAITarget
                        && TFTVAISquadPlanner.TargetMultiplier(tacticalActor, tacAITarget.Actor) <= 0f)
                    {
                        __result = 0f;
                        return false;
                    }

                    return true;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }
        }

        #endregion
    }
}
