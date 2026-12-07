using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Vanilla bug: the Pandoran igloo (ALN_Igloo_Top_05x05, on lair and citadel maps) blocks shots through its doorways
    /// that the stone leaves open.
    ///
    /// The igloo is a hollow ring with a doorway on each side, about 0.7 m wide and 1.5 m high. Above 1.2 m its collision
    /// is a ring of convex lumps, and the two lumps over each doorway bulge into the opening: at 1.4 m they meet in the
    /// middle of the far doorway, which looks 0.6 m wide. Sophia Brown could see a Chiron through the doorway, but the
    /// game offered no damage preview and all four bullets hit the bulge (playtest 2026-12-06, save lair_new_1).
    ///
    /// At tactical start, the doorway's arch (measured from the visible stone, in the prefab's own frame) is cut out of
    /// every collider of the igloo's upper half that reaches into it. A cut collider becomes one convex part per side of
    /// the arch, so everything around the opening stays solid, including the stone above it. The parts take the
    /// collider's layer and physics material and are parented to the prop, so hits count on it and they switch off when
    /// it breaks. The lower half's collision already matches the stone and is left alone.
    /// </summary>
    internal static class IglooDoorwayColliderTrim
    {
        private const string PrefabPrefix = "ALN_Igloo_Top_05x05";
        private const string PartPrefix = "TFTV_DoorTrim";

        /// <summary>Doorway arches (x, y in the prefab root's frame), counter-clockwise; the near doorway is at z 0, the far one at z 5.</summary>
        private static readonly Vector2[] NearArch =
        {
            new Vector2(-2.87f, -1f), new Vector2(-2.10f, -1f), new Vector2(-2.10f, 1.00f), new Vector2(-2.15f, 1.20f),
            new Vector2(-2.18f, 1.30f), new Vector2(-2.20f, 1.35f), new Vector2(-2.23f, 1.40f), new Vector2(-2.28f, 1.42f),
            new Vector2(-2.44f, 1.47f), new Vector2(-2.47f, 1.47f), new Vector2(-2.67f, 1.40f), new Vector2(-2.71f, 1.35f),
            new Vector2(-2.75f, 1.30f), new Vector2(-2.80f, 1.20f), new Vector2(-2.87f, 1.00f),
        };

        private static readonly Vector2[] FarArch =
        {
            new Vector2(-2.94f, -1f), new Vector2(-1.97f, -1f), new Vector2(-1.97f, 1.00f), new Vector2(-2.01f, 1.20f),
            new Vector2(-2.07f, 1.35f), new Vector2(-2.11f, 1.40f), new Vector2(-2.28f, 1.47f), new Vector2(-2.43f, 1.52f),
            new Vector2(-2.48f, 1.52f), new Vector2(-2.74f, 1.40f), new Vector2(-2.79f, 1.35f), new Vector2(-2.83f, 1.30f),
            new Vector2(-2.88f, 1.20f), new Vector2(-2.94f, 1.00f),
        };

        private const float DoorSplitZ = 2.5f;
        private const float MinExtent = 0.01f;
        private const int MaxPartVertices = 250;

        internal static void Trim()
        {
            try
            {
                Stopwatch watch = Stopwatch.StartNew();
                Dictionary<Transform, List<MeshCollider>> igloos = new Dictionary<Transform, List<MeshCollider>>();

                foreach (MeshCollider collider in UnityEngine.Object.FindObjectsOfType<MeshCollider>())
                {
                    if (collider == null)
                    {
                        continue;
                    }

                    Transform t = collider.transform;
                    Transform root = IsIglooTop(t) ? t : (t.parent != null && IsIglooTop(t.parent) ? t.parent : null);

                    if (root == null)
                    {
                        continue;
                    }

                    if (!igloos.TryGetValue(root, out List<MeshCollider> list))
                    {
                        list = new List<MeshCollider>();
                        igloos.Add(root, list);
                    }

                    list.Add(collider);
                }

                int trimmed = 0;
                int parts = 0;
                int done = 0;

                foreach (KeyValuePair<Transform, List<MeshCollider>> igloo in igloos)
                {
                    if (igloo.Value.Any(c => c.name.StartsWith(PartPrefix, StringComparison.Ordinal)))
                    {
                        continue;
                    }

                    bool any = false;

                    foreach (MeshCollider collider in igloo.Value)
                    {
                        int made = TrimCollider(igloo.Key, collider);

                        if (made >= 0)
                        {
                            trimmed++;
                            parts += made;
                            any = true;
                        }
                    }

                    if (any)
                    {
                        done++;
                    }
                }

                watch.Stop();

                if (igloos.Count > 0)
                {
                    TFTVLogger.Always($"[DoorTrim] {done} of {igloos.Count} igloo(s): {trimmed} collider(s) cut out of the doorways into {parts} part(s), {watch.ElapsedMilliseconds} ms");
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        private static bool IsIglooTop(Transform t)
        {
            return t.name.StartsWith(PrefabPrefix, StringComparison.Ordinal);
        }

        /// <summary>Cuts the doorway out of one collider. Returns the number of parts it became, or -1 if it was left alone.</summary>
        private static int TrimCollider(Transform root, MeshCollider collider)
        {
            if (!collider.enabled || collider.isTrigger || !collider.convex || collider.sharedMesh == null || !collider.sharedMesh.isReadable)
            {
                return -1;
            }

            Transform t = collider.transform;
            Vector3[] local = collider.sharedMesh.vertices.Select(v => root.InverseTransformPoint(t.TransformPoint(v))).Distinct().ToArray();

            if (local.Length < 4)
            {
                return -1;
            }

            Vector2[] arch = local.Average(v => v.z) < DoorSplitZ ? NearArch : FarArch;

            if (!Overlaps(local, arch))
            {
                return -1;
            }

            List<List<Vector3>> pieces = new List<List<Vector3>>();

            for (int i = 0; i < arch.Length; i++)
            {
                List<Vector3> part = OutsideEdge(local, arch[i], arch[(i + 1) % arch.Length]);

                if (part.Count >= 4 && Extent(part, 0) > MinExtent && Extent(part, 1) > MinExtent && Extent(part, 2) > MinExtent)
                {
                    pieces.Add(part);
                }
            }

            if (pieces.Count == 0)
            {
                collider.enabled = false;
                return 0;
            }

            collider.sharedMesh = BuildMesh($"{collider.sharedMesh.name} trimmed", pieces[0].Select(p => t.InverseTransformPoint(root.TransformPoint(p))));

            for (int i = 1; i < pieces.Count; i++)
            {
                GameObject go = new GameObject($"{PartPrefix} {collider.name} {i}")
                {
                    layer = collider.gameObject.layer
                };
                go.transform.SetParent(root, false);
                go.transform.localPosition = Vector3.zero;
                go.transform.localRotation = Quaternion.identity;
                go.transform.localScale = Vector3.one;

                MeshCollider part = go.AddComponent<MeshCollider>();
                part.convex = true;
                part.sharedMaterial = collider.sharedMaterial;
                part.sharedMesh = BuildMesh(go.name, pieces[i]);
            }

            return pieces.Count;
        }

        /// <summary>
        /// Whether the collider reaches into the arch, seen along z. A separating line along one of the arch's edges or
        /// one of the collider's own outline edges means it doesn't.
        /// </summary>
        private static bool Overlaps(Vector3[] points, Vector2[] arch)
        {
            List<Vector2> outline = Hull(points.Select(p => new Vector2(p.x, p.y)));

            if (outline.Count < 3)
            {
                return false;
            }

            for (int i = 0; i < arch.Length; i++)
            {
                Vector2 a = arch[i];
                Vector2 b = arch[(i + 1) % arch.Length];

                if (outline.All(p => Cross(a, b, p) <= 0f))
                {
                    return false;
                }
            }

            for (int i = 0; i < outline.Count; i++)
            {
                Vector2 a = outline[i];
                Vector2 b = outline[(i + 1) % outline.Count];

                if (arch.All(p => Cross(a, b, p) <= 0f))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// The part of the convex hull of points on the outer side of the arch edge a->b (the vertical plane through it):
        /// the points on that side, plus the hull of where the lines between points on either side cross the plane.
        /// </summary>
        private static List<Vector3> OutsideEdge(Vector3[] points, Vector2 a, Vector2 b)
        {
            List<Vector3> kept = new List<Vector3>();
            List<Vector3> inside = new List<Vector3>();
            List<float> outsideSide = new List<float>();
            List<float> insideSide = new List<float>();

            foreach (Vector3 p in points)
            {
                float side = Cross(a, b, new Vector2(p.x, p.y));

                if (side <= 0f)
                {
                    kept.Add(p);
                    outsideSide.Add(side);
                }
                else
                {
                    inside.Add(p);
                    insideSide.Add(side);
                }
            }

            if (kept.Count == 0 || inside.Count == 0)
            {
                return kept;
            }

            int keptCount = kept.Count;
            Vector2 along = (b - a).normalized;
            List<Vector2> cut = new List<Vector2>();
            List<Vector3> cutPoints = new List<Vector3>();

            for (int i = 0; i < inside.Count; i++)
            {
                for (int j = 0; j < keptCount; j++)
                {
                    float sp = insideSide[i];
                    float sq = outsideSide[j];

                    if (sq >= 0f)
                    {
                        continue;
                    }

                    Vector3 c = inside[i] + (kept[j] - inside[i]) * (sp / (sp - sq));
                    cutPoints.Add(c);
                    cut.Add(new Vector2(Vector2.Dot(new Vector2(c.x, c.y) - a, along), c.z));
                }
            }

            // Only the corners of the cut face matter: keep the points on its outline.
            List<Vector2> outline = Hull(cut);
            HashSet<Vector2> corners = new HashSet<Vector2>(outline);

            for (int i = 0; i < cut.Count; i++)
            {
                if (corners.Remove(cut[i]))
                {
                    kept.Add(cutPoints[i]);
                }
            }

            return kept;
        }

        private static Mesh BuildMesh(string name, IEnumerable<Vector3> input)
        {
            List<Vector3> points = input.Distinct().ToList();

            if (points.Count > MaxPartVertices)
            {
                int step = Mathf.CeilToInt(points.Count / (float)MaxPartVertices);
                points = points.Where((p, i) => i % step == 0).ToList();
            }

            int[] triangles = new int[(points.Count - 2) * 3];

            for (int i = 1; i < points.Count - 1; i++)
            {
                triangles[(i - 1) * 3] = 0;
                triangles[(i - 1) * 3 + 1] = i;
                triangles[(i - 1) * 3 + 2] = i + 1;
            }

            return new Mesh { name = name, vertices = points.ToArray(), triangles = triangles };
        }

        private static float Extent(List<Vector3> points, int axis)
        {
            return points.Max(p => p[axis]) - points.Min(p => p[axis]);
        }

        private static float Cross(Vector2 o, Vector2 a, Vector2 b)
        {
            return (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);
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
    }
}
