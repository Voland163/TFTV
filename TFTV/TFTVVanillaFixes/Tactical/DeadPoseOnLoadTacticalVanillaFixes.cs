using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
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
    ///
    /// The death clip is looked for in the active idle set, the animator's override of it, the idle sets of the unit's
    /// own animation definitions and their bases, and the animator's own death/die clips; the first one that moves the
    /// skeleton is used (an Acheron's active set at load named Chiron_death, which fits no Acheron bone; its own sets
    /// have Acheron_Death; playtested 2026-12-01).
    ///
    /// Any other kind of corpse: two seconds after a loaded mission starts, every unit that was dead on load and is still
    /// drawn is checked. Baked, ragdolled or not drawn is fine. One still held by a running animator, which shows
    /// whatever its animator plays (the idle, standing), is put at the end of its death clip and its animator stopped.
    /// A skinned corpse held by nothing is only reported. TFTV.log: [DeadPose] for each.
    /// </summary>
    internal static class DeadPoseOnLoadTacticalVanillaFixes
    {
        private static readonly HashSet<TacticalActor> DeadOnLoad = new HashSet<TacticalActor>();

        /// <summary>Every unit dead when it entered play (loaded), for the check after tactical start.</summary>
        private static readonly HashSet<TacticalActor> AllDeadOnLoad = new HashSet<TacticalActor>();

        private static readonly FieldInfo RagdollField = AccessTools.Field(typeof(TacticalActor), "_ragdollDummy");

        private static readonly FieldInfo HulksField = AccessTools.Field(typeof(DebrisChunks), "_doomedForHulk");
        private static readonly FieldInfo HulkerTransformField = AccessTools.Field(AccessTools.Inner(typeof(DebrisChunks), "Hulker"), "Transform");

        [HarmonyPatch(typeof(TacticalActorBase), "FinalizeEnterPlay")]
        internal static class TacticalActorBase_FinalizeEnterPlay_DeadPose_Patch
        {
            private static void Postfix(TacticalActorBase __instance)
            {
                try
                {
                    if (__instance is TacticalActor dead && dead.IsDead)
                    {
                        AllDeadOnLoad.RemoveWhere(a => a == null);
                        AllDeadOnLoad.Add(dead);
                    }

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

        /// <summary>A clip that moves no bone further than this did not fit the skeleton.</summary>
        private const float MinMove = 0.05f;

        /// <summary>
        /// The death clip of the unit's animation set first (ActiveIdleClips.Death), then any death/die clip of its own
        /// animator controller: an Acheron's set names Chiron_death, and a loaded dead Acheron still stood
        /// (playtest 2026-12-01). Then the Death clips of the idle sets in its own animation definitions. The first clip
        /// that moves the skeleton is kept; the pose is reset between tries.
        /// </summary>
        private static bool Pose(TacticalActor actor)
        {
            GameObject root = actor.Animator.gameObject;
            List<AnimationClip> candidates = new List<AnimationClip>();
            AnimationClip setDeath = actor.ActorAnimActions?.ActiveIdleClips?.Death;

            if (setDeath != null)
            {
                candidates.Add(setDeath);
            }

            RuntimeAnimatorController controller = actor.Animator.runtimeAnimatorController;

            if (controller is AnimatorOverrideController overrides && setDeath != null && overrides[setDeath] != null && overrides[setDeath] != setDeath)
            {
                candidates.Insert(0, overrides[setDeath]);
            }

            // The idle sets of its own animation definitions, then their bases: an Acheron's own sets (E_AcheronIdle,
            // E_Acheron_IdleParalysed) die with Acheron_Death, but at load its active set was an inherited Chiron one.
            var animActions = actor.ActorAnimActions;
            var defs = new List<PhoenixPoint.Tactical.Entities.Animations.TacActorAnimActionsDef>
            {
                animActions?.TacActorAnimActionsDefOverride,
                animActions?.TacActorAnimActionsDef
            };

            foreach (var top in defs)
            {
                for (var def = top; def != null; def = def.BaseAnimActions)
                {
                    if (def.AnimActions == null)
                    {
                        continue;
                    }

                    foreach (var idle in def.AnimActions.OfType<PhoenixPoint.Tactical.Entities.Animations.TacActorIdleAnimActionDef>())
                    {
                        if (idle.Death != null && !candidates.Contains(idle.Death))
                        {
                            candidates.Add(idle.Death);
                        }
                    }
                }
            }

            if (controller != null)
            {
                foreach (AnimationClip clip in controller.animationClips)
                {
                    if (clip != null && !candidates.Contains(clip)
                        && (clip.name.IndexOf("death", StringComparison.OrdinalIgnoreCase) >= 0 || clip.name.IndexOf("die", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        candidates.Add(clip);
                    }
                }
            }

            if (candidates.Count == 0)
            {
                TFTVLogger.Always($"[DeadPose] {actor.name}: no death animation to pose the corpse with");
                return false;
            }

            Transform[] bones = root.GetComponentsInChildren<Transform>(true);
            Vector3[] positions = new Vector3[bones.Length];
            Quaternion[] rotations = new Quaternion[bones.Length];
            Vector3[] world = new Vector3[bones.Length];

            for (int i = 0; i < bones.Length; i++)
            {
                positions[i] = bones[i].localPosition;
                rotations[i] = bones[i].localRotation;
                world[i] = bones[i].position;
            }

            List<string> tried = new List<string>();

            foreach (AnimationClip clip in candidates)
            {
                clip.SampleAnimation(root, clip.length);

                float moved = 0f;

                for (int i = 0; i < bones.Length; i++)
                {
                    moved = Mathf.Max(moved, Vector3.Distance(world[i], bones[i].position));
                }

                if (moved >= MinMove)
                {
                    TFTVLogger.Always($"[DeadPose] {actor.name} posed at the end of {clip.name} before its corpse is baked (bones moved up to {moved:0.00} m" +
                        $"{(tried.Count > 0 ? "; no effect: " + string.Join(", ", tried) : "")})");
                    return true;
                }

                tried.Add($"{clip.name} {moved:0.000} m");

                for (int i = 0; i < bones.Length; i++)
                {
                    bones[i].localPosition = positions[i];
                    bones[i].localRotation = rotations[i];
                }
            }

            TFTVLogger.Always($"[DeadPose] {actor.name}: no death clip moved its skeleton ({string.Join(", ", tried)}); animator on {root.name}, " +
                $"controller {(controller != null ? controller.name : "none")}, {bones.Length} transforms");
            return false;
        }

        /// <summary>Called at tactical start: checks the corpses of a loaded mission two seconds later.</summary>
        internal static void CheckCorpsesLater(MonoBehaviour host)
        {
            try
            {
                AllDeadOnLoad.RemoveWhere(a => a == null);

                if (AllDeadOnLoad.Count == 0 || host == null)
                {
                    return;
                }

                List<TacticalActor> corpses = AllDeadOnLoad.ToList();
                AllDeadOnLoad.Clear();
                host.StartCoroutine(CheckCorpses(corpses));
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        private static IEnumerator CheckCorpses(List<TacticalActor> corpses)
        {
            float until = Time.realtimeSinceStartup + 2f;

            while (Time.realtimeSinceStartup < until)
            {
                yield return null;
            }

            int baked = 0, ragdolls = 0, hidden = 0, posed = 0;
            List<string> unknown = new List<string>();

            foreach (TacticalActor actor in corpses)
            {
                try
                {
                    if (actor == null || !actor.IsDead)
                    {
                        continue;
                    }

                    if (GameObject.Find("__HULK__" + actor.name) != null)
                    {
                        baked++;
                        continue;
                    }

                    if (RagdollField?.GetValue(actor) is RagdollDummy ragdoll && ragdoll != null && ragdoll.IsActive)
                    {
                        ragdolls++;
                        continue;
                    }

                    bool drawn = actor.GetComponentsInChildren<SkinnedMeshRenderer>(false).Any(r => r != null && r.enabled && r.gameObject.activeInHierarchy);

                    if (!drawn)
                    {
                        hidden++;
                        continue;
                    }

                    Animator animator = actor.Animator;

                    if (animator != null && animator.isActiveAndEnabled)
                    {
                        string state = $"animator was on (state {animator.GetCurrentAnimatorStateInfo(0).shortNameHash})";

                        if (Pose(actor))
                        {
                            animator.enabled = false;
                            posed++;
                            TFTVLogger.Always($"[DeadPose] {actor.name}: corpse held by its running animator, not baked or ragdolled; posed dead and its animator stopped ({state})");
                        }
                        else
                        {
                            unknown.Add($"{actor.name} ({state}, no death clip fits)");
                        }

                        continue;
                    }

                    unknown.Add($"{actor.name} (skinned, animator {(animator == null ? "none" : "off")}, not baked, no active ragdoll)");
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            TFTVLogger.Always($"[DeadPose] loaded corpses: {baked} baked, {ragdolls} ragdolls, {hidden} not drawn, {posed} posed now" +
                $"{(unknown.Count > 0 ? "; left as they are: " + string.Join("; ", unknown) : "")}");
        }
    }
}
