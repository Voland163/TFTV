using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    internal static partial class MeshHitboxesTacticalVanillaFixes
    {
        /// <summary>A decoration: every connected piece of that many vertices, or only its vertices where Cut holds.</summary>
        private sealed class Decoration
        {
            public int Vertices;
            public string What;

            /// <summary>Optional: only the piece's vertices where this holds (mesh space, bind pose) are left out.</summary>
            public Func<Vector3, bool> Cut;

            /// <summary>
            /// Optional (metres): only the piece's vertices farther than this from the rest of the mesh (less its other
            /// decorations) are left out, so cloth lying on the body stays and what hangs off it goes. Works on a posed
            /// copy too: distances hardly change with the pose.
            /// </summary>
            public float KeepNear;

            /// <summary>
            /// Optional (metres): the piece's vertices within this of its rim are left out too: edges only one triangle
            /// uses, or sharp folds (cloth modelled with a thickness, as the Outrider hood and poncho are, has no open
            /// edge, its rims are folds). The hanging rim of a hood or poncho, not the shell over the body.
            /// </summary>
            public float EdgeBand;

            public Decoration(int vertices, string what, Func<Vector3, bool> cut = null, float keepNear = 0f, float edgeBand = 0f)
            {
                Vertices = vertices;
                What = what;
                Cut = cut;
                KeepNear = keepNear;
                EdgeBand = edgeBand;
            }
        }

        /// <summary>
        /// Rigid decorations: pieces of a drawn mesh (connected geometry, corners welded by position) that only decorate
        /// it and should not take hits, found with Ctrl+Shift+F10 marks (user, 2026-12-20). Keyed by the drawn mesh's
        /// name and the piece's vertex count (the "connected piece: K of V vertices" of a mark), both fixed by the asset;
        /// every piece of that size in that mesh is left out of its hit box. Meshes the game won't let be read are done
        /// on the hit box's first bake instead (same vertices, posed), without cuts.
        /// </summary>
        private static readonly Dictionary<string, Decoration[]> Decorations = new Dictionary<string, Decoration[]>
        {
            // The horns are one piece with the chest armour, which has no body under it (leaving the whole piece out
            // opened a hole through the chest, marks 2026-12-20 17:09): only the horns are cut off, the part behind the
            // back (z < -0.155) and the part out to the sides behind the shoulders, up to the shoulder block (worked out
            // from the piece's .obj; the first cut left a root over the shoulders that marks still hit, 17:33).
            ["CHR_AN_Priest_TS_F"] = new[]
            {
                new Decoration(498, "shoulder bulbs"),
                new Decoration(2922, "back horns", v => v.z < -0.155f || v.z < -0.085f && Mathf.Abs(v.x) > 0.12f && v.y > 1.03f),
            },
            ["CHR_PX_SNI_TS_M_V01"] = new[] { new Decoration(66, "belt pouches") },
            // Anu assault: the canister on the back, its cradle and the hose over the shoulder (marks 18:13-18:22).
            ["CHR_AN_Assault_M_Torso"] = new[]
            {
                new Decoration(1156, "back canister"),
                new Decoration(194, "canister cradle"),
                new Decoration(323, "shoulder hose"),
            },
            // Chitin armour: the horn spike over the shoulder; the knee guard only where it sticks out over 3 cm from the
            // rest of the leg, as the leg under it may not be modelled (marks 18:14).
            ["CHR_PX_Chitin_TS_F_V01"] = new[] { new Decoration(297, "shoulder spike") },
            ["CHR_PX_Chitin_RL_F_V01"] = new[] { new Decoration(203, "knee guard spike", keepNear: 0.03f) },
            ["CHR_PX_Chitin_LL_F_V01"] = new[] { new Decoration(203, "knee guard spike", keepNear: 0.03f) },
            // The cloth flap between the legs: half on each leg mesh, and the strap flap at the knee (84 vertices, marked
            // 18:23 on the female left leg; every leg mesh has one). The others by size and bones, not marked.
            ["CHR_AN_Assault_F_Leftleg"] = new[] { new Decoration(308, "cloth flap"), new Decoration(84, "knee strap") },
            ["CHR_AN_Assault_F_Rightleg"] = new[] { new Decoration(326, "cloth flap"), new Decoration(84, "knee strap") },
            ["CHR_AN_Assault_M_Leftleg"] = new[] { new Decoration(308, "cloth flap"), new Decoration(84, "knee strap") },
            ["CHR_AN_Assault_M_Rightleg"] = new[] { new Decoration(326, "cloth flap"), new Decoration(84, "knee strap") },
            // Outrider armour (can't be read): the satchel and the pack on the back (marks 17:20, 17:34), and the
            // poncho's edges (marks 17:55). Not the whole poncho (1643 vertices): it is the torso's outer layer and the
            // body under it is not all there (a mark went through the back once it was out, 17:33), so only what lies
            // more than 5 cm from the rest of the torso goes. Not the hood (588 of the headgear's 1646): the head's shell.
            ["CHR_KS_INF_TS_F_V01"] = new[]
            {
                new Decoration(136, "satchel"),
                new Decoration(284, "back pack"),
                // 5 cm alone left the edges that marks still hit (18:14-18:24): the 3 cm along its rims go too (4 cm took 73 % of the rest in a test on its .obj, the collar and shoulders with it).
                new Decoration(1643, "poncho edges", keepNear: 0.05f, edgeBand: 0.03f),
            },
            // The hood's rim (marks 18:15), not its shell: the head under it may not be modelled.
            ["CHR_KS_INF_HG_F_V01"] = new[] { new Decoration(588, "hood rim", edgeBand: 0.03f) },
        };

        /// <summary>Per drawn mesh: which vertices are on a decoration (null: none). Emptied with the hit boxes each mission.</summary>
        private static readonly Dictionary<Mesh, bool[]> DecorationVertices = new Dictionary<Mesh, bool[]>();

        /// <summary>
        /// The same armour's other meshes (other sex, other side) whose pieces are logged once, to find their decorations
        /// without a mark. Developer logging, to go once the table is complete.
        /// </summary>
        private static string Family(string name) =>
            Regex.Replace(Regex.Replace(name, "_[MF](?=_|$)", "_X"), "Left|Right", "Side", RegexOptions.IgnoreCase);

        private static readonly HashSet<string> DecorationFamilies = new HashSet<string>(Decorations.Keys.Select(Family));

        private static bool IsListed(SkinnedMeshRenderer skinned) =>
            skinned.sharedMesh != null && (Decorations.ContainsKey(skinned.name) || Decorations.ContainsKey(skinned.sharedMesh.name));

        /// <summary>
        /// <paramref name="kept"/> (or all of <paramref name="shape"/>'s triangles when null) less those on the mesh's
        /// decorations; null when it has none. <paramref name="shape"/>: the game's mesh when it can be read, else the
        /// hit box's baked copy (same vertices and corners, posed).
        /// </summary>
        private static int[] TrianglesOffDecorations(SkinnedMeshRenderer skinned, Mesh shape, int[] kept, string itemName, string unit)
        {
            Mesh mesh = skinned.sharedMesh;

            if (mesh == null || shape == null || !shape.isReadable)
            {
                return null;
            }

            if (!DecorationVertices.TryGetValue(mesh, out bool[] decoration))
            {
                decoration = FindDecorations(skinned, shape, itemName, unit);
                DecorationVertices[mesh] = decoration;
            }

            if (decoration == null || decoration.Length != shape.vertexCount)
            {
                return null;
            }

            if (kept == null)
            {
                List<int> all = new List<int>();

                for (int s = 0; s < shape.subMeshCount; s++)
                {
                    all.AddRange(shape.GetTriangles(s));
                }

                kept = all.ToArray();
            }

            List<int> left = new List<int>(kept.Length);

            for (int t = 0; t + 2 < kept.Length; t += 3)
            {
                if (!(decoration[kept[t]] && decoration[kept[t + 1]] && decoration[kept[t + 2]]))
                {
                    left.Add(kept[t]);
                    left.Add(kept[t + 1]);
                    left.Add(kept[t + 2]);
                }
            }

            return left.ToArray();
        }

        private static bool[] FindDecorations(SkinnedMeshRenderer skinned, Mesh shape, string itemName, string unit)
        {
            Mesh mesh = skinned.sharedMesh;
            bool listed = Decorations.TryGetValue(skinned.name, out Decoration[] pieces) || Decorations.TryGetValue(mesh.name, out pieces);
            bool bindPose = shape == mesh;

            if (!listed && !DecorationFamilies.Contains(Family(skinned.name)))
            {
                return null;
            }

            int[] group = PieceOfVertex(shape);
            Vector3[] vertices = shape.vertices;
            Dictionary<int, List<int>> members = new Dictionary<int, List<int>>();

            for (int v = 0; v < group.Length; v++)
            {
                if (!members.TryGetValue(group[v], out List<int> list))
                {
                    members[group[v]] = list = new List<int>();
                }

                list.Add(v);
            }

            string Describe(List<int> list)
            {
                Bounds bounds = new Bounds(vertices[list[0]], Vector3.zero);

                foreach (int v in list)
                {
                    bounds.Encapsulate(vertices[v]);
                }

                Vector3 size = bounds.size;
                return $"{list.Count} vertices, {size.x:0.00}x{size.y:0.00}x{size.z:0.00} m, following {TopBones(skinned, list)}";
            }

            if (!listed)
            {
                if (Reported.Add("pieces " + skinned.name))
                {
                    TFTVLogger.Always($"[MeshHitbox] {itemName} {skinned.name} ({shape.vertexCount} vertices), its pieces of 30+ vertices, for the decoration list: " +
                        string.Join(" | ", members.Values.Where(l => l.Count >= 30).OrderByDescending(l => l.Count).Take(30).Select(Describe)));
                }

                return null;
            }

            bool[] decoration = new bool[vertices.Length];
            bool any = false;
            HashSet<int> sizes = new HashSet<int>(pieces.Select(d => d.Vertices));
            Dictionary<Vector3Int, List<Vector3>> rest = null;

            foreach (Decoration piece in pieces)
            {
                List<List<int>> found = members.Values.Where(l => l.Count == piece.Vertices).ToList();
                int cut = 0;

                if (piece.KeepNear > 0f)
                {
                    rest = Grid(members.Values.Where(l => !sizes.Contains(l.Count)).SelectMany(l => l).Select(v => vertices[v]), piece.KeepNear);
                }

                foreach (List<int> list in found)
                {
                    Dictionary<Vector3Int, List<Vector3>> border = piece.EdgeBand > 0f
                        ? Grid(BorderVertices(shape, vertices, list).Select(v => vertices[v]), piece.EdgeBand) : null;

                    foreach (int v in list)
                    {
                        // A cut is in mesh space: on a posed copy it can't be trusted, so the piece is kept whole.
                        bool off = piece.KeepNear > 0f || piece.EdgeBand > 0f
                            ? piece.KeepNear > 0f && !Near(rest, vertices[v], piece.KeepNear) || border != null && Near(border, vertices[v], piece.EdgeBand)
                            : piece.Cut == null || bindPose && piece.Cut(vertices[v]);

                        if (off)
                        {
                            decoration[v] = true;
                            cut++;
                            any = true;
                        }
                    }
                }

                string part = piece.KeepNear > 0f || piece.EdgeBand > 0f
                    ? $" ({cut} of its vertices: {(piece.KeepNear > 0f ? $"over {piece.KeepNear:0.00} m from the rest" : "")}{(piece.KeepNear > 0f && piece.EdgeBand > 0f ? " or " : "")}{(piece.EdgeBand > 0f ? $"within {piece.EdgeBand:0.00} m of its open border" : "")})"
                    : piece.Cut == null ? "" : bindPose ? $" ({cut} of its vertices)" : " (not cut: the mesh can't be read)";
                TFTVLogger.Always(found.Count > 0
                    ? $"[MeshHitbox] {itemName} {skinned.name}: {piece.What} left out of its hit box{part} ({found.Count} piece(s): {string.Join(" | ", found.Select(Describe))}) (seen on {unit})"
                    : $"[MeshHitbox] {itemName} {skinned.name}: no piece of {piece.Vertices} vertices for the {piece.What}, nothing left out (seen on {unit})");
            }

            return any ? decoration : null;
        }

        /// <summary>
        /// The piece's vertices on its rims: edges only one of its triangles uses, or whose two triangles turn by more
        /// than about 80 degrees (a thick cloth's hem), corners welded at 1 mm.
        /// </summary>
        private static List<int> BorderVertices(Mesh shape, Vector3[] vertices, List<int> piece)
        {
            HashSet<int> inside = new HashSet<int>(piece);
            Dictionary<Vector3Int, int> weld = new Dictionary<Vector3Int, int>();
            Dictionary<int, int> welded = new Dictionary<int, int>();

            foreach (int v in piece)
            {
                Vector3Int key = Vector3Int.RoundToInt(vertices[v] * 1000f);

                if (!weld.TryGetValue(key, out int first))
                {
                    weld[key] = first = v;
                }

                welded[v] = first;
            }

            Dictionary<long, List<Vector3>> uses = new Dictionary<long, List<Vector3>>();
            int[] triangles = shape.triangles;

            void Use(int a, int b, Vector3 normal)
            {
                a = welded[a];
                b = welded[b];

                if (a == b)
                {
                    return;
                }

                long key = a < b ? (long)a << 32 | (uint)b : (long)b << 32 | (uint)a;

                if (!uses.TryGetValue(key, out List<Vector3> normals))
                {
                    uses[key] = normals = new List<Vector3>(2);
                }

                normals.Add(normal);
            }

            for (int i = 0; i + 2 < triangles.Length; i += 3)
            {
                int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];

                if (inside.Contains(a) && inside.Contains(b) && inside.Contains(c))
                {
                    Vector3 normal = Vector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]).normalized;
                    Use(a, b, normal);
                    Use(b, c, normal);
                    Use(c, a, normal);
                }
            }

            HashSet<int> border = new HashSet<int>();

            foreach (KeyValuePair<long, List<Vector3>> edge in uses)
            {
                List<Vector3> n = edge.Value;
                bool rim = n.Count == 1 || n.Count == 2 && n[0] != Vector3.zero && n[1] != Vector3.zero && Vector3.Dot(n[0], n[1]) < 0.17f;

                if (rim)
                {
                    border.Add((int)(edge.Key >> 32));
                    border.Add((int)(edge.Key & 0xffffffff));
                }
            }

            return piece.Where(v => border.Contains(welded[v])).ToList();
        }

        /// <summary>Points bucketed in cubes of <paramref name="cell"/> m, for Near.</summary>
        private static Dictionary<Vector3Int, List<Vector3>> Grid(IEnumerable<Vector3> points, float cell)
        {
            Dictionary<Vector3Int, List<Vector3>> grid = new Dictionary<Vector3Int, List<Vector3>>();

            foreach (Vector3 p in points)
            {
                Vector3Int key = Vector3Int.FloorToInt(p / cell);

                if (!grid.TryGetValue(key, out List<Vector3> list))
                {
                    grid[key] = list = new List<Vector3>();
                }

                list.Add(p);
            }

            return grid;
        }

        /// <summary>Whether a point of the grid (made with the same cell size) is within <paramref name="distance"/> of <paramref name="p"/>.</summary>
        private static bool Near(Dictionary<Vector3Int, List<Vector3>> grid, Vector3 p, float distance)
        {
            Vector3Int key = Vector3Int.FloorToInt(p / distance);
            float squared = distance * distance;

            for (int x = -1; x <= 1; x++)
            {
                for (int y = -1; y <= 1; y++)
                {
                    for (int z = -1; z <= 1; z++)
                    {
                        if (grid.TryGetValue(key + new Vector3Int(x, y, z), out List<Vector3> list) && list.Any(q => (q - p).sqrMagnitude <= squared))
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        /// <summary>For each vertex, a vertex standing for its connected piece (triangles sharing corners, corners welded at 1 mm).</summary>
        private static int[] PieceOfVertex(Mesh mesh)
        {
            Vector3[] vertices = mesh.vertices;
            int[] parent = new int[vertices.Length];
            Dictionary<Vector3Int, int> weld = new Dictionary<Vector3Int, int>();

            int Find(int x)
            {
                while (parent[x] != x)
                {
                    parent[x] = parent[parent[x]];
                    x = parent[x];
                }

                return x;
            }

            void Join(int x, int y)
            {
                x = Find(x);
                y = Find(y);

                if (x != y)
                {
                    parent[Math.Max(x, y)] = Math.Min(x, y);
                }
            }

            for (int v = 0; v < vertices.Length; v++)
            {
                parent[v] = v;
                Vector3Int key = Vector3Int.RoundToInt(vertices[v] * 1000f);

                if (weld.TryGetValue(key, out int first))
                {
                    Join(v, first);
                }
                else
                {
                    weld[key] = v;
                }
            }

            int[] triangles = mesh.triangles;

            for (int i = 0; i + 2 < triangles.Length; i += 3)
            {
                Join(triangles[i], triangles[i + 1]);
                Join(triangles[i + 1], triangles[i + 2]);
            }

            for (int v = 0; v < vertices.Length; v++)
            {
                parent[v] = Find(v);
            }

            return parent;
        }

        private static string TopBones(SkinnedMeshRenderer skinned, List<int> list)
        {
            if (!skinned.sharedMesh.isReadable)
            {
                return "bones unknown (mesh can't be read)";
            }

            BoneWeight[] weights = skinned.sharedMesh.boneWeights;
            Transform[] bones = skinned.bones;

            if (weights.Length != skinned.sharedMesh.vertexCount || bones == null)
            {
                return "?";
            }

            Dictionary<int, float> sums = new Dictionary<int, float>();
            float total = 0f;

            void Add(int bone, float w)
            {
                if (w > 0f)
                {
                    sums[bone] = (sums.TryGetValue(bone, out float s) ? s : 0f) + w;
                    total += w;
                }
            }

            foreach (int v in list)
            {
                BoneWeight w = weights[v];
                Add(w.boneIndex0, w.weight0);
                Add(w.boneIndex1, w.weight1);
                Add(w.boneIndex2, w.weight2);
                Add(w.boneIndex3, w.weight3);
            }

            return total <= 0f ? "no weights" : string.Join(", ", sums.OrderByDescending(p => p.Value).Take(3)
                .Select(p => $"{(p.Key >= 0 && p.Key < bones.Length && bones[p.Key] != null ? bones[p.Key].name.Split(' ')[0] : "#" + p.Key)} {p.Value / total:P0}"));
        }
    }
}
