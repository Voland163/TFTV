using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Vanilla bug: after loading a tactical save, dead Chirons stood in their idle pose.
    ///
    /// Most corpses are ragdolls, held by physics bodies. A Chiron has none: its corpse is the end of its death
    /// animation, and once its Animator is off the game bakes every skinned mesh of the corpse into one static mesh
    /// (DebrisChunks.UpdateHulks, a "__HULK__&lt;actor&gt;" object under the map's navigable root) and drops the skinned
    /// meshes. On load the corpse is registered for that bake as it enters play and baked on the next update, before
    /// anything plays the death again, so it was baked standing.
    ///
    /// Corpses without physics bodies that are already dead when they enter play (loaded) are now put at the last
    /// frame of their death animation right before the bake. Units that die during play are left to vanilla.
    /// Playtested 2026-11-30: two loaded dead Chirons lie down (baked corpse 1.6 m tall instead of 2-2.2 m).
    /// Posing at tactical start was too late: the bake had already run.
    /// </summary>
    internal static class DeadPoseOnLoadTacticalVanillaFixes
    {
        private static readonly HashSet<TacticalActor> DeadOnLoad = new HashSet<TacticalActor>();

        private static readonly FieldInfo HulksField = AccessTools.Field(typeof(DebrisChunks), "_doomedForHulk");
        private static readonly FieldInfo HulkerTransformField = AccessTools.Field(AccessTools.Inner(typeof(DebrisChunks), "Hulker"), "Transform");

        [HarmonyPatch(typeof(TacticalActorBase), "FinalizeEnterPlay")]
        internal static class TacticalActorBase_FinalizeEnterPlay_DeadPose_Patch
        {
            private static void Postfix(TacticalActorBase __instance)
            {
                try
                {
                    if (__instance is TacticalActor actor && actor.IsDead && actor.Animator != null
                        && actor.GetComponentsInChildren<Rigidbody>(true).Length == 0)
                    {
                        DeadOnLoad.RemoveWhere(a => a == null);
                        DeadOnLoad.Add(actor);
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        [HarmonyPatch(typeof(DebrisChunks), "UpdateHulks")]
        internal static class DebrisChunks_UpdateHulks_DeadPose_Patch
        {
            private static void Prefix()
            {
                if (DeadOnLoad.Count == 0)
                {
                    return;
                }

                try
                {
                    if (!(HulksField?.GetValue(null) is IList hulks) || HulkerTransformField == null)
                    {
                        return;
                    }

                    foreach (object hulker in hulks)
                    {
                        Transform t = HulkerTransformField.GetValue(hulker) as Transform;
                        TacticalActor actor = t != null ? t.GetComponent<TacticalActor>() : null;

                        // Vanilla bakes once the first Animator under the corpse is off; until then the corpse waits.
                        Animator gate = t != null ? t.GetComponentInChildren<Animator>() : null;

                        if (actor == null || !DeadOnLoad.Contains(actor) || actor.Animator == null || gate == null || gate.enabled)
                        {
                            continue;
                        }

                        DeadOnLoad.Remove(actor);
                        Pose(actor);
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        private static void Pose(TacticalActor actor)
        {
            AnimationClip death = actor.ActorAnimActions?.ActiveIdleClips?.Death;

            if (death == null)
            {
                TFTVLogger.Always($"[DeadPose] {actor.name}: no death animation to pose the corpse with");
                return;
            }

            death.SampleAnimation(actor.Animator.gameObject, death.length);
            TFTVLogger.Always($"[DeadPose] {actor.name} posed at the end of {death.name} before its corpse is baked");
        }
    }
}
