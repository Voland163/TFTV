using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.View;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Developer keys for checking mesh hit boxes in play (user, 2026-12-16), in a tactical mission:
    ///   Ctrl+Shift+F10  mark what is under the reticle as a candidate for exclusion: saves a screenshot and logs the unit,
    ///                   the part the game picks, the colliders the ray meets (mesh hit box or vanilla) and the drawn
    ///                   meshes under the reticle. [HitboxMark] in TFTV.log, and the same line in TFTV_HitboxMarks.txt
    ///                   next to Player.log (a deploy wipes TFTV.log, not that file). Screenshots go to TFTV_HitboxMarks\.
    ///   Ctrl+Shift+F11  draw every mesh hit box in see-through magenta on top of everything, and again to stop.
    ///   Ctrl+Shift+F8   draw the scenery colliders in cyan (see PropColliderOverlay).
    ///   Ctrl+Shift+F7   switch the drawn-shape prop colliders off or on, live and for later missions this session (see
    ///                   PropDrawnColliders; [PhysicsCost] logs the game's physics cost per turn either way).
    ///   Ctrl+Shift+F4   draw the units' vanilla hit colliders in yellow: depth-tested, again on top of everything,
    ///                   again to hide (see MeshHitboxVanillaOverlay.cs). Those a mesh hit box stands in for are shrunk to
    ///                   nothing and drawn only while it is off (Ctrl+Shift+F6).
    ///   Ctrl+Shift+F3   body mode on or off: armour slots hit on the plain body under the armour (see MeshHitboxBodyMode).
    ///   Ctrl+Shift+F6   switch the units' mesh hit boxes off (the game's own hit boxes back) or on, live for this mission.
    ///                   Each press first logs the costs since the last press or turn ([MeshHitbox cost], [AimCost],
    ///                   [PhysicsCost]), so aiming and shooting with and without them can be compared.
    /// Not F9: the game quick-loads on F9 whatever the modifiers.
    /// </summary>
    internal static partial class MeshHitboxesTacticalVanillaFixes
    {
        private static Ray _aimRay;
        private static IDamageReceiver _aimPicked;
        private static TacticalActor _aimShooter;
        private static float _aimTime = -10f;
        private static int _marks;

        private static string MarksFolder => System.IO.Path.Combine(Application.persistentDataPath, "TFTV_HitboxMarks");
        private static string MarksFile => System.IO.Path.Combine(Application.persistentDataPath, "TFTV_HitboxMarks.txt");

        [HarmonyPatch(typeof(TacticalView), "Update")]
        internal static class TacticalView_Update_MeshHitboxKeys_Patch
        {
            private static void Postfix(TacticalView __instance)
            {
                try
                {
                    PrebuildTick(__instance);
                    HitShapesTick(__instance);

                    if (_showBoxes)
                    {
                        SyncShownBoxes();
                    }

                    if (PropColliderOverlay.On)
                    {
                        PropColliderOverlay.Sync();
                    }

                    if (VanillaOverlayOn)
                    {
                        SyncVanillaOverlay();
                    }

                    if (!(Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))
                        || !(Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)))
                    {
                        return;
                    }

                    if (Input.GetKeyDown(KeyCode.F10))
                    {
                        Mark();
                    }
                    else if (Input.GetKeyDown(KeyCode.F11))
                    {
                        ToggleBoxes();
                    }
                    else if (Input.GetKeyDown(KeyCode.F7))
                    {
                        PropDrawnColliders.Toggle();
                    }
                    else if (Input.GetKeyDown(KeyCode.F8))
                    {
                        PropColliderOverlay.Toggle();
                    }
                    else if (Input.GetKeyDown(KeyCode.F4))
                    {
                        ToggleVanillaOverlay();
                    }
                    else if (Input.GetKeyDown(KeyCode.F6))
                    {
                        ToggleHitboxes();
                    }
                    else if (Input.GetKeyDown(KeyCode.F3))
                    {
                        ToggleBodyMode();
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        /// <summary>The free-aim ray and what the game picked on it, kept for a mark.</summary>
        private static void RememberAim(Ray ray, IDamageReceiver picked, TacticalActor shooter)
        {
            _aimRay = ray;
            _aimPicked = picked;
            _aimShooter = shooter;
            _aimTime = Time.realtimeSinceStartup;
        }

        private static string DescribeCollider(Collider c)
        {
            string kind = c.GetComponent<Marker>() != null ? "mesh hit box" : Shrunk.ContainsKey(c) ? "game's, shrunk" : "game's";
            string mesh = c is MeshCollider m ? $" mesh {(m.sharedMesh != null ? m.sharedMesh.name : "none")}{(m.convex ? " convex" : "")}" : "";
            Vector3 size = c.bounds.size;
            return $"{(c.transform.parent != null ? c.transform.parent.name : "?")}/{c.name} {c.GetType().Name} [{kind}]{mesh} " +
                $"size {size.x:0.00}x{size.y:0.00}x{size.z:0.00}";
        }

        private static string DescribeReceiver(IDamageReceiver receiver)
        {
            if (receiver == null)
            {
                return "nothing";
            }

            string unit = receiver.GetActor() != null ? NameOf(receiver.GetActor()) : "no unit";
            return receiver is TacticalItem item ? $"{item.ItemDef?.name} of {unit}" : $"{receiver.GetType().Name} {unit}";
        }

        /// <summary>The body part def a drawn mesh belongs to, from the mesh hit boxes, else from the items' visual roots.</summary>
        private static string PartOf(TacticalActor actor, Renderer renderer)
        {
            if (Hitboxes.TryGetValue(actor, out Hitbox hitbox))
            {
                Piece piece = hitbox.Pieces.FirstOrDefault(p => p.Renderer == renderer);

                if (piece != null)
                {
                    return piece.Item?.ItemDef?.name;
                }
            }

            TacticalItem owner = actor.BodyState?.GetAllBodyparts()
                .Where(a => a?.OwnerItem?.VisualRoot != null)
                .Select(a => a.OwnerItem)
                .Concat(actor.Equipments?.Equipments?.Cast<TacticalItem>() ?? Enumerable.Empty<TacticalItem>())
                .FirstOrDefault(i => i?.VisualRoot != null && renderer.transform.IsChildOf(i.VisualRoot.transform));
            return owner?.ItemDef?.name ?? "no part";
        }

        /// <summary>
        /// The scenery drawn on the ray, nearest first, whether or not anything of it blocks shots: names the prop when a
        /// target can be aimed at through something solid (a rock whose colliders don't cover it, 2026-12-23).
        /// </summary>
        private static string DrawnScenery(Ray ray)
        {
            List<KeyValuePair<float, string>> found = new List<KeyValuePair<float, string>>();

            foreach (MeshRenderer renderer in UnityEngine.Object.FindObjectsOfType<MeshRenderer>())
            {
                Mesh mesh = renderer.enabled ? renderer.GetComponent<MeshFilter>()?.sharedMesh : null;

                if (mesh == null || !renderer.bounds.IntersectRay(ray, out float near) || near > 60f
                    || renderer.GetComponentInParent<TacticalActorBase>() != null)
                {
                    continue;
                }

                string name = $"{(renderer.transform.parent != null ? renderer.transform.parent.name + "/" : "")}{renderer.name}";
                bool blocks = renderer.GetComponentsInChildren<Collider>(false).Any(c => c.enabled && !c.isTrigger
                    && ((1 << c.gameObject.layer) & PhoenixPoint.Common.Utils.UnityLayers.BlockingAll.value) != 0);
                string tail = blocks ? "" : " (no shot-blocking collider)";

                if (!mesh.isReadable || mesh.vertexCount > 60000 || renderer.isPartOfStaticBatch)
                {
                    found.Add(new KeyValuePair<float, string>(near, $"~{near:0.0} m {name} (bounds only){tail}"));
                    continue;
                }

                Vector3 origin = renderer.transform.InverseTransformPoint(ray.origin), end = renderer.transform.InverseTransformPoint(ray.origin + ray.direction);
                Vector3 direction = end - origin;
                Vector3[] vertices = mesh.vertices;
                int[] triangles = mesh.triangles;
                float best = float.MaxValue;

                for (int t = 0; t + 2 < triangles.Length; t += 3)
                {
                    Vector3 a = vertices[triangles[t]], ab = vertices[triangles[t + 1]] - a, ac = vertices[triangles[t + 2]] - a;
                    Vector3 p = Vector3.Cross(direction, ac);
                    float det = Vector3.Dot(ab, p);

                    if (Mathf.Abs(det) < 1e-12f)
                    {
                        continue;
                    }

                    Vector3 s = origin - a;
                    float u = Vector3.Dot(s, p) / det;
                    Vector3 q = Vector3.Cross(s, ab);
                    float v = Vector3.Dot(direction, q) / det, d = Vector3.Dot(ac, q) / det;

                    if (u >= 0f && v >= 0f && u + v <= 1f && d > 0.01f && d < best)
                    {
                        best = d;
                    }
                }

                if (best < 60f)
                {
                    found.Add(new KeyValuePair<float, string>(best, $"{best:0.0} m {name}{tail}"));
                }
            }

            return found.Count == 0 ? "nothing" : string.Join(" | ", found.OrderBy(x => x.Key).Take(8).Select(x => x.Value));
        }

        /// <summary>
        /// For a ray that met a mesh hit box: which sub-mesh and material of the drawn mesh the hit triangle is on, the
        /// bones its corners follow, and the connected piece of geometry it belongs to (triangles linked by shared corners,
        /// welded by position) with that piece's own bones. Used to find decorations to leave out (user, 2026-12-20).
        /// </summary>
        private static string DescribeTriangle(RaycastHit hit, string objName)
        {
            try
            {
                Piece piece = Hitboxes.Values.SelectMany(box => box.Pieces).FirstOrDefault(p => p.Collider == hit.collider);

                if (piece == null || hit.triangleIndex < 0)
                {
                    return "unknown";
                }

                if (piece.Capsule)
                {
                    return $"standard body capsule: {piece.CapsuleName} of {piece.Item?.ItemDef?.name}";
                }

                Mesh baked = piece.Collider.sharedMesh;
                int[] bakedTriangles = baked.triangles;
                int t = hit.triangleIndex;

                if (3 * t + 2 >= bakedTriangles.Length)
                {
                    return $"index {t} out of range";
                }

                int a = bakedTriangles[3 * t], b = bakedTriangles[3 * t + 1], c = bakedTriangles[3 * t + 2];
                Mesh source = piece.Skinned != null ? piece.Skinned.sharedMesh : piece.Renderer.GetComponent<MeshFilter>()?.sharedMesh;

                if (source == null || !source.isReadable)
                {
                    // The game's mesh can't be read (the Outrider armour, 2026-12-20): the hit box's own copy has the
                    // same vertices and corners in the posed shape, enough for the connected piece, not for bones.
                    List<int> posed = Island(baked, a);
                    string dumped = DumpPiece(baked, posed, null, objName);
                    return $"{piece.Renderer.name} (its mesh can't be read: no sub-mesh, material or bones; read from the hit box, posed) " +
                        $"connected piece: {posed.Count} of {baked.vertexCount} vertices{dumped}";
                }

                Material[] materials = piece.Renderer.sharedMaterials;
                int subMesh = -1;
                int[] subTriangles = null;

                for (int s = 0; s < source.subMeshCount && subMesh < 0; s++)
                {
                    int[] list = source.GetTriangles(s);

                    for (int i = 0; i + 2 < list.Length; i += 3)
                    {
                        if (list[i] == a && list[i + 1] == b && list[i + 2] == c)
                        {
                            subMesh = s;
                            subTriangles = list;
                            break;
                        }
                    }
                }

                string material = subMesh >= 0 && materials.Length > 0 ? materials[Math.Min(subMesh, materials.Length - 1)]?.name ?? "none" : "?";
                List<int> island = Island(source, a);
                string text = $"{piece.Renderer.name} sub-mesh {subMesh} of {source.subMeshCount} ({(subTriangles != null ? subTriangles.Length / 3 : 0)} triangles, " +
                    $"material {material}); its corners follow {Bones(piece, new[] { a, b, c })}; connected piece: {island.Count} of {source.vertexCount} vertices, " +
                    $"following {Bones(piece, island)}{DumpPiece(source, island, piece, objName)}";
                return text;
            }
            catch (Exception e)
            {
                return $"can't read it ({e.GetType().Name}: {e.Message})";
            }
        }

        /// <summary>
        /// Writes the connected piece to an .obj next to the mark's screenshot (mesh space, the hit vertex's piece only),
        /// with each vertex's main bone as a comment, to work out where to cut a piece that is partly decoration.
        /// </summary>
        private static string DumpPiece(Mesh mesh, List<int> island, Piece piece, string objName)
        {
            try
            {
                Vector3[] vertices = mesh.vertices;
                int[] triangles = mesh.triangles;
                BoneWeight[] weights = piece?.Skinned != null && mesh.isReadable ? mesh.boneWeights : null;
                Transform[] bones = piece?.Skinned?.bones;
                Dictionary<int, int> index = new Dictionary<int, int>();
                System.Text.StringBuilder obj = new System.Text.StringBuilder();
                obj.Append("# ").Append(mesh.name).Append(", ").Append(island.Count).Append(" of ").Append(mesh.vertexCount).Append(" vertices\n");

                foreach (int v in island)
                {
                    index[v] = index.Count + 1;
                    Vector3 p = vertices[v];
                    obj.Append(System.FormattableString.Invariant($"v {p.x:0.#####} {p.y:0.#####} {p.z:0.#####}\n"));

                    if (weights != null && v < weights.Length)
                    {
                        BoneWeight w = weights[v];
                        string bone = w.boneIndex0 >= 0 && bones != null && w.boneIndex0 < bones.Length && bones[w.boneIndex0] != null ? bones[w.boneIndex0].name.Split(' ')[0] : "#" + w.boneIndex0;
                        obj.Append(System.FormattableString.Invariant($"# b {index[v]} {v} {bone} {w.weight0:0.##}\n"));
                    }
                }

                for (int i = 0; i + 2 < triangles.Length; i += 3)
                {
                    if (index.TryGetValue(triangles[i], out int x) && index.TryGetValue(triangles[i + 1], out int y) && index.TryGetValue(triangles[i + 2], out int z))
                    {
                        obj.Append("f ").Append(x).Append(' ').Append(y).Append(' ').Append(z).Append('\n');
                    }
                }

                System.IO.Directory.CreateDirectory(MarksFolder);
                System.IO.File.WriteAllText(System.IO.Path.Combine(MarksFolder, objName), obj.ToString());
                return $" (saved as {objName})";
            }
            catch (Exception e)
            {
                return $" (not saved: {e.GetType().Name})";
            }
        }

        /// <summary>The vertices connected to <paramref name="start"/> through triangles, corners at the same place welded.</summary>
        private static List<int> Island(Mesh mesh, int start)
        {
            Vector3[] vertices = mesh.vertices;
            int[] triangles = mesh.triangles;
            Dictionary<Vector3Int, int> weld = new Dictionary<Vector3Int, int>();
            int[] root = new int[vertices.Length];

            for (int v = 0; v < vertices.Length; v++)
            {
                Vector3Int key = Vector3Int.RoundToInt(vertices[v] * 1000f);

                if (!weld.TryGetValue(key, out int first))
                {
                    weld[key] = first = v;
                }

                root[v] = first;
            }

            Dictionary<int, List<int>> links = new Dictionary<int, List<int>>();

            void Link(int x, int y)
            {
                x = root[x];
                y = root[y];

                if (!links.TryGetValue(x, out List<int> list))
                {
                    links[x] = list = new List<int>();
                }

                list.Add(y);
            }

            for (int i = 0; i + 2 < triangles.Length; i += 3)
            {
                Link(triangles[i], triangles[i + 1]);
                Link(triangles[i + 1], triangles[i]);
                Link(triangles[i + 1], triangles[i + 2]);
                Link(triangles[i + 2], triangles[i + 1]);
                Link(triangles[i], triangles[i + 2]);
                Link(triangles[i + 2], triangles[i]);
            }

            HashSet<int> seen = new HashSet<int> { root[start] };
            Queue<int> queue = new Queue<int>(seen);

            while (queue.Count > 0)
            {
                if (links.TryGetValue(queue.Dequeue(), out List<int> next))
                {
                    foreach (int n in next.Where(seen.Add))
                    {
                        queue.Enqueue(n);
                    }
                }
            }

            return Enumerable.Range(0, vertices.Length).Where(v => seen.Contains(root[v])).ToList();
        }

        /// <summary>The bones these vertices follow, by summed weight, top five with their share.</summary>
        private static string Bones(Piece piece, IEnumerable<int> vertices)
        {
            if (piece.Skinned == null)
            {
                return "nothing (rigid mesh)";
            }

            BoneWeight[] weights = piece.Skinned.sharedMesh.boneWeights;
            Transform[] bones = piece.Skinned.bones;
            Dictionary<int, float> sums = new Dictionary<int, float>();
            float total = 0f;

            void Add(int bone, float w)
            {
                if (w <= 0f)
                {
                    return;
                }

                sums[bone] = (sums.TryGetValue(bone, out float s) ? s : 0f) + w;
                total += w;
            }

            foreach (int v in vertices)
            {
                if (v < 0 || v >= weights.Length)
                {
                    continue;
                }

                BoneWeight w = weights[v];
                Add(w.boneIndex0, w.weight0);
                Add(w.boneIndex1, w.weight1);
                Add(w.boneIndex2, w.weight2);
                Add(w.boneIndex3, w.weight3);
            }

            return total <= 0f ? "no weights" : string.Join(", ", sums.OrderByDescending(p => p.Value).Take(5)
                .Select(p => $"{(p.Key >= 0 && p.Key < bones.Length && bones[p.Key] != null ? bones[p.Key].name : "#" + p.Key)} {p.Value / total:P0}"));
        }

        private static void Mark()
        {
            Camera camera = Camera.main;
            bool aiming = Time.realtimeSinceStartup - _aimTime < 1f;

            if (!aiming && camera == null)
            {
                return;
            }

            Ray ray = aiming ? _aimRay : camera.ScreenPointToRay(Input.mousePosition);
            _marks++;
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string shot = $"mark_{stamp}_{_marks:00}.png";

            int mask = PhoenixPoint.Common.Utils.UnityLayers.Characters | PhoenixPoint.Common.Utils.UnityLayers.BlockingAll.value;
            IEnumerable<string> met = Physics.RaycastAll(ray, 120f, mask)
                .Where(h => h.collider != null && (aiming ? h.collider.GetComponentInParent<TacticalActor>() != _aimShooter : true))
                .OrderBy(h => h.distance)
                .Take(4)
                .Select(h =>
                {
                    TacticalActorBase owner = h.collider.GetComponentInParent<TacticalActorBase>();
                    return $"{h.distance:0.0} m {(owner != null ? NameOf(owner) : "scenery")} {DescribeCollider(h.collider)}" +
                        $" layer {LayerMask.LayerToName(h.collider.gameObject.layer)} ({h.collider.gameObject.layer}){(h.collider.isTrigger ? " trigger" : "")}" +
                        CutoutShots.Describe(h.collider, h) + PropColliderOverlay.WhyNotDrawn(h.collider);
                });

            string triangle = "";

            foreach (RaycastHit h in Physics.RaycastAll(ray, 120f, mask).OrderBy(x => x.distance))
            {
                if (h.collider == null || aiming && h.collider.GetComponentInParent<TacticalActor>() == _aimShooter)
                {
                    continue;
                }

                if (h.collider.GetComponent<Marker>() != null)
                {
                    triangle = "; hit triangle: " + DescribeTriangle(h, System.IO.Path.GetFileNameWithoutExtension(shot) + "_piece.obj");
                }

                break;
            }

            List<string> drawn = new List<string>();
            TacticalLevelController level = Base.Core.GameUtl.CurrentLevel()?.GetComponent<TacticalLevelController>();

            if (level?.Map != null)
            {
                foreach (TacticalActor actor in level.Map.GetActors<TacticalActor>(null))
                {
                    if (actor == null || !actor.IsAlive || actor == _aimShooter && aiming || DistanceFromRay(ray, actor.Pos + Vector3.up) > 4f)
                    {
                        continue;
                    }

                    foreach (Renderer r in actor.GetComponentsInChildren<Renderer>(false))
                    {
                        if (r == null || !r.enabled || r.GetComponent<Marker>() != null || !(r is SkinnedMeshRenderer || r is MeshRenderer)
                            || !r.bounds.IntersectRay(ray, out float d))
                        {
                            continue;
                        }

                        drawn.Add($"{d:0.0} m {NameOf(actor)} {r.name} ({PartOf(actor, r)}{(IsCosmetic(r) ? ", cape or coat: no box" : "")})");
                    }
                }
            }

            string line = $"[HitboxMark] #{_marks} {DateTime.Now:yyyy-MM-dd HH:mm:ss} {shot}: " +
                $"{(aiming ? "free aim, the game picks " + DescribeReceiver(_aimPicked) : "not in free aim, mouse ray")}; " +
                $"mesh hit boxes {(_onThisMission ? "on" : "off (idle freeze off)")}; " +
                $"ray meets: {string.Join(" | ", met)}{triangle}; " +
                $"drawn meshes whose bounds the ray crosses: {string.Join(" | ", drawn.OrderBy(x => x).Take(8))}; " +
                $"scenery drawn on the ray: {DrawnScenery(ray)}";

            try
            {
                System.IO.Directory.CreateDirectory(MarksFolder);
                // ScreenCapture lives in UnityEngine.ScreenCaptureModule, which the mod doesn't reference; the game loads it.
                Type capture = Type.GetType("UnityEngine.ScreenCapture, UnityEngine.ScreenCaptureModule");
                System.Reflection.MethodInfo take = capture?.GetMethod("CaptureScreenshot", new[] { typeof(string) });

                if (take != null)
                {
                    take.Invoke(null, new object[] { System.IO.Path.Combine(MarksFolder, shot) });
                }
                else
                {
                    line += " (no screenshot: ScreenCapture not found)";
                }

                System.IO.File.AppendAllText(MarksFile, line + Environment.NewLine);
            }
            catch (Exception e)
            {
                line += $" (can't save the mark: {e.Message})";
            }

            TFTVLogger.Always(line);
        }

        private static bool _showBoxes;
        private static Material _boxMaterial;

        private static void ToggleBoxes()
        {
            _showBoxes = !_showBoxes;

            foreach (Hitbox hitbox in Hitboxes.Values)
            {
                if (_showBoxes)
                {
                    ShowBoxes(hitbox);
                }
                else
                {
                    HideBoxes(hitbox);
                }
            }

            TFTVLogger.Always($"[MeshHitbox] magenta boxes {(_showBoxes ? "shown" : "hidden")} ({Hitboxes.Count} units)");
        }

        private static void ShowBoxesIfOn(TacticalActor actor)
        {
            if (_showBoxes && Hitboxes.TryGetValue(actor, out Hitbox hitbox))
            {
                ShowBoxes(hitbox);
            }
        }

        private static void ShowBoxes(Hitbox hitbox)
        {
            if (_boxMaterial == null)
            {
                Shader shader = Shader.Find("Hidden/Internal-Colored");

                if (shader == null)
                {
                    TFTVLogger.Always("[MeshHitbox] can't draw the mesh hit boxes: no Hidden/Internal-Colored shader");
                    return;
                }

                _boxMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave, color = new Color(1f, 0f, 1f, 0.35f) };
                _boxMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                _boxMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                _boxMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
                _boxMaterial.SetInt("_ZWrite", 0);
                _boxMaterial.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
                _boxMaterial.renderQueue = 4000;
            }

            foreach (Piece piece in hitbox.Pieces.Where(p => p.Collider != null && p.Mesh != null))
            {
                GameObject go = piece.Collider.gameObject;
                MeshFilter filter = go.GetComponent<MeshFilter>() ?? go.AddComponent<MeshFilter>();
                filter.sharedMesh = piece.Collider.sharedMesh != null ? piece.Collider.sharedMesh : piece.Mesh;
                MeshRenderer renderer = go.GetComponent<MeshRenderer>() ?? go.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = _boxMaterial;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.enabled = piece.Collider.enabled;
            }
        }

        private static void HideBoxes(Hitbox hitbox)
        {
            foreach (Piece piece in hitbox.Pieces.Where(p => p.Collider != null))
            {
                MeshRenderer renderer = piece.Collider.GetComponent<MeshRenderer>();

                if (renderer != null)
                {
                    UnityEngine.Object.Destroy(renderer);
                }

                MeshFilter filter = piece.Collider.GetComponent<MeshFilter>();

                if (filter != null)
                {
                    UnityEngine.Object.Destroy(filter);
                }
            }
        }

        /// <summary>A drawn box shows only while its collider is on (a box switched off stays where it was).</summary>
        private static void SyncShownBoxes()
        {
            foreach (Hitbox hitbox in Hitboxes.Values)
            {
                foreach (Piece piece in hitbox.Pieces)
                {
                    if (piece.Collider == null)
                    {
                        continue;
                    }

                    MeshRenderer renderer = piece.Collider.GetComponent<MeshRenderer>();

                    if (renderer != null && renderer.enabled != piece.Collider.enabled)
                    {
                        renderer.enabled = piece.Collider.enabled;
                    }
                }
            }
        }
    }
}
