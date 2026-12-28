using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Vanilla: some map props block shots with collision that reaches past what is drawn. Fixed one prop at a time,
    /// like the igloo doorways and the stair ramps (user, 2026-12-16), for the props listed in <see cref="Props"/>.
    ///
    /// At tactical start, each listed prop's shot-blocking collision becomes its own drawn mesh: the first blocking
    /// collider (on whose object the game finds the breakable prop, so hits still count on it) gets a mesh collider of
    /// the drawn shape, in its own space, and the prop's other blocking colliders are switched off. Layer and physics
    /// material stay. Breaking the prop switches its colliders off as before. Runs before the seam fillers, which then
    /// leave these props alone (they only join convex pieces that are on). Log: [PropCollider].
    ///
    /// Props:
    ///  - NJR_LoCov_Sofa_1x1_A: its collider is the 1 m tile square to the corners; the drawn sofa stops 2 cm short on
    ///    every side and is rounded at the corners (about 7 cm in). Free aim past its corner at a heavy berserker hit
    ///    the sofa (playtest 2026-12-16, AmbushFallen map, mark 1).
    /// Added after the scenery collider overlay (Ctrl+Shift+F8) and marks on the same map, measured in the level files:
    ///  - GEN_Buttress_Clad_1x_A: the collider (GEN_WallSolid_SideCover_1x_A_Col) is a plain slab; the drawn buttress has
    ///    chamfered, recessed edges, 50 cm and more shallower than the slab at 0.2-0.5 m and 2.0-2.1 m, and nothing drawn
    ///    beside the slab's sides from 2.3 m up. A shot just past it hit nothing to be seen (mark 2).
    ///  - GEN_WallRound_WndCladCrn_1x_R_A / _L_A: the window corner's collider runs 5-10 cm into the window opening from 0.7 to
    ///    1.7 m (mark 1, the right one; the left one is 5 cm proud along the same edge).
    ///  - NJR_LC_Supply_Crate_05x1_A: the box collider is about 5 cm bigger than the crate on every side, and closes the
    ///    10 cm gap between two crates side by side (marks 3, 4).
    ///  - NJR_LoCov_Sofa_2x1_A: its collider follows the sofa but about 4 cm high over the seat and armrests, and fills the
    ///    grooves between them (marks 5, 6).
    ///  - NJR_LC_CrateSmall_Rusty_1x1_A: box collider squared off where the drawn crate is bevelled, about 5 cm (second round
    ///    of marks, mark 1).
    ///  - GEN_LoCov_MetalFence_3x_A: four convex rail colliders. Their hulls fill the gaps between the rails over the outer
    ///    thirds of the fence, and nothing collides below the second rail, so a shot through a gap could hit and one at the
    ///    bottom rail went through it (marks 3, 4).
    ///  - NJ_IND_MetalWall_LoCov_B_1x: a metal panel with diagonal slots you can see through; its three convex colliders fill
    ///    the slots (about 5 cm wide, 0.30-0.45 m up), so bullets aimed through them stopped (third round, mark 1).
    ///  - GEN_Prop_Rock_A to _F (user, 2026-12-23): the big ones block shots with one to eight convex pieces that leave wedges
    ///    of the drawn rock uncovered (rock B: 0.15-0.3 m2 seen from the side), so a head behind the rock's edge could be aimed
    ///    at and hit through it (ambush map, marks 1 and 2). Rocks with no blocking collider (pebbles, far scenery) stay so.
    ///  - Every alien cover prop (ALN_LoCov_, ALN_HiCov_, ALN_Cover_; user: "everything, we want maximum fidelity"): organic
    ///    shapes wrapped in a pile of convex pieces. Measured in the nest levels, the share of collision sticking out more
    ///    than 10 cm past what is drawn: tube coral 21-34%, brain coral 17-30%, tentacles 19%, rocky coral 5-11%, spines 2-3%
    ///    (nest marks 1-4, 2026-12-16). A nest has hundreds of them, so copies of a prop share one collision mesh.
    ///  - Then every cover prop on every map (user, 2026-12-16: about 45 of some 680 cover prop kinds were listed): any prop
    ///    whose name has a cover token (<see cref="CoverName"/>: LoCov, HiCov, LowCov, HighCov, LC, HC or Cover between
    ///    underscores). Walls, buildings and floors don't carry these. Props matched this way only (not listed by name) are
    ///    left with their old collision when any drawn part uses a see-through material (cut-out or transparent: a wire
    ///    fence, a net, foliage, glass), where the drawn mesh would block shots through holes you can see through, and when
    ///    they are part of a unit or a tactical structure. The log counts what was left alone and why, by prop kind.
    ///  - Cut-out props (user, 2026-12-16): a wire fence is a solid panel whose holes are only in a cut-out texture. A prop
    ///    with cut-out materials (cover props, and NoCov ones such as IN_NoCov_WireFence_2x_B and IN_NoCov_WireSmallGate)
    ///    gets two drawn-shape colliders on the same object: its solid parts, and its cut-out parts (double-sided, with UVs,
    ///    kept only where the old collision already was). Shots through the holes of the second pass (CutoutShots). Props
    ///    with blended see-through materials (glass) are still left alone.
    /// </summary>
    internal static class PropDrawnColliders
    {
        private const string ColliderName = "TFTV_DrawnCollider";

        /// <summary>Prop root name prefixes (instances add " (n)" or "_V..." suffixes).</summary>
        private static readonly string[] Props =
        {
            "NJR_LoCov_Sofa_1x1_A",
            "NJR_LoCov_Sofa_2x1_A",
            "NJR_LC_Supply_Crate_05x1_A",
            "GEN_Buttress_Clad_1x_A",
            "GEN_WallRound_WndCladCrn_1x_R_A",
            "GEN_WallRound_WndCladCrn_1x_L_A",
            "NJR_LC_CrateSmall_Rusty_1x1_A",
            "GEN_LoCov_MetalFence_3x_A",
            "NJ_IND_MetalWall_LoCov_B_1x",
            "GEN_Prop_Rock_",
            "ALN_LoCov_",
            "ALN_HiCov_",
            "ALN_Cover_",
        };

        private const int IgnoreNavigationLayer = 26;

        private static int BlockingMask => PhoenixPoint.Common.Utils.UnityLayers.BlockingAll.value;

        /// <summary>A cover token between underscores (or at the end): NJR_LoCov_Sofa, NJR_LC_Supply_Crate, ALN_Cover_Tentacles.</summary>
        private static readonly System.Text.RegularExpressions.Regex CoverName = new System.Text.RegularExpressions.Regex(
            "_(LoCov|HiCov|LowCov|HighCov|LC|HC|Cover)(_|$| )", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>"No cover" props: taken only when they have cut-out parts (wire fences and gates).</summary>
        private static readonly System.Text.RegularExpressions.Regex NoCovName = new System.Text.RegularExpressions.Regex(
            "_NoCov_", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>Prepare's answer for a NoCov prop with nothing cut out: not ours, not logged.</summary>
        private const string NotOurs = "\u0001";

        /// <summary>Cut-out collision meshes made this mission => mask index of each triangle.</summary>
        private static readonly Dictionary<Mesh, int[]> CutTriangles = new Dictionary<Mesh, int[]>();

        private static bool Listed(string name)
        {
            for (int i = 0; i < Props.Length; i++)
            {
                if (name.StartsWith(Props[i], StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Collision meshes made this mission, by what they are built from (each drawn mesh and where it sits in the collider's
        /// space): copies of a prop share one, so it is built and cooked once.
        /// </summary>
        private static readonly Dictionary<string, Mesh> Shared = new Dictionary<string, Mesh>();
        private static int _reused;

        /// <summary>
        /// What the swap costs (user, 2026-12-16), logged as [PropCollider cost]: at mission start, time spent finding the
        /// props, building the meshes and handing them to the physics engine (which cooks them), and the triangles they add;
        /// in play, the cost of a ray against a prop, timed on a sample of props with the same rays against their old
        /// colliders and against the drawn one (Collider.Raycast: the narrow-phase test a shot runs on each collider its
        /// ray reaches), with how many of those rays each blocks.
        /// </summary>
        private static class Cost
        {
            internal const int SampledProps = 40;
            internal const int SamplesPerKind = 3;
            internal const int RaysPerProp = 32;

            internal static long ScanTicks, BuildTicks, BakeTicks, AssignTicks;
            internal static int BakeThreads, BakeFailed;
            internal static int CollidersOff, TrianglesBuilt, TrianglesInUse, Sampled, Rays, OldHits, NewHits, Differ, CutoutProps, CutTrianglesLeftOut;
            internal static long OldRayTicks, NewRayTicks;
            internal static readonly Dictionary<string, int> SampledKinds = new Dictionary<string, int>();

            internal static void Clear()
            {
                ScanTicks = BuildTicks = BakeTicks = AssignTicks = OldRayTicks = NewRayTicks = 0;
                BakeThreads = BakeFailed = 0;
                CollidersOff = TrianglesBuilt = TrianglesInUse = Sampled = Rays = OldHits = NewHits = Differ = CutoutProps = CutTrianglesLeftOut = 0;
                SampledKinds.Clear();
            }

            internal static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

            internal static double MicrosPerRay(long ticks) => Rays > 0 ? ticks * 1000000.0 / Stopwatch.Frequency / Rays : 0;

            /// <summary>Rays from all round a prop into its bounds, the same ones for its old and its new collision.</summary>
            internal static List<Ray> RaysFor(Transform root, Bounds bounds)
            {
                System.Random random = new System.Random(root.name.GetHashCode());
                float radius = bounds.extents.magnitude + 1f;
                List<Ray> rays = new List<Ray>(RaysPerProp);

                for (int i = 0; i < RaysPerProp; i++)
                {
                    Vector3 direction = new Vector3((float)random.NextDouble() * 2f - 1f, (float)random.NextDouble() * 2f - 1f, (float)random.NextDouble() * 2f - 1f);
                    Vector3 origin = bounds.center + (direction.sqrMagnitude > 0.0001f ? direction.normalized : Vector3.up) * radius;
                    Vector3 target = bounds.center + Vector3.Scale(bounds.extents * 0.8f,
                        new Vector3((float)random.NextDouble() * 2f - 1f, (float)random.NextDouble() * 2f - 1f, (float)random.NextDouble() * 2f - 1f));
                    rays.Add(new Ray(origin, target - origin));
                }

                return rays;
            }

            /// <summary>Times the rays against the colliders; true for each ray that hits any of them.</summary>
            internal static bool[] Cast(List<Ray> rays, IList<Collider> colliders, float length, out long ticks)
            {
                bool[] hits = new bool[rays.Count];
                long started = Stopwatch.GetTimestamp();

                for (int r = 0; r < rays.Count; r++)
                {
                    for (int c = 0; c < colliders.Count; c++)
                    {
                        if (colliders[c].Raycast(rays[r], out RaycastHit _, length))
                        {
                            hits[r] = true;
                        }
                    }
                }

                ticks = Stopwatch.GetTimestamp() - started;
                return hits;
            }
        }

        /// <summary>The prop's name without the instance suffixes " (n)" and "_V0.123".</summary>
        private static string BaseName(string name)
        {
            int cut = name.IndexOf(" (", StringComparison.Ordinal);
            name = cut > 0 ? name.Substring(0, cut) : name;
            int v = name.LastIndexOf("_V", StringComparison.Ordinal);

            if (v > 0 && v + 2 < name.Length && char.IsDigit(name[v + 2]))
            {
                name = name.Substring(0, v);
            }

            return name.TrimEnd();
        }

        /// <summary>
        /// Times 32 rays per sampled prop against its old and its drawn collision ([PropCollider cost], about 7 ms on a nest).
        /// Diagnostics: switch off (or remove with the rest of the cost logging) before release.
        /// </summary>
        internal static bool MeasureRays = true;

        /// <summary>
        /// Whether the swap runs (Ctrl+Shift+F7 flips it, live and for later missions this session): for comparing the game's
        /// physics cost with and without it ([PhysicsCost]). Diagnostic.
        /// </summary>
        internal static bool Enabled = true;

        /// <summary>How to put one swapped prop back as the game made it.</summary>
        private sealed class Undo
        {
            internal MeshCollider Collider;
            internal bool Added;
            internal Mesh OldMesh;
            internal bool OldConvex;
            internal MeshColliderCookingOptions OldCooking;
            internal List<Collider> TurnedOff;
        }

        private static readonly List<Undo> Undos = new List<Undo>();

        /// <summary>The drawn collision in use, some of it gone if its prop broke.</summary>
        internal static IEnumerable<Collider> Drawn => Undos.Select(u => (Collider)u.Collider);

        /// <summary>Ctrl+Shift+F7: puts every swapped prop back as the game made it, or swaps them again.</summary>
        internal static void Toggle()
        {
            try
            {
                Enabled = !Enabled;

                if (Enabled)
                {
                    TFTVLogger.Always("[PropCollider] Ctrl+Shift+F7: drawn-shape prop colliders switched back ON");
                    Apply();
                }
                else
                {
                    Stopwatch watch = Stopwatch.StartNew();
                    int restored = Restore();
                    TFTVLogger.Always($"[PropCollider] Ctrl+Shift+F7: drawn-shape prop colliders switched OFF, {restored} props back to the game's own collision " +
                        $"in {watch.ElapsedMilliseconds} ms (seam fillers are not added back; for a clean comparison reload the save, which keeps this setting)");
                }

                if (PropColliderOverlay.On)
                {
                    PropColliderOverlay.Rebuild();
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        private static int Restore()
        {
            int restored = 0;

            foreach (Undo undo in Undos)
            {
                if (undo.Collider == null)
                {
                    continue;
                }

                if (undo.Added)
                {
                    // Off now: Destroy only lands at the end of the frame, after the overlay is drawn again.
                    undo.Collider.enabled = false;
                    UnityEngine.Object.Destroy(undo.Collider);
                }
                else
                {
                    undo.Collider.sharedMesh = null;
                    undo.Collider.cookingOptions = undo.OldCooking;
                    undo.Collider.convex = undo.OldConvex;
                    undo.Collider.sharedMesh = undo.OldMesh;
                }

                foreach (Collider collider in undo.TurnedOff.Where(c => c != null))
                {
                    collider.enabled = true;
                }

                restored++;
            }

            Undos.Clear();
            CutoutShots.ForgetColliders();
            CutTriangles.Clear();

            foreach (Mesh mesh in Shared.Values.Where(m => m != null))
            {
                UnityEngine.Object.Destroy(mesh);
            }

            Shared.Clear();
            return restored;
        }

        /// <summary>A prop whose drawn collision is built and waits for the physics bake before it is swapped in.</summary>
        private sealed class Pending
        {
            internal Transform Root;
            internal string Kind;
            internal List<Collider> Blocking;
            internal Mesh Mesh;
            internal Mesh CutMesh;
            internal List<Ray> Rays;
            internal bool[] OldHits;
            internal float Length;
        }

        private static readonly List<Pending> Pendings = new List<Pending>();

        /// <summary>Outermost listed-prop ancestor (or null) of each transform looked at this mission.</summary>
        private static readonly Dictionary<Transform, Transform> Outer = new Dictionary<Transform, Transform>();

        /// <summary>Cooking options a new MeshCollider gets: Physics.BakeMesh bakes with these, and a collider only reuses a bake made with its own options.</summary>
        private static MeshColliderCookingOptions? _defaultCooking;

        internal static void Apply()
        {
            try
            {
                if (!Enabled)
                {
                    TFTVLogger.Always("[PropCollider] switched off with Ctrl+Shift+F7 this session: props keep the game's own collision");
                    return;
                }

                Stopwatch watch = Stopwatch.StartNew();
                Undos.RemoveAll(u => u.Collider == null);
                Shared.Clear();
                CutTriangles.Clear();
                CutoutShots.Clear();
                Pendings.Clear();
                Outer.Clear();
                _reused = 0;
                Cost.Clear();
                HashSet<Transform> roots = new HashSet<Transform>();

                // Every listed prop has a shot-blocking collider on, or there is nothing to swap: start from those, far fewer
                // than the drawn meshes, and look at each parent once.
                foreach (Collider collider in UnityEngine.Object.FindObjectsOfType<Collider>())
                {
                    if (collider == null || !collider.enabled || collider.isTrigger || ((1 << collider.gameObject.layer) & BlockingMask) == 0)
                    {
                        continue;
                    }

                    Transform root = RootOf(collider.transform) ?? NoCovRootOf(collider.transform);

                    if (root != null)
                    {
                        roots.Add(root);
                    }
                }

                Cost.ScanTicks = watch.ElapsedTicks;
                // Reason => prop kind (with the material, for see-through ones) => count.
                Dictionary<string, Dictionary<string, int>> problems = new Dictionary<string, Dictionary<string, int>>();
                int alreadyDone = 0;

                foreach (Transform root in roots)
                {
                    string problem = Prepare(root);

                    if (problem == "")
                    {
                        alreadyDone++;
                    }
                    else if (problem != null && problem != NotOurs)
                    {
                        int colon = problem.IndexOf(": ", StringComparison.Ordinal);
                        string reason = colon > 0 ? problem.Substring(0, colon) : problem;
                        string what = BaseName(root.name) + (colon > 0 ? $" ({problem.Substring(colon + 2)})" : "");

                        if (!problems.TryGetValue(reason, out Dictionary<string, int> kinds))
                        {
                            kinds = new Dictionary<string, int>();
                            problems[reason] = kinds;
                        }

                        kinds[what] = kinds.TryGetValue(what, out int seen) ? seen + 1 : 1;
                    }
                }

                Bake();

                Dictionary<string, int> perProp = new Dictionary<string, int>();

                foreach (Pending pending in Pendings)
                {
                    Swap(pending);
                    perProp[pending.Kind] = perProp.TryGetValue(pending.Kind, out int n) ? n + 1 : 1;
                }

                int done = Pendings.Count;
                Pendings.Clear();
                Outer.Clear();
                watch.Stop();
                CutoutShots.DropUnusedReads();

                if (roots.Count > 0)
                {
                    TFTVLogger.Always($"[PropCollider] {done} of {roots.Count} cover prop(s) now block shots with their drawn shape " +
                        $"({perProp.Count} kinds: {string.Join(", ", perProp.OrderByDescending(p => p.Value).Take(30).Select(p => $"{p.Key} x{p.Value}"))}" +
                            $"{(perProp.Count > 30 ? $" and {perProp.Count - 30} more kinds" : "")}), " +
                        $"{Shared.Count} collision meshes built, {_reused} shared by copies, {watch.ElapsedMilliseconds} ms" +
                        (alreadyDone > 0 ? $"; {alreadyDone} done already" : "") +
                        "");

                    foreach (KeyValuePair<string, Dictionary<string, int>> reason in problems.OrderByDescending(r => r.Value.Values.Sum()))
                    {
                        TFTVLogger.Always($"[PropCollider] left alone, {reason.Key}: {reason.Value.Values.Sum()} props of {reason.Value.Count} kinds " +
                            $"({string.Join(", ", reason.Value.OrderByDescending(k => k.Value).Take(25).Select(k => $"{k.Key} x{k.Value}"))}" +
                            $"{(reason.Value.Count > 25 ? $" and {reason.Value.Count - 25} more" : "")})");
                    }

                    if (Cost.CutoutProps > 0 || CutoutShots.MaskCount > 0)
                    {
                        TFTVLogger.Always($"[PropCollider] {Cost.CutoutProps} props got collision for their cut-out parts, shots through its holes ({CutoutShots.MaskCount} textures, " +
                            $"{CutoutShots.ReadsReused} of them kept from an earlier load, read " +
                            $"in {Cost.Ms(CutoutShots.MaskTicks):0} ms; {Cost.CutTrianglesLeftOut} see-through triangles left out where the old collision wasn't)");
                    }

                    double watchMs = watch.ElapsedTicks * 1000.0 / Stopwatch.Frequency;
                    double scanMs = Cost.Ms(Cost.ScanTicks), buildMs = Cost.Ms(Cost.BuildTicks), bakeMs = Cost.Ms(Cost.BakeTicks), assignMs = Cost.Ms(Cost.AssignTicks);
                    double sampleMs = Cost.Ms(Cost.OldRayTicks + Cost.NewRayTicks);
                    TFTVLogger.Always($"[PropCollider cost] mission start: {watchMs:0} ms = finding props {scanMs:0} ms, building meshes {buildMs:0} ms, " +
                        $"baking them for physics {bakeMs:0} ms (up to {Cost.BakeThreads} threads{(Cost.BakeFailed > 0 ? $", {Cost.BakeFailed} failed and cooked on assignment" : "")}), " +
                        $"swapping colliders {assignMs:0} ms, ray sample {sampleMs:0} ms, the rest {Math.Max(0, watchMs - scanMs - buildMs - bakeMs - assignMs - sampleMs):0} ms; " +
                        $"{Cost.CollidersOff} old colliders replaced by {done} drawn ones; {Cost.TrianglesBuilt} triangles built, {Cost.TrianglesInUse} in use counting copies");

                    if (Cost.Rays > 0)
                    {
                        TFTVLogger.Always($"[PropCollider cost] per ray against a prop, {Cost.Rays} rays at {Cost.Sampled} props ({string.Join(", ", Cost.SampledKinds.Keys.Take(12))}): " +
                            $"old collision {Cost.MicrosPerRay(Cost.OldRayTicks):0.00} us, drawn {Cost.MicrosPerRay(Cost.NewRayTicks):0.00} us; " +
                            $"rays blocked: old {100.0 * Cost.OldHits / Cost.Rays:0}%, drawn {100.0 * Cost.NewHits / Cost.Rays:0}%; {Cost.Differ} rays changed");
                    }
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        /// <summary>
        /// The outermost ancestor named for a listed prop: a prop's own parts can start with its name too (the NJ metal
        /// panel's colliders are NJ_IND_MetalWall_LoCov_B_1x_1_COL and _2_COL under NJ_IND_MetalWall_LoCov_B_1x (2)_V...).
        /// Each transform is looked at once a mission: props sit in shared containers.
        /// </summary>
        private static Transform RootOf(Transform t)
        {
            if (t == null)
            {
                return null;
            }

            if (Outer.TryGetValue(t, out Transform known))
            {
                return known;
            }

            Transform above = RootOf(t.parent);
            Transform root = above ?? (Matches(t.name) ? t : null);
            Outer[t] = root;
            return root;
        }

        private static bool Matches(string name)
        {
            return Listed(name) || CoverName.IsMatch(name);
        }

        /// <summary>The outermost "NoCov" ancestor, for colliders under no cover prop: taken only if it has cut-out parts.</summary>
        private static Transform NoCovRootOf(Transform t)
        {
            Transform root = null;

            for (Transform p = t; p != null; p = p.parent)
            {
                if (NoCovName.IsMatch(p.name))
                {
                    root = p;
                }
            }

            return root;
        }

        /// <summary>
        /// Builds (or finds the shared) drawn collision for one prop and queues it. Returns null when queued, "" when it was
        /// done already, else why not.
        /// </summary>
        private static string Prepare(Transform root)
        {
            string problem = PrepareProp(root);

            // A "NoCov" prop is ours only for its cut-out parts: anything else about it isn't worth a log line.
            return problem != null && problem != "" && !Listed(root.name) && !CoverName.IsMatch(root.name) ? NotOurs : problem;
        }

        private static string PrepareProp(Transform root)
        {
            if (root.GetComponentsInChildren<MeshCollider>(true).Any(c => c.sharedMesh != null && c.sharedMesh.name.StartsWith(ColliderName, StringComparison.Ordinal)))
            {
                return "";
            }

            List<Collider> blocking = root.GetComponentsInChildren<Collider>(false)
                .Where(c => c != null && c.enabled && !c.isTrigger && ((1 << c.gameObject.layer) & BlockingMask) != 0)
                .ToList();

            if (blocking.Count == 0)
            {
                return "no shot-blocking collider on";
            }

            // The first collider's object gets the drawn shape and keeps its layer. Some rocks (GEN_Prop_Rock_F) have it on the
            // layer movement ignores and their obstacle pieces below it: take one of those, or units could walk through.
            if (blocking[0].gameObject.layer == IgnoreNavigationLayer && root.name.StartsWith("GEN_Prop_Rock_", StringComparison.Ordinal))
            {
                blocking = blocking.OrderBy(c => c.gameObject.layer == IgnoreNavigationLayer ? 1 : 0).ToList();
            }

            List<MeshFilter> drawn = DrawnMeshes(root);

            if (drawn.Count == 0)
            {
                return "no drawn mesh";
            }

            MeshFilter batched = drawn.FirstOrDefault(f => f.sharedMesh.name.StartsWith("Combined Mesh", StringComparison.Ordinal));

            if (batched != null)
            {
                return "drawn mesh merged into a combined mesh";
            }

            MeshFilter unreadable = drawn.FirstOrDefault(f => !f.sharedMesh.isReadable);

            if (unreadable != null)
            {
                return $"drawn mesh can't be read: {unreadable.sharedMesh.name}";
            }

            bool listed = Listed(root.name);
            List<Material> materials = drawn.SelectMany(f => f.GetComponent<Renderer>()?.sharedMaterials ?? new Material[0]).Where(m => m != null).ToList();
            bool cutouts = materials.Any(CutoutShots.IsCutout);

            if (!listed && !CoverName.IsMatch(root.name) && !cutouts)
            {
                return NotOurs;
            }

            if (!listed && (root.GetComponentInParent<PhoenixPoint.Tactical.Entities.TacticalActorBase>() != null
                || root.GetComponentInChildren<PhoenixPoint.Tactical.Entities.TacticalActorBase>(true) != null))
            {
                return "part of a unit or tactical structure";
            }

            Pending pending = new Pending { Root = root, Kind = BaseName(root.name), Blocking = blocking };

            if (MeasureRays && Cost.Sampled < Cost.SampledProps
                && (!Cost.SampledKinds.TryGetValue(pending.Kind, out int sampled) || sampled < Cost.SamplesPerKind))
            {
                Bounds bounds = blocking[0].bounds;
                blocking.ForEach(c => bounds.Encapsulate(c.bounds));
                pending.Rays = Cost.RaysFor(root, bounds);
                pending.Length = (bounds.extents.magnitude + 1f) * 2f;
                pending.OldHits = Cost.Cast(pending.Rays, blocking, pending.Length, out long oldTicks);
                Cost.OldRayTicks += oldTicks;
                Cost.Sampled++;
                Cost.SampledKinds[pending.Kind] = sampled + 1;
            }

            long buildStarted = Stopwatch.GetTimestamp();
            Matrix4x4 toCollider = blocking[0].transform.worldToLocalMatrix;
            Matrix4x4[] placed = drawn.Select(f => toCollider * f.transform.localToWorldMatrix).ToArray();
            System.Text.StringBuilder key = new System.Text.StringBuilder();

            for (int f = 0; f < drawn.Count; f++)
            {
                key.Append(drawn[f].sharedMesh.GetInstanceID()).Append(':');

                // Rows 0-2 by row and column: the whole affine placement, translation included (the flat indexer is
                // column-major, so its first 12 entries leave the translation out; Codex review of PR #124).
                for (int row = 0; row < 3; row++)
                {
                    for (int column = 0; column < 4; column++)
                    {
                        key.Append(Mathf.RoundToInt(placed[f][row, column] * 1000f)).Append(',');
                    }
                }

                // What BuildMeshes makes of each submesh's material: solid, blended, or which cut-out mask (the mask
                // carries the texture, tiling and cutoff). Copies drawn with other materials must not share the meshes
                // and their triangle-to-mask table (Codex review of PR #125).
                Material[] partMaterials = drawn[f].GetComponent<Renderer>()?.sharedMaterials ?? new Material[0];
                bool hasUVs = drawn[f].sharedMesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord0);

                for (int s = 0; s < drawn[f].sharedMesh.subMeshCount; s++)
                {
                    Material material = partMaterials.Length > 0 ? partMaterials[Math.Min(s, partMaterials.Length - 1)] : null;
                    int mask = cutouts && hasUVs && CutoutShots.IsCutout(material) ? CutoutShots.MaskFor(material) : -1;
                    key.Append(mask >= 0 ? "m" + mask : CutoutShots.IsTransparent(material) ? "t" : "s").Append(',');
                }

                key.Append('|');
            }

            if (cutouts)
            {
                // The cut-out part is kept only where the old collision was, so copies share it only with the same layout.
                key.Append("cut:");

                foreach (Collider old in blocking)
                {
                    Matrix4x4 m = toCollider * old.transform.localToWorldMatrix;
                    key.Append(old.GetType().Name).Append(old is MeshCollider oldMesh && oldMesh.sharedMesh != null ? oldMesh.sharedMesh.GetInstanceID() : 0).Append('@');

                    for (int row = 0; row < 3; row++)
                    {
                        for (int column = 0; column < 4; column++)
                        {
                            key.Append(Mathf.RoundToInt(m[row, column] * 1000f)).Append(',');
                        }
                    }

                    key.Append(';');
                }
            }

            string solidKey = key + "|solid", cutKey = key + "|cut";

            if (Shared.TryGetValue(solidKey, out Mesh solid) | Shared.TryGetValue(cutKey, out Mesh cut))
            {
                _reused++;
            }
            else
            {
                BuildMeshes(pending.Kind, drawn, placed, blocking, cutouts, out solid, out cut);

                if (solid != null)
                {
                    Shared[solidKey] = solid;
                }

                if (cut != null)
                {
                    Shared[cutKey] = cut;
                }
            }

            Cost.BuildTicks += Stopwatch.GetTimestamp() - buildStarted;

            if (solid == null && cut == null)
            {
                return "nothing drawn where its collision is";
            }

            pending.Mesh = solid;
            pending.CutMesh = cut;
            Cost.TrianglesInUse += (int)(((solid != null ? solid.GetIndexCount(0) : 0) + (cut != null ? cut.GetIndexCount(0) : 0)) / 3);
            Pendings.Add(pending);
            return null;
        }

        /// <summary>
        /// The prop's drawn shape in the first collider's space: one mesh of its solid parts, and one of its cut-out parts
        /// (materials whose texture has real holes), with UVs, each triangle both ways round so a ray from either side meets
        /// it, and only where the old collision was (within 5 cm), so leaves and the like don't start stopping shots.
        /// Blended parts (decals, glass) go with the solid ones, also only where the old collision was.
        /// </summary>
        private static void BuildMeshes(string kind, List<MeshFilter> drawn, Matrix4x4[] placed, List<Collider> blocking, bool cutouts,
            out Mesh solid, out Mesh cut)
        {
            List<Vector3> solidVertices = new List<Vector3>();
            List<int> solidTriangles = new List<int>();
            List<Vector3> cutVertices = new List<Vector3>();
            List<Vector2> cutUVs = new List<Vector2>();
            List<int> cutTriangles = new List<int>();
            List<int> cutMasks = new List<int>();
            Matrix4x4 toWorld = blocking[0].transform.localToWorldMatrix;

            for (int f = 0; f < drawn.Count; f++)
            {
                Matrix4x4 m = placed[f];
                Mesh source = drawn[f].sharedMesh;
                Vector3[] vertices = source.vertices.Select(v => m.MultiplyPoint3x4(v)).ToArray();
                Material[] materials = drawn[f].GetComponent<Renderer>()?.sharedMaterials ?? new Material[0];
                Vector2[] uvs = null;
                int solidStart = -1;

                for (int s = 0; s < source.subMeshCount; s++)
                {
                    Material material = materials.Length > 0 ? materials[Math.Min(s, materials.Length - 1)] : null;
                    int[] triangles = source.GetTriangles(s);
                    int mask = -1;

                    if (cutouts && CutoutShots.IsCutout(material))
                    {
                        uvs = uvs ?? source.uv;
                        mask = uvs != null && uvs.Length == vertices.Length ? CutoutShots.MaskFor(material) : -1;
                    }

                    if (mask < 0 && CutoutShots.IsTransparent(material))
                    {
                        // Blended parts (sign and dirt decals, glass) stay solid, but only on the old collision: a decal
                        // or glow card sticking out of the prop must not start stopping shots.
                        if (solidStart < 0)
                        {
                            solidStart = solidVertices.Count;
                            solidVertices.AddRange(vertices);
                        }

                        for (int t = 0; t + 2 < triangles.Length; t += 3)
                        {
                            if (NearOldCollision(blocking, toWorld.MultiplyPoint3x4((vertices[triangles[t]] + vertices[triangles[t + 1]] + vertices[triangles[t + 2]]) / 3f)))
                            {
                                solidTriangles.Add(triangles[t] + solidStart);
                                solidTriangles.Add(triangles[t + 1] + solidStart);
                                solidTriangles.Add(triangles[t + 2] + solidStart);
                            }
                            else
                            {
                                Cost.CutTrianglesLeftOut++;
                            }
                        }

                        continue;
                    }

                    if (mask < 0)
                    {
                        if (solidStart < 0)
                        {
                            solidStart = solidVertices.Count;
                            solidVertices.AddRange(vertices);
                        }

                        solidTriangles.AddRange(triangles.Select(i => i + solidStart));
                        continue;
                    }

                    for (int t = 0; t + 2 < triangles.Length; t += 3)
                    {
                        int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];

                        if (!NearOldCollision(blocking, toWorld.MultiplyPoint3x4((vertices[a] + vertices[b] + vertices[c]) / 3f)))
                        {
                            Cost.CutTrianglesLeftOut++;
                            continue;
                        }

                        int start = cutVertices.Count;
                        cutVertices.Add(vertices[a]);
                        cutVertices.Add(vertices[b]);
                        cutVertices.Add(vertices[c]);
                        cutUVs.Add(uvs[a]);
                        cutUVs.Add(uvs[b]);
                        cutUVs.Add(uvs[c]);
                        cutTriangles.AddRange(new[] { start, start + 1, start + 2, start, start + 2, start + 1 });
                        cutMasks.Add(mask);
                        cutMasks.Add(mask);
                    }
                }
            }

            solid = solidTriangles.Count > 0 ? MakeMesh($"{ColliderName} {kind}", solidVertices, solidTriangles, null) : null;
            cut = cutTriangles.Count > 0 ? MakeMesh($"{ColliderName} {kind} cut-out", cutVertices, cutTriangles, cutUVs) : null;

            if (cut != null)
            {
                CutTriangles[cut] = cutMasks.ToArray();
            }
        }

        private static Mesh MakeMesh(string name, List<Vector3> vertices, List<int> triangles, List<Vector2> uvs)
        {
            Mesh mesh = new Mesh { name = name };

            if (vertices.Count > 65000)
            {
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            }

            mesh.SetVertices(vertices);

            if (uvs != null)
            {
                mesh.SetUVs(0, uvs);
            }

            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            Cost.TrianglesBuilt += triangles.Count / 3;
            return mesh;
        }

        /// <summary>Within 5 cm of one of the prop's old shot-blocking colliders (inside its bounds, for a non-convex mesh).</summary>
        private static bool NearOldCollision(List<Collider> blocking, Vector3 point)
        {
            foreach (Collider old in blocking)
            {
                if (old is MeshCollider mesh && !mesh.convex)
                {
                    Bounds bounds = old.bounds;
                    bounds.Expand(0.1f);

                    if (bounds.Contains(point))
                    {
                        return true;
                    }
                }
                else if ((old.ClosestPoint(point) - point).sqrMagnitude <= 0.0025f)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Readies each collision mesh for the physics engine once, on several threads (Physics.BakeMesh is thread-safe and keeps
        /// the result on the mesh). Without it every collider handed a mesh cooked its own copy: 145 cooks for 17 meshes on a nest.
        /// </summary>
        private static void Bake()
        {
            long started = Stopwatch.GetTimestamp();
            int[] ids = Shared.Values.Select(m => m.GetInstanceID()).ToArray();
            int failed = 0;

            try
            {
                System.Threading.Tasks.Parallel.For(0, ids.Length, i =>
                {
                    try
                    {
                        Physics.BakeMesh(ids[i], false);
                    }
                    catch
                    {
                        System.Threading.Interlocked.Increment(ref failed);
                    }
                });
            }
            catch (Exception e)
            {
                // No threads to be had: the colliders cook the meshes as they get them, as before.
                failed = ids.Length;
                TFTVLogger.Always($"[PropCollider] baking in parallel failed ({e.GetType().Name}: {e.Message}); meshes cook on assignment");
            }

            Cost.BakeThreads = Math.Min(Environment.ProcessorCount, Math.Max(1, ids.Length));
            Cost.BakeFailed = failed;
            Cost.BakeTicks = Stopwatch.GetTimestamp() - started;
        }

        /// <summary>Hands the prop its drawn collision and switches its old pieces off.</summary>
        private static void Swap(Pending pending)
        {
            long started = Stopwatch.GetTimestamp();

            if (_defaultCooking == null)
            {
                GameObject probe = new GameObject("TFTV_CookingProbe");
                _defaultCooking = probe.AddComponent<MeshCollider>().cookingOptions;
                UnityEngine.Object.DestroyImmediate(probe);
            }

            Collider first = pending.Blocking[0];
            MeshCollider collider = first as MeshCollider;
            Undo undo = new Undo { TurnedOff = new List<Collider>(pending.Blocking.Skip(1)) };

            if (collider == null)
            {
                collider = first.gameObject.AddComponent<MeshCollider>();
                collider.sharedMaterial = first.sharedMaterial;
                first.enabled = false;
                undo.Added = true;
                undo.TurnedOff.Add(first);
            }
            else
            {
                undo.OldMesh = collider.sharedMesh;
                undo.OldConvex = collider.convex;
                undo.OldCooking = collider.cookingOptions;
                // Dropped first, or making it non-convex would cook the old convex piece as a triangle mesh for nothing.
                collider.sharedMesh = null;
            }

            undo.Collider = collider;
            Undos.Add(undo);

            collider.convex = false;
            collider.cookingOptions = _defaultCooking.Value;
            collider.sharedMesh = pending.Mesh ?? pending.CutMesh;
            collider.enabled = true;

            if (pending.Mesh == null)
            {
                CutoutShots.Register(collider, CutTriangles.TryGetValue(pending.CutMesh, out int[] only) ? only : null);
                Cost.CutoutProps++;
            }
            else if (pending.CutMesh != null)
            {
                // A second collider on the same object, so a hit on the wire still counts on the breakable prop.
                MeshCollider cutCollider = first.gameObject.AddComponent<MeshCollider>();
                cutCollider.sharedMaterial = first.sharedMaterial;
                cutCollider.convex = false;
                cutCollider.cookingOptions = _defaultCooking.Value;
                cutCollider.sharedMesh = pending.CutMesh;
                cutCollider.enabled = true;
                Undos.Add(new Undo { Collider = cutCollider, Added = true, TurnedOff = new List<Collider>() });
                CutoutShots.Register(cutCollider, CutTriangles.TryGetValue(pending.CutMesh, out int[] masks) ? masks : null);
                Cost.CutoutProps++;
            }

            foreach (Collider other in pending.Blocking.Skip(1))
            {
                other.enabled = false;
            }

            Cost.AssignTicks += Stopwatch.GetTimestamp() - started;
            Cost.CollidersOff += pending.Blocking.Count;

            if (pending.Rays != null)
            {
                bool[] newHits = Cost.Cast(pending.Rays, new Collider[] { collider }, pending.Length, out long newTicks);
                Cost.NewRayTicks += newTicks;
                Cost.Rays += pending.Rays.Count;

                for (int r = 0; r < pending.Rays.Count; r++)
                {
                    Cost.OldHits += pending.OldHits[r] ? 1 : 0;
                    Cost.NewHits += newHits[r] ? 1 : 0;
                    Cost.Differ += pending.OldHits[r] != newHits[r] ? 1 : 0;
                }
            }
        }

        /// <summary>The prop's drawn meshes that are on; only the most detailed level where it has levels of detail.</summary>
        private static List<MeshFilter> DrawnMeshes(Transform root)
        {
            HashSet<Renderer> skip = new HashSet<Renderer>();

            foreach (LODGroup group in root.GetComponentsInChildren<LODGroup>(true))
            {
                LOD[] lods = group.GetLODs();

                for (int i = 1; i < lods.Length; i++)
                {
                    foreach (Renderer r in lods[i].renderers.Where(r => r != null))
                    {
                        skip.Add(r);
                    }
                }
            }

            return root.GetComponentsInChildren<MeshRenderer>(false)
                .Where(r => r != null && r.enabled && !skip.Contains(r))
                .Select(r => r.GetComponent<MeshFilter>())
                .Where(f => f != null && f.sharedMesh != null)
                .ToList();
        }
    }
}
