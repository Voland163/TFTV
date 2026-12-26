using Base.Core;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Entities.Weapons;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Body mode (prototype, user 2026-12-20): armour is clothing over a body, and only the body takes hits. Every human
    /// soldier gets the same standard body: capsules on the bones (head, neck, chest, belly, hips, shoulders, upper arm,
    /// forearm, hand, thigh, shin, foot), their length from the unit's own bones and their thickness from one table, the
    /// same for every faction, armour and sex. Each capsule hangs under the slot's own vanilla hit collider on that bone
    /// (as the mesh hit boxes do), so a hit lands on the slot's item: armour values and part HP work as before. The
    /// capsules ride on the bones, so they are never rebuilt. Bionics and mutations keep their own shape. Ctrl+Shift+F3
    /// switches between the standard body and the armour's own shape, live and for later missions this session.
    /// </summary>
    internal static partial class MeshHitboxesTacticalVanillaFixes
    {
        internal static bool BodyMode = true;

        /// <summary>
        /// A capsule of the standard body: from bone From to bone To (or Length metres past From, along From - Back),
        /// Start and End move the ends along that line (0 = From, 1 = To), Radius in metres; it hangs on the first of
        /// HostBones the slot has a hit collider on.
        /// </summary>
        private sealed class Segment
        {
            public string Slot;
            public string Name;
            public string From;
            public string To;
            public string Back;
            public float Length;
            public float Start;
            public float End = 1f;
            public float Radius;
            public string[] HostBones;

            /// <summary>The bone the capsule rides on (default From).</summary>
            public string Ref;

            public Segment Mirrored() => new Segment
            {
                Slot = Slot, Name = Name, From = Mirror(From), To = Mirror(To), Back = Mirror(Back), Length = Length, Start = Start,
                End = End, Radius = Radius, HostBones = HostBones.Select(Mirror).ToArray(), Ref = Mirror(Ref),
            };

            private static string Mirror(string bone) => bone == null ? null
                : bone.StartsWith("L.") ? "R." + bone.Substring(2) : bone.StartsWith("R.") ? "L." + bone.Substring(2) : bone;
        }

        private static IEnumerable<Segment> Side(string side, string slot) => slot.EndsWith("Arm")
            ? new[]
            {
                new Segment { Slot = slot, Name = "upper arm", From = side + ".Arm", To = side + ".ForeArm", Radius = 0.045f,
                    HostBones = new[] { side + ".Arm", side + ".Arm_Roll_1", side + ".Arm_Roll_2" } },
                new Segment { Slot = slot, Name = "forearm", From = side + ".ForeArm", To = side + ".Hand", Radius = 0.035f,
                    HostBones = new[] { side + ".ForeArm", side + ".ForeArm_Roll_1", side + ".ForeArm_Roll_2" } },
                new Segment { Slot = slot, Name = "hand", From = side + ".Hand", Back = side + ".ForeArm", Length = 0.09f, Radius = 0.035f,
                    HostBones = new[] { side + ".Hand", side + ".ForeArm" } },
            }
            : new[]
            {
                new Segment { Slot = slot, Name = "thigh", From = side + ".UpLeg", To = side + ".Leg", Radius = 0.065f,
                    HostBones = new[] { side + ".UpLeg", side + ".UpLeg_Roll_1", side + ".UpLeg_Roll_2" } },
                new Segment { Slot = slot, Name = "shin", From = side + ".Leg", To = side + ".Foot", Radius = 0.045f,
                    HostBones = new[] { side + ".Leg", side + ".Leg_Roll_1", side + ".Leg_Roll_2" } },
                new Segment { Slot = slot, Name = "foot", From = side + ".Foot", To = side + ".Foot_Toes", End = 1.4f, Radius = 0.04f,
                    HostBones = new[] { side + ".Foot", side + ".Leg" } },
            };

        private static readonly Segment[] StandardBody = new[]
        {
            new Segment { Slot = "Head", Name = "head", From = "Head", Back = "Neck", Length = 0.1f, Start = 0.3f, Radius = 0.08f,
                HostBones = new[] { "Head", "Neck" } },
            new Segment { Slot = "Torso", Name = "neck", From = "Neck", To = "Head", Radius = 0.045f, HostBones = new[] { "Neck", "Chest" } },
            new Segment { Slot = "Torso", Name = "chest", From = "Spine_3", To = "Neck", End = 0.5f, Radius = 0.12f,
                HostBones = new[] { "Chest", "Spine_3", "Spine_2" } },
            new Segment { Slot = "Torso", Name = "shoulders", From = "L.Arm", To = "R.Arm", Radius = 0.07f, Ref = "Chest",
                HostBones = new[] { "Chest", "Spine_3" } },
            new Segment { Slot = "Torso", Name = "belly", From = "Spine_1", To = "Spine_3", Radius = 0.12f,
                HostBones = new[] { "Spine_1", "Spine_2", "Root" } },
            new Segment { Slot = "Torso", Name = "hips", From = "L.UpLeg", To = "R.UpLeg", Radius = 0.1f, Ref = "Root",
                HostBones = new[] { "Root", "Spine_1" } },
        }
            .Concat(Side("L", "LeftArm")).Concat(Side("R", "RightArm")).Concat(Side("L", "LeftLeg")).Concat(Side("R", "RightLeg"))
            .ToArray();

        /// <summary>Bionics and mutations replace the limb rather than cover it: they keep their own shape.</summary>
        private static bool IsAugment(TacticalItem item, IEnumerable<Renderer> renderers)
        {
            try
            {
                var tags = GameUtl.GameComponent<SharedData>()?.SharedGameTags;

                if (tags != null && item.GameTags != null
                    && (item.GameTags.Contains(tags.BionicalTag) || item.GameTags.Contains(tags.AnuMutationTag)))
                {
                    return true;
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }

            // Bionic arms and legs aren't tagged as bionics, only torsos and helmets are (NJ_Jugg_BIO_*, NJ_Exo_BIO_*,
            // SY_Shinobi_BIO_*): they got the standard body, thinner than the drawn limb, and shots at a Pure's shoulder,
            // arm or thigh went past it (user, 2026-12-23, marks 1-3).
            if (item.ItemDef?.name != null && item.ItemDef.name.IndexOf("_BIO_", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            // Anu enemies' mutated parts aren't tagged as mutations.
            return renderers.Any(r => r != null && r.name.IndexOf("_Mutant_", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>The body slot an item covers, from its def name (Human_Torso_BodyPartDef, SY_Assault_Helmet_BodyPartDef).</summary>
        private static string SlotOf(TacticalItem item)
        {
            string name = item?.ItemDef?.name ?? "";

            foreach (string slot in new[] { "LeftArm", "RightArm", "LeftLeg", "RightLeg", "Torso" })
            {
                if (name.IndexOf("_" + slot, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return slot;
                }
            }

            return name.IndexOf("_Helmet", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("_Head", StringComparison.OrdinalIgnoreCase) >= 0
                ? "Head" : null;
        }

        /// <summary>The bone a vanilla hit collider rides on: its parent is "#&lt;bone&gt;_Addon => &lt;def&gt;".</summary>
        private static string BoneOf(Collider host)
        {
            string name = host?.transform.parent?.name;

            if (name == null || !name.StartsWith("#"))
            {
                return null;
            }

            int end = name.IndexOf("_Addon", StringComparison.Ordinal);
            return end > 1 ? name.Substring(1, end - 1) : null;
        }

        /// <summary>
        /// Adds the standard body's capsules to a human soldier's hit box, slot by slot, and marks the armour's own pieces
        /// of those slots as covered. Returns what each slot got, for the log.
        /// </summary>
        private static List<string> AddStandardBody(Hitbox hitbox, TacticalActor actor)
        {
            List<string> result = new List<string>();

            if (actor?.TacticalActorDef == null || actor.TacticalActorDef.name != "Soldier_ActorDef")
            {
                return result;
            }

            // The drawn rig first (the bones the armour meshes are skinned to: drawn ones, then hidden ones, as an enemy is set
            // up before it is seen), then anything else on the unit, never its target dummy's skeleton (see RigTransforms).
            Dictionary<string, Transform> bones = new Dictionary<string, Transform>();

            foreach (Transform t in hitbox.Pieces.Where(p => p.Skinned != null).OrderBy(p => IsOn(p.Renderer) ? 0 : 1)
                .SelectMany(p => p.Skinned.bones ?? new Transform[0])
                .Concat(RigTransforms(actor)))
            {
                if (t != null && !bones.ContainsKey(t.name))
                {
                    bones[t.name] = t;
                }
            }

            foreach (IGrouping<TacticalItem, Piece> item in hitbox.Pieces.Where(p => p.Item != null && !p.Capsule).GroupBy(p => p.Item).ToList())
            {
                string slot = SlotOf(item.Key);

                if (slot == null || item.Key is Weapon)
                {
                    continue;
                }

                if (IsAugment(item.Key, item.Select(p => p.Renderer)))
                {
                    result.Add($"{item.Key.ItemDef.name}: own shape (bionic or mutation)");
                    continue;
                }

                Piece model = item.First();

                // The hidden base body (Human_Torso_BodyPartDef...) under the armour of the same slot: the armour gets the
                // standard body. (Not by its hit colliders being off: at this point every slot's are, 2026-12-20.)
                if (item.Key.ItemDef.name.StartsWith("Human_", StringComparison.Ordinal)
                    && hitbox.Pieces.Any(p => p.Item != null && p.Item != item.Key && !(p.Item is Weapon) && SlotOf(p.Item) == slot))
                {
                    continue;
                }

                if (StandardBodyMeshes() != null)
                {
                    List<string> civilian = AddCivilianPieces(hitbox, model, slot, actor, bones);

                    if (civilian.Count > 0)
                    {
                        foreach (Piece piece in item)
                        {
                            piece.Covered = true;
                        }

                        result.Add($"{item.Key.ItemDef.name}: civilian body {string.Join("+", civilian)}");
                        continue;
                    }

                    // No civilian copy of this slot yet: the armour's own shape until one is copied, not capsules
                    // (user 2026-12-20, they didn't look good).
                    result.Add($"{item.Key.ItemDef.name}: own shape (no civilian copy of the {slot} yet)");
                    continue;
                }

                List<string> made = new List<string>();
                List<string> missing = new List<string>();

                foreach (Segment segment in StandardBody.Where(s => s.Slot == slot))
                {
                    // Hands and fingers keep the armour's own mesh (gloves, user 2026-12-20); a capsule only if it has none.
                    int count = segment.Name == "hand" ? AddHandMeshes(hitbox, item.ToList(), segment, bones) : 0;

                    if (count > 0)
                    {
                        made.Add("hand (its mesh)");
                        continue;
                    }

                    count = AddCapsule(hitbox, model, segment, bones);

                    if (count == 0 && slot != "Torso" && slot != "Head")
                    {
                        // Some armour (the Synedrion infiltrator's arms) has the left arm's hit colliders on the R.* bones.
                        count = AddCapsule(hitbox, model, segment.Mirrored(), bones);
                    }

                    if (count > 0)
                    {
                        made.Add(segment.Name);
                    }
                    else
                    {
                        missing.Add(segment.Name);
                    }
                }

                if (made.Count == 0)
                {
                    result.Add($"{item.Key.ItemDef.name}: own shape (no standard body made: {string.Join(", ", missing)}; " +
                        $"hit colliders on {string.Join(", ", model.Hosts.Select(h => BoneOf(h) ?? h.transform.parent?.name ?? "?").Distinct())})");
                    continue;
                }

                foreach (Piece piece in item)
                {
                    piece.Covered = true;
                }

                result.Add($"{item.Key.ItemDef.name}: standard {string.Join(", ", made)}{(missing.Count > 0 ? $" (none for {string.Join(", ", missing)})" : "")}");
            }

            string strays = TakeStrayColliders(hitbox, actor);

            if (strays != null)
            {
                result.Add(strays);
            }

            return result;
        }

        /// <summary>
        /// The unit's other hit colliders, of no part with a mesh hit box, no weapon and no bionic or mutation (the New
        /// Jericho heavy's jetpack wing boxes, which kept the armour's shape beside the standard body, 2026-12-21), go with
        /// the standard torso: off while it is on. Returns what was taken, for the log, or null.
        /// </summary>
        private static string TakeStrayColliders(Hitbox hitbox, TacticalActor actor)
        {
            List<Piece> torso = hitbox.Pieces.Where(p => p.StandardOnly && !p.Capsule && p.Item != null && SlotOf(p.Item) == "Torso").ToList();

            if (torso.Count == 0)
            {
                return null;
            }

            HashSet<Collider> owned = new HashSet<Collider>(hitbox.Pieces.Where(p => p.Vanilla != null).SelectMany(p => p.Vanilla));

            IEnumerable<TacticalItem> items = actor.BodyState.GetAllBodyparts()
                .Where(a => a?.OwnerItem != null)
                .Select(a => a.OwnerItem)
                .Concat(actor.Equipments?.Equipments?.Cast<TacticalItem>() ?? Enumerable.Empty<TacticalItem>())
                .Where(i => i?.ItemDef != null)
                .Distinct();

            foreach (TacticalItem item in items.Where(i => i is Weapon || IsAugment(i, i.VisualRoot != null
                ? i.VisualRoot.GetComponentsInChildren<Renderer>(true) : new Renderer[0])))
            {
                owned.UnionWith(VanillaOf(item, HostCandidates(item)));
            }

            List<Collider> strays = actor.GetComponentsInChildren<Collider>(true)
                .Where(c => c != null && !owned.Contains(c) && c.name.StartsWith(HitColliderName, StringComparison.Ordinal)
                    && ((1 << c.gameObject.layer) & CharactersLayer) != 0 && c.GetComponent<Marker>() == null)
                .ToList();

            if (strays.Count == 0)
            {
                return null;
            }

            List<Collider> vanilla = torso[0].Vanilla?.Concat(strays).Distinct().ToList() ?? strays;

            foreach (Piece piece in torso)
            {
                piece.Vanilla = vanilla;
            }

            return $"also off with the standard torso: {string.Join(", ", strays.Select(c => $"{c.transform.parent?.name ?? "?"}/{c.name}").Distinct())}";
        }

        /// <summary>
        /// One capsule per vanilla hit collider of the slot on the segment's host bone (a part can have more than one set,
        /// one on at a time), its shape written in that collider's own space so it rides with it. Returns how many.
        /// </summary>
        private static int AddCapsule(Hitbox hitbox, Piece model, Segment segment, Dictionary<string, Transform> bones)
        {
            if (!bones.TryGetValue(segment.From, out Transform from))
            {
                return 0;
            }

            Vector3 a = from.position;
            Vector3 b;

            if (segment.To != null)
            {
                if (!bones.TryGetValue(segment.To, out Transform to))
                {
                    return 0;
                }

                b = to.position;
            }
            else
            {
                if (segment.Back == null || !bones.TryGetValue(segment.Back, out Transform back) || (from.position - back.position).sqrMagnitude < 1e-6f)
                {
                    return 0;
                }

                b = from.position + (from.position - back.position).normalized * segment.Length;
            }

            Vector3 start = Vector3.LerpUnclamped(a, b, segment.Start);
            Vector3 end = Vector3.LerpUnclamped(a, b, segment.End);
            List<Collider> hosts = null;

            foreach (string bone in segment.HostBones)
            {
                hosts = (model.Hosts ?? new List<Collider>()).Where(h => h != null && BoneOf(h) == bone).ToList();

                if (hosts.Count > 0)
                {
                    break;
                }
            }

            if (hosts == null || hosts.Count == 0 || !bones.TryGetValue(segment.Ref ?? segment.From, out Transform refBone))
            {
                return 0;
            }

            Matrix4x4 toBone = Matrix4x4.TRS(refBone.position, refBone.rotation, Vector3.one).inverse;

            foreach (Collider host in hosts)
            {
                Mesh mesh = CapsuleMesh(start, end, segment.Radius, toBone);
                mesh.name = $"TFTV_Body_{segment.Name}";
                GameObject go = new GameObject(HitColliderName) { layer = host.gameObject.layer };
                go.AddComponent<Marker>();
                go.transform.SetParent(host.transform, false);
                MeshCollider collider = go.AddComponent<MeshCollider>();
                collider.convex = false;
                collider.enabled = false;

                hitbox.Pieces.Add(new Piece
                {
                    Renderer = model.Renderer,
                    Item = model.Item,
                    Host = host,
                    Hosts = new List<Collider> { host },
                    Collider = collider,
                    Mesh = mesh,
                    Replace = true,
                    Vanilla = model.Vanilla,
                    Body = true,
                    Capsule = true,
                    StandardOnly = true,
                    Bone = refBone,
                    Baked = mesh.vertices,
                    CapsuleName = segment.Name,
                });
            }

            return hosts.Count;
        }

        /// <summary>
        /// The slot's own skinned meshes cut down to the triangles on the hand and its finger bones (the bones under
        /// segment.From), each a piece used only by the standard body. Unreadable meshes can't be cut: 0, and the hand
        /// gets a capsule. Returns how many pieces.
        /// </summary>
        private static int AddHandMeshes(Hitbox hitbox, List<Piece> pieces, Segment segment, Dictionary<string, Transform> bones)
        {
            int count = 0;

            foreach (Piece source in pieces.Where(p => p.Skinned != null && !p.Capsule && p.Skinned.sharedMesh != null && p.Skinned.sharedMesh.isReadable))
            {
                Mesh shared = source.Skinned.sharedMesh;
                Transform[] skinBones = source.Skinned.bones;
                BoneWeight[] weights = shared.boneWeights;

                if (skinBones == null || weights.Length != shared.vertexCount)
                {
                    continue;
                }

                bool[] onHand = skinBones.Select(b => UnderBone(b, segment.From)).ToArray();

                if (!onHand.Any(h => h))
                {
                    continue;
                }

                bool[] handVertex = new bool[weights.Length];

                for (int v = 0; v < weights.Length; v++)
                {
                    BoneWeight w = weights[v];
                    handVertex[v] = (Loose(onHand, w.boneIndex0) ? w.weight0 : 0f) + (Loose(onHand, w.boneIndex1) ? w.weight1 : 0f)
                        + (Loose(onHand, w.boneIndex2) ? w.weight2 : 0f) + (Loose(onHand, w.boneIndex3) ? w.weight3 : 0f) >= 0.5f;
                }

                int[] all = source.Merged ?? Enumerable.Range(0, shared.subMeshCount).SelectMany(i => shared.GetTriangles(i)).ToArray();
                List<int> kept = new List<int>();

                for (int t = 0; t + 2 < all.Length; t += 3)
                {
                    if (handVertex[all[t]] && handVertex[all[t + 1]] && handVertex[all[t + 2]])
                    {
                        kept.Add(all[t]);
                        kept.Add(all[t + 1]);
                        kept.Add(all[t + 2]);
                    }
                }

                if (kept.Count == 0)
                {
                    continue;
                }

                GameObject go = new GameObject(HitColliderName) { layer = source.Host.gameObject.layer };
                go.AddComponent<Marker>();
                go.transform.SetParent(source.Host.transform, false);
                MeshCollider collider = go.AddComponent<MeshCollider>();
                collider.convex = false;
                collider.enabled = false;

                hitbox.Pieces.Add(new Piece
                {
                    Renderer = source.Renderer,
                    Skinned = source.Skinned,
                    Item = source.Item,
                    Host = source.Host,
                    Hosts = source.Hosts,
                    Collider = collider,
                    Mesh = new Mesh { name = source.Renderer.name + "_TFTVHand" },
                    Replace = true,
                    Vanilla = source.Vanilla,
                    Merged = kept.ToArray(),
                    Body = true,
                    StandardOnly = true,
                    CapsuleName = "hand mesh",
                });
                count++;
            }

            return count;
        }

        /// <summary>Whether the bone is the named one or under it (fingers under the hand).</summary>
        private static bool UnderBone(Transform bone, string name)
        {
            for (Transform t = bone; t != null; t = t.parent)
            {
                if (t.name == name)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Puts a capsule on its bone: its shape is kept in the bone's space and written into its host's whenever the two
        /// move apart. The hit colliders don't follow the bones exactly, and capsules fixed on them sat a few cm off the
        /// drawn body (Ruth's head and feet, 2026-12-20). Returns whether the shape was rewritten.
        /// </summary>
        private static bool PlaceCapsule(Piece piece)
        {
            Transform host = piece.Collider.transform.parent;

            if (host == null || piece.Bone == null)
            {
                return false;
            }

            Matrix4x4 toHost = host.worldToLocalMatrix * Matrix4x4.TRS(piece.Bone.position, piece.Bone.rotation, Vector3.one);

            if (piece.Collider.sharedMesh != null && SameMatrix(toHost, piece.LastToHost, 0.0005f))
            {
                return false;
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
            return true;
        }

        /// <summary>A capsule from a to b (world), radius r, written through toLocal: 12 around, 4 rings a cap.</summary>
        private static Mesh CapsuleMesh(Vector3 a, Vector3 b, float r, Matrix4x4 toLocal)
        {
            const int around = 12;
            const int capRings = 4;
            Vector3 axis = b - a;

            if (axis.sqrMagnitude < 1e-8f)
            {
                axis = Vector3.up * 1e-4f;
            }

            Vector3 dir = axis.normalized;
            Vector3 u = Vector3.Cross(dir, Mathf.Abs(dir.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            Vector3 v = Vector3.Cross(dir, u);
            List<Vector3> vertices = new List<Vector3>();

            // Rings from the pole at a to the pole at b.
            for (int ring = 0; ring <= 2 * capRings + 1; ring++)
            {
                bool second = ring > capRings;
                int k = second ? ring - capRings - 1 : ring;
                float phi = second ? Mathf.PI / 2f * k / capRings : -Mathf.PI / 2f + Mathf.PI / 2f * k / capRings;
                Vector3 centre = (second ? b : a) + dir * (r * Mathf.Sin(phi));
                float ringRadius = r * Mathf.Cos(phi);

                for (int i = 0; i < around; i++)
                {
                    float angle = 2f * Mathf.PI * i / around;
                    vertices.Add(toLocal.MultiplyPoint3x4(centre + (u * Mathf.Cos(angle) + v * Mathf.Sin(angle)) * ringRadius));
                }
            }

            List<int> triangles = new List<int>();
            int rings = 2 * capRings + 2;

            for (int ring = 0; ring < rings - 1; ring++)
            {
                for (int i = 0; i < around; i++)
                {
                    int p = ring * around + i, q = ring * around + (i + 1) % around;
                    int p2 = p + around, q2 = q + around;
                    triangles.Add(p);
                    triangles.Add(p2);
                    triangles.Add(q);
                    triangles.Add(q);
                    triangles.Add(p2);
                    triangles.Add(q2);
                }
            }

            Mesh mesh = new Mesh();
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>Whether the piece is in use in the current mode, and its mesh counted as on.</summary>
        private static bool InUse(Piece piece) => piece.StandardOnly ? BodyMode && (piece.Capsule || IsOn(piece.Renderer))
            : BodyMode ? !piece.Covered && IsOn(piece.Renderer) : IsOn(piece.Renderer);

        internal static void ToggleBodyMode()
        {
            BodyMode = !BodyMode;
            int units = 0;

            foreach (Hitbox hitbox in Hitboxes.Values.ToList())
            {
                if (hitbox.Actor == null)
                {
                    continue;
                }

                units++;

                // Off first, so every piece in use is baked afresh in the new mode.
                foreach (Piece piece in hitbox.Pieces.Where(p => p.Collider != null))
                {
                    piece.Collider.enabled = false;
                }

                if (!UserOff)
                {
                    Bake(hitbox);
                }

                ShowBoxesIfOn(hitbox.Actor);
            }

            Physics.SyncTransforms();
            TFTVLogger.Always($"[MeshHitbox] Ctrl+Shift+F3: {(BodyMode ? "STANDARD BODY, humans hit on the same capsule body" : "ARMOUR mode, hit boxes in the armour's own shape")} ({units} units)");
        }
    }
}
