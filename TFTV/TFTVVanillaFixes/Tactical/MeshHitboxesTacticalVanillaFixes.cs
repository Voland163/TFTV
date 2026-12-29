using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Entities.Weapons;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Vanilla: units are hit-tested with simple capsules and boxes along their skeleton, not with the body the player
    /// sees, and across the 31 unit types checked by hand (2026-12-15/16) about three in four body parts were off: too
    /// small (shots through the drawn body miss), too big (shots at empty space hit) or both.
    ///
    /// So every body part and held item of every unit gets mesh colliders of the exact shape of its drawn meshes, and its
    /// vanilla hit colliders are shrunk to nothing while those are on. Until 2026-12-28 only with the idle freeze on
    /// (Tactical Tempo, FreezeIdleWhileAiming), for fear of the cost of moving targets. Measured then on three maps: the
    /// same frame times either way (the game slows free aim to 1 % speed), but for one frame of 8-50 ms on first turning
    /// to a group, which the freeze's pre-build hid and AimBudgetMs now spreads out. Capes, coats and the like
    /// (<see cref="IsCosmetic"/>) get no mesh collider.
    ///
    /// Each skinned mesh is baked from its current pose, each rigid mesh uses its own mesh. Every collider sits under
    /// one of that part's own vanilla hit colliders (named EXT_TargetCollider, layer Characters), so a hit on it counts
    /// on that body part. Baking costs about 0.7 ms per mesh, so it is done only where a shot can go and only when the
    /// pose changed (any bone turned more than 0.5 degrees or moved 5 mm): for units near the free-aim reticle ray (at
    /// most every 0.25 s, looser, see LooseRotationTolerance), near the line of a damage prediction (0.25 s), and near the line of each bullet right before
    /// it is fired (0.05 s). The shooter is never baked for its own shot. A unit's boxes go when it dies.
    ///
    /// TFTV.log: [MeshHitbox], [MeshHitbox cost] (per turn and per mission). Ctrl+Shift+F10 marks what is under the
    /// reticle (MeshHitboxMarks.cs), Ctrl+Shift+F11 draws the boxes in magenta.
    /// </summary>
    internal static partial class MeshHitboxesTacticalVanillaFixes
    {
        private const string HitColliderName = "EXT_TargetCollider";
        private const float RotationTolerance = 0.5f;
        private const float PositionTolerance = 0.005f;

        /// <summary>
        /// Free aim and damage previews only need the reticle to land on the right part, and Guardians, the Cyclops
        /// above all, sway in their idle pose all the time: with the shot tolerances every Hoplite near the reticle was
        /// rebuilt (about 9 ms) every 0.15 s and the Cyclops legs (shape written in their stretched host's space) were
        /// re-cooked every frame, and free aim felt sluggish (playtest 2026-12-18). Those callers now redo a box only
        /// for a bigger change; the bake right before a shot keeps the tight tolerances, so hits stay exact.
        /// </summary>
        private const float LooseRotationTolerance = 2f;
        private const float LoosePositionTolerance = 0.02f;
        private const float LooseHostTolerance = 0.01f;
        private static bool _loose;
        private const float SlowBakeMs = 8f;
        private const int MaxFitLogs = 12;
        private const int MaxSlowBakeLogs = 20;
        private const int MaxProblemLogs = 30;

        private sealed class Piece
        {
            public Renderer Renderer;
            public SkinnedMeshRenderer Skinned;
            public TacticalItem Item;
            public Collider Host;
            public List<Collider> Hosts;
            public MeshCollider Collider;
            public Mesh Mesh;

            /// <summary>All sub-meshes' triangles in one list, for skinned meshes with more than one (see Bake).</summary>
            public int[] Merged;
            public Quaternion[] LastRotations;
            public Vector3[] LastPositions;
            public bool Replace;

            /// <summary>For replaced parts: every vanilla hit collider of the part, hosts and the rest (see VanillaOf).</summary>
            public List<Collider> Vanilla;

            /// <summary>Set while the shape is written in a stretched host's own space (see FitSkinned).</summary>
            public bool Skewed;
            public Vector3[] Baked;
            public Matrix4x4 LastToHost;

            /// <summary>A rigid mesh's copy written in a stretched host's space (see FitRigid).</summary>
            public Mesh Moved;

            /// <summary>Listed decorations on a mesh that can't be read: found on the first bake (see Decorations).</summary>
            public bool DecorationsPending;

            /// <summary>Body mode (see MeshHitboxBodyMode): a piece of the standard body standing in for the slot's armour.</summary>
            public bool Body;

            /// <summary>Body mode: an armour mesh of a slot that has the standard body, not used while body mode is on.</summary>
            public bool Covered;

            /// <summary>A capsule of the standard body: a fixed shape riding on its host, never baked.</summary>
            public bool Capsule;
            public string CapsuleName;

            /// <summary>The bone a standard body capsule rides on (its shape, in Baked, is in this bone's space).</summary>
            public Transform Bone;

            /// <summary>Why the box is off, for the log (see ReportLost).</summary>
            public string Why;

            /// <summary>The shape last given to the collider.</summary>
            public Mesh Given;

            /// <summary>Switched on by the last bake.</summary>
            public bool LeftOn;

            /// <summary>Only used by the standard body (its capsules, and the hands cut from the glove meshes).</summary>
            public bool StandardOnly;
        }

        private sealed class Hitbox
        {
            public TacticalActor Actor;
            public readonly List<Piece> Pieces = new List<Piece>();
            public float LastBake = -100f;

            /// <summary>What the last rebuild in free aim took (see AimBudgetMs).</summary>
            public double LastAimMs;
            public float Radius = 2f;
            public bool ReportedOff;
        }

        private static readonly Dictionary<TacticalActor, Hitbox> Hitboxes = new Dictionary<TacticalActor, Hitbox>();

        /// <summary>The mission the boxes were set up for.</summary>
        private static PhoenixPoint.Tactical.Levels.TacticalLevelController _level;

        /// <summary>A new mission (another level controller) starts afresh, its costs too.</summary>
        private static void StartMissionOf(TacticalActorBase actor)
        {
            PhoenixPoint.Tactical.Levels.TacticalLevelController level = actor?.TacticalLevel;

            if (level != null && level != _level)
            {
                _level = level;
                UserOff = false;
                Hitboxes.Clear();
                DecorationVertices.Clear();
                Shrunk.Clear();
                HiddenMeshes.Clear();
                GameShapes.Clear();
                Costs.Clear();
                MissionCosts.Clear();
                _setupMs = 0;
                _setupUnits = 0;
                _setupMeshes = 0;
                AimBoxesPending = false;
                bool freeze = TFTV.TFTVTacticalTempo.TacticalTempoMain.Settings?.FreezeIdleWhileAiming == true;
                TFTVLogger.Always($"[MeshHitbox] every body part gets a mesh hit box in this mission (idle freeze {(freeze ? "on" : "off")})");
            }
        }

        /// <summary>
        /// Capes, coats and other loose cloth: cosmetic, a shot through them should not count (user, 2026-12-15/16).
        /// Matched on the drawn mesh's name ("scape" excluded); what is skipped is logged once per mesh name.
        /// </summary>
        private static readonly Regex CosmeticName = new Regex("(?<!s)cape|cloak|coat|poncho|robe|scarf|tabard|mantle|shawl|skirt",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// The bones the game swings with DynamicBone (each component's m_Root and everything under it, less its
        /// m_Exclusions): skirt strips, cords, hoods and other loose cloth that only follows the body. Triangles drawn
        /// on them are left out of the hit boxes (user, 2026-12-20: Anu priest cords, sniper skirts and hoods).
        /// </summary>
        private static HashSet<Transform> DanglingBones(TacticalActor actor)
        {
            HashSet<Transform> bones = new HashSet<Transform>();

            foreach (DynamicBone dynamic in actor.GetComponentsInChildren<DynamicBone>(true))
            {
                if (dynamic?.m_Root == null)
                {
                    continue;
                }

                HashSet<Transform> excluded = new HashSet<Transform>();

                foreach (Transform exclusion in dynamic.m_Exclusions ?? new List<Transform>())
                {
                    if (exclusion != null)
                    {
                        excluded.UnionWith(exclusion.GetComponentsInChildren<Transform>(true));
                    }
                }

                bones.UnionWith(dynamic.m_Root.GetComponentsInChildren<Transform>(true).Where(t => !excluded.Contains(t)));
            }

            return bones;
        }

        /// <summary>
        /// The mesh's triangles (all sub-meshes) less those whose three corners mostly follow dangling bones, or null when
        /// none hang on them. An empty array means the whole mesh dangles.
        /// </summary>
        private static int[] TrianglesOffDanglingBones(SkinnedMeshRenderer skinned, HashSet<Transform> dangling, out int total)
        {
            total = 0;
            Mesh shared = skinned.sharedMesh;
            Transform[] bones = skinned.bones;

            if (dangling.Count == 0 || shared == null || bones == null || !shared.isReadable)
            {
                return null;
            }

            bool[] loose = bones.Select(b => b != null && dangling.Contains(b)).ToArray();

            if (!loose.Any(l => l))
            {
                return null;
            }

            BoneWeight[] weights = shared.boneWeights;

            if (weights.Length != shared.vertexCount)
            {
                return null;
            }

            bool[] hangs = new bool[weights.Length];

            for (int v = 0; v < weights.Length; v++)
            {
                BoneWeight w = weights[v];
                float share = (Loose(loose, w.boneIndex0) ? w.weight0 : 0f) + (Loose(loose, w.boneIndex1) ? w.weight1 : 0f)
                    + (Loose(loose, w.boneIndex2) ? w.weight2 : 0f) + (Loose(loose, w.boneIndex3) ? w.weight3 : 0f);
                hangs[v] = share >= 0.5f;
            }

            List<int> kept = new List<int>();

            for (int s = 0; s < shared.subMeshCount; s++)
            {
                int[] triangles = shared.GetTriangles(s);
                total += triangles.Length / 3;

                for (int t = 0; t + 2 < triangles.Length; t += 3)
                {
                    if (!(hangs[triangles[t]] && hangs[triangles[t + 1]] && hangs[triangles[t + 2]]))
                    {
                        kept.Add(triangles[t]);
                        kept.Add(triangles[t + 1]);
                        kept.Add(triangles[t + 2]);
                    }
                }
            }

            return kept.Count / 3 == total ? null : kept.ToArray();
        }

        private static bool Loose(bool[] loose, int index) => index >= 0 && index < loose.Length && loose[index];

        private static bool IsCosmetic(Renderer r) =>
            CosmeticName.IsMatch(r.name) || r is SkinnedMeshRenderer s && s.sharedMesh != null && CosmeticName.IsMatch(s.sharedMesh.name);

        /// <summary>Vanilla colliders shrunk while the part's mesh hit box is on, with what to put back.</summary>
        private static readonly Dictionary<Collider, Action> Shrunk = new Dictionary<Collider, Action>();

        /// <summary>The size each of those had before, in its own space.</summary>
        private static readonly Dictionary<Collider, Bounds> GameShapes = new Dictionary<Collider, Bounds>();

        /// <summary>
        /// For whoever wants the game's own hit box and not what is left of it. The AI's hit chance measured the shrunk ones, so
        /// that all of a unit was a point (playtest 2026-12-25).
        /// </summary>
        internal static bool TryGameShape(Collider c, out Bounds shape)
        {
            shape = default;
            return c != null && Shrunk.ContainsKey(c) && GameShapes.TryGetValue(c, out shape);
        }

        private static void ShrinkVanilla(Collider c)
        {
            if (c == null || Shrunk.ContainsKey(c))
            {
                return;
            }

            switch (c)
            {
                case CapsuleCollider capsule:
                    float radius = capsule.radius, height = capsule.height;
                    Vector3 across = Vector3.one * radius * 2f;
                    across[capsule.direction] = Mathf.Max(radius * 2f, height);
                    GameShapes[c] = new Bounds(capsule.center, across);
                    Shrunk[c] = () => { capsule.radius = radius; capsule.height = height; };
                    break;
                case BoxCollider box:
                    Vector3 size = box.size;
                    GameShapes[c] = new Bounds(box.center, size);
                    Shrunk[c] = () => box.size = size;
                    break;
                case SphereCollider sphere:
                    float sphereRadius = sphere.radius;
                    GameShapes[c] = new Bounds(sphere.center, Vector3.one * sphereRadius * 2f);
                    Shrunk[c] = () => sphere.radius = sphereRadius;
                    break;
                case MeshCollider mesh:
                    Mesh shared = mesh.sharedMesh;

                    if (shared != null)
                    {
                        GameShapes[c] = shared.bounds;
                    }

                    if (IsOnDummy(mesh))
                    {
                        int layer = mesh.gameObject.layer;
                        HiddenMeshes.Add(mesh);
                        Shrunk[c] = () => mesh.gameObject.layer = layer;
                    }
                    else
                    {
                        Shrunk[c] = () => mesh.sharedMesh = shared;
                    }

                    break;
            }

            Empty(c);
        }

        private static void Empty(Collider c)
        {
            switch (c)
            {
                case CapsuleCollider capsule:
                    capsule.radius = 0.001f;
                    capsule.height = 0.002f;
                    break;
                case BoxCollider box:
                    box.size = Vector3.one * 0.001f;
                    break;
                case SphereCollider sphere:
                    sphere.radius = 0.001f;
                    break;
                case MeshCollider mesh when HiddenMeshes.Contains(mesh):
                    mesh.gameObject.layer = HiddenLayer;
                    break;
                case MeshCollider mesh:
                    mesh.sharedMesh = null;
                    break;
            }
        }

        private static void RestoreVanilla(IEnumerable<Collider> colliders)
        {
            foreach (Collider c in colliders)
            {
                if (c != null && Shrunk.TryGetValue(c, out Action restore))
                {
                    restore();
                    Shrunk.Remove(c);
                    HiddenMeshes.Remove(c as MeshCollider);
                }
            }
        }

        private static readonly HashSet<string> Reported = new HashSet<string>();
        private static int _fitLogs;
        private static int _slowBakeLogs;

        private static int CharactersLayer => PhoenixPoint.Common.Utils.UnityLayers.Characters.Mask;

        /// <summary>A unit's name for the log; DisplayName throws for some units (Blathergut's haven defence, 2026-12-12).</summary>
        private static string NameOf(TacticalActorBase actor)
        {
            if (actor == null)
            {
                return "nobody";
            }

            try
            {
                return actor.DisplayName;
            }
            catch
            {
                return actor.name;
            }
        }

        private static void Problem(string key, string message)
        {
            if (Reported.Count < MaxProblemLogs && Reported.Add(key))
            {
                TFTVLogger.Always("[MeshHitbox] " + message);
            }
        }

        private static bool IsOn(Component c)
        {
            if (c == null || !c.gameObject.activeInHierarchy)
            {
                return false;
            }

            return c is Collider col ? col.enabled : !(c is Renderer r) || r.enabled;
        }

        /// <summary>
        /// The part's own vanilla hit colliders, all sets of them (on or off). Gathered once per part: looking them up at
        /// every bake walked the whole unit and cost 10-28 ms a bake on a Siren whose colliders were off (v1.1.4.39,
        /// Blathergut 2026-12-13).
        /// </summary>
        private static List<Collider> HostCandidates(TacticalItem item)
        {
            // A part's hit colliders sit on objects named "#<bone>_Addon => <its def>" under the unit's bones (seen in
            // the heavy berserker dump); those are taken first. Failing that, colliders on the part's own transforms.
            string defName = item.ItemDef?.name;
            IEnumerable<Collider> candidates = item.TacticalActor != null && !string.IsNullOrEmpty(defName)
                ? item.TacticalActor.GetComponentsInChildren<Collider>(true)
                    .Where(c => c != null && c.transform.parent != null && c.transform.parent.name.EndsWith("=> " + defName))
                : Enumerable.Empty<Collider>();

            if (!candidates.Any(c => c.name == HitColliderName))
            {
                candidates = (item.OwnedTransforms ?? Enumerable.Empty<Transform>())
                    .Where(t => t != null)
                    .SelectMany(t => t.GetComponents<Collider>());
            }

            return candidates
                .Where(c => c != null && c.name == HitColliderName && ((1 << c.gameObject.layer) & CharactersLayer) != 0
                    && c.GetComponent<Marker>() == null)
                .ToList();
        }

        /// <summary>
        /// All vanilla hit colliders of a replaced part: its hosts plus hit colliders under the part's own transforms.
        /// The Scylla heavy legs also have convex hit colliders under an "ALN_Queen_*_Leg_Heavy_Ready" object, not
        /// under a "#bone_Addon => def" one, and those reached into empty space (2026-12-15).
        /// </summary>
        private static List<Collider> VanillaOf(TacticalItem item, List<Collider> hosts)
        {
            List<Collider> all = new List<Collider>(hosts ?? new List<Collider>());
            string defName = item.ItemDef?.name;

            // Every hit collider of the part, the extra ones too: the leg armour's groin capsules "EXT_TargetColliderZ" on
            // the Root bone copy stayed on beside the mesh hit box and made the groin bigger than it (2026-12-21).
            Func<Collider, bool> hit = c => c != null && c.name.StartsWith(HitColliderName, StringComparison.Ordinal)
                && ((1 << c.gameObject.layer) & CharactersLayer) != 0 && c.GetComponent<Marker>() == null;

            if (item.TacticalActor != null && !string.IsNullOrEmpty(defName))
            {
                all.AddRange(item.TacticalActor.GetComponentsInChildren<Collider>(true)
                    .Where(c => hit(c) && c.transform.parent != null && c.transform.parent.name.EndsWith("=> " + defName)));
            }

            foreach (Transform t in (item.OwnedTransforms ?? Enumerable.Empty<Transform>()).Where(t => t != null))
            {
                all.AddRange(t.GetComponentsInChildren<Collider>(true).Where(hit));
            }

            all = all.Distinct().ToList();

            return all;
        }

        /// <summary>
        /// The part's own vanilla hit collider that is on, else any of them. Hosts scaled the same on every axis come
        /// first, largest first: the mesh box hangs under its host, and a host stretched unevenly (the Scylla gun arms'
        /// elbow capsules, about 1 x 1.5 x 0.8) skews a rotated child in a way its own scale can't undo (2026-12-15).
        /// </summary>
        private static Collider PickHost(List<Collider> hosts)
        {
            Collider best = null;
            float bestSize = -1f;
            bool bestEven = false;
            Collider fallback = null;

            if (hosts != null)
            {
                foreach (Collider c in hosts)
                {
                    if (c == null)
                    {
                        continue;
                    }

                    if (fallback == null)
                    {
                        fallback = c;
                    }

                    if (IsOn(c))
                    {
                        float size = c is MeshCollider m && HiddenMeshes.Contains(m) ? 0f : c.bounds.size.sqrMagnitude;
                        bool even = IsEvenlyScaled(c.transform);

                        if (even && !bestEven || even == bestEven && size > bestSize)
                        {
                            bestSize = size;
                            bestEven = even;
                            best = c;
                        }
                    }
                }
            }

            return best ?? fallback;
        }

        private static bool IsEvenlyScaled(Transform t)
        {
            Vector3 s = t.lossyScale;
            float min = Mathf.Min(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));
            float max = Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));
            return min > 0.0001f && max / min < 1.02f;
        }

        /// <summary>Tags the colliders this class adds, so they are never taken for a vanilla host.</summary>
        private sealed class Marker : MonoBehaviour
        {
        }

        private static void Create(TacticalActor actor)
        {
            if (actor == null)
            {
                return;
            }

            StartMissionOf(actor);

            if (Hitboxes.ContainsKey(actor) || actor.BodyState == null)
            {
                return;
            }

            Stopwatch watch = Stopwatch.StartNew();
            Hitbox hitbox = new Hitbox { Actor = actor };

            // GetAllBodyparts lists BodyPartAspects, not items. The first general build cast them to items, found
            // none, and never made a hit box (v1.1.4.38, Blathergut's log had no [MeshHitbox] line at all).
            // Body parts, and held weapons and other equipment (Marduk's Fist, 2026-12-15).
            List<TacticalItem> items = actor.BodyState.GetAllBodyparts()
                .Where(a => a?.OwnerItem != null)
                .Select(a => a.OwnerItem)
                .Concat(actor.Equipments?.Equipments?.Cast<TacticalItem>() ?? Enumerable.Empty<TacticalItem>())
                .Where(i => i != null)
                .Distinct()
                .ToList();

            HashSet<Transform> dangling = DanglingBones(actor);
            List<string> coverage = new List<string>();

            if (items.Count == 0 && !Reported.Contains("noparts"))
            {
                Problem("noparts", $"{NameOf(actor)}: no body parts listed, no mesh hit box");
            }

            foreach (TacticalItem item in items)
            {
                if (item?.VisualRoot == null || item.ItemDef == null)
                {
                    continue;
                }

                List<Renderer> renderers = item.VisualRoot.GetComponentsInChildren<Renderer>(true)
                    .Where(r => r is SkinnedMeshRenderer s ? s.sharedMesh != null : r is MeshRenderer && r.GetComponent<MeshFilter>()?.sharedMesh != null)
                    .ToList();

                foreach (Renderer cosmetic in renderers.Where(IsCosmetic))
                {
                    if (Reported.Add("cosmetic " + cosmetic.name))
                    {
                        TFTVLogger.Always($"[MeshHitbox] {item.ItemDef.name} {cosmetic.name}: cape or coat, no mesh hit box (seen on {NameOf(actor)})");
                    }
                }

                renderers.RemoveAll(IsCosmetic);

                if (renderers.Count > 0)
                {
                    AddPieces(hitbox, item, renderers, dangling);
                }
            }

            coverage.AddRange(AddStandardBody(hitbox, actor));

            if (coverage.Count > 0 && Reported.Add("body " + NameOf(actor)))
            {
                TFTVLogger.Always($"[MeshHitbox body] {NameOf(actor)}: {string.Join(" | ", coverage)}");
            }

            if (hitbox.Pieces.Count > 0)
            {
                Hitboxes[actor] = hitbox;
            }

            TryCaptureStandardBody(actor);

            watch.Stop();
            _setupMs += watch.Elapsed.TotalMilliseconds;
            _setupUnits++;
            _setupMeshes += hitbox.Pieces.Count;
        }

        private static void AddPieces(Hitbox hitbox, TacticalItem item, List<Renderer> renderers, HashSet<Transform> dangling)
        {
            List<Collider> hosts = HostCandidates(item);
            Collider host = PickHost(hosts);

            if (host == null)
            {
                Problem("nohost " + item.ItemDef.name, $"{NameOf(hitbox.Actor)} {item.ItemDef.name}: no hit collider of its own, its meshes keep the vanilla hit box");
                return;
            }

            List<Collider> vanilla = VanillaOf(item, hosts);

            foreach (Renderer renderer in renderers)
            {
                SkinnedMeshRenderer skinned = renderer as SkinnedMeshRenderer;
                Mesh mesh;
                int[] kept = null;

                if (skinned != null)
                {
                    kept = TrianglesOffDanglingBones(skinned, dangling, out int total);

                    if (kept != null && Reported.Add("dangling " + renderer.name))
                    {
                        TFTVLogger.Always($"[MeshHitbox] {item.ItemDef.name} {renderer.name}: {total - kept.Length / 3} of {total} triangles hang on " +
                            $"swinging bones (loose cloth), left out of its hit box (seen on {NameOf(hitbox.Actor)})");
                    }

                    kept = TrianglesOffDecorations(skinned, skinned.sharedMesh, kept, item.ItemDef.name, NameOf(hitbox.Actor)) ?? kept;

                    if (kept != null && kept.Length == 0)
                    {
                        continue;
                    }

                    mesh = new Mesh { name = renderer.name + "_TFTVHitbox" };
                }
                else
                {
                    mesh = renderer.GetComponent<MeshFilter>().sharedMesh;

                    if (!mesh.isReadable)
                    {
                        Problem("unreadable " + mesh.name, $"{NameOf(hitbox.Actor)} {item.ItemDef.name}: mesh {mesh.name} can't be read, it keeps the vanilla hit box");
                        continue;
                    }
                }

                GameObject go = new GameObject(HitColliderName) { layer = host.gameObject.layer };
                go.AddComponent<Marker>();
                go.transform.SetParent(host.transform, false);
                MeshCollider collider = go.AddComponent<MeshCollider>();
                collider.convex = false;
                collider.enabled = false;

                hitbox.Pieces.Add(new Piece { Renderer = renderer, Skinned = skinned, Item = item, Host = host, Hosts = hosts, Collider = collider, Mesh = mesh,
                    Replace = true, Vanilla = vanilla, Merged = kept,
                    DecorationsPending = skinned != null && !skinned.sharedMesh.isReadable && IsListed(skinned) });
            }
        }

        /// <summary>
        /// Whether the drawn shape changed since the last bake: each bone against the renderer (what BakeMesh's shape is
        /// relative to), not against its parent bone. Parent-relative missed the Scylla smasher blade, whose few bones
        /// keep their angles while the arm bones above them (not in its list) sway it: the box kept an old shape and the
        /// teeth slid off it, gaps counting and teeth not (2026-12-15).
        /// </summary>
        private static bool PoseChanged(Piece piece)
        {
            Transform[] bones = piece.Skinned.bones;
            Transform r = piece.Renderer.transform;
            Quaternion inverse = Quaternion.Inverse(r.rotation);

            if (piece.LastRotations == null || piece.LastRotations.Length != bones.Length)
            {
                return true;
            }

            for (int i = 0; i < bones.Length; i++)
            {
                Transform bone = bones[i];

                if (bone == null)
                {
                    continue;
                }

                float rotation = _loose ? LooseRotationTolerance : RotationTolerance;
                float position = _loose ? LoosePositionTolerance : PositionTolerance;

                if (Quaternion.Angle(inverse * bone.rotation, piece.LastRotations[i]) > rotation
                    || (r.InverseTransformPoint(bone.position) - piece.LastPositions[i]).sqrMagnitude > position * position)
                {
                    return true;
                }
            }

            return false;
        }

        private static void RememberPose(Piece piece)
        {
            Transform[] bones = piece.Skinned.bones;
            Transform r = piece.Renderer.transform;
            Quaternion inverse = Quaternion.Inverse(r.rotation);
            piece.LastRotations = new Quaternion[bones.Length];
            piece.LastPositions = new Vector3[bones.Length];

            for (int i = 0; i < bones.Length; i++)
            {
                if (bones[i] != null)
                {
                    piece.LastRotations[i] = inverse * bones[i].rotation;
                    piece.LastPositions[i] = r.InverseTransformPoint(bones[i].position);
                }
            }
        }

        /// <summary>
        /// Puts every sub-mesh's triangles into one, so the hit box has the whole drawn shape. The Achlys Champion's
        /// carapace, leg pads and front tubes are extra sub-meshes over the plain Acheron body: its boxes, drawn on screen,
        /// had the plain Acheron's shape and the front tubes never registered (2026-12-15). The triangles don't change
        /// with the pose, so the merged list is made once.
        /// </summary>
        private static void MergeSubMeshes(Piece piece)
        {
            Mesh mesh = piece.Mesh;

            // Merged is set up front when loose-cloth triangles were taken out (see TrianglesOffDanglingBones).
            if (mesh.subMeshCount <= 1 && piece.Merged == null)
            {
                return;
            }

            if (piece.Merged == null)
            {
                List<int> all = new List<int>();

                for (int i = 0; i < mesh.subMeshCount; i++)
                {
                    all.AddRange(mesh.GetTriangles(i));
                }

                piece.Merged = all.ToArray();

                if (Reported.Add("merge " + piece.Renderer.name))
                    TFTVLogger.Always($"[MeshHitbox] {NameOf(piece.Item?.TacticalActor)} {piece.Renderer.name}: {mesh.subMeshCount} sub-meshes merged into one hit box " +
                    $"({piece.Merged.Length / 3} triangles, the first had {mesh.GetTriangles(0).Length / 3})");
            }

            mesh.subMeshCount = 1;
            mesh.SetTriangles(piece.Merged, 0, false);
        }

        private static void PlaceOnRenderer(Piece piece, bool withScale)
        {
            Transform t = piece.Collider.transform;
            Transform r = piece.Renderer.transform;
            t.SetPositionAndRotation(r.position, r.rotation);
            Vector3 parentScale = t.parent != null ? t.parent.lossyScale : Vector3.one;
            Vector3 wanted = withScale ? r.lossyScale : Vector3.one;
            t.localScale = new Vector3(wanted.x / parentScale.x, wanted.y / parentScale.y, wanted.z / parentScale.z);
        }

        /// <summary>
        /// Puts a skinned piece's baked shape where the mesh is drawn. Normally the collider just sits on the renderer.
        /// A host stretched unevenly (every hit collider of the Scylla gun arms, about 1 x 1.5 x 0.8; 2026-12-15) skews
        /// any rotated child in a way the child's own scale can't undo, so then the collider sits still in the host's
        /// space and the shape's vertices are moved into that space instead, again whenever host and mesh move apart.
        /// <paramref name="rebaked"/>: the mesh was just baked (its vertices are fresh, in the renderer's space).
        /// </summary>
        private static void FitSkinned(Piece piece, bool rebaked)
        {
            Transform host = piece.Collider.transform.parent;

            if (host == null || IsEvenlyScaled(host))
            {
                if (piece.Skewed && !rebaked && piece.Baked != null)
                {
                    piece.Mesh.vertices = piece.Baked;
                    piece.Mesh.RecalculateBounds();
                    rebaked = true;
                }

                piece.Skewed = false;
                PlaceOnRenderer(piece, false);

                if (rebaked)
                {
                    GiveShape(piece, piece.Mesh);
                }

                return;
            }

            Transform r = piece.Renderer.transform;
            Matrix4x4 toHost = host.worldToLocalMatrix * Matrix4x4.TRS(r.position, r.rotation, Vector3.one);

            if (rebaked || !piece.Skewed || piece.Baked == null)
            {
                piece.Baked = piece.Mesh.vertices;
            }
            else if (SameMatrix(toHost, piece.LastToHost, _loose ? LooseHostTolerance : 0.0001f))
            {
                return;
            }

            Vector3[] moved = new Vector3[piece.Baked.Length];

            for (int i = 0; i < moved.Length; i++)
            {
                moved[i] = toHost.MultiplyPoint3x4(piece.Baked[i]);
            }

            piece.Mesh.vertices = moved;
            piece.Mesh.RecalculateBounds();
            Transform t = piece.Collider.transform;
            t.localPosition = Vector3.zero;
            t.localRotation = Quaternion.identity;
            t.localScale = Vector3.one;
            GiveShape(piece, piece.Mesh);
            piece.LastToHost = toHost;

            if (!piece.Skewed && Reported.Add("skewed " + piece.Renderer.name))
            {
                TFTVLogger.Always($"[MeshHitbox] {piece.Renderer.name}: its host {host.name} is scaled {host.lossyScale}, so the shape is written in the host's space");
            }

            piece.Skewed = true;
        }

        /// <summary>
        /// Puts a rigid piece's shape where the mesh is drawn; true when the collider got a new shape. On an evenly
        /// scaled host the collider just sits on the renderer with its scale. A host stretched unevenly skews a rotated
        /// child (the Anu priest's Redemptor stuck out ahead of the drawn gun, 0.92 x 0.92 m against 0.6 x 0.6 m,
        /// 2026-12-20), so then a copy of the mesh is written in the host's own space, as FitSkinned does.
        /// </summary>
        private static bool FitRigid(Piece piece)
        {
            Transform host = piece.Collider.transform.parent;
            Transform r = piece.Renderer.transform;

            // Placed on the renderer, the collider must end up with the renderer's own matrix; a stretched or mirrored
            // host can't give a rotated child that (checked rather than guessed from the host's scale).
            PlaceOnRenderer(piece, true);

            Vector3 hostScale = host != null ? host.lossyScale : Vector3.one;
            bool flat = Mathf.Min(Mathf.Abs(hostScale.x), Mathf.Abs(hostScale.y), Mathf.Abs(hostScale.z)) < 0.001f;

            if (host == null || flat || SameMatrix(piece.Collider.transform.localToWorldMatrix, r.localToWorldMatrix, 0.001f))
            {
                piece.Skewed = false;

                if (piece.Collider.sharedMesh == piece.Mesh)
                {
                    return false;
                }

                SetShape(piece, piece.Mesh);
                return true;
            }

            Matrix4x4 toHost = host.worldToLocalMatrix * r.localToWorldMatrix;
            Transform t = piece.Collider.transform;
            t.localPosition = Vector3.zero;
            t.localRotation = Quaternion.identity;
            t.localScale = Vector3.one;

            if (piece.Skewed && piece.Moved != null && piece.Collider.sharedMesh == piece.Moved
                && SameMatrix(toHost, piece.LastToHost, _loose ? LooseHostTolerance : 0.0001f))
            {
                return false;
            }

            if (piece.Moved == null)
            {
                piece.Moved = UnityEngine.Object.Instantiate(piece.Mesh);
                piece.Moved.name = piece.Mesh.name + "_TFTVHitbox";
                piece.Baked = piece.Mesh.vertices;
            }

            Vector3[] moved = new Vector3[piece.Baked.Length];

            for (int i = 0; i < moved.Length; i++)
            {
                moved[i] = toHost.MultiplyPoint3x4(piece.Baked[i]);
            }

            piece.Moved.vertices = moved;
            piece.Moved.RecalculateBounds();
            SetShape(piece, piece.Moved);
            piece.LastToHost = toHost;

            if (!piece.Skewed && Reported.Add("skewed " + piece.Renderer.name))
            {
                TFTVLogger.Always($"[MeshHitbox] {piece.Renderer.name} (rigid): its host {host.name} is scaled {hostScale.x:0.####}x{hostScale.y:0.####}x{hostScale.z:0.####}, so the shape is written in the host's space");
            }

            piece.Skewed = true;
            return true;
        }

        /// <summary>The collider's shape, and the magenta overlay's when it is shown (Ctrl+Shift+F11).</summary>
        private static void SetShape(Piece piece, Mesh mesh)
        {
            GiveShape(piece, mesh);
            MeshFilter overlay = piece.Collider.GetComponent<MeshFilter>();

            if (overlay != null)
            {
                overlay.sharedMesh = mesh;
            }
        }

        private static bool SameMatrix(Matrix4x4 a, Matrix4x4 b, float tolerance)
        {
            for (int i = 0; i < 16; i++)
            {
                if (Mathf.Abs(a[i] - b[i]) > tolerance)
                {
                    return false;
                }
            }

            return true;
        }

        private static void Bake(Hitbox hitbox)
        {
            BakeRun run = null;
            _batching = true;

            try
            {
                run = BeginBake(hitbox);
            }
            finally
            {
                _batching = false;
                HandOutShapes();
            }

            EndBake(run);
        }

        /// <summary>
        /// A collider given a new mesh makes the physics engine's form of it on the spot, one after another: a burst at the
        /// Hoplites (9,900 triangles in a torso) cost up to 100 ms a bullet (audit 2026-12-23). So while a unit's, or
        /// several units', boxes are redone the new shapes are only noted; then Physics.BakeMesh, which may run on any
        /// thread, readies them all at once, and the colliders take them ready made. It uses a new MeshCollider's cooking
        /// options, and a collider set to others would make its own again: hence none are set (see PropDrawnColliders).
        /// </summary>
        private static bool _batching;
        private static readonly List<Piece> NewShapes = new List<Piece>();
        private static double _cookMs, _handOutMs, _vanillaMs, _syncMs;

        private static void GiveShape(Piece piece, Mesh mesh)
        {
            piece.Given = mesh;
            NewShapes.Add(piece);

            if (!_batching)
            {
                HandOutShapes();
            }
        }

        private static void HandOutShapes()
        {
            if (NewShapes.Count == 0)
            {
                return;
            }

            Stopwatch watch = Stopwatch.StartNew();

            try
            {
                // Only meshes of our own: the game's rigid meshes, which others may be using, are left to the collider.
                int[] ids = NewShapes
                    .Where(p => p.Given != null && p.Given.vertexCount > 0 && (p.Skinned != null || p.Capsule || p.Given == p.Moved))
                    .Select(p => p.Given.GetInstanceID()).Distinct().ToArray();

                // Let go of first: a shape must not be made again on another thread while a collider is using it.
                foreach (Piece piece in NewShapes)
                {
                    if (piece.Collider != null)
                    {
                        piece.Collider.sharedMesh = null;
                    }
                }

                if (ids.Length > 1)
                {
                    System.Threading.Tasks.Parallel.For(0, ids.Length, i => Physics.BakeMesh(ids[i], false));
                }
            }
            catch (Exception e)
            {
                // The colliders make their own as they get them.
                Problem("parallel cooking", $"readying shapes on several threads failed ({e.GetType().Name}: {e.Message})");
            }

            _cookMs += watch.Elapsed.TotalMilliseconds;
            watch.Restart();

            foreach (Piece piece in NewShapes)
            {
                if (piece.Collider != null)
                {
                    piece.Collider.sharedMesh = piece.Given;
                }
            }

            _meshesRebuilt += NewShapes.Count;
            NewShapes.Clear();
            _handOutMs += watch.Elapsed.TotalMilliseconds;
        }

        private static bool HasShape(Piece piece) => piece.Collider.sharedMesh != null && piece.Collider.bounds.size.sqrMagnitude > 1e-8f;

        private static int _secondTries;

        /// <summary>
        /// Switches a box on; false, and off again, if it has no shape. On first, then the question: a collider that was off
        /// and had a shape before says it has none when it is given it again, and only has it once it is on. Asked while off,
        /// the box stayed off for good, with the game's own colliders back: every target's from the second press of H, whose
        /// colliders the game switches off in between (Naeris, Cytherea, 2026-12-23).
        /// </summary>
        private static bool SwitchOn(Hitbox hitbox, Piece piece)
        {
            piece.Collider.enabled = true;

            if (HasShape(piece))
            {
                return true;
            }

            if (piece.Given != null)
            {
                piece.Collider.sharedMesh = null;
                piece.Collider.sharedMesh = piece.Given;

                if (_secondTries++ < 10)
                {
                    TFTVLogger.Always($"[MeshHitbox lost] {NameOf(hitbox.Actor)} {piece.Renderer.name}: no shape once on, given it again: {(HasShape(piece) ? "has it now" : "still none")}");
                }

                if (HasShape(piece))
                {
                    return true;
                }
            }

            piece.Collider.enabled = false;
            piece.Why = $"its collider has no shape (its mesh {(piece.Given != null ? $"has {piece.Given.vertexCount} vertices, bounds {piece.Given.bounds}" : "is gone")})";
            return false;
        }

        private const int MaxLostLogs = 40;
        private static readonly HashSet<string> LostReported = new HashSet<string>();

        /// <summary>
        /// Diagnostic: a living unit's standard body part that is off though its slot's hit colliders are on, and why, once
        /// per unit, part and reason. Apart from Problem, whose limit had long been reached when this happened.
        /// </summary>
        private static void ReportLost(Hitbox hitbox, Piece piece)
        {
            if (LostReported.Count < MaxLostLogs && LostReported.Add($"{hitbox.Actor.GetInstanceID()} {piece.Renderer?.name} {piece.Why}"))
            {
                TFTVLogger.Always($"[MeshHitbox lost] {NameOf(hitbox.Actor)} {piece.Item?.ItemDef?.name} {(piece.Renderer != null ? piece.Renderer.name : "(renderer gone)")}: {piece.Why}");
            }
        }

        /// <summary>A unit's boxes being redone: between the new shapes noted and the colliders switched on with them.</summary>
        private sealed class BakeRun
        {
            public Hitbox Hitbox;
            public readonly List<Piece> Ready = new List<Piece>();
            public readonly List<string> Off = new List<string>();
            public int Baked;
            public double Ms;
        }

        private static BakeRun BeginBake(Hitbox hitbox)
        {
            hitbox.LastBake = Time.realtimeSinceStartup;

            if (hitbox.Pieces.Count == 0)
            {
                return null;
            }

            Stopwatch watch = Stopwatch.StartNew();
            bool alive = hitbox.Actor.IsAlive;
            BakeRun run = new BakeRun { Hitbox = hitbox };
            int baked = 0;
            List<string> off = run.Off;

            foreach (Piece piece in hitbox.Pieces)
            {
                if (piece.Collider == null)
                {
                    continue;
                }

                if (piece.LeftOn && !piece.Collider.enabled && !UserOff && alive)
                {
                    piece.Why = "had been switched off since the last bake, by something else";
                    ReportLost(hitbox, piece);
                }

                piece.LeftOn = false;
                piece.Why = null;

                if (piece.Renderer == null)
                {
                    piece.Collider.enabled = false;
                    piece.Why = "its renderer is gone";
                    continue;
                }

                if (piece.Skinned != null && piece.Mesh == null)
                {
                    piece.Mesh = new Mesh { name = piece.Renderer.name + "_TFTVHitbox" };
                    piece.Baked = null;
                    piece.Why = "its shape's mesh was gone, made again";
                    ReportLost(hitbox, piece);
                }

                // A part has more than one collider set and which is on changes (at entering play none is on yet), so
                // the mesh collider follows whichever is on.
                if (!IsOn(piece.Host))
                {
                    Collider host = PickHost(piece.Hosts);

                    if (host != null && host != piece.Host)
                    {
                        piece.Host = host;
                        piece.Collider.gameObject.layer = PhoenixPoint.Common.Utils.UnityLayers.Characters.Index;
                        piece.Collider.transform.SetParent(host.transform, false);
                    }
                }

                if (!alive || !IsOn(piece.Host) || !InUse(piece))
                {
                    piece.Collider.enabled = false;
                    piece.Why = !IsOn(piece.Host) ? null : !IsOn(piece.Renderer)
                        ? $"its renderer is off (enabled {piece.Renderer.enabled}, object active {piece.Renderer.gameObject.activeInHierarchy})" : "not in use";

                    if (alive && !(BodyMode && piece.Covered) && !(piece.StandardOnly && !BodyMode))
                    {
                        off.Add($"{piece.Renderer.name} ({(IsOn(piece.Host) ? "" : "collider off")}{(IsOn(piece.Renderer) ? "" : " mesh off")})");
                    }

                    continue;
                }

                try
                {
                    if (piece.Capsule)
                    {
                        // Standard body capsule: follows its bone.
                        if (PlaceCapsule(piece))
                        {
                            baked++;
                        }
                    }
                    else if (piece.Skinned == null)
                    {
                        // Rigid mesh: its own shape, put where the mesh is drawn.
                        if (FitRigid(piece))
                        {
                            baked++;
                        }
                    }
                    else if (piece.Collider.sharedMesh == null || !piece.Collider.enabled || PoseChanged(piece))
                    {
                        // BakeMesh (Unity 2019) gives the skinned shape in the renderer's space with its scale applied,
                        // so the collider sits on the renderer with a world scale of 1 (checked: drawn and hit box match).
                        piece.Skinned.BakeMesh(piece.Mesh);

                        if (piece.Body && piece.Mesh.vertexCount == 0)
                        {
                            Problem("bodyempty " + piece.Renderer.name, $"{NameOf(hitbox.Actor)} {piece.Renderer.name}: the hidden body mesh baked to nothing");
                        }

                        if (piece.DecorationsPending)
                        {
                            piece.DecorationsPending = false;
                            piece.Merged = TrianglesOffDecorations(piece.Skinned, piece.Mesh, piece.Merged, piece.Item.ItemDef?.name, NameOf(hitbox.Actor)) ?? piece.Merged;
                        }

                        MergeSubMeshes(piece);
                        FitSkinned(piece, true);
                        RememberPose(piece);
                        baked++;
                    }
                    else
                    {
                        FitSkinned(piece, false);
                    }
                }
                catch (Exception e)
                {
                    piece.Collider.enabled = false;
                    piece.Why = $"can't make its shape: {e}";
                    Problem("bake " + piece.Renderer.name, $"{NameOf(hitbox.Actor)} {piece.Renderer.name}: can't make a hit box ({e.GetType().Name}: {e.Message}), it keeps the vanilla one");
                    continue;
                }

                run.Ready.Add(piece);
            }

            run.Baked = baked;
            run.Ms = watch.Elapsed.TotalMilliseconds;
            return run;
        }

        private static void EndBake(BakeRun run)
        {
            if (run == null)
            {
                return;
            }

            Stopwatch watch = Stopwatch.StartNew();
            Hitbox hitbox = run.Hitbox;
            bool alive = hitbox.Actor.IsAlive;
            int baked = run.Baked;
            int on = 0;
            List<string> off = run.Off;
            Bounds? all = null;

            foreach (Piece piece in run.Ready)
            {
                if (piece.Collider == null || piece.Renderer == null)
                {
                    continue;
                }

                if (!SwitchOn(hitbox, piece))
                {
                    continue;
                }

                piece.LeftOn = true;
                on++;
                Bounds b = piece.Collider.bounds;

                if (all.HasValue)
                {
                    Bounds u = all.Value;
                    u.Encapsulate(b);
                    all = u;
                }
                else
                {
                    all = b;
                }

                if (baked > 0 && _fitLogs < MaxFitLogs && Reported.Add("fit " + piece.Renderer.name))
                {
                    _fitLogs++;
                    TFTVLogger.Always($"[MeshHitbox] {NameOf(hitbox.Actor)} {piece.Item.ItemDef?.name} {piece.Renderer.name}: hit box {b.min}-{b.max}, drawn {piece.Renderer.bounds.min}-{piece.Renderer.bounds.max}, " +
                        $"mesh scale {piece.Renderer.transform.localScale} own, {piece.Renderer.transform.lossyScale} in the world");
                }
            }

            if (alive && BodyMode)
            {
                foreach (Piece piece in hitbox.Pieces)
                {
                    if (piece.StandardOnly && piece.Why != null && piece.Collider != null && !piece.Collider.enabled)
                    {
                        ReportLost(hitbox, piece);
                    }
                }
            }

            if (all.HasValue)
            {
                hitbox.Radius = all.Value.extents.magnitude;
            }

            double beforeVanilla = watch.Elapsed.TotalMilliseconds;

            // Replaced parts: the vanilla colliders go to nothing while the part's mesh hit box is on, back otherwise.
            // The pieces of a part can carry different lists (the standard torso also takes the unit's stray hit colliders,
            // 2026-12-21): those of the pieces on go, the rest come back.
            foreach (IGrouping<TacticalItem, Piece> part in hitbox.Pieces.Where(p => p.Replace && p.Vanilla != null).GroupBy(p => p.Item))
            {
                List<Collider> first = part.First().Vanilla;
                bool oneList = part.All(p => p.Vanilla == first);

                if (oneList)
                {
                    if (part.Any(p => p.Collider != null && p.Collider.enabled))
                    {
                        first.ForEach(ShrinkVanilla);
                    }
                    else
                    {
                        RestoreVanilla(first);
                    }

                    continue;
                }

                HashSet<Collider> piecesOn = new HashSet<Collider>(part.Where(p => p.Collider != null && p.Collider.enabled).SelectMany(p => p.Vanilla));

                foreach (Collider c in piecesOn)
                {
                    ShrinkVanilla(c);
                }

                RestoreVanilla(part.SelectMany(p => p.Vanilla).Where(c => !piecesOn.Contains(c)).Distinct().ToList());
            }

            watch.Stop();
            _vanillaMs += watch.Elapsed.TotalMilliseconds - beforeVanilla;
            double ms = run.Ms + watch.Elapsed.TotalMilliseconds;

            if (off.Count > 0 && on == 0 && alive && !hitbox.ReportedOff)
            {
                hitbox.ReportedOff = true;
                TFTVLogger.Always($"[MeshHitbox] {NameOf(hitbox.Actor)}: no mesh hit box on, off: {string.Join(", ", off.Take(8))}");
            }

            if (ms > SlowBakeMs && _slowBakeLogs < MaxSlowBakeLogs)
            {
                _slowBakeLogs++;
                TFTVLogger.Always($"[MeshHitbox] baking {baked} of {hitbox.Pieces.Count} meshes of {NameOf(hitbox.Actor)} took {ms:0.0} ms, readying the shapes apart");
            }
        }

        private static readonly List<TacticalActor> Gone = new List<TacticalActor>();

        /// <summary>
        /// Puts every mesh hit box that is on back where its mesh is drawn. They hang under the target dummy's colliders
        /// (so a hit counts on the right part), and the game re-poses that dummy in its idle cover pose for targeting
        /// (CharacterTargetDummy.PlaceForIdle), which carried them off the drawn body when the drawn pose itself had not
        /// changed: free aim at a Forsaken priest's heavy armour went through it with all 7 boxes on (2026-12-15).
        /// </summary>
        private static void Place(Hitbox hitbox)
        {

            foreach (Piece piece in hitbox.Pieces)
            {
                if (piece.Collider != null && piece.Collider.enabled && piece.Renderer != null)
                {
                    if (piece.Capsule)
                    {
                        PlaceCapsule(piece);
                        continue;
                    }

                    if (piece.Skinned != null)
                    {
                        FitSkinned(piece, false);
                    }
                    else
                    {
                        // Not PlaceOnRenderer: a copy written in a stretched host's space must stay at the host's
                        // origin (placed on the renderer it was moved twice, 20 m long, 2026-12-20).
                        FitRigid(piece);
                    }
                }
            }
        }

        /// <summary>
        /// Rebakes units whose body comes within reach of the line from <paramref name="origin"/> along
        /// <paramref name="direction"/> for <paramref name="length"/> m (widening 10 cm per metre for spread), unless baked
        /// within the last <paramref name="minInterval"/> seconds.
        /// </summary>
        /// <summary>Time spent keeping mesh hit boxes on the drawn bodies, per caller, for the turn summary.</summary>
        private sealed class Cost
        {
            public int Calls;
            public int Busy;
            public int Meshes;
            public double TotalMs;
            public double MaxMs;
        }

        private static readonly Dictionary<string, Cost> Costs = new Dictionary<string, Cost>();
        private static readonly Dictionary<string, Cost> MissionCosts = new Dictionary<string, Cost>();
        private static int _meshesRebuilt;
        private static double _setupMs;
        private static int _setupUnits;
        private static int _setupMeshes;
        private const double SlowCallMs = 8.0;
        private const int MaxSlowCallLogs = 40;
        private static int _slowCallLogs;

        private static void BakeNear(Vector3 origin, Vector3 direction, float length, float minInterval, TacticalActorBase skip, string source)
        {
            // The reticle's own look, and the damage preview it asks for in the same frame.
            bool aiming = source == "free aim" || source == "prediction" && _aimFrame == Time.frameCount;

            if (source == "free aim")
            {
                AimBoxesPending = false;

                if (_aimFrame != Time.frameCount)
                {
                    // The throttle lets at most half a second pass within one aim: longer, and this is a new one.
                    if (Time.realtimeSinceStartup - _aimSeen > 0.75f)
                    {
                        _aimStarted = Time.realtimeSinceStartup;
                    }

                    _aimSeen = Time.realtimeSinceStartup;
                    _aimFrame = Time.frameCount;
                    _aimFrameMs = 0;
                }
            }

            if (UserOff || Hitboxes.Count == 0 || float.IsNaN(origin.x) || direction.sqrMagnitude < 1e-6f)
            {
                return;
            }

            Stopwatch watch = Stopwatch.StartNew();
            int meshesBefore = _meshesRebuilt;
            _cookMs = _handOutMs = _vanillaMs = _syncMs = 0;
            bool busy;
            _loose = !source.StartsWith("shot", StringComparison.Ordinal);

            try
            {
                busy = BakeNearCore(origin, direction, length, minInterval, skip, aiming);
            }
            finally
            {
                _loose = false;
            }

            watch.Stop();

            double ms = watch.Elapsed.TotalMilliseconds;
            int meshes = _meshesRebuilt - meshesBefore;
            RecordCost(Costs, source, ms, busy, meshes);
            RecordCost(MissionCosts, source, ms, busy, meshes);

            if (ms > SlowCallMs && _slowCallLogs < MaxSlowCallLogs)
            {
                _slowCallLogs++;
                TFTVLogger.Always($"[MeshHitbox cost] slow {source}: {ms:0.0} ms, {meshes} meshes rebuilt; " +
                    $"readying them {_cookMs:0.0}, handing them out {_handOutMs:0.0}, the game's own colliders {_vanillaMs:0.0}, telling physics {_syncMs:0.0}, " +
                    $"the rest (posing) {ms - _cookMs - _handOutMs - _vanillaMs - _syncMs:0.0}");
            }
        }

        private static void RecordCost(Dictionary<string, Cost> costs, string source, double ms, bool busy, int meshes)
        {
            if (!costs.TryGetValue(source, out Cost cost))
            {
                cost = new Cost();
                costs[source] = cost;
            }

            cost.Calls++;
            cost.Busy += busy ? 1 : 0;
            cost.Meshes += meshes;
            cost.TotalMs += ms;
            cost.MaxMs = Math.Max(cost.MaxMs, ms);
        }

        private static string DescribeCosts(Dictionary<string, Cost> costs) =>
            string.Join("; ", costs.OrderBy(c => c.Key).Select(c =>
                $"{c.Key}: {c.Value.Calls} calls, {c.Value.Busy} with a unit near the line, {c.Value.Meshes} meshes rebuilt, " +
                $"total {c.Value.TotalMs:0.0} ms, worst call {c.Value.MaxMs:0.0} ms"));

        /// <summary>The whole mission's cost, at its end (user, 2026-12-16: to weigh the mesh hit boxes).</summary>
        private static void LogMissionCost()
        {
            if (_setupUnits == 0)
            {
                return;
            }

            TFTVLogger.Always($"[MeshHitbox cost] mission: set up {_setupUnits} units with {_setupMeshes} meshes in {_setupMs:0.0} ms; " +
                (MissionCosts.Count > 0 ? DescribeCosts(MissionCosts) : "no aiming or shots near a unit"));
        }

        [HarmonyPatch(typeof(PhoenixPoint.Tactical.Levels.TacticalLevelController), nameof(PhoenixPoint.Tactical.Levels.TacticalLevelController.GameOver))]
        internal static class TacticalLevelController_GameOver_MeshHitboxCost_Patch
        {
            private static void Postfix()
            {
                try
                {
                    LogMissionCost();
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        /// <summary>
        /// Logs what keeping the mesh hit boxes up cost, by caller: free aim (the player aiming), prediction (damage
        /// prediction: the player's aiming preview and the AI weighing shots), shot (every shot fired). Called from
        /// Tactical Tempo's AI loop: at an AI turn's start for what came before (the player's turn), at its end for the AI
        /// turn. TacticalFaction.EndTurn, hooked before, is never called by the game, so nothing was logged (2026-12-18).
        /// </summary>
        internal static void LogTurnCost(string who)
        {
            try
            {
                if (Costs.Count == 0)
                {
                    return;
                }

                TFTVLogger.Always($"[MeshHitbox cost] {who}: " + DescribeCosts(Costs));
                Costs.Clear();
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        /// <summary>
        /// Free aim: turning to a group rebuilt every unit near the reticle's line in one frame, 8-50 ms (measured
        /// 2026-12-28 with the idle freeze off; with it on MeshHitboxPrebuild has them ready). Now the units nearest the
        /// line go first, and once a frame has spent this much the others wait for the next one, keeping the box they had.
        /// FreeAimPreviewThrottle lets the reticle's look run every frame until none waits. A shot rebuilds them all.
        /// </summary>
        private const double AimBudgetMs = 4.0;

        /// <summary>
        /// A costly body that keeps moving is redone less often while aiming: a Hatching Sentinel took 9 ms four times a
        /// second. This many seconds per ms it took, at most AimMaxInterval.
        /// </summary>
        private const double AimSecondsPerMs = 0.08;
        private const float AimMaxInterval = 1.5f;

        /// <summary>Units near the reticle still wait for their boxes to be redone.</summary>
        internal static bool AimBoxesPending;
        private static int _aimFrame = -1;
        private static double _aimFrameMs;
        private static float _aimSeen = -100f;
        private static float _aimStarted = -100f;
        private static readonly List<KeyValuePair<float, Hitbox>> AimWaiting = new List<KeyValuePair<float, Hitbox>>();

        private static void BakeWithinBudget()
        {
            AimWaiting.Sort((a, b) => a.Key.CompareTo(b.Key));

            foreach (KeyValuePair<float, Hitbox> waiting in AimWaiting)
            {
                Hitbox hitbox = waiting.Value;

                if (_aimFrameMs >= AimBudgetMs)
                {
                    AimBoxesPending = true;
                    Place(hitbox);
                    continue;
                }

                Stopwatch watch = Stopwatch.StartNew();
                Bake(hitbox);
                hitbox.LastAimMs = watch.Elapsed.TotalMilliseconds;
                _aimFrameMs += hitbox.LastAimMs;

                if (hitbox.Pieces.Count == 0)
                {
                    Gone.Add(hitbox.Actor);
                }
            }

            AimWaiting.Clear();
        }

        private static bool BakeNearCore(Vector3 origin, Vector3 direction, float length, float minInterval, TacticalActorBase skip, bool aiming)
        {
            AimWaiting.Clear();
            direction.Normalize();
            float now = Time.realtimeSinceStartup;
            bool moved = false;
            Gone.Clear();
            List<BakeRun> runs = new List<BakeRun>();
            _batching = true;

            try
            {
                moved = BeginNear(origin, direction, length, minInterval, skip, now, runs, aiming);
            }
            finally
            {
                _batching = false;
                HandOutShapes();
            }

            runs.ForEach(EndBake);
            BakeWithinBudget();

            foreach (TacticalActor actor in Gone)
            {
                Hitboxes.Remove(actor);
            }

            // Moved colliders reach raycasts only at the next physics step unless synced; the cast follows at once.
            if (moved)
            {
                Stopwatch watch = Stopwatch.StartNew();
                Physics.SyncTransforms();
                _syncMs += watch.Elapsed.TotalMilliseconds;
            }

            return moved;
        }

        /// <summary>The units near the line: their boxes put back in place or redone (finished by EndBake); whether there were any.</summary>
        private static bool BeginNear(Vector3 origin, Vector3 direction, float length, float minInterval, TacticalActorBase skip, float now, List<BakeRun> runs, bool aiming)
        {
            bool moved = false;

            foreach (KeyValuePair<TacticalActor, Hitbox> entry in Hitboxes)
            {
                TacticalActor actor = entry.Key;

                if (actor == null)
                {
                    Gone.Add(actor);
                    continue;
                }

                Hitbox hitbox = entry.Value;

                if (actor == skip)
                {
                    continue;
                }

                Vector3 centre = actor.Pos + Vector3.up;
                float along = Mathf.Clamp(Vector3.Dot(centre - origin, direction), 0f, length);
                float distance = (centre - (origin + direction * along)).magnitude;

                if (distance > hitbox.Radius + 1f + along * 0.1f)
                {
                    continue;
                }

                moved = true;

                float interval = aiming && hitbox.LastBake >= _aimStarted ? Mathf.Clamp((float)(hitbox.LastAimMs * AimSecondsPerMs), minInterval, AimMaxInterval) : minInterval;

                if (now - hitbox.LastBake < interval)
                {
                    // Not reshaped this often, but always put back on the drawn body (see Place).
                    Place(hitbox);
                    continue;
                }

                if (aiming)
                {
                    AimWaiting.Add(new KeyValuePair<float, Hitbox>(distance, hitbox));
                    continue;
                }

                runs.Add(BeginBake(hitbox));

                if (hitbox.Pieces.Count == 0)
                {
                    Gone.Add(actor);
                }
            }

            return moved;
        }

        private static Vector3 TargetPoint(TacticalAbilityTarget target)
        {
            if (target == null)
            {
                return new Vector3(float.NaN, float.NaN, float.NaN);
            }

            if (target.Actor != null)
            {
                return target.Actor.Pos + Vector3.up;
            }

            return target.PositionToApply;
        }

        private static void BakeAlong(Vector3 from, TacticalAbilityTarget target, float minInterval, TacticalActorBase skip, string source)
        {
            Vector3 to = TargetPoint(target);

            if (float.IsNaN(to.x) || float.IsNaN(from.x))
            {
                return;
            }

            Vector3 delta = to - from;
            BakeNear(from, delta, delta.magnitude + 5f, minInterval, skip, source);
        }

        /// <summary>Ctrl+Shift+F6: the units' mesh hit boxes switched off for this mission (user, 2026-12-18).</summary>
        internal static bool UserOff;

        internal static void ToggleHitboxes()
        {
            string was = UserOff ? "OFF" : "ON";
            string label = $"while mesh hit boxes were {was} (until Ctrl+Shift+F6)";
            LogTurnCost(label);
            AimPreviewCost.LogTurn(label);
            SlowFrameRecorder.LogTurn(label);
            PhysicsCastCost.LogSegment(label);

            UserOff = !UserOff;
            int units = 0;

            if (UserOff)
            {
                foreach (Hitbox hitbox in Hitboxes.Values)
                {
                    units++;

                    foreach (Piece piece in hitbox.Pieces.Where(p => p.Collider != null))
                    {
                        piece.Collider.enabled = false;
                    }

                    RestoreVanilla(hitbox.Pieces.Where(p => p.Replace && p.Vanilla != null).SelectMany(p => p.Vanilla).Distinct().ToList());
                }

                Physics.SyncTransforms();
            }
            else
            {
                units = Hitboxes.Count;
            }

            TFTVLogger.Always(UserOff
                ? $"[MeshHitbox] Ctrl+Shift+F6: mesh hit boxes switched OFF for {units} units, the game's own hit boxes are back"
                : $"[MeshHitbox] Ctrl+Shift+F6: mesh hit boxes switched back ON for {units} units (rebuilt as the reticle or a shot comes near)");
        }

        private static void Remove(TacticalActor actor)
        {
            if (actor != null && Hitboxes.TryGetValue(actor, out Hitbox hitbox))
            {
                foreach (Piece piece in hitbox.Pieces.Where(p => p.Collider != null))
                {
                    piece.Collider.enabled = false;
                }

                RestoreVanilla(hitbox.Pieces.Where(p => p.Replace && p.Vanilla != null).SelectMany(p => p.Vanilla).Distinct().ToList());
                Hitboxes.Remove(actor);
            }
        }

        [HarmonyPatch(typeof(TacticalActorBase), "FinalizeEnterPlay")]
        internal static class TacticalActorBase_FinalizeEnterPlay_MeshHitbox_Patch
        {
            private static void Postfix(TacticalActorBase __instance)
            {
                try
                {
                    if (__instance is TacticalActor actor && actor.IsAlive)
                    {
                        Create(actor);
                        ShowBoxesIfOn(actor);
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        /// <summary>A dead unit's hit box goes at once, so its corpse leaves no shape standing where it fell.</summary>
        [HarmonyPatch(typeof(TacticalActor), "Die")]
        internal static class TacticalActor_Die_MeshHitbox_Patch
        {
            private static void Postfix(TacticalActor __instance)
            {
                try
                {
                    Remove(__instance);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        [HarmonyPatch(typeof(PhoenixPoint.Tactical.View.ViewStates.UIStateFreeCam), "GetDamageReceiverUnderCursor")]
        internal static class UIStateFreeCam_GetDamageReceiverUnderCursor_MeshHitbox_Patch
        {
            private static readonly AccessTools.FieldRef<PhoenixPoint.Tactical.View.ViewStates.UIStateFreeCam, TacticalActor> ControlledActor =
                AccessTools.FieldRefAccess<PhoenixPoint.Tactical.View.ViewStates.UIStateFreeCam, TacticalActor>("_controlledActor");

            private static void Prefix(PhoenixPoint.Tactical.View.ViewStates.UIStateFreeCam __instance, Ray __0)
            {
                try
                {
                    BakeNear(__0.origin, __0.direction, 80f, 0.25f, ControlledActor(__instance), "free aim");
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            private static void Postfix(PhoenixPoint.Tactical.View.ViewStates.UIStateFreeCam __instance, Ray __0,
                PhoenixPoint.Tactical.Entities.IDamageReceiver __result, ref Vector3 __1)
            {
                try
                {
                    LogAimMiss(__0, __result, __1, ControlledActor(__instance));
                    RememberAim(__0, __result, ControlledActor(__instance));
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        private const int MaxAimMissLogs = 30;
        private static int _aimMissLogs;
        private static float _lastAimMissSearch = -10f;
        private static readonly Dictionary<TacticalActor, float> LastAimMissLog = new Dictionary<TacticalActor, float>();

        /// <summary>
        /// Diagnostic (2026-12-14, user: aiming at a heavy berserker's armour gave no prediction and no hit). When the
        /// free-aim ray picks no unit but passes close to one, logs that unit's hit colliders near the ray (on/off, which
        /// part, size, distance) and the state of its mesh hit boxes, at most once per unit every 3 s.
        /// </summary>
        private static void LogAimMiss(Ray ray, PhoenixPoint.Tactical.Entities.IDamageReceiver picked, Vector3 hitPoint, TacticalActor shooter)
        {
            if (_aimMissLogs >= MaxAimMissLogs || picked?.GetActor() is TacticalActor || Time.realtimeSinceStartup - _lastAimMissSearch < 0.5f)
            {
                return;
            }

            _lastAimMissSearch = Time.realtimeSinceStartup;
            TacticalActor nearest = null;
            float nearestDistance = 0.9f;
            float along = 0f;
            PhoenixPoint.Tactical.Levels.TacticalLevelController level =
                Base.Core.GameUtl.CurrentLevel()?.GetComponent<PhoenixPoint.Tactical.Levels.TacticalLevelController>();

            if (level?.Map == null)
            {
                return;
            }

            foreach (TacticalActor actor in level.Map.GetActors<TacticalActor>(null))
            {
                if (actor == null || actor == shooter || !actor.IsAlive)
                {
                    continue;
                }

                Vector3 centre = actor.Pos + Vector3.up;
                float t = Vector3.Dot(centre - ray.origin, ray.direction);

                if (t <= 0f)
                {
                    continue;
                }

                float distance = (centre - (ray.origin + ray.direction * t)).magnitude;

                if (distance < nearestDistance)
                {
                    nearestDistance = distance;
                    nearest = actor;
                    along = t;
                }
            }

            if (nearest == null)
            {
                return;
            }

            // Stopped by scenery well before the unit: cover in the way, not a hit box problem (it used up all 30 lines
            // behind one sofa, 2026-12-16; Ctrl+Shift+F10 marks cover that blocks wrongly).
            if (!float.IsNaN(hitPoint.x) && Vector3.Dot(hitPoint - ray.origin, ray.direction) < along - 1f)
            {
                return;
            }

            float now = Time.realtimeSinceStartup;

            if (LastAimMissLog.TryGetValue(nearest, out float last) && now - last < 3f)
            {
                return;
            }

            LastAimMissLog[nearest] = now;
            _aimMissLogs++;

            List<Collider> hits = nearest.GetComponentsInChildren<Collider>(true)
                .Where(c => c != null && c.name == HitColliderName)
                .ToList();
            Vector3 point = ray.origin + ray.direction * along;
            IEnumerable<string> close = hits
                .Select(c => new { c, d = (c.ClosestPointOnBounds(point) - point).magnitude, r = DistanceFromRay(ray, c.bounds.center) })
                .Where(x => x.r < 0.8f)
                .OrderBy(x => x.r)
                .Take(10)
                .Select(x => $"{(x.c.transform.parent != null ? x.c.transform.parent.name : "?")}/{x.c.GetType().Name}" +
                    $"{(x.c.GetComponent<Marker>() != null ? " (mesh box)" : "")} {(IsOn(x.c) ? "ON" : "off")} layer {x.c.gameObject.layer} " +
                    $"size {x.c.bounds.size.x:0.00}x{x.c.bounds.size.y:0.00}x{x.c.bounds.size.z:0.00}, centre {x.r:0.00} m from the ray");

            string pieces = Hitboxes.TryGetValue(nearest, out Hitbox hitbox)
                ? $"mesh hit boxes {hitbox.Pieces.Count(p => p.Collider != null && p.Collider.enabled)} on / {hitbox.Pieces.Count} " +
                  $"({string.Join(", ", hitbox.Pieces.Where(p => p.Collider != null).Select(p => $"{p.Item?.ItemDef?.name} host {(IsOn(p.Host) ? "on" : "off")}").Distinct())})"
                : "no mesh hit box record for this unit";

            object pickedName = picked?.GetActor() != null ? (object)NameOf(picked.GetActor()) : "nothing";

            // What the vanilla cast (Characters + BlockingAll, nearest first) stopped on, against where the unit is along the ray.
            string stoppedAt = float.IsNaN(hitPoint.x)
                ? "the game's cast hit nothing"
                : $"the game's cast stopped {Vector3.Dot(hitPoint - ray.origin, ray.direction):0.0} m along the ray (unit centre at {along:0.0} m)";
            int mask = PhoenixPoint.Common.Utils.UnityLayers.Characters | PhoenixPoint.Common.Utils.UnityLayers.BlockingAll.value;
            IEnumerable<string> firstHits = Physics.RaycastAll(ray, along + 5f, mask)
                .Where(h => h.collider != null)
                .OrderBy(h => h.distance)
                .Take(5)
                .Select(h =>
                {
                    TacticalActorBase owner = h.collider.GetComponentInParent<TacticalActorBase>();
                    IDamageable damageable = h.collider.GetComponentInParent<IDamageable>();
                    return $"{h.distance:0.0} m {h.collider.name}<{(h.collider.transform.parent != null ? h.collider.transform.parent.name : "-")}> " +
                        $"{h.collider.GetType().Name} layer {h.collider.gameObject.layer}{(h.collider.isTrigger ? " trigger" : "")}" +
                        $"{(h.collider.CompareTag("WindowPane") ? " WindowPane" : "")} " +
                        $"{(owner != null ? NameOf(owner) + (owner == shooter ? " (shooter)" : "") : "scenery")}, damageable {(damageable != null ? damageable.GetType().Name : "none")}";
                });

            TFTVLogger.Always($"[AimMiss] free-aim ray picked {pickedName}, passing {nearestDistance:0.00} m from {NameOf(nearest)}'s centre; {stoppedAt}; " +
                $"first hits: {string.Join(" | ", firstHits)}; ({hits.Count(IsOn)} of {hits.Count} hit colliders on); {pieces}; near the ray: {string.Join(" | ", close)}");
        }

        private static float DistanceFromRay(Ray ray, Vector3 p)
        {
            float t = Mathf.Max(0f, Vector3.Dot(p - ray.origin, ray.direction));
            return (p - (ray.origin + ray.direction * t)).magnitude;
        }

        [HarmonyPatch]
        internal static class DamagePredictor_Simulate_MeshHitbox_Patch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                return AccessTools.GetDeclaredMethods(typeof(DamagePredictor)).Where(m => m.Name == "Simulate").Cast<MethodBase>();
            }

            private static void Prefix(DamagePredictor __instance)
            {
                try
                {
                    BakeAlong(__instance.ShooterPosition + Vector3.up, __instance.Target, 0.25f, __instance.Shooter, "prediction");
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        private static int _projectileLogs;
        private const int MaxProjectileLogs = 60;

        /// <summary>
        /// Diagnostic. Blathergut (v1.1.4.39, Synedrion haven defence): a Chiron fired six worm volleys and few worms
        /// landed; two volleys after its body got mesh hit boxes produced no worm at all. The log can't tell where they
        /// went, so for arcing projectiles (worms, grenades, mortars) this logs what each one hits, and for any
        /// projectile it logs a hit on a mesh hit box. Real shots only, not the AI's simulated ones.
        /// </summary>
        [HarmonyPatch(typeof(ProjectileLogic), "OnProjectileHit")]
        internal static class ProjectileLogic_OnProjectileHit_MeshHitbox_Patch
        {
            private static void Prefix(ProjectileLogic __instance, Base.Levels.CastHit __0)
            {
                try
                {
                    if (_projectileLogs >= MaxProjectileLogs || __instance == null || __instance.IsSimulation)
                    {
                        return;
                    }

                    Collider collider = __0.Collider;
                    bool mesh = collider != null && collider.GetComponent<Marker>() != null;

                    if (!mesh && (__instance.IsLine || __instance.IsInstant))
                    {
                        return;
                    }

                    _projectileLogs++;
                    TacticalActor shooter = __instance.TacticalActor;
                    TacticalActorBase hitActor = collider != null ? collider.GetComponentInParent<TacticalActorBase>() : null;
                    string what = collider == null ? "nothing"
                        : hitActor != null ? $"{(hitActor == shooter ? "ITSELF " : "")}{NameOf(hitActor)} {collider.name}{(mesh ? " (mesh hit box)" : "")}"
                        : $"level {collider.name}";
                    float from = shooter != null ? Vector3.Distance(shooter.Pos, __0.Point) : -1f;

                    TFTVLogger.Always($"[MeshHitbox] {NameOf(shooter)}'s {__instance.Weapon?.WeaponDef?.name} " +
                        $"{(__instance.IsLine ? "shot" : "arcing projectile")} hit {what} at {__0.Point}, {from:0.0} m from it");
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        /// <summary>
        /// Bullets of one burst come about 0.1 s apart. Rebuilding every unit near the line for each of them stalled the
        /// game: a machine-gun burst at the Cyclops rebuilt 20-26 meshes per bullet, 60-80 ms each, about 0.8 s in one
        /// second (playtest 2026-12-18). After the burst's first bullet a unit is rebuilt at most every 0.25 s; in
        /// between its boxes still follow the drawn body (Place).
        /// </summary>
        private const float BurstGapSeconds = 0.5f;
        private const float BurstBakeInterval = 0.25f;
        private static TacticalActor _lastShooter;
        private static float _lastShotAt = -100f;

        [HarmonyPatch(typeof(Weapon), "FireProjectile")]
        internal static class Weapon_FireProjectile_MeshHitbox_Patch
        {
            private static void Prefix(TacticalActor sourceActor, TacticalAbilityTarget target)
            {
                try
                {
                    if (sourceActor != null)
                    {
                        float now = Time.realtimeSinceStartup;
                        bool burst = sourceActor == _lastShooter && now - _lastShotAt < BurstGapSeconds;
                        _lastShooter = sourceActor;
                        _lastShotAt = now;
                        BakeAlong(sourceActor.Pos + Vector3.up, target, burst ? BurstBakeInterval : 0.05f, sourceActor, burst ? "shot (burst)" : "shot");
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }
    }
}
