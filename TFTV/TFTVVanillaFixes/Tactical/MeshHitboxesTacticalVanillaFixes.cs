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
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Vanilla: units are hit-tested with simple capsules and boxes along their skeleton, not with the body the player
    /// sees. Where a mesh is bulkier than its capsules, shots through the visible body miss. Found with the Anu heavy
    /// berserker (worn by Forsaken): its Regenerator torso is about 0.7 x 0.6 x 0.7 m around a chest capsule of radius
    /// 0.15, so free aim at its hump showed no prediction and the shot hit the scenery behind (playtest 2026-12-12).
    /// Widening the capsules made the hit box far bigger than the body; the user wants the hit box to be exactly what
    /// is drawn.
    ///
    /// Only body parts whose drawn meshes stick out of the unit's vanilla hit colliders get one (judged once per body
    /// part def, the first time a shot can reach a unit wearing it: more than 20% of a sample of its drawn surface lies
    /// over 6 cm outside every vanilla hit collider). Such a part gets mesh colliders of the exact shape of its drawn
    /// meshes: each skinned mesh
    /// under the part's visual root is baked from its current pose; each rigid mesh uses its own mesh. Every collider
    /// sits under one of that part's own vanilla hit colliders (named EXT_TargetCollider, layer Characters), so a hit
    /// on it counts on that body part, and it moves with that bone between bakes. The vanilla colliders stay (they
    /// mostly lie inside the mesh). Weapons and other held items keep their vanilla colliders.
    ///
    /// Baking costs about 0.7 ms per mesh (4-6 ms for a heavy berserker's 7), so it is done only where a shot can
    /// go and only when the pose changed (any bone turned more than 0.5 degrees or moved 5 mm): for units near the
    /// free-aim reticle ray (at most every 0.15 s), near the line of a damage prediction (0.25 s), and near the line of
    /// each bullet right before it is fired (0.05 s). The shooter is never baked for its own shot. A part whose
    /// colliders, meshes or unit are off (dead, hidden, disabled) has its mesh colliders off; a unit's go when it dies.
    /// Verdicts are kept in a record between sessions (TFTV_MeshHitboxRecord.tsv next to Player.log), so each def is
    /// checked once ever; the aim is a closed list of bad defs (<see cref="KnownBad"/>), after which nothing is checked.
    /// TFTV.log: [MeshHitbox].
    /// </summary>
    internal static class MeshHitboxesTacticalVanillaFixes
    {
        private const string HitColliderName = "EXT_TargetCollider";
        private const float RotationTolerance = 0.5f;
        private const float PositionTolerance = 0.005f;
        private const float SlowBakeMs = 8f;
        private const int MaxFitLogs = 12;
        private const int MaxSlowBakeLogs = 20;
        private const int MaxProblemLogs = 30;

        private const MeshColliderCookingOptions Cooking = MeshColliderCookingOptions.EnableMeshCleaning | MeshColliderCookingOptions.WeldColocatedVertices;

        private sealed class Piece
        {
            public Renderer Renderer;
            public SkinnedMeshRenderer Skinned;
            public TacticalItem Item;
            public Collider Host;
            public List<Collider> Hosts;
            public MeshCollider Collider;
            public Mesh Mesh;
            public Quaternion[] LastRotations;
            public Vector3[] LastPositions;
        }

        private sealed class Candidate
        {
            public TacticalItem Item;
            public List<Renderer> Renderers;
        }

        private sealed class Hitbox
        {
            public TacticalActor Actor;
            public readonly List<Piece> Pieces = new List<Piece>();
            public readonly List<Candidate> Pending = new List<Candidate>();
            public float LastBake = -100f;
            public float Radius = 2f;
            public bool ReportedOff;
        }

        private static readonly Dictionary<TacticalActor, Hitbox> Hitboxes = new Dictionary<TacticalActor, Hitbox>();

        /// <summary>Per body part def: whether its drawn meshes stick out of its vanilla hit box enough to need a mesh one.</summary>
        private static readonly Dictionary<string, bool> Decisions = new Dictionary<string, bool>();

        /// <summary>
        /// The closed list of body part defs whose drawn meshes stick out of their vanilla hit box, to be filled from
        /// the record once enough of the game has been seen. While <see cref="ClosedListFinal"/> is false, these count
        /// as bad and every def not in the record is still checked; once true, only these get a mesh hit box and
        /// nothing is checked or recorded.
        /// </summary>
        private static readonly HashSet<string> KnownBad = new HashSet<string>
        {
            // Bulky regenerator armour over thin capsules (2026-12-12 dump). The check called them good on a Fallen One
            // (Valyndor, 2026-12-13: 0 % outside, farthest 0.00 m, not credible), and on 2026-12-14 the user again could
            // not hit or get a prediction on the armour.
            "AN_Berserker_Heavy_Torso_BodyPartDef",
            "AN_Berserker_Heavy_LeftArm_BodyPartDef",
            "AN_Berserker_Heavy_RightArm_BodyPartDef",
        };

        private const bool ClosedListFinal = false;

        /// <summary>
        /// Every verdict ever made, kept between sessions (outside the mod folder, which a deploy replaces), so a def
        /// is checked once ever, not once per session: def, bad/good, share of drawn points outside, farthest point
        /// outside (m), unit it was judged on, date.
        /// </summary>
        private static string RecordPath => System.IO.Path.Combine(Application.persistentDataPath, "TFTV_MeshHitboxRecord.tsv");

        private static bool _recordLoaded;

        private static void LoadRecord()
        {
            if (_recordLoaded)
            {
                return;
            }

            _recordLoaded = true;

            foreach (string def in KnownBad)
            {
                Decisions[def] = true;
            }

            if (ClosedListFinal)
            {
                TFTVLogger.Always($"[MeshHitbox] closed list: {KnownBad.Count} body parts get a mesh hit box, nothing else is checked");
                return;
            }

            try
            {
                if (System.IO.File.Exists(RecordPath))
                {
                    foreach (string line in System.IO.File.ReadAllLines(RecordPath))
                    {
                        string[] fields = line.Split('\t');

                        if (fields.Length >= 2 && !KnownBad.Contains(fields[0]))
                        {
                            Decisions[fields[0]] = fields[1] == "bad";
                        }
                    }
                }

                TFTVLogger.Always($"[MeshHitbox] record {RecordPath}: {Decisions.Count} body parts known, {Decisions.Count(d => d.Value)} bad " +
                    $"({string.Join(", ", Decisions.Where(d => d.Value).Select(d => d.Key))})");
            }
            catch (Exception e)
            {
                TFTVLogger.Always($"[MeshHitbox] can't read the record {RecordPath}: {e.Message}");
            }
        }

        private static void Record(string def, bool bad, float share, float farthest, string unit)
        {
            try
            {
                System.IO.File.AppendAllText(RecordPath,
                    $"{def}\t{(bad ? "bad" : "good")}\t{share:0.00}\t{farthest:0.00}\t{unit}\t{DateTime.Now:yyyy-MM-dd}{Environment.NewLine}");
            }
            catch (Exception e)
            {
                TFTVLogger.Always($"[MeshHitbox] can't write the record {RecordPath}: {e.Message}");
            }
        }

        /// <summary>The verdict for a def if known; with the closed list final, every def is known.</summary>
        private static bool TryGetDecision(string def, out bool needed)
        {
            LoadRecord();

            if (ClosedListFinal)
            {
                needed = KnownBad.Contains(def);
                return true;
            }

            return Decisions.TryGetValue(def, out needed);
        }

        private const int SamplesPerMesh = 200;
        private const float OutsideTolerance = 0.06f;
        private const float OutsideShare = 0.2f;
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

        /// <summary>The part's own vanilla hit collider that is on (largest if several), else any of them.</summary>
        private static Collider PickHost(List<Collider> hosts)
        {
            Collider best = null;
            float bestSize = -1f;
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
                        float size = c.bounds.size.sqrMagnitude;

                        if (size > bestSize)
                        {
                            bestSize = size;
                            best = c;
                        }
                    }
                }
            }

            return best ?? fallback;
        }

        /// <summary>Tags the colliders this class adds, so they are never taken for a vanilla host.</summary>
        private sealed class Marker : MonoBehaviour
        {
        }

        private static void Create(TacticalActor actor)
        {
            if (actor == null || Hitboxes.ContainsKey(actor) || actor.BodyState == null)
            {
                return;
            }

            Hitbox hitbox = new Hitbox { Actor = actor };

            // GetAllBodyparts lists BodyPartAspects, not items. The first general build cast them to items, found
            // none, and never made a hit box (v1.1.4.38, Blathergut's log had no [MeshHitbox] line at all).
            List<TacticalItem> items = actor.BodyState.GetAllBodyparts()
                .Where(a => a?.OwnerItem != null)
                .Select(a => a.OwnerItem)
                .Distinct()
                .ToList();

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

                if (TryGetDecision(item.ItemDef.name, out bool needed) && !needed)
                {
                    continue;
                }

                List<Renderer> renderers = item.VisualRoot.GetComponentsInChildren<Renderer>(true)
                    .Where(r => r is SkinnedMeshRenderer s ? s.sharedMesh != null : r is MeshRenderer && r.GetComponent<MeshFilter>()?.sharedMesh != null)
                    .ToList();

                if (renderers.Count == 0)
                {
                    continue;
                }

                if (needed)
                {
                    AddPieces(hitbox, item, renderers);
                }
                else
                {
                    hitbox.Pending.Add(new Candidate { Item = item, Renderers = renderers });
                }
            }

            if (hitbox.Pieces.Count > 0 || hitbox.Pending.Count > 0)
            {
                Hitboxes[actor] = hitbox;
            }
        }

        private static void AddPieces(Hitbox hitbox, TacticalItem item, List<Renderer> renderers)
        {
            List<Collider> hosts = HostCandidates(item);
            Collider host = PickHost(hosts);

            if (host == null)
            {
                Problem("nohost " + item.ItemDef.name, $"{NameOf(hitbox.Actor)} {item.ItemDef.name}: no hit collider of its own, its meshes keep the vanilla hit box");
                return;
            }

            foreach (Renderer renderer in renderers)
            {
                SkinnedMeshRenderer skinned = renderer as SkinnedMeshRenderer;
                Mesh mesh;

                if (skinned != null)
                {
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
                collider.cookingOptions = Cooking;
                collider.enabled = false;

                hitbox.Pieces.Add(new Piece { Renderer = renderer, Skinned = skinned, Item = item, Host = host, Hosts = hosts, Collider = collider, Mesh = mesh });
            }
        }

        /// <summary>
        /// Whether a body part needs a mesh hit box: a sample of its drawn surface (up to <see cref="SamplesPerMesh"/>
        /// vertices per mesh, in the current pose) is checked against every vanilla hit collider of the unit that is on.
        /// Needed if more than <see cref="OutsideShare"/> of it lies more than <see cref="OutsideTolerance"/> outside
        /// all of them. Null while it can't be judged yet (no collider or mesh on). Decided once per body part def.
        /// </summary>
        private static bool? Decide(TacticalActor actor, Candidate candidate)
        {
            List<Collider> vanilla = actor.GetComponentsInChildren<Collider>(false)
                .Where(c => c != null && c.enabled && c.name == HitColliderName && ((1 << c.gameObject.layer) & CharactersLayer) != 0
                    && c.GetComponent<Marker>() == null && !(c is MeshCollider m && !m.convex))
                .ToList();

            if (vanilla.Count == 0 || !candidate.Renderers.Any(IsOn))
            {
                return null;
            }

            Stopwatch watch = Stopwatch.StartNew();
            Mesh temp = new Mesh();
            float tolerance = OutsideTolerance * OutsideTolerance;
            int total = 0;
            int outside = 0;
            float worst = 0f;

            try
            {
                foreach (Renderer renderer in candidate.Renderers.Where(IsOn))
                {
                    Vector3[] vertices;
                    Transform t = renderer.transform;
                    bool skinned = renderer is SkinnedMeshRenderer;

                    if (renderer is SkinnedMeshRenderer s)
                    {
                        s.BakeMesh(temp);
                        vertices = temp.vertices;
                    }
                    else
                    {
                        Mesh mesh = renderer.GetComponent<MeshFilter>().sharedMesh;

                        if (!mesh.isReadable)
                        {
                            continue;
                        }

                        vertices = mesh.vertices;
                    }

                    int stride = Mathf.Max(1, vertices.Length / SamplesPerMesh);

                    for (int i = 0; i < vertices.Length; i += stride)
                    {
                        // Baked skinned vertices already carry the renderer's scale; rigid ones don't.
                        Vector3 p = skinned ? t.position + t.rotation * vertices[i] : t.localToWorldMatrix.MultiplyPoint3x4(vertices[i]);
                        float best = float.MaxValue;

                        foreach (Collider c in vanilla)
                        {
                            float d = (c.ClosestPoint(p) - p).sqrMagnitude;

                            if (d < best)
                            {
                                best = d;

                                if (best <= tolerance)
                                {
                                    break;
                                }
                            }
                        }

                        total++;

                        if (best > tolerance)
                        {
                            outside++;
                            worst = Mathf.Max(worst, best);
                        }
                    }
                }
            }
            finally
            {
                UnityEngine.Object.Destroy(temp);
            }

            if (total == 0)
            {
                return null;
            }

            float share = (float)outside / total;
            bool needed = share > OutsideShare;
            Record(candidate.Item.ItemDef.name, needed, share, Mathf.Sqrt(worst), NameOf(actor));
            TFTVLogger.Always($"[MeshHitbox] {candidate.Item.ItemDef.name} (on {NameOf(actor)}): {share:P0} of {total} drawn points more than " +
                $"{OutsideTolerance * 100:0} cm outside the vanilla hit box (farthest {Mathf.Sqrt(worst):0.00} m) -> " +
                $"{(needed ? "mesh hit box" : "vanilla hit box kept")} ({watch.Elapsed.TotalMilliseconds:0} ms)");
            return needed;
        }

        /// <summary>Judges the parts of this unit not decided yet, and adds mesh hit boxes to those that need one.</summary>
        private static void DecidePending(Hitbox hitbox)
        {
            for (int i = hitbox.Pending.Count - 1; i >= 0; i--)
            {
                Candidate candidate = hitbox.Pending[i];

                if (candidate.Item == null)
                {
                    hitbox.Pending.RemoveAt(i);
                    continue;
                }

                string def = candidate.Item.ItemDef.name;

                if (!TryGetDecision(def, out bool needed))
                {
                    bool? decided = Decide(hitbox.Actor, candidate);

                    if (!decided.HasValue)
                    {
                        continue;
                    }

                    needed = decided.Value;
                    Decisions[def] = needed;
                }

                hitbox.Pending.RemoveAt(i);

                if (needed)
                {
                    AddPieces(hitbox, candidate.Item, candidate.Renderers);
                    TFTVLogger.Always($"[MeshHitbox] {NameOf(hitbox.Actor)}: mesh hit box on {def} ({candidate.Renderers.Count} meshes)");
                }
            }
        }

        private static bool PoseChanged(Piece piece)
        {
            Transform[] bones = piece.Skinned.bones;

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

                if (Quaternion.Angle(bone.localRotation, piece.LastRotations[i]) > RotationTolerance
                    || (bone.localPosition - piece.LastPositions[i]).sqrMagnitude > PositionTolerance * PositionTolerance)
                {
                    return true;
                }
            }

            return false;
        }

        private static void RememberPose(Piece piece)
        {
            Transform[] bones = piece.Skinned.bones;
            piece.LastRotations = new Quaternion[bones.Length];
            piece.LastPositions = new Vector3[bones.Length];

            for (int i = 0; i < bones.Length; i++)
            {
                if (bones[i] != null)
                {
                    piece.LastRotations[i] = bones[i].localRotation;
                    piece.LastPositions[i] = bones[i].localPosition;
                }
            }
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

        private static void Bake(Hitbox hitbox)
        {
            hitbox.LastBake = Time.realtimeSinceStartup;

            if (hitbox.Pending.Count > 0 && hitbox.Actor.IsAlive)
            {
                DecidePending(hitbox);
            }

            if (hitbox.Pieces.Count == 0)
            {
                return;
            }

            Stopwatch watch = Stopwatch.StartNew();
            bool alive = hitbox.Actor.IsAlive;
            int baked = 0;
            int on = 0;
            List<string> off = new List<string>();
            Bounds? all = null;

            foreach (Piece piece in hitbox.Pieces)
            {
                if (piece.Collider == null)
                {
                    continue;
                }

                if (piece.Renderer == null)
                {
                    piece.Collider.enabled = false;
                    continue;
                }

                // A part has more than one collider set and which is on changes (at entering play none is on yet), so
                // the mesh collider follows whichever is on.
                if (!IsOn(piece.Host))
                {
                    Collider host = PickHost(piece.Hosts);

                    if (host != null && host != piece.Host)
                    {
                        piece.Host = host;
                        piece.Collider.gameObject.layer = host.gameObject.layer;
                        piece.Collider.transform.SetParent(host.transform, false);
                    }
                }

                if (!alive || !IsOn(piece.Host) || !IsOn(piece.Renderer))
                {
                    piece.Collider.enabled = false;

                    if (alive)
                    {
                        off.Add($"{piece.Renderer.name} ({(IsOn(piece.Host) ? "" : "collider off")}{(IsOn(piece.Renderer) ? "" : " mesh off")})");
                    }

                    continue;
                }

                try
                {
                    if (piece.Skinned == null)
                    {
                        // Rigid mesh: its own shape, just put where the mesh is drawn.
                        PlaceOnRenderer(piece, true);

                        if (piece.Collider.sharedMesh == null)
                        {
                            piece.Collider.sharedMesh = piece.Mesh;
                            baked++;
                        }
                    }
                    else if (piece.Collider.sharedMesh == null || !piece.Collider.enabled || PoseChanged(piece))
                    {
                        // BakeMesh (Unity 2019) gives the skinned shape in the renderer's space with its scale applied,
                        // so the collider sits on the renderer with a world scale of 1 (checked: drawn and hit box match).
                        piece.Skinned.BakeMesh(piece.Mesh);
                        PlaceOnRenderer(piece, false);
                        piece.Collider.sharedMesh = null;
                        piece.Collider.sharedMesh = piece.Mesh;
                        RememberPose(piece);
                        baked++;
                    }
                }
                catch (Exception e)
                {
                    piece.Collider.enabled = false;
                    Problem("bake " + piece.Renderer.name, $"{NameOf(hitbox.Actor)} {piece.Renderer.name}: can't make a hit box ({e.GetType().Name}: {e.Message}), it keeps the vanilla one");
                    continue;
                }

                piece.Collider.enabled = true;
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
                    TFTVLogger.Always($"[MeshHitbox] {NameOf(hitbox.Actor)} {piece.Item.ItemDef?.name} {piece.Renderer.name}: hit box {b.min}-{b.max}, drawn {piece.Renderer.bounds.min}-{piece.Renderer.bounds.max}");
                }
            }

            if (all.HasValue)
            {
                hitbox.Radius = all.Value.extents.magnitude;
            }

            watch.Stop();

            if (off.Count > 0 && on == 0 && alive && !hitbox.ReportedOff)
            {
                hitbox.ReportedOff = true;
                TFTVLogger.Always($"[MeshHitbox] {NameOf(hitbox.Actor)}: no mesh hit box on, off: {string.Join(", ", off.Take(8))}");
            }

            if (watch.Elapsed.TotalMilliseconds > SlowBakeMs && _slowBakeLogs < MaxSlowBakeLogs)
            {
                _slowBakeLogs++;
                TFTVLogger.Always($"[MeshHitbox] baking {baked} of {hitbox.Pieces.Count} meshes of {NameOf(hitbox.Actor)} took {watch.Elapsed.TotalMilliseconds:0.0} ms");
            }
        }

        private static readonly List<TacticalActor> Gone = new List<TacticalActor>();

        /// <summary>
        /// Rebakes units whose body comes within reach of the line from <paramref name="origin"/> along
        /// <paramref name="direction"/> for <paramref name="length"/> m (widening 10 cm per metre for spread), unless baked
        /// within the last <paramref name="minInterval"/> seconds.
        /// </summary>
        private static void BakeNear(Vector3 origin, Vector3 direction, float length, float minInterval, TacticalActorBase skip)
        {
            if (Hitboxes.Count == 0 || float.IsNaN(origin.x) || direction.sqrMagnitude < 1e-6f)
            {
                return;
            }

            direction.Normalize();
            float now = Time.realtimeSinceStartup;
            Gone.Clear();

            foreach (KeyValuePair<TacticalActor, Hitbox> entry in Hitboxes)
            {
                TacticalActor actor = entry.Key;

                if (actor == null)
                {
                    Gone.Add(actor);
                    continue;
                }

                Hitbox hitbox = entry.Value;

                if (actor == skip || now - hitbox.LastBake < minInterval)
                {
                    continue;
                }

                Vector3 centre = actor.Pos + Vector3.up;
                float along = Mathf.Clamp(Vector3.Dot(centre - origin, direction), 0f, length);
                float distance = (centre - (origin + direction * along)).magnitude;

                if (distance <= hitbox.Radius + 1f + along * 0.1f)
                {
                    Bake(hitbox);

                    if (hitbox.Pieces.Count == 0 && hitbox.Pending.Count == 0)
                    {
                        Gone.Add(actor);
                    }
                }
            }

            foreach (TacticalActor actor in Gone)
            {
                Hitboxes.Remove(actor);
            }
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

        private static void BakeAlong(Vector3 from, TacticalAbilityTarget target, float minInterval, TacticalActorBase skip)
        {
            Vector3 to = TargetPoint(target);

            if (float.IsNaN(to.x) || float.IsNaN(from.x))
            {
                return;
            }

            Vector3 delta = to - from;
            BakeNear(from, delta, delta.magnitude + 5f, minInterval, skip);
        }

        private static void Remove(TacticalActor actor)
        {
            if (actor != null && Hitboxes.TryGetValue(actor, out Hitbox hitbox))
            {
                foreach (Piece piece in hitbox.Pieces.Where(p => p.Collider != null))
                {
                    piece.Collider.enabled = false;
                }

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
                    BakeNear(__0.origin, __0.direction, 80f, 0.15f, ControlledActor(__instance));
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
                  $"({string.Join(", ", hitbox.Pieces.Where(p => p.Collider != null).Select(p => $"{p.Item?.ItemDef?.name} host {(IsOn(p.Host) ? "on" : "off")}").Distinct())}), " +
                  $"{hitbox.Pending.Count} parts not judged yet"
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
                    BakeAlong(__instance.ShooterPosition + Vector3.up, __instance.Target, 0.25f, __instance.Shooter);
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

        [HarmonyPatch(typeof(Weapon), "FireProjectile")]
        internal static class Weapon_FireProjectile_MeshHitbox_Patch
        {
            private static void Prefix(TacticalActor sourceActor, TacticalAbilityTarget target)
            {
                try
                {
                    if (sourceActor != null)
                    {
                        BakeAlong(sourceActor.Pos + Vector3.up, target, 0.05f, sourceActor);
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
