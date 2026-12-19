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
    /// A skinned corpse held by nothing (animator off, no active ragdoll) is put at the end of its death clip too when its
    /// skeleton still reaches 1.2 m or more above its feet (a dead NJ soldier stood like this, 2026-12-17); a lower one is
    /// only reported. TFTV.log: [DeadPose] for each.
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
        private static bool Pose(TacticalActor actor, GameObject target = null)
        {
            GameObject root = target != null ? target : actor.Animator.gameObject;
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
                    // The corpse stays where it is: a clip that moves the animator's own object (root motion) is undone there.
                    root.transform.localPosition = positions[0];
                    root.transform.localRotation = rotations[0];

                    // The meshes may be skinned to another copy of the skeleton (the ragdoll's): pose that copy too.
                    List<string> copies = new List<string>();

                    foreach (GameObject copy in target == null ? SkinRoots(actor) : new List<GameObject>())
                    {
                        Vector3 at = copy.transform.localPosition;
                        Quaternion turned = copy.transform.localRotation;
                        clip.SampleAnimation(copy, clip.length);
                        copy.transform.localPosition = at;
                        copy.transform.localRotation = turned;
                        copies.Add(Path(copy.transform, actor.transform));
                    }

                    TFTVLogger.Always($"[DeadPose] {actor.name}{(target != null ? $" ({Path(root.transform, null)})" : "")} posed at the end of {clip.name} (bones moved up to {moved:0.00} m" +
                        $"{(tried.Count > 0 ? "; no effect: " + string.Join(", ", tried) : "")}" +
                        $"{(copies.Count > 0 ? "; also the skeleton copies its meshes use: " + string.Join(", ", copies) : "")})");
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

        /// <summary>
        /// Skeleton copies outside the animator's object that the corpse's skinned meshes are bound to (a copy of the
        /// animator's object, found by name above each mesh's root bone). After a death the meshes can follow the ragdoll's
        /// copy of the rig, and posing the animator's own bones then changes nothing that is drawn.
        /// </summary>
        private static List<GameObject> SkinRoots(TacticalActor actor)
        {
            List<GameObject> roots = new List<GameObject>();
            Transform animatorRoot = actor.Animator != null ? actor.Animator.transform : null;

            if (animatorRoot == null)
            {
                return roots;
            }

            foreach (SkinnedMeshRenderer skin in actor.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                Transform bone = skin != null ? skin.rootBone : null;

                if (bone == null || bone.IsChildOf(animatorRoot))
                {
                    continue;
                }

                for (Transform t = bone; t != null; t = t.parent)
                {
                    if (t != animatorRoot && t.name == animatorRoot.name)
                    {
                        if (!roots.Contains(t.gameObject))
                        {
                            roots.Add(t.gameObject);
                        }

                        break;
                    }
                }
            }

            return roots;
        }

        private static string Path(Transform t, Transform stop)
        {
            List<string> names = new List<string>();

            for (; t != null && t != stop; t = t.parent)
            {
                names.Insert(0, t.name);
            }

            return string.Join("/", names);
        }

        /// <summary>Where the corpse's skinned meshes are bound: under the animator's object, or elsewhere (and where).</summary>
        private static string SkinReport(TacticalActor actor)
        {
            Transform animatorRoot = actor.Animator != null ? actor.Animator.transform : null;
            int under = 0, outside = 0, none = 0;
            HashSet<string> elsewhere = new HashSet<string>();

            foreach (SkinnedMeshRenderer skin in actor.GetComponentsInChildren<SkinnedMeshRenderer>(false))
            {
                Transform bone = skin.rootBone != null ? skin.rootBone : skin.bones?.FirstOrDefault(b => b != null);

                if (bone == null)
                {
                    none++;
                }
                else if (animatorRoot != null && bone.IsChildOf(animatorRoot))
                {
                    under++;
                }
                else
                {
                    outside++;
                    elsewhere.Add(bone.IsChildOf(actor.transform) ? Path(bone, actor.transform) : $"outside the actor: {bone.root.name}/../{bone.name}");
                }
            }

            return $"skinned meshes drawn: {under} on the animator's bones, {outside} elsewhere{(elsewhere.Count > 0 ? " (" + string.Join("; ", elsewhere.Take(4)) + ")" : "")}" +
                $"{(none > 0 ? $", {none} without bones" : "")}; drawn top {DrawnTop(actor):0.00} m";
        }

        private static IEnumerable<Transform> DrawnBones(TacticalActor actor)
        {
            return actor.GetComponentsInChildren<SkinnedMeshRenderer>(false)
                .Where(r => r != null && r.enabled)
                .SelectMany(r => r.bones ?? new Transform[0])
                .Where(b => b != null)
                .Distinct();
        }

        /// <summary>The drawn body's own height: highest drawn bone minus the lowest.</summary>
        private static float DrawnSpan(TacticalActor actor)
        {
            List<Transform> bones = DrawnBones(actor).ToList();
            return bones.Count == 0 ? 0f : bones.Max(b => b.position.y) - bones.Min(b => b.position.y);
        }

        /// <summary>
        /// Puts the posed body on the ground under the unit: its lowest drawn bone just above the unit's position, its
        /// middle over the unit's tile (a death clip throws the body about a metre, and a body killed off its tile, as on
        /// a ladder, would lie in the air).
        /// </summary>
        private static string Settle(TacticalActor actor)
        {
            List<Transform> bones = DrawnBones(actor).ToList();

            if (bones.Count == 0 || actor.Animator == null)
            {
                return "nothing to settle";
            }

            Vector3 middle = Vector3.zero;

            foreach (Transform b in bones)
            {
                middle += b.position;
            }

            middle /= bones.Count;
            float lowest = bones.Min(b => b.position.y);
            Vector3 shift = new Vector3(actor.Pos.x - middle.x, actor.Pos.y + 0.05f - lowest, actor.Pos.z - middle.z);
            actor.Animator.transform.position += shift;
            return $"moved {shift.magnitude:0.00} m ({shift.x:0.00}, {shift.y:0.00}, {shift.z:0.00}) onto its tile";
        }

        /// <summary>Where the drawn body is, relative to the unit's position: lowest and highest bones, head, animator object.</summary>
        private static string BoneReport(TacticalActor actor)
        {
            List<Transform> bones = DrawnBones(actor).ToList();

            if (bones.Count == 0)
            {
                return "no drawn bones";
            }

            Vector3 at = actor.Pos;
            Transform low = bones.OrderBy(b => b.position.y).First();
            Transform high = bones.OrderByDescending(b => b.position.y).First();
            Transform head = bones.FirstOrDefault(b => b.name == "Head");
            Transform anim = actor.Animator != null ? actor.Animator.transform : null;
            string Rel(Transform t) => t == null ? "-" : $"{t.name} {(t.position - at).ToString("0.00")}";

            return $"unit at {at}, lowest {Rel(low)}, highest {Rel(high)}, head {Rel(head)}, span {high.position.y - low.position.y:0.00} m; " +
                $"animator object {(anim != null ? $"{(anim.position - at).ToString("0.00")} turned {anim.rotation.eulerAngles.ToString("0")}" : "-")}, " +
                $"unit turned {actor.transform.rotation.eulerAngles.ToString("0")}";
        }

        private static readonly MethodInfo ColliderProxies = AccessTools.Method(typeof(PhoenixPoint.Tactical.Entities.Abilities.RagdollDieAbility), "SetupColliderProxies");

        /// <summary>The fall of RagdollDieAbility.Die, for a corpse loaded upright: ragdoll for 3.5 s, then colliders inactive.</summary>
        private static IEnumerator Drop(TacticalActor actor)
        {
            var die = actor.GetAbility<PhoenixPoint.Tactical.Entities.Abilities.RagdollDieAbility>();

            try
            {
                actor.AddonsManager.SetRagdollMode(PhoenixPoint.Common.Entities.Addons.CollidersRagdollActivationMode.Ragdoll);

                if (die != null)
                {
                    ColliderProxies?.Invoke(die, new object[] { true });
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                yield break;
            }

            float until = Time.realtimeSinceStartup + 3.5f;

            while (Time.realtimeSinceStartup < until)
            {
                yield return null;
            }

            try
            {
                if (actor == null)
                {
                    yield break;
                }

                actor.AddonsManager.SetRagdollMode(PhoenixPoint.Common.Entities.Addons.CollidersRagdollActivationMode.InactiveAll);
                actor.TacticalPerceptionBase?.RefreshCollidersMode();

                if (die != null)
                {
                    ColliderProxies?.Invoke(die, new object[] { false });
                }

                TFTVLogger.Always($"[DeadPose] {actor.name} after its ragdoll fall: {BoneReport(actor)}");
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        /// <summary>Three seconds later: whether the posed body stayed down (something could put the bones back).</summary>
        private static IEnumerator Recheck(TacticalActor actor)
        {
            float until = Time.realtimeSinceStartup + 3f;

            while (Time.realtimeSinceStartup < until)
            {
                yield return null;
            }

            if (actor != null)
            {
                RagdollDummy body = RagdollField?.GetValue(actor) as RagdollDummy;
                TFTVLogger.Always($"[DeadPose] {actor.name} 3 s after posing: {BoneReport(actor)}; animator {(actor.Animator != null && actor.Animator.enabled ? "on" : "off")}, " +
                    $"ragdoll {(body == null ? "none" : body.IsActive ? "active" : "off")}");
            }
        }

        private static float Top(IEnumerable<SkinnedMeshRenderer> skins)
        {
            float top = float.MinValue;

            foreach (SkinnedMeshRenderer skin in skins)
            {
                foreach (Transform bone in skin.bones ?? new Transform[0])
                {
                    if (bone != null)
                    {
                        top = Mathf.Max(top, bone.position.y);
                    }
                }
            }

            return top == float.MinValue ? 0f : top;
        }

        /// <summary>How far the corpse's drawn (skinned) meshes reach above its position, from the bones they follow.</summary>
        private static float DrawnTop(TacticalActor actor)
        {
            float top = float.MinValue;

            foreach (SkinnedMeshRenderer skin in actor.GetComponentsInChildren<SkinnedMeshRenderer>(false))
            {
                foreach (Transform bone in skin.bones ?? new Transform[0])
                {
                    if (bone != null)
                    {
                        top = Mathf.Max(top, bone.position.y);
                    }
                }
            }

            return top == float.MinValue ? 0f : top - actor.Pos.y;
        }

        /// <summary>A corpse whose skeleton reaches this far above its feet is standing (lying ones are about 0.5 m).</summary>
        private const float StandingAbove = 1.2f;

        /// <summary>A body held by nothing that is taller than this (toes to brows) isn't lying down.</summary>
        private const float UprightAbove = 0.7f;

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
            List<string> hiddenNames = new List<string>();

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
                        // Not drawn by its own meshes: the ragdoll's copy of the body may be what is drawn, standing when the
                        // ragdoll isn't running (a dead Madman stood after load while its own meshes were all off, 2026-12-17).
                        RagdollDummy dummy = RagdollField?.GetValue(actor) as RagdollDummy;
                        GameObject copy = dummy != null ? dummy.gameObject : null;
                        List<SkinnedMeshRenderer> copySkins = copy != null
                            ? copy.GetComponentsInChildren<SkinnedMeshRenderer>(false).Where(r => r != null && r.enabled).ToList()
                            : new List<SkinnedMeshRenderer>();
                        float copyTop = Top(copySkins) - actor.Pos.y;
                        string where = copy == null ? "no ragdoll copy"
                            : $"ragdoll copy {Path(copy.transform, null)}{(copy.transform.IsChildOf(actor.transform) ? " (inside the unit)" : "")}, {copySkins.Count} skinned meshes drawn, top {copyTop:0.00} m";

                        if (copySkins.Count > 0 && copyTop >= StandingAbove && actor.Animator != null)
                        {
                            Transform rig = copy.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == actor.Animator.gameObject.name) ?? copy.transform;

                            if (Pose(actor, rig.gameObject))
                            {
                                posed++;
                                TFTVLogger.Always($"[DeadPose] {actor.name} ({actor.DisplayName}): own meshes off, {where}; posed dead, now top {Top(copySkins) - actor.Pos.y:0.00} m");
                                continue;
                            }
                        }

                        hidden++;
                        int meshes = actor.GetComponentsInChildren<MeshRenderer>(false).Count(r => r != null && r.enabled);
                        hiddenNames.Add($"{actor.name} ({actor.DisplayName}, {meshes} plain meshes drawn, {where})");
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

                    // Held by nothing: its skeleton stays wherever it was left. A dead NJ soldier (Soldier_10, StoryNJ0, user's
                    // load of a tester's save, 2026-12-17) stood like this: skinned, animator off, not baked, ragdoll not
                    // active. Laid down with its death clip when it still stands; one already lying is left alone.
                    // The drawn meshes' bones, not every transform under the animator: a marker object high above the
                    // skeleton made a lying corpse (0.93 m) look 1.85 m tall.
                    // Measured as the body's own height (highest drawn bone minus lowest), not above its position: a Madman
                    // killed on a ladder that was blown up with him (StoryNJ0, 2026-12-17) kept his climbing pose against
                    // the wall below the wall top where his position is, only 0.93 m above it.
                    // The ladder Madman turned out kneeling on the wall top, 0.91 m from toes to brows (playtest 2026-12-17),
                    // so anything taller than a lying body is laid down.
                    float height = DrawnSpan(actor);

                    if (animator != null && height >= UprightAbove)
                    {
                        string before = BoneReport(actor);

                        // A soldier's death clip is only the stagger before the ragdoll takes over (HL_Death_AR left the
                        // ladder Madman 1.07 m tall), and the RagdollDummy is only for flinches (switching it on moved
                        // nothing, playtest 2026-12-17). Dropped the way RagdollDieAbility.Die does it: the body's colliders
                        // in ragdoll mode for 3.5 s, then all of them inactive again.
                        if (actor.AddonsManager != null)
                        {
                            posed++;
                            TFTVLogger.Always($"[DeadPose] {actor.name} ({actor.DisplayName}): corpse held by nothing stood {height:0.00} m tall; dropped as a ragdoll. Before: {before}");
                            TacticalActor fallen = actor;
                            Base.Core.GameUtl.CurrentLevel()?.GetComponent<PhoenixPoint.Tactical.Levels.TacticalLevelController>()?.StartCoroutine(Drop(fallen));
                            continue;
                        }

                        if (Pose(actor))
                        {
                            posed++;
                            string settled = Settle(actor);
                            TFTVLogger.Always($"[DeadPose] {actor.name} ({actor.DisplayName}): corpse held by nothing stood {height:0.00} m tall; posed dead, {settled}. " +
                                $"Before: {before}. After: {BoneReport(actor)}");
                            TacticalActor held = actor;
                            Base.Core.GameUtl.CurrentLevel()?.GetComponent<PhoenixPoint.Tactical.Levels.TacticalLevelController>()?.StartCoroutine(Recheck(held));
                        }
                        else
                        {
                            unknown.Add($"{actor.name} (skinned, animator off, standing {height:0.00} m, no death clip fits)");
                        }

                        continue;
                    }

                    unknown.Add($"{actor.name} (skinned, animator {(animator == null ? "none" : "off")}, not baked, no active ragdoll, {height:0.00} m tall: {BoneReport(actor)})");
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            TFTVLogger.Always($"[DeadPose] loaded corpses: {baked} baked, {ragdolls} ragdolls, {hidden} not drawn, {posed} posed now" +
                $"{(hiddenNames.Count > 0 ? "; not drawn: " + string.Join("; ", hiddenNames) : "")}" +
                $"{(unknown.Count > 0 ? "; left as they are: " + string.Join("; ", unknown) : "")}");
        }

    }
}
