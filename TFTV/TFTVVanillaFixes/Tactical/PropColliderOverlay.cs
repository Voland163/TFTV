using Base.Core;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Levels;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Developer key for finding scenery whose collision differs from what is drawn (user, 2026-12-16): Ctrl+Shift+F8 in a
    /// tactical mission draws every scenery collider that blocks shots or movement in see-through cyan, cycling through
    ///   1. with depth: only collider surfaces in front of the drawn scenery show, so a collider bigger than its mesh shows
    ///      where it sticks out and one that matches it tints the surface;
    ///   2. on top of everything: whole colliders, also those smaller than their mesh or hidden inside walls;
    ///   3. off.
    /// Units (and the items they carry) are left out: Ctrl+Shift+F11 draws their mesh hit boxes in magenta. Flat colliders
    /// under 10 cm tall (floors) are left out too, or every floor would be cyan. A convex mesh collider blocks as its convex
    /// hull, so that hull is what is drawn for it (computed here, cached by mesh).
    /// Marks (Ctrl+Shift+F10) say why a collider they met is not in the overlay, if it isn't.
    /// The overlay is built when switched on: a door opened after that keeps its overlay where it went (it is parented to the
    /// collider), but scenery created later (a TFTV filler, a wreck) needs the key pressed through the cycle again.
    /// </summary>
    internal static class PropColliderOverlay
    {
        private enum Mode { Off, Depth, OnTop }

        private const string OverlayName = "TFTV_ColliderOverlay";
        private const float FlatHeight = 0.1f;

        private static Mode _mode;
        private static TacticalLevelController _level;
        private static readonly List<KeyValuePair<Collider, MeshRenderer>> Shown = new List<KeyValuePair<Collider, MeshRenderer>>();
        private static Material _depthMaterial;
        private static Material _onTopMaterial;
        private static Mesh _cube;
        private static Mesh _sphere;
        private static Mesh _capsule;

        internal static bool On => _mode != Mode.Off;

        internal static void Toggle()
        {
            TacticalLevelController level = GameUtl.CurrentLevel()?.GetComponent<TacticalLevelController>();

            if (level == null)
            {
                return;
            }

            if (level != _level)
            {
                Shown.Clear();
                _mode = Mode.Off;
                _level = level;
            }

            _mode = (Mode)(((int)_mode + 1) % 3);

            if (_mode == Mode.Off)
            {
                Hide();
                TFTVLogger.Always("[ColliderOverlay] scenery colliders hidden");
                return;
            }

            if (!MakeMaterials())
            {
                _mode = Mode.Off;
                return;
            }

            if (_mode == Mode.Depth)
            {
                Build();
            }
            else
            {
                foreach (KeyValuePair<Collider, MeshRenderer> entry in Shown)
                {
                    if (entry.Value != null)
                    {
                        entry.Value.sharedMaterial = _onTopMaterial;
                    }
                }

                TFTVLogger.Always($"[ColliderOverlay] {Shown.Count} scenery colliders drawn on top of everything (Ctrl+Shift+F8 again to hide)");
            }
        }

        /// <summary>A drawn collider shows only while the collider is on.</summary>
        internal static void Sync()
        {
            foreach (KeyValuePair<Collider, MeshRenderer> entry in Shown)
            {
                if (entry.Key == null || entry.Value == null)
                {
                    continue;
                }

                if (entry.Value.enabled != entry.Key.enabled)
                {
                    entry.Value.enabled = entry.Key.enabled;
                }
            }
        }

        /// <summary>Draws the colliders again after the scenery collision changed (the prop swap switched on or off).</summary>
        internal static void Rebuild()
        {
            if (!On)
            {
                return;
            }

            Mode mode = _mode;
            Build();

            if (mode == Mode.OnTop)
            {
                foreach (KeyValuePair<Collider, MeshRenderer> entry in Shown)
                {
                    if (entry.Value != null)
                    {
                        entry.Value.sharedMaterial = _onTopMaterial;
                    }
                }
            }
        }

        private static void Build()
        {
            Hide();
            LoadMeshes();

            int mask = PhoenixPoint.Common.Utils.UnityLayers.BlockingAll.value & ~PhoenixPoint.Common.Utils.UnityLayers.Characters;
            int boxes = 0, meshes = 0, convex = 0, spheres = 0, capsules = 0, flat = 0, other = 0;

            foreach (Collider collider in Object.FindObjectsOfType<Collider>())
            {
                if (collider == null || !collider.enabled || collider.isTrigger || ((1 << collider.gameObject.layer) & mask) == 0
                    || collider.GetComponentInParent<TacticalActor>() != null)
                {
                    continue;
                }

                if (collider.bounds.size.y < FlatHeight)
                {
                    flat++;
                    continue;
                }

                Mesh mesh;
                Vector3 position = Vector3.zero;
                Quaternion rotation = Quaternion.identity;
                Vector3 scale = Vector3.one;

                switch (collider)
                {
                    case BoxCollider box:
                        mesh = _cube;
                        position = box.center;
                        scale = box.size;
                        boxes++;
                        break;
                    case SphereCollider sphere:
                        mesh = _sphere;
                        position = sphere.center;
                        scale = Vector3.one * sphere.radius * 2f;
                        spheres++;
                        break;
                    case CapsuleCollider capsule:
                        // Unity's capsule mesh is 2 m tall and 1 m wide along Y.
                        mesh = _capsule;
                        position = capsule.center;
                        rotation = capsule.direction == 0 ? Quaternion.Euler(0f, 0f, 90f) : capsule.direction == 2 ? Quaternion.Euler(90f, 0f, 0f) : Quaternion.identity;
                        float width = capsule.radius * 2f;
                        scale = new Vector3(width, Mathf.Max(capsule.height, width) / 2f, width);
                        capsules++;
                        break;
                    case MeshCollider meshCollider:
                        mesh = meshCollider.sharedMesh;
                        meshes++;
                        if (meshCollider.convex && mesh != null)
                        {
                            convex++;
                            mesh = Hull(mesh);
                        }
                        break;
                    default:
                        mesh = null;
                        break;
                }

                if (mesh == null)
                {
                    other++;
                    continue;
                }

                GameObject overlay = new GameObject(OverlayName) { layer = 0 };
                overlay.transform.SetParent(collider.transform, false);
                overlay.transform.localPosition = position;
                overlay.transform.localRotation = rotation;
                overlay.transform.localScale = scale;
                overlay.AddComponent<MeshFilter>().sharedMesh = mesh;
                MeshRenderer renderer = overlay.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = _depthMaterial;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.enabled = collider.enabled;
                Shown.Add(new KeyValuePair<Collider, MeshRenderer>(collider, renderer));
            }

            TFTVLogger.Always($"[ColliderOverlay] {Shown.Count} scenery colliders drawn in cyan, depth-tested ({boxes} boxes, {meshes} meshes of which {convex} convex, " +
                $"{spheres} spheres, {capsules} capsules); left out {flat} flat ones (floors) and {other} of other kinds. Ctrl+Shift+F8 again: on top of everything");
        }

        /// <summary>For marks: why the overlay leaves this collider out, or "" when it would draw it.</summary>
        internal static string WhyNotDrawn(Collider collider)
        {
            int mask = PhoenixPoint.Common.Utils.UnityLayers.BlockingAll.value & ~PhoenixPoint.Common.Utils.UnityLayers.Characters;

            if (!collider.enabled)
            {
                return " [overlay: off]";
            }

            if (collider.isTrigger)
            {
                return " [overlay: trigger]";
            }

            if (((1 << collider.gameObject.layer) & mask) == 0)
            {
                return " [overlay: layer not shot-blocking]";
            }

            if (collider.GetComponentInParent<TacticalActor>() != null)
            {
                return " [overlay: part of a unit]";
            }

            if (collider.bounds.size.y < FlatHeight)
            {
                return " [overlay: flat]";
            }

            if (collider is MeshCollider m && m.sharedMesh == null)
            {
                return " [overlay: no mesh]";
            }

            if (!(collider is MeshCollider || collider is BoxCollider || collider is SphereCollider || collider is CapsuleCollider))
            {
                return $" [overlay: {collider.GetType().Name} not drawn]";
            }

            return On && !Shown.Any(e => e.Key == collider) ? " [overlay: made after the overlay was built]" : "";
        }

        private static readonly Dictionary<int, Mesh> Hulls = new Dictionary<int, Mesh>();

        /// <summary>
        /// The convex hull of a mesh, which is what a convex MeshCollider blocks with (incremental hull; a flat or unreadable
        /// mesh is drawn as it is).
        /// </summary>
        internal static Mesh Hull(Mesh source)
        {
            int id = source.GetInstanceID();

            if (Hulls.TryGetValue(id, out Mesh known) && known != null)
            {
                return known;
            }

            Mesh hull = source;

            try
            {
                if (source.isReadable)
                {
                    hull = BuildHull(source) ?? source;
                }
            }
            catch (System.Exception e)
            {
                TFTVLogger.Always($"[ColliderOverlay] hull of {source.name} failed ({e.Message}); drawn as its mesh");
            }

            Hulls[id] = hull;
            return hull;
        }

        private static Mesh BuildHull(Mesh source)
        {
            List<Vector3> points = new List<Vector3>();
            HashSet<Vector3Int> seen = new HashSet<Vector3Int>();

            foreach (Vector3 v in source.vertices)
            {
                if (seen.Add(new Vector3Int(Mathf.RoundToInt(v.x * 1000f), Mathf.RoundToInt(v.y * 1000f), Mathf.RoundToInt(v.z * 1000f))))
                {
                    points.Add(v);
                }
            }

            if (points.Count < 4)
            {
                return null;
            }

            float size = source.bounds.size.magnitude;
            float eps = Mathf.Max(1e-5f, size * 1e-5f);

            // Starting tetrahedron from extreme points.
            int a = 0;

            for (int i = 1; i < points.Count; i++)
            {
                if (points[i].x < points[a].x)
                {
                    a = i;
                }
            }

            int b = Farthest(points, i => (points[i] - points[a]).sqrMagnitude);
            Vector3 ab = points[b] - points[a];
            int c = Farthest(points, i => Vector3.Cross(ab, points[i] - points[a]).sqrMagnitude);
            Vector3 n0 = Vector3.Cross(ab, points[c] - points[a]);
            int d = Farthest(points, i => Mathf.Abs(Vector3.Dot(n0, points[i] - points[a])));

            if (n0.magnitude < eps || Mathf.Abs(Vector3.Dot(n0.normalized, points[d] - points[a])) < eps * 10f)
            {
                return null;
            }

            List<int[]> faces = new List<int[]>();
            Vector3 inside = (points[a] + points[b] + points[c] + points[d]) / 4f;

            void AddFace(int p, int q, int r)
            {
                Vector3 normal = Vector3.Cross(points[q] - points[p], points[r] - points[p]);
                faces.Add(Vector3.Dot(normal, points[p] - inside) < 0f ? new[] { p, r, q } : new[] { p, q, r });
            }

            AddFace(a, b, c);
            AddFace(a, b, d);
            AddFace(a, c, d);
            AddFace(b, c, d);

            for (int i = 0; i < points.Count; i++)
            {
                if (i == a || i == b || i == c || i == d)
                {
                    continue;
                }

                Vector3 point = points[i];
                List<int[]> visible = faces.Where(f => Vector3.Dot(Vector3.Cross(points[f[1]] - points[f[0]], points[f[2]] - points[f[0]]).normalized, point - points[f[0]]) > eps).ToList();

                if (visible.Count == 0)
                {
                    continue;
                }

                HashSet<long> edges = new HashSet<long>();

                foreach (int[] f in visible)
                {
                    for (int e = 0; e < 3; e++)
                    {
                        edges.Add((long)f[e] * points.Count + f[(e + 1) % 3]);
                    }
                }

                foreach (int[] f in visible)
                {
                    faces.Remove(f);
                }

                foreach (long edge in edges)
                {
                    int from = (int)(edge / points.Count), to = (int)(edge % points.Count);

                    // A horizon edge: its reverse isn't in a visible face.
                    if (!edges.Contains((long)to * points.Count + from))
                    {
                        faces.Add(new[] { from, to, i });
                    }
                }

                if (faces.Count > 4000)
                {
                    return null;
                }
            }

            Mesh hull = new Mesh { name = $"{source.name} convex hull" };
            hull.SetVertices(points);
            hull.SetTriangles(faces.SelectMany(f => f).ToList(), 0);
            hull.RecalculateBounds();
            hull.RecalculateNormals();
            return hull;
        }

        private static int Farthest(List<Vector3> points, System.Func<int, float> measure)
        {
            int best = 0;
            float bestValue = float.MinValue;

            for (int i = 0; i < points.Count; i++)
            {
                float value = measure(i);

                if (value > bestValue)
                {
                    bestValue = value;
                    best = i;
                }
            }

            return best;
        }

        private static void Hide()
        {
            foreach (KeyValuePair<Collider, MeshRenderer> entry in Shown)
            {
                if (entry.Value != null)
                {
                    Object.Destroy(entry.Value.gameObject);
                }
            }

            Shown.Clear();
        }

        private static bool MakeMaterials()
        {
            if (_depthMaterial != null && _onTopMaterial != null)
            {
                return true;
            }

            Shader shader = Shader.Find("Hidden/Internal-Colored");

            if (shader == null)
            {
                TFTVLogger.Always("[ColliderOverlay] can't draw the colliders: no Hidden/Internal-Colored shader");
                return false;
            }

            _depthMaterial = MakeMaterial(shader, 0.35f, UnityEngine.Rendering.CompareFunction.LessEqual);
            _onTopMaterial = MakeMaterial(shader, 0.2f, UnityEngine.Rendering.CompareFunction.Always);
            return true;
        }

        private static Material MakeMaterial(Shader shader, float alpha, UnityEngine.Rendering.CompareFunction zTest) =>
            MakeMaterial(shader, new Color(0f, 1f, 1f, alpha), zTest);

        internal static Material MakeMaterial(Shader shader, Color color, UnityEngine.Rendering.CompareFunction zTest)
        {
            Material material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave, color = color };
            material.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            material.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            material.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            material.SetInt("_ZWrite", 0);
            material.SetInt("_ZTest", (int)zTest);
            // Pulled a little toward the camera, so a collider face lying on the drawn surface tints it instead of flickering.
            material.SetFloat("_ZBias", -1f);
            material.renderQueue = 4000;
            return material;
        }

        internal static Mesh Cube => _cube;
        internal static Mesh Sphere => _sphere;
        internal static Mesh Capsule => _capsule;

        internal static void LoadMeshes()
        {
            if (_cube != null && _sphere != null && _capsule != null)
            {
                return;
            }

            _cube = PrimitiveMesh(PrimitiveType.Cube);
            _sphere = PrimitiveMesh(PrimitiveType.Sphere);
            _capsule = PrimitiveMesh(PrimitiveType.Capsule);
        }

        private static Mesh PrimitiveMesh(PrimitiveType type)
        {
            // CreatePrimitive adds a collider too: destroyed at once, so it never blocks a shot.
            GameObject primitive = GameObject.CreatePrimitive(type);
            Mesh mesh = primitive.GetComponent<MeshFilter>().sharedMesh;
            Object.DestroyImmediate(primitive);
            return mesh;
        }
    }
}
