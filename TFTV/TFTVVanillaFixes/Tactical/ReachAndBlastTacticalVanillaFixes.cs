using Base.Levels;
using HarmonyLib;
using PhoenixPoint.Common.Entities.GameTags;
using PhoenixPoint.Common.Utils;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.Effects;
using PhoenixPoint.Tactical.Entities.Weapons;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Two long-standing tester complaints (#bug-reporting 2024-2026): melee that refuses an enemy standing right next
    /// to the attacker, and blasts that leave a target next to them untouched. Both come from single thin lines traced
    /// through level geometry.
    /// </summary>
    internal static class ReachAndBlastTacticalVanillaFixes
    {
        private static int GeometryMask => UnityLayers.BlockingAll.value;

        internal static bool BlockedByGeometry(Vector3 from, Vector3 to)
        {
            Vector3 delta = to - from;
            float length = delta.magnitude;

            if (length < 0.01f)
            {
                return false;
            }

            foreach (RaycastHit hit in Physics.RaycastAll(from, delta / length, length, GeometryMask, QueryTriggerInteraction.Ignore))
            {
                if (hit.collider != null && hit.collider.GetComponentInParent<TacticalActorBase>() == null)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Free around a corner: through one of the two tiles beside the straight line (same x as one end, same z as the
        /// other), both legs clear. Diagonal neighbours split by a wall column or the end of a wall reach each other
        /// through the open side tile; a corner closed on both sides does not let anything through.
        /// </summary>
        private static bool ClearAroundCorner(Vector3 from, Vector3 to)
        {
            float y = Mathf.Max(from.y, to.y);
            Vector3 first = new Vector3(to.x, y, from.z);
            Vector3 second = new Vector3(from.x, y, to.z);

            return (!BlockedByGeometry(from, first) && !BlockedByGeometry(first, to))
                || (!BlockedByGeometry(from, second) && !BlockedByGeometry(second, to));
        }

        // ---- Melee ----

        /// <summary>Farther than this, flat or up/down, the usual line-of-sight answer stands.</summary>
        private const float MeleeRetryHorizontal = 2.2f;
        private const float MeleeRetryVertical = 2f;
        private static readonly float[] AttackerHeights = { 0.5f, 1f, 1.5f };
        private static readonly float[] TargetHeights = { 0.15f, 0.45f, 0.9f, 1.4f };

        private static GameTagDef _meleeTag;

        private static bool IsMelee(TacticalAbility ability)
        {
            if (ability is BashAbility)
            {
                return true;
            }

            if (!(ability is ShootAbility))
            {
                return false;
            }

            if (_meleeTag == null)
            {
                _meleeTag = TFTVMain.Main.DefCache.GetDef<GameTagDef>("MeleeWeapon_TagDef");
            }

            Weapon weapon = ability.Source as Weapon ?? ability.SelectedEquipment as Weapon;
            return weapon?.WeaponDef != null && _meleeTag != null && weapon.WeaponDef.Tags.Contains(_meleeTag);
        }

        /// <summary>
        /// Vanilla allows a strike when a line from the attacker's eye reaches the target's centre or one of its aim
        /// points. Next to a small target, or across a stair step, a curb or a low fence, every one of those lines can
        /// clip the edge: "can't even melee a worm on stairs", a Fireworm that could not be struck from any side, an
        /// adjacent enemy behind a broken fence. For melee within reach, the strike is also allowed when any line between
        /// the two bodies, at a few heights, is free of level geometry. A wall between them still blocks all of them.
        /// </summary>
        private static void RetryMeleeReach(TacticalAbility ability, Vector3 attackerPosition, TacticalActorBase target, ref bool result)
        {
            try
            {
                if (result || target == null || ability == null || !IsMelee(ability))
                {
                    return;
                }

                Vector3 targetPosition = target.Pos;
                Vector3 flat = targetPosition - attackerPosition;
                float vertical = Mathf.Abs(flat.y);
                flat.y = 0f;

                if (flat.magnitude > MeleeRetryHorizontal || vertical > MeleeRetryVertical)
                {
                    return;
                }

                List<Vector3> targetPoints = TargetHeights.Select(h => targetPosition + Vector3.up * h).ToList();

                if (target is TacticalActor actor)
                {
                    targetPoints.AddRange(actor.GetAimPoints().Where(t => t != null).Select(t => t.position));
                }

                foreach (float height in AttackerHeights)
                {
                    Vector3 from = attackerPosition + Vector3.up * height;

                    foreach (Vector3 to in targetPoints)
                    {
                        if (!BlockedByGeometry(from, to))
                        {
                            result = true;
                            return;
                        }
                    }
                }

                // Diagonal past the end of a wall or a column (playtest 2026-11-29: a Fireworm one tile diagonally
                // from Liora, past the foot of the column between two arches).
                foreach (float height in AttackerHeights)
                {
                    Vector3 from = attackerPosition + Vector3.up * height;
                    Vector3 to = targetPosition + Vector3.up * Mathf.Min(height, TargetHeights[1]);

                    if (ClearAroundCorner(from, to))
                    {
                        result = true;
                        return;
                    }
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        [HarmonyPatch(typeof(TacticalAbility), "CheckVisibleLineBetweenActors")]
        internal static class TacticalAbility_CheckVisibleLineBetweenActors_MeleeReach_Patch
        {
            private static void Postfix(TacticalAbility __instance, Vector3 __1, TacticalActorBase __2, ref bool __result)
            {
                RetryMeleeReach(__instance, __1, __2, ref __result);
            }
        }

        [HarmonyPatch(typeof(BashAbility), "CheckVisibleLineBetweenActors")]
        internal static class BashAbility_CheckVisibleLineBetweenActors_MeleeReach_Patch
        {
            private static void Postfix(BashAbility __instance, Vector3 __1, TacticalActorBase __2, ref bool __result)
            {
                RetryMeleeReach(__instance, __1, __2, ref __result);
            }
        }

        /// <summary>
        /// Bash then keeps only body parts it can reach without "clipping through a wall": one straight line from the
        /// basher, at the lower of the two eye heights, to the part. Diagonally past a wall end or a column that line
        /// clips the corner, and the target is dropped ("There is no valid target"). The part is also kept when the
        /// line is clear a little higher, or around the corner through an open side tile.
        /// </summary>
        [HarmonyPatch(typeof(BashAbility), "IsClippingThroughWall")]
        internal static class BashAbility_IsClippingThroughWall_AroundCorner_Patch
        {
            private static void Postfix(Vector3 __0, Vector3 __1, ref bool __result)
            {
                try
                {
                    if (!__result)
                    {
                        return;
                    }

                    Vector3 flat = __1 - __0;
                    flat.y = 0f;

                    if (flat.magnitude > MeleeRetryHorizontal)
                    {
                        return;
                    }

                    if (!BlockedByGeometry(__0 + Vector3.up * 0.3f, __1) || !BlockedByGeometry(__0 + Vector3.up * 0.6f, __1) || ClearAroundCorner(__0, __1))
                    {
                        __result = false;
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        // ---- Blasts ----

        /// <summary>How far above the floor a blast that went off on it is traced from.</summary>
        private const float BlastLift = 0.25f;

        /// <summary>
        /// Each body part a blast reaches is damaged along a line from the blast centre to the part. Grenades, worm
        /// explosions and stomps go off at floor level, so to a low target (a worm, a crouched body part) the line runs
        /// along the floor and the slightest step, lip or seam takes the blast: "ever tried to grenade a worm which is
        /// like 5 cm above the targeted tile?", a Cyclops stomp that did no damage to worms. The line now starts a little
        /// above a floor the blast sits on. It is left alone when there is no floor just below (a wall or ceiling hit, a
        /// mid-air burst) or something just above.
        /// </summary>
        internal static Vector3 LiftedBlastOrigin(Vector3 origin)
        {
            try
            {
                Vector3 lifted = origin + Vector3.up * BlastLift;

                if (!Physics.Raycast(lifted, Vector3.down, BlastLift + 0.1f, GeometryMask, QueryTriggerInteraction.Ignore))
                {
                    return origin;
                }

                if (Physics.Raycast(origin + Vector3.up * 0.01f, Vector3.up, BlastLift, GeometryMask, QueryTriggerInteraction.Ignore))
                {
                    return origin;
                }

                return lifted;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return origin;
            }
        }

        internal static void SetLineFromLiftedOrigin(PhysicsCast cast, Vector3 start, Vector3 end)
        {
            cast.SetLine(LiftedBlastOrigin(start), end);
        }

        [HarmonyPatch(typeof(ExplosionEffect), nameof(ExplosionEffect.ApplyToSingleTarget))]
        internal static class ExplosionEffect_ApplyToSingleTarget_LiftedOrigin_Patch
        {
            private static readonly MethodInfo SetLine = AccessTools.Method(typeof(PhysicsCast), nameof(PhysicsCast.SetLine), new[] { typeof(Vector3), typeof(Vector3) });
            private static readonly MethodInfo Lifted = AccessTools.Method(typeof(ReachAndBlastTacticalVanillaFixes), nameof(SetLineFromLiftedOrigin));

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                int replaced = 0;

                foreach (CodeInstruction code in instructions)
                {
                    if ((code.opcode == OpCodes.Callvirt || code.opcode == OpCodes.Call) && code.operand as MethodInfo == SetLine)
                    {
                        code.opcode = OpCodes.Call;
                        code.operand = Lifted;
                        replaced++;
                    }

                    yield return code;
                }

                if (replaced != 1)
                {
                    TFTVLogger.Always($"[Blast] expected one blast line in ExplosionEffect.ApplyToSingleTarget, rewrote {replaced}");
                }
            }
        }
    }
}
