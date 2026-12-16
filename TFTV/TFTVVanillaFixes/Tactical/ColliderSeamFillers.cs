using PhoenixPoint.Tactical.Levels.Destruction;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Vanilla bug: shots and aim lines pass through some map props at the joints of their collision.
    ///
    /// Tall props such as ALN_StalagmiteWalls_Pillar_A have no single collider: their collision is a stack of convex
    /// pieces, one on top of the other, and each piece tapers at its ends. Where two pieces meet, the solid part is
    /// only about half the visible stone for a few centimetres. Free aim took a Mutog behind a pillar in the Derleth
    /// lair as a target through such a joint, and 1 of 6 bullets went through it (shot log 2026-12-05).
    ///
    /// At tactical start, every pair of convex pieces of the same prop where one sits on the other gets a filler: a
    /// convex collider made from the top of the lower piece and the bottom of the upper one, which closes the joint.
    ///  - Same prop: both pieces belong to the same breakable (the game looks for it on the collider's object or its
    ///    parent), or, with none, to the same prefab node. The filler is placed under that object, so a hit on it counts
    ///    as a hit on the prop, and Breakable.DisableColliders (all colliders in children) switches it off when the
    ///    prop breaks.
    ///  - One on the other: the lower piece's top within JoinGap of the upper piece's bottom, the two joint faces
    ///    overlapping by at least MinOverlap of the smaller one, and of similar size (MinAreaRatio), so a wall under a
    ///    wide floor slab, or a step beside the next step, gets nothing.
    /// The filler takes the lower piece's layer and physics material, so it blocks whatever the piece blocks. It lies
    /// inside the visible stone, so walking, cover and navigation are unchanged.
    /// </summary>
    internal static class ColliderSeamFillers
    {
        private const string FillerPrefix = "TFTV_SeamFill";
        private const string ColSuffix = "_COL";

        /// <summary>The lower piece's top and the upper piece's bottom must be this close, in metres.</summary>
        private const float JoinGap = 0.12f;

        /// <summary>How far into each piece the filler reaches from the joint, in metres.</summary>
        private const float Band = 0.3f;

        /// <summary>Overlap of the two joint faces seen from above, as a share of the smaller face.</summary>
        private const float MinOverlap = 0.5f;

        /// <summary>Smaller joint face over the bigger one.</summary>
        private const float MinAreaRatio = 0.4f;

        private const int MaxFillerVertices = 250;

        private sealed class Piece
        {
            public MeshCollider Collider;
            public Vector3[] World;
            public float MinY;
            public float MaxY;
        }

        internal static void AddFillers()
        {
            try
            {
                Stopwatch watch = Stopwatch.StartNew();
                Dictionary<Transform, List<Piece>> groups = new Dictionary<Transform, List<Piece>>();
                HashSet<Transform> alreadyFilled = new HashSet<Transform>();
                int unreadable = 0;

                foreach (MeshCollider collider in UnityEngine.Object.FindObjectsOfType<MeshCollider>())
                {
                    if (collider == null)
                    {
                        continue;
                    }

                    if (collider.name.StartsWith(FillerPrefix, StringComparison.Ordinal))
                    {
                        if (collider.transform.parent != null)
                        {
                            alreadyFilled.Add(collider.transform.parent);
                        }

                        continue;
                    }

                    if (!collider.enabled || collider.isTrigger || !collider.convex || collider.sharedMesh == null)
                    {
                        continue;
                    }

                    if (!collider.sharedMesh.isReadable)
                    {
                        unreadable++;
                        continue;
                    }

                    Transform owner = Owner(collider);

                    if (owner == null)
                    {
                        continue;
                    }

                    if (!groups.TryGetValue(owner, out List<Piece> pieces))
                    {
                        pieces = new List<Piece>();
                        groups.Add(owner, pieces);
                    }

                    pieces.Add(new Piece { Collider = collider });
                }

                int fillers = 0;
                int props = 0;
                Dictionary<string, int> perPrefab = new Dictionary<string, int>();

                foreach (KeyValuePair<Transform, List<Piece>> group in groups)
                {
                    if (group.Value.Count < 2 || alreadyFilled.Contains(group.Key))
                    {
                        continue;
                    }

                    foreach (Piece piece in group.Value)
                    {
                        Matrix4x4 m = piece.Collider.transform.localToWorldMatrix;
                        Vector3[] local = piece.Collider.sharedMesh.vertices;
                        piece.World = new Vector3[local.Length];
                        piece.MinY = float.MaxValue;
                        piece.MaxY = float.MinValue;

                        for (int i = 0; i < local.Length; i++)
                        {
                            Vector3 w = m.MultiplyPoint3x4(local[i]);
                            piece.World[i] = w;
                            piece.MinY = Mathf.Min(piece.MinY, w.y);
                            piece.MaxY = Mathf.Max(piece.MaxY, w.y);
                        }
                    }

                    int added = 0;

                    foreach (Piece lower in group.Value)
                    {
                        foreach (Piece upper in group.Value)
                        {
                            if (lower == upper || lower.World.Length == 0 || upper.World.Length == 0)
                            {
                                continue;
                            }

                            if (Mathf.Abs(lower.MaxY - upper.MinY) > JoinGap
                                || upper.MaxY < lower.MaxY + 0.1f || lower.MinY > upper.MinY - 0.1f)
                            {
                                continue;
                            }

                            if (TryAddFiller(group.Key, lower, upper))
                            {
                                added++;
                            }
                        }
                    }

                    if (added > 0)
                    {
                        fillers += added;
                        props++;
                        string prefab = PrefabName(group.Key);
                        perPrefab.TryGetValue(prefab, out int n);
                        perPrefab[prefab] = n + added;
                    }
                }

                watch.Stop();
                TFTVLogger.Always($"[SeamFill] {fillers} joint filler(s) on {props} prop(s), {groups.Count} collider group(s) checked, " +
                    $"{unreadable} unreadable collider mesh(es), {watch.ElapsedMilliseconds} ms");

                foreach (KeyValuePair<string, int> entry in perPrefab.OrderByDescending(e => e.Value).Take(25))
                {
                    TFTVLogger.Always($"[SeamFill]   {entry.Key}: {entry.Value}");
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        /// <summary>
        /// The object a piece belongs to: the breakable the game would find for it (on the collider's object or its
        /// parent, as DestructableBase.GetFromCollider looks), else the prefab node above any "_COL" objects.
        /// </summary>
        private static Transform Owner(Collider collider)
        {
            Transform t = collider.transform;

            if (t.GetComponent<DestructableBase>() != null)
            {
                return t;
            }

            if (t.parent != null && t.parent.GetComponent<DestructableBase>() != null)
            {
                return t.parent;
            }

            while (t != null && t.name.IndexOf(ColSuffix, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                t = t.parent;
            }

            return t;
        }

        private static string PrefabName(Transform t)
        {
            string name = t.name;
            int cut = name.IndexOf(" (", StringComparison.Ordinal);
            return cut > 0 ? name.Substring(0, cut) : name;
        }

        private static bool TryAddFiller(Transform owner, Piece lower, Piece upper)
        {
            float bandLow = Mathf.Min(Band, (lower.MaxY - lower.MinY) * 0.4f);
            float bandHigh = Mathf.Min(Band, (upper.MaxY - upper.MinY) * 0.4f);

            List<Vector3> top = lower.World.Where(v => v.y >= lower.MaxY - bandLow).ToList();
            List<Vector3> bottom = upper.World.Where(v => v.y <= upper.MinY + bandHigh).ToList();

            if (top.Count < 3 || bottom.Count < 3)
            {
                return false;
            }

            List<Vector2> topHull = Hull(top.Select(v => new Vector2(v.x, v.z)));
            List<Vector2> bottomHull = Hull(bottom.Select(v => new Vector2(v.x, v.z)));
            float topArea = Area(topHull);
            float bottomArea = Area(bottomHull);
            float small = Mathf.Min(topArea, bottomArea);
            float big = Mathf.Max(topArea, bottomArea);

            if (small < 0.01f || small / big < MinAreaRatio)
            {
                return false;
            }

            if (Area(Clip(topHull, bottomHull)) < MinOverlap * small)
            {
                return false;
            }

            List<Vector3> points = top.Concat(bottom).Distinct().ToList();

            if (points.Count > MaxFillerVertices)
            {
                int step = Mathf.CeilToInt(points.Count / (float)MaxFillerVertices);
                points = points.Where((p, i) => i % step == 0).ToList();
            }

            GameObject go = new GameObject($"{FillerPrefix} {lower.Collider.name}+{upper.Collider.name}")
            {
                layer = lower.Collider.gameObject.layer
            };
            go.transform.SetParent(owner, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;

            Vector3[] local = points.Select(p => owner.InverseTransformPoint(p)).ToArray();
            int[] triangles = new int[(local.Length - 2) * 3];

            for (int i = 1; i < local.Length - 1; i++)
            {
                triangles[(i - 1) * 3] = 0;
                triangles[(i - 1) * 3 + 1] = i;
                triangles[(i - 1) * 3 + 2] = i + 1;
            }

            Mesh mesh = new Mesh { name = go.name, vertices = local, triangles = triangles };
            MeshCollider filler = go.AddComponent<MeshCollider>();
            filler.convex = true;
            filler.sharedMaterial = lower.Collider.sharedMaterial;
            filler.sharedMesh = mesh;
            return true;
        }

        /// <summary>Convex hull, counter-clockwise (monotone chain).</summary>
        private static List<Vector2> Hull(IEnumerable<Vector2> input)
        {
            List<Vector2> pts = input.Distinct().OrderBy(p => p.x).ThenBy(p => p.y).ToList();

            if (pts.Count < 3)
            {
                return pts;
            }

            Vector2[] hull = new Vector2[pts.Count * 2];
            int k = 0;

            for (int i = 0; i < pts.Count; i++)
            {
                while (k >= 2 && Cross(hull[k - 2], hull[k - 1], pts[i]) <= 0f)
                {
                    k--;
                }

                hull[k++] = pts[i];
            }

            for (int i = pts.Count - 2, lowerCount = k + 1; i >= 0; i--)
            {
                while (k >= lowerCount && Cross(hull[k - 2], hull[k - 1], pts[i]) <= 0f)
                {
                    k--;
                }

                hull[k++] = pts[i];
            }

            return hull.Take(k - 1).ToList();
        }

        private static float Cross(Vector2 o, Vector2 a, Vector2 b)
        {
            return (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);
        }

        private static float Area(List<Vector2> poly)
        {
            if (poly.Count < 3)
            {
                return 0f;
            }

            float sum = 0f;

            for (int i = 0; i < poly.Count; i++)
            {
                Vector2 a = poly[i];
                Vector2 b = poly[(i + 1) % poly.Count];
                sum += a.x * b.y - b.x * a.y;
            }

            return Mathf.Abs(sum) * 0.5f;
        }

        /// <summary>The part of a convex polygon inside another convex counter-clockwise polygon (Sutherland-Hodgman).</summary>
        private static List<Vector2> Clip(List<Vector2> subject, List<Vector2> clip)
        {
            List<Vector2> output = subject;

            for (int i = 0; i < clip.Count && output.Count > 0; i++)
            {
                Vector2 a = clip[i];
                Vector2 b = clip[(i + 1) % clip.Count];
                List<Vector2> input = output;
                output = new List<Vector2>();

                for (int j = 0; j < input.Count; j++)
                {
                    Vector2 p = input[j];
                    Vector2 q = input[(j + 1) % input.Count];
                    bool pIn = Cross(a, b, p) >= 0f;
                    bool qIn = Cross(a, b, q) >= 0f;

                    if (pIn)
                    {
                        output.Add(p);
                    }

                    if (pIn != qIn)
                    {
                        float dp = Cross(a, b, p);
                        float dq = Cross(a, b, q);
                        output.Add(p + (q - p) * (dp / (dp - dq)));
                    }
                }
            }

            return output;
        }
    }
}
