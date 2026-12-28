using Base.AI;
using HarmonyLib;
using PhoenixPoint.Common.Entities.GameTags;
using PhoenixPoint.Common.Utils;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.AI.Actions;
using PhoenixPoint.Tactical.AI.Considerations;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Entities.Statuses;
using PhoenixPoint.Tactical.Levels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    internal class ShieldDeployedTacticalVanillaFixes
    {
        /// <summary>
        /// A deployed shield retracting itself when a tactical save is loaded, leaving the soldier free to
        /// move with the shield in hand.
        ///
        /// ShieldDeployedStatus retracts on two signals: its shield being detached (OnDetached) and its
        /// carrier moving (OnActorMoved; it ignores exactly one move, the one it expects while being
        /// restored). Loading a save fires them while the status is being restored - the shield is
        /// re-attached to its shield point ("attaching ... for a second time") - so the status was
        /// unapplied in the same instant it was applied. With it gone nothing roots the soldier: the
        /// abilities bar, which with a shield deployed only offers Retrieve Shield and Stand By, is back
        /// to normal and the soldier can walk off.
        ///
        /// Neither signal is the player doing anything while a save is loading, so both are ignored then.
        /// </summary>
        private static bool IsLoading(ShieldDeployedStatus status)
        {
            return status?.TacticalActor?.TacticalLevel != null
                && status.TacticalActor.TacticalLevel.IsLoadingSavedGame;
        }

        private static void LogKept(ShieldDeployedStatus status, string signal)
        {
            TFTVLogger.Always($"[ShieldDeployed] Kept {status?.TacticalActor?.DisplayName}'s shield deployed: ignored '{signal}' while loading a save.");
        }

        [HarmonyPatch(typeof(ShieldDeployedStatus), "OnDetached")]
        internal static class ShieldDeployedStatus_OnDetached_Patch
        {
            private static bool Prefix(ShieldDeployedStatus __instance)
            {
                try
                {
                    if (!IsLoading(__instance))
                    {
                        return true;
                    }

                    LogKept(__instance, "shield detached");
                    return false;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    return true;
                }
            }
        }

        [HarmonyPatch(typeof(ShieldDeployedStatus), "OnActorMoved")]
        internal static class ShieldDeployedStatus_OnActorMoved_Patch
        {
            private static bool Prefix(ShieldDeployedStatus __instance, TacticalActorBase actor)
            {
                try
                {
                    if (actor == null || actor != __instance?.TacticalActor || !IsLoading(__instance))
                    {
                        return true;
                    }

                    LogKept(__instance, "carrier moved");
                    return false;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    return true;
                }
            }
        }

        /// <summary>
        /// An AI shield raised towards a far-off group with an enemy right behind it.
        ///
        /// AIDeployShieldConsideration faces the direction with the most known enemies, however far away, and never one
        /// with cover next to the unit. Nothing asks who can shoot it: the Pure, tucked in behind cover from the Synedrion
        /// nearby, couldn't pick that side and faced the player's squad far off behind a building (playtest 2026-12-24).
        ///
        /// Whether to deploy at all is left to vanilla; this re-aims it. Each known enemy counts by how much of the unit
        /// it can hit from where it stands or steps out to (so cover speaks for itself) over its distance squared. One
        /// without a line counts for next to nothing, and decides only when nobody has one. One that can only strike by hand
        /// doesn't count at all: the shield doesn't stop that, and Sigma turned it to the ASPIDA's arms (user, 2026-12-24).
        ///
        /// The share it can hit counts squared: anybody with a sliver of a line used to weigh at least 40 %, so Sigma, behind
        /// a lamp post that hid most of them from the three soldiers in front, raised the shield right behind the post, and
        /// the two with a clear view from either side got little of it (user, 2026-12-25). The places an enemy can step to
        /// on its turn count for a little more, which brings in the open sides of the unit's cover.
        /// </summary>
        private const float NoLineWeight = 0.03f;
        private const float HardlyActsWeight = 0.1f;

        /// <summary>An enemy this close to the edge of the protected arc is only partly covered, in degrees.</summary>
        private const float EdgeOfShield = 25f;
        private const float EdgeCover = 0.4f;
        private const int AimStep = 5;

        private static readonly float[] BodyHeights = { 0.4f, 0.8f, 1.2f, 1.6f };
        private const float HalfBodyWidth = 0.2f;

        /// <summary>What the places an enemy can get to count for, next to where it stands.</summary>
        private const float MovedShare = 0.3f;
        private static readonly float[] MoveSteps = { 4f, 8f };
        private const int EnemiesThatMove = 6;

        /// <summary>
        /// With this much of the way right in front blocked the shield would only stand in a wall: Sigma, on a stair landing
        /// with nobody much in view, raised it into the wall beside them (user, 2026-12-25).
        /// </summary>
        private const float InWall = 0.6f;
        private const float InWallFactor = 0.05f;
        private const float ShieldReach = 0.9f;
        private static readonly float[] ShieldHeights = { 0.8f, 1.2f, 1.6f };

        /// <summary>The share of a shield raised that way that would be in a wall, or right behind one.</summary>
        private static float Walled(Vector3 pos, Vector3 direction)
        {
            int blocked = 0;

            foreach (float height in ShieldHeights)
            {
                for (int degrees = -30; degrees <= 30; degrees += 30)
                {
                    if (Physics.Raycast(pos + Vector3.up * height, Quaternion.AngleAxis(degrees, Vector3.up) * direction, ShieldReach,
                        UnityLayers.BlockingAll, QueryTriggerInteraction.Ignore))
                    {
                        blocked++;
                    }
                }
            }

            return blocked / (3f * ShieldHeights.Length);
        }

        private sealed class ShieldAim
        {
            internal string Text;
        }

        private static readonly ConditionalWeakTable<TacticalActor, ShieldAim> LastAim = new ConditionalWeakTable<TacticalActor, ShieldAim>();

        /// <summary>The largest share of the unit's body that the enemy has a clear line to.</summary>
        private static float Exposed(TacticalActor enemy, TacticalActor unit)
        {
            float most = 0f;

            foreach (Vector3 eye in TFTVAICombatAbilities.Stances.FiringPoints(enemy, unit.Pos))
            {
                most = Mathf.Max(most, InView(eye, unit.Pos));
            }

            return most;
        }

        /// <summary>The share of a body standing there that shows from that point: its left and right half at four heights.</summary>
        private static float InView(Vector3 eye, Vector3 pos)
        {
            Vector3 side = Vector3.Cross(Vector3.up, pos - eye).normalized * HalfBodyWidth;
            int clear = 0;

            foreach (float height in BodyHeights)
            {
                for (int s = -1; s <= 1; s += 2)
                {
                    if (!Physics.Linecast(eye, pos + side * s + Vector3.up * height, UnityLayers.BlockingAll, QueryTriggerInteraction.Ignore))
                    {
                        clear++;
                    }
                }
            }

            return clear / (2f * BodyHeights.Length);
        }

        /// <summary>Adds the places the enemy could shoot the unit from after a short walk, sharing out that weight.</summary>
        private static void AddPlacesToMoveTo(TacticalActor unit, TacticalActor enemy, float weight, List<Vector3> ways, List<float> weights)
        {
            if (enemy.TacticalPerceptionBase == null || TFTVAILowThreatTargets.BarelyActs(enemy))
            {
                return;
            }

            float eyeHeight = enemy.TacticalPerception.GetVisionPointAt(enemy.Pos).y - enemy.Pos.y;
            float reach = TFTVAILowThreatTargets.NextTurnReach(enemy);
            int first = ways.Count, places = 0;

            foreach (float step in MoveSteps.Where(m => m <= reach))
            {
                for (int degrees = 0; degrees < 360; degrees += 45)
                {
                    Vector3 place = enemy.Pos + Quaternion.AngleAxis(degrees, Vector3.up) * Vector3.forward * step;
                    place.x = Mathf.Floor(place.x) + 0.5f;
                    place.z = Mathf.Floor(place.z) + 0.5f;
                    Vector3 way = place - unit.Pos;
                    way.y = 0f;

                    if (way.sqrMagnitude < 4f || !enemy.TacticalPerceptionBase.CanStandAt(place, null))
                    {
                        continue;
                    }

                    places++;
                    float share = InView(place + Vector3.up * eyeHeight, unit.Pos);

                    if (share > 0f)
                    {
                        ways.Add(way);
                        weights.Add(share * share);
                    }
                }
            }

            for (int i = first; i < weights.Count; i++)
            {
                weights[i] *= weight / places;
            }
        }

        private static bool Shoots(TacticalActor enemy)
        {
            _meleeTag = _meleeTag ?? TFTVMain.Main.DefCache.GetDef<GameTagDef>("MeleeWeapon_TagDef");

            return enemy.Equipments != null && enemy.Equipments.GetWeapons().Any(w => w?.WeaponDef != null && w.IsUsable
                && !w.WeaponDef.Tags.Contains(_meleeTag) && (TFTVAICombatAbilities.PeekAndFallBackAI.IsGun(w) || w.WeaponDef.EffectiveRange > 3f));
        }

        private static GameTagDef _meleeTag;

        private static float ThreatTo(TacticalActor unit, TacticalActor enemy, out float exposed)
        {
            if (!Shoots(enemy))
            {
                exposed = 0f;
                return 0f;
            }

            // Distance in 3D: a soldier one floor up, 1 m across, counted as close as a berserker 1 m away on the same
            // floor, and the shield turned to face upstairs.
            float distance = Mathf.Max(1f, (enemy.Pos - unit.Pos).magnitude);
            exposed = Exposed(enemy, unit);
            float weight = Mathf.Max(NoLineWeight, exposed * exposed);

            if (TFTVAILowThreatTargets.BarelyActs(enemy) || TFTVAILowThreatTargets.WillDieAnyway(enemy))
            {
                weight *= HardlyActsWeight;
            }

            return weight / (distance * distance);
        }

        [HarmonyPatch(typeof(AIDeployShieldConsideration), nameof(AIDeployShieldConsideration.Evaluate))]
        internal static class AIDeployShieldConsideration_Evaluate_Patch
        {
            private static void Postfix(AIDeployShieldConsideration __instance, IAIActor actor, IAITarget target, ref float __result)
            {
                try
                {
                    if (__result <= 0f || !(actor is TacticalActor tacActor) || !(target is TacAITarget aiTarget))
                    {
                        return;
                    }

                    List<TacticalActor> enemies = tacActor.TacticalFaction.AIBlackboard
                        .GetEnemies(tacActor.AIActor.GetEnemyMask(__instance.Def.EnemyMask), true)
                        .OfType<TacticalActor>().Where(e => e.IsAlive).ToList();

                    if (enemies.Count == 0)
                    {
                        return;
                    }

                    List<Vector3> ways = new List<Vector3>();
                    List<float> weights = new List<float>();
                    List<string> notes = new List<string>();

                    foreach (TacticalActor enemy in enemies)
                    {
                        Vector3 way = enemy.Pos - tacActor.Pos;
                        float weight = ThreatTo(tacActor, enemy, out float exposed);
                        notes.Add($"{enemy.DisplayName} {way.magnitude:0}m {(weight <= 0f ? "can't shoot" : exposed > 0f ? $"hits {exposed:P0}" : "no line")}");
                        way.y = 0f;
                        ways.Add(way);
                        weights.Add(weight);
                    }

                    // Who it is about, for the log; what follows adds the places they can get to.
                    List<float> enemyWeights = weights.ToList();

                    foreach (int i in Enumerable.Range(0, enemyWeights.Count).Where(n => enemyWeights[n] > 0f)
                        .OrderBy(n => ways[n].sqrMagnitude).Take(EnemiesThatMove).ToList())
                    {
                        float distance = Mathf.Max(1f, (enemies[i].Pos - tacActor.Pos).magnitude);
                        AddPlacesToMoveTo(tacActor, enemies[i], MovedShare / (distance * distance), ways, weights);
                    }

                    float halfFov = __instance.Def.ShieldProtectionFOV / 2f;
                    float best = 0f;
                    Vector3 bestDirection = Vector3.zero;
                    float bestWalled = 0f;

                    for (int degrees = 0; degrees < 360; degrees += AimStep)
                    {
                        Vector3 direction = Quaternion.AngleAxis(degrees, Vector3.up) * Vector3.forward;
                        float covered = 0f;

                        for (int i = 0; i < ways.Count; i++)
                        {
                            float angle = Vector3.Angle(direction, ways[i]);

                            if (angle < halfFov)
                            {
                                // The rest of the weight goes to facing it squarely.
                                covered += weights[i] * (Mathf.Lerp(EdgeCover, 1f, (halfFov - angle) / EdgeOfShield) + 0.1f * (1f - angle / halfFov));
                            }
                        }

                        if (covered <= best)
                        {
                            continue;
                        }

                        float walled = Walled(tacActor.Pos, direction);
                        covered *= walled >= InWall ? InWallFactor : 1f - walled;

                        if (covered > best)
                        {
                            best = covered;
                            bestWalled = walled;
                            bestDirection = direction;
                        }
                    }

                    // Nobody it would stop, or walls on every side that matters.
                    if (best <= 0f || bestWalled >= InWall)
                    {
                        __result = 0f;
                        return;
                    }

                    aiTarget.Direction = bestDirection;
                    LastAim.GetOrCreateValue(tacActor).Text = $"faces ({bestDirection.x:0.0}, {bestDirection.z:0.0}) from {tacActor.Pos}{(bestWalled > 0f ? $", {bestWalled:P0} of it at a wall" : "")}: "
                        + string.Join(", ", Enumerable.Range(0, enemyWeights.Count).OrderByDescending(i => enemyWeights[i]).Take(6)
                            .Select(i => notes[i] + (Vector3.Angle(bestDirection, ways[i]) < halfFov ? "" : " (not covered)")));
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        [HarmonyPatch(typeof(AIActionDeployShield), nameof(AIActionDeployShield.Execute))]
        internal static class AIActionDeployShield_Execute_Patch
        {
            private static void Prefix(AIScoredTarget __0)
            {
                try
                {
                    if (__0?.Actor is TacticalActor actor && LastAim.TryGetValue(actor, out ShieldAim aim))
                    {
                        TFTVLogger.Always($"[AI shield] {actor.DisplayName} {aim.Text}");
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        /// <summary>The unit's raised shield is between it and somebody shooting from there.</summary>
        internal static bool ShieldFaces(TacticalActorBase unit, Vector3 from)
        {
            ShieldDeployedStatus shield = unit?.Status?.GetStatus<ShieldDeployedStatus>();

            if (shield == null)
            {
                return false;
            }

            Vector3 facing = shield.DeployDirection, way = from - unit.Pos;
            facing.y = way.y = 0f;
            return facing.sqrMagnitude > 0.01f && Vector3.Angle(facing, way) < ShieldHalfArc;
        }

        /// <summary>Half the arc the game's own shield AI counts on, less a margin.</summary>
        private const float ShieldHalfArc = 38f;

        /// <summary>
        /// A soldier still holding the shield in one hand after retrieving it.
        ///
        /// Deploying makes the shield the selected equipment (TacticalAbility.Activate, or the AI action
        /// before it), but RetrieveShieldAbility never selects anything else: whatever is selected when
        /// the shield comes back stays selected. A player usually picked a weapon in between, and TFTV's
        /// AI turn-start weapon pick (GetBestWeaponForQA) happened to do the same for the AI, so it only
        /// showed when a unit deployed and retrieved without switching in between.
        ///
        /// The equipment a unit switches away from when it takes up a shield is remembered, and once the
        /// retrieve finishes, a unit still holding the shield gets it back (or its first usable weapon).
        /// </summary>
        private static readonly ConditionalWeakTable<EquipmentComponent, Equipment> EquipmentBeforeShield =
            new ConditionalWeakTable<EquipmentComponent, Equipment>();

        private static bool IsShield(Equipment equipment)
        {
            return equipment?.TacticalItemDef?.Abilities != null
                && equipment.TacticalItemDef.Abilities.Any(ability => ability is DeployShieldAbilityDef);
        }

        [HarmonyPatch(typeof(EquipmentComponent), nameof(EquipmentComponent.SetSelectedEquipment))]
        internal static class EquipmentComponent_SetSelectedEquipment_Patch
        {
            private static void Prefix(EquipmentComponent __instance, Equipment equipment)
            {
                try
                {
                    Equipment current = __instance.SelectedEquipment;

                    if (current == null || current == equipment || IsShield(current) || !IsShield(equipment))
                    {
                        return;
                    }

                    EquipmentBeforeShield.Remove(__instance);
                    EquipmentBeforeShield.Add(__instance, current);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        [HarmonyPatch]
        internal static class RetrieveShieldAbility_RetrieveShield_Patch
        {
            private static MethodBase TargetMethod()
            {
                // The compiler-generated iterator of RetrieveShieldAbility.RetrieveShield (<RetrieveShield>d__5).
                Type iterator = typeof(RetrieveShieldAbility).GetNestedTypes(BindingFlags.NonPublic)
                    .First(type => type.Name.StartsWith("<RetrieveShield>"));
                return AccessTools.Method(iterator, "MoveNext");
            }

            private static void Postfix(object __instance, bool __result)
            {
                try
                {
                    if (__result)
                    {
                        return;
                    }

                    RetrieveShieldAbility ability = Traverse.Create(__instance).Field("<>4__this").GetValue<RetrieveShieldAbility>();
                    TacticalActor actor = ability?.TacticalActor;
                    EquipmentComponent equipments = actor?.Equipments;

                    if (equipments == null || actor.IsDead || !IsShield(equipments.SelectedEquipment))
                    {
                        return;
                    }

                    Equipment restore = null;

                    if (EquipmentBeforeShield.TryGetValue(equipments, out Equipment before)
                        && before != null && before.IsUsable && equipments.Equipments.Contains(before))
                    {
                        restore = before;
                    }

                    if (restore == null)
                    {
                        restore = equipments.GetWeapons().FirstOrDefault(weapon => weapon != null && weapon.IsUsable);
                    }

                    if (restore == null)
                    {
                        return;
                    }

                    TFTVLogger.Always($"[ShieldDeployed] {actor.DisplayName} retrieved the shield still holding it; switching back to {restore.DisplayName}.");
                    equipments.SetSelectedEquipment(restore);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }
    }
}
