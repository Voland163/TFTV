using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Equipments;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// The standard body from civilians (user 2026-12-20): their plain body meshes, skin weights and all, are copied once (the first time one enters a mission, to TFTV_StandardBody.bin next to the game's saves; shipped
    /// copies are read from the mod's Assets folder first), then every human soldier gets them skinned to their own
    /// bones, never drawn, as the hit shape of each armour slot. Bones the civilian has and the soldier lacks are made
    /// under the soldier's nearest shared bone, where the civilian had them.
    /// </summary>
    internal static partial class MeshHitboxesTacticalVanillaFixes
    {
        private sealed class BodyMesh
        {
            public string Name;
            public string Slot;
            public string[] Bones;
            public Matrix4x4[] Bind;
            public Vector3[] Vertices;
            public BoneWeight[] Weights;
            public int[] Triangles;
            public Mesh Mesh;
            /// <summary>The civilian's bones this mesh was copied from, where they were (each civilian has its own).</summary>
            public Dictionary<string, RigBone> Rig;
        }

        private sealed class RigBone
        {
            public string Parent;
            public Matrix4x4 World;
        }

        private const string StandardBodyFile = "TFTV_StandardBody.bin";
        private const string StandardBodyMagic = "TFTVSB3";
        private const string OlderBodyMagic = "TFTVSB2";

        /// <summary>
        /// Where each part of the body is copied from, the first time a unit wearing it is set up (user 2026-12-20):
        /// torso and arms from the Anu civilian (the Synedrion civilian's jacket made the torso too wide, and its arms start
        /// below the jacket sleeves, leaving a gap at the Anu torso); the head from the Synedrion civilian; the legs from
        /// the Synedrion leader armour, a smaller groin than the Synedrion civilian's trousers (the Anu ones are thicker).
        /// Loose cloth on swinging bones is left out.
        /// </summary>
        private static readonly Regex TorsoSource = new Regex(@"^CHR_AN_Civilian", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex HeadSource = new Regex(@"^CHR_SY_Uniform", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex LegSource = new Regex(@"^CHR_SY_Leader", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly string[] TorsoSlots = { "Torso", "LeftArm", "RightArm" };
        private static readonly string[] HeadSlots = { "Head" };
        private static readonly string[] LegSlots = { "LeftLeg", "RightLeg" };
        private static IEnumerable<string> AllBodySlots => TorsoSlots.Concat(HeadSlots).Concat(LegSlots);

        /// <summary>
        /// A copied mesh still wanted: torso and arms from the Anu civilian, legs from the leader armour, the head from
        /// neither (the Synedrion civilian's head is named after its face, not its outfit).
        /// </summary>
        private static bool WantedBodyMesh(BodyMesh mesh) =>
            TorsoSlots.Contains(mesh.Slot) ? TorsoSource.IsMatch(mesh.Name)
            : LegSlots.Contains(mesh.Slot) ? LegSource.IsMatch(mesh.Name)
            : !TorsoSource.IsMatch(mesh.Name) && !LegSource.IsMatch(mesh.Name) && !HeadSource.IsMatch(mesh.Name);

        private static readonly Regex NotBody = new Regex(@"Eye|Lash|Brow|Teeth|Tongue|Shadow|Hair|Beard|Mouth|Moustache|Mustache",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static List<BodyMesh> _bodyMeshes;
        private static bool _bodyLoadTried;

        private static string SavedBodyPath => Path.Combine(Application.persistentDataPath, StandardBodyFile);

        private static List<BodyMesh> StandardBodyMeshes()
        {
            if (_bodyMeshes != null || _bodyLoadTried)
            {
                return _bodyMeshes;
            }

            _bodyLoadTried = true;

            foreach (string path in new[] { TFTVMain.ModDirectory != null ? Path.Combine(TFTVMain.ModDirectory, "Assets", StandardBodyFile) : null, SavedBodyPath })
            {
                try
                {
                    if (path != null && File.Exists(path) && ReadStandardBody(path))
                    {
                        TFTVLogger.Always($"[MeshHitbox body] standard body read from {path}: {string.Join(", ", _bodyMeshes.Select(m => $"{m.Name} ({m.Slot}, {m.Vertices.Length} vertices)"))}");
                        return _bodyMeshes;
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Always($"[MeshHitbox body] couldn't read the standard body from {path}: {e.Message}");
                }
            }

            return null;
        }

        private static bool ReadStandardBody(string path)
        {
            using (BinaryReader reader = new BinaryReader(File.OpenRead(path)))
            {
                string magic = reader.ReadString();

                if (magic != StandardBodyMagic && magic != OlderBodyMagic)
                {
                    return false;
                }

                // The older file has one civilian's bones for all its meshes.
                Dictionary<string, RigBone> shared = magic == OlderBodyMagic ? ReadRig(reader) : null;
                List<BodyMesh> meshes = new List<BodyMesh>();
                int meshCount = reader.ReadInt32();

                for (int m = 0; m < meshCount; m++)
                {
                    BodyMesh mesh = new BodyMesh { Name = reader.ReadString(), Slot = reader.ReadString() };
                    mesh.Rig = shared ?? ReadRig(reader);
                    int bones = reader.ReadInt32();
                    mesh.Bones = new string[bones];
                    mesh.Bind = new Matrix4x4[bones];

                    for (int b = 0; b < bones; b++)
                    {
                        mesh.Bones[b] = reader.ReadString();
                        mesh.Bind[b] = ReadMatrix(reader);
                    }

                    int vertices = reader.ReadInt32();
                    mesh.Vertices = new Vector3[vertices];
                    mesh.Weights = new BoneWeight[vertices];

                    for (int v = 0; v < vertices; v++)
                    {
                        mesh.Vertices[v] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                        mesh.Weights[v] = new BoneWeight
                        {
                            boneIndex0 = reader.ReadInt32(), boneIndex1 = reader.ReadInt32(), boneIndex2 = reader.ReadInt32(), boneIndex3 = reader.ReadInt32(),
                            weight0 = reader.ReadSingle(), weight1 = reader.ReadSingle(), weight2 = reader.ReadSingle(), weight3 = reader.ReadSingle(),
                        };
                    }

                    int indices = reader.ReadInt32();
                    mesh.Triangles = new int[indices];

                    for (int t = 0; t < indices; t++)
                    {
                        mesh.Triangles[t] = reader.ReadInt32();
                    }

                    if (LegSlots.Contains(mesh.Slot))
                    {
                        // Legs copied before 2026-12-21 kept the toes where the live toe bone was, which on Tobias West's right
                        // foot lagged the foot and left the toes 16 cm up the shin (a tail off the foot): toes moved onto the
                        // foot now take the foot's own binding, the rest shape.
                        for (int b = 1; b < mesh.Bones.Length; b++)
                        {
                            int first = Array.IndexOf(mesh.Bones, mesh.Bones[b]);

                            if (first < b)
                            {
                                mesh.Bind[b] = mesh.Bind[first];
                            }
                        }
                    }

                    if (WantedBodyMesh(mesh))
                    {
                        if (HeadSlots.Contains(mesh.Slot))
                        {
                            DropBust(mesh);
                        }

                        meshes.Add(mesh);
                    }
                }

                _bodyMeshes = meshes;
                return meshes.Count > 0;
            }
        }

        private static readonly Regex BustBone = new Regex(@"^#(Chest|[LR]\.Shoulder|[LR]\.Arm)_Addon", RegexOptions.CultureInvariant);

        /// <summary>
        /// The head mesh goes on under the clothes, down to the collarbones, on the chest and shoulder bones of the helmet's
        /// skeleton: on a crouched sniper with the head turned that part hung in the air beside the neck and could be hit
        /// (Sylva, mark 4, 2026-12-23). The torso has its own neck and shoulders, so it is left out; what remains follows
        /// the neck where it followed the chest a little.
        /// </summary>
        private static void DropBust(BodyMesh mesh)
        {
            bool[] bust = mesh.Bones.Select(name => BustBone.IsMatch(name)).ToArray();
            int neck = Array.FindIndex(mesh.Bones, name => name.StartsWith("#Neck_Addon", StringComparison.Ordinal));

            if (neck < 0 || !bust.Any(x => x))
            {
                return;
            }

            float OnBust(BoneWeight w) => (bust[w.boneIndex0] ? w.weight0 : 0f) + (bust[w.boneIndex1] ? w.weight1 : 0f)
                + (bust[w.boneIndex2] ? w.weight2 : 0f) + (bust[w.boneIndex3] ? w.weight3 : 0f);

            float[] share = mesh.Weights.Select(OnBust).ToArray();
            List<int> kept = new List<int>(mesh.Triangles.Length);

            for (int t = 0; t + 2 < mesh.Triangles.Length; t += 3)
            {
                int a = mesh.Triangles[t], b = mesh.Triangles[t + 1], c = mesh.Triangles[t + 2];

                if (share[a] < 0.5f && share[b] < 0.5f && share[c] < 0.5f)
                {
                    kept.Add(a);
                    kept.Add(b);
                    kept.Add(c);
                }
            }

            int before = mesh.Triangles.Length / 3;
            mesh.Triangles = kept.ToArray();

            for (int v = 0; v < mesh.Weights.Length; v++)
            {
                BoneWeight w = mesh.Weights[v];
                w.boneIndex0 = bust[w.boneIndex0] ? neck : w.boneIndex0;
                w.boneIndex1 = bust[w.boneIndex1] ? neck : w.boneIndex1;
                w.boneIndex2 = bust[w.boneIndex2] ? neck : w.boneIndex2;
                w.boneIndex3 = bust[w.boneIndex3] ? neck : w.boneIndex3;
                mesh.Weights[v] = w;
            }

            TFTVLogger.Always($"[MeshHitbox body] {mesh.Name}: {before - kept.Count / 3} of {before} triangles on the chest and shoulders left out");
        }

        private static Dictionary<string, RigBone> ReadRig(BinaryReader reader)
        {
            Dictionary<string, RigBone> rig = new Dictionary<string, RigBone>();
            int rigCount = reader.ReadInt32();

            for (int i = 0; i < rigCount; i++)
            {
                string name = reader.ReadString();
                string parent = reader.ReadString();
                rig[name] = new RigBone { Parent = parent.Length > 0 ? parent : null, World = ReadMatrix(reader) };
            }

            return rig;
        }

        private static void WriteRig(BinaryWriter writer, Dictionary<string, RigBone> rig)
        {
            writer.Write(rig.Count);

            foreach (KeyValuePair<string, RigBone> bone in rig)
            {
                writer.Write(bone.Key);
                writer.Write(bone.Value.Parent ?? "");
                WriteMatrix(writer, bone.Value.World);
            }
        }

        private static Matrix4x4 ReadMatrix(BinaryReader reader)
        {
            Matrix4x4 m = new Matrix4x4();

            for (int i = 0; i < 16; i++)
            {
                m[i] = reader.ReadSingle();
            }

            return m;
        }

        private static void WriteMatrix(BinaryWriter writer, Matrix4x4 m)
        {
            for (int i = 0; i < 16; i++)
            {
                writer.Write(m[i]);
            }
        }

        /// <summary>
        /// Copies the body parts the body still lacks from a unit wearing them (the Anu civilian's torso and arms, the
        /// Synedrion civilian's head, the Synedrion leader armour's legs) the first time one is set up, then rebuilds every
        /// soldier's hit box with them.
        /// </summary>
        private static void TryCaptureStandardBody(TacticalActor actor)
        {
            List<BodyMesh> have = StandardBodyMeshes() ?? new List<BodyMesh>();

            if (AllBodySlots.All(slot => have.Any(m => m.Slot == slot)) || actor?.BodyState == null || actor.TacticalActorDef == null)
            {
                return;
            }

            bool civilian = actor.TacticalActorDef.name.IndexOf("Civilian", StringComparison.OrdinalIgnoreCase) >= 0;

            List<(TacticalItem item, SkinnedMeshRenderer skin)> sources = actor.BodyState.GetAllBodyparts()
                .Where(a => a?.OwnerItem?.VisualRoot != null)
                .Select(a => a.OwnerItem)
                .Distinct()
                .SelectMany(item => item.VisualRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true).Select(skin => (item, skin)))
                .Where(x => x.skin.sharedMesh != null && IsOn(x.skin) && !IsCosmetic(x.skin) && !NotBody.IsMatch(x.skin.name))
                .ToList();

            // Which slots this unit gives, and whether a mesh is one to take for them.
            bool anu = civilian && sources.Any(x => TorsoSource.IsMatch(x.skin.name));
            bool synedrion = civilian && sources.Any(x => HeadSource.IsMatch(x.skin.name));
            bool leader = sources.Any(x => LegSource.IsMatch(x.skin.name) && LegSlots.Contains(SlotOf(x.item)));
            string[] slots = (anu ? TorsoSlots : new string[0]).Concat(synedrion ? HeadSlots : new string[0]).Concat(leader ? LegSlots : new string[0])
                .Where(slot => !have.Any(m => m.Slot == slot)).ToArray();
            Func<string, string, bool> take = (slot, skinName) => slots.Contains(slot) && (!LegSlots.Contains(slot) || LegSource.IsMatch(skinName));

            if (slots.Length == 0)
            {
                return;
            }

            HashSet<Transform> dangling = DanglingBones(actor);
            List<BodyMesh> meshes = new List<BodyMesh>();
            List<string> skipped = new List<string>();

            foreach ((TacticalItem item, SkinnedMeshRenderer skin) in sources)
            {
                Mesh shared = skin.sharedMesh;
                string slot = SlotOf(item);

                if (slot != null && !take(slot, skin.name))
                {
                    continue;
                }

                if (slot == null || !shared.isReadable || skin.bones == null || skin.bones.Any(b => b == null))
                {
                    skipped.Add($"{skin.name} ({(slot == null ? "no slot" : !shared.isReadable ? "can't be read" : "missing bones")})");
                    continue;
                }

                Transform[] skinBones = (Transform[])skin.bones.Clone();
                Matrix4x4[] bind = shared.bindposes;
                int moved = Rebind(actor, item, skinBones, bind);

                if (moved > 0)
                {
                    skipped.Add($"{skin.name}: {moved} bones moved onto the item's bone copies");
                }

                Dictionary<string, RigBone> rig = new Dictionary<string, RigBone>();

                foreach (Transform bone in skinBones)
                {
                    for (Transform t = bone; t != null && t != actor.transform; t = t.parent)
                    {
                        if (!rig.ContainsKey(t.name))
                        {
                            rig[t.name] = new RigBone { Parent = t.parent != null && t.parent != actor.transform ? t.parent.name : null, World = t.localToWorldMatrix };
                        }
                    }
                }

                int[] triangles = TrianglesOffDanglingBones(skin, dangling, out _)
                    ?? Enumerable.Range(0, shared.subMeshCount).SelectMany(i => shared.GetTriangles(i)).ToArray();

                meshes.Add(new BodyMesh
                {
                    Name = skin.name,
                    Slot = slot,
                    Bones = skinBones.Select(b => b.name).ToArray(),
                    Bind = bind,
                    Vertices = shared.vertices,
                    Weights = shared.boneWeights,
                    Triangles = triangles,
                    Rig = rig,
                });
            }

            if (meshes.Count == 0)
            {
                TFTVLogger.Always($"[MeshHitbox body] {NameOf(actor)}: nothing of its body could be copied ({string.Join(", ", skipped)})");
                return;
            }

            List<BodyMesh> all = have.Concat(meshes).ToList();

            try
            {
                using (BinaryWriter writer = new BinaryWriter(File.Create(SavedBodyPath)))
                {
                    writer.Write(StandardBodyMagic);
                    writer.Write(all.Count);

                    foreach (BodyMesh mesh in all)
                    {
                        writer.Write(mesh.Name);
                        writer.Write(mesh.Slot);
                        WriteRig(writer, mesh.Rig);
                        writer.Write(mesh.Bones.Length);

                        for (int b = 0; b < mesh.Bones.Length; b++)
                        {
                            writer.Write(mesh.Bones[b]);
                            WriteMatrix(writer, mesh.Bind[b]);
                        }

                        writer.Write(mesh.Vertices.Length);

                        for (int v = 0; v < mesh.Vertices.Length; v++)
                        {
                            Vector3 p = mesh.Vertices[v];
                            BoneWeight w = mesh.Weights[v];
                            writer.Write(p.x);
                            writer.Write(p.y);
                            writer.Write(p.z);
                            writer.Write(w.boneIndex0);
                            writer.Write(w.boneIndex1);
                            writer.Write(w.boneIndex2);
                            writer.Write(w.boneIndex3);
                            writer.Write(w.weight0);
                            writer.Write(w.weight1);
                            writer.Write(w.weight2);
                            writer.Write(w.weight3);
                        }

                        writer.Write(mesh.Triangles.Length);

                        foreach (int index in mesh.Triangles)
                        {
                            writer.Write(index);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Always($"[MeshHitbox body] couldn't save the standard body: {e.Message}");
            }

            _bodyMeshes = all;
            string lacking = string.Join(", ", AllBodySlots.Where(slot => !all.Any(m => m.Slot == slot)));
            TFTVLogger.Always($"[MeshHitbox body] standard body {string.Join("/", slots)} copied from {NameOf(actor)} to {SavedBodyPath}" +
                $"{(lacking.Length > 0 ? $" (still lacking {lacking})" : "")}: " +
                $"{string.Join(", ", meshes.Select(m => $"{m.Name} ({m.Slot}, {m.Vertices.Length} vertices, {m.Triangles.Length / 3} triangles)"))}" +
                $"{(skipped.Count > 0 ? $"; {string.Join(", ", skipped)}" : "")}");

            // Soldiers already set up get the new body.
            foreach (TacticalActor soldier in Hitboxes.Keys.Where(a => a != null && IsSoldier(a)).ToList())
            {
                Rebuild(soldier);
            }
        }

        /// <summary>
        /// Puts every vertex on the item's own bone copies ("#Head_Addon => Human_Head_BodyPartDef"): the face bones (Jaw,
        /// lips) are plain bones, which on a soldier sit away from the drawn body and stretched the head to half a metre,
        /// and the toes go onto the foot, as armour toes differ (the Priest's long ones made a spike; 2026-12-20). The
        /// binding is rewritten so the shape stays as it is now. Returns how many bones were moved.
        /// </summary>
        private static int Rebind(TacticalActor actor, TacticalItem item, Transform[] bones, Matrix4x4[] bind)
        {
            Dictionary<string, Transform> copies = new Dictionary<string, Transform>();

            foreach (Transform t in RigTransforms(actor))
            {
                int arrow = t.name.IndexOf(AddonArrow, StringComparison.Ordinal);

                if (t.name.StartsWith("#") && arrow > 1)
                {
                    string bone = t.name.Substring(1, arrow - 1);
                    bool own = t.name.EndsWith("=> " + item.ItemDef.name, StringComparison.Ordinal);

                    if (own || !copies.ContainsKey(bone))
                    {
                        copies[bone] = t;
                    }
                }
            }

            int moved = 0;
            Transform[] original = (Transform[])bones.Clone();

            for (int i = 0; i < bones.Length; i++)
            {
                Transform b = bones[i];
                int arrow = b.name.IndexOf(AddonArrow, StringComparison.Ordinal);
                bool copy = b.name.StartsWith("#") && arrow > 1;
                string name = copy ? b.name.Substring(1, arrow - 1) : b.name;
                string wanted = Regex.Replace(name, @"\.Foot_(Toes|Tip)$", ".Foot");

                if (copy && wanted == name)
                {
                    continue;
                }

                Transform target = null;

                if (copy)
                {
                    copies.TryGetValue(wanted, out target);
                }
                else
                {
                    for (Transform t = b; t != null && t != actor.transform && target == null; t = t.parent)
                    {
                        copies.TryGetValue(t.name, out target);
                    }
                }

                if (target == null || target == b)
                {
                    continue;
                }

                // A bone the mesh is skinned to already: its own binding, the rest shape (the live bones can be out of step,
                // Tobias West's right toes sat 16 cm up the shin, 2026-12-21). Else where the bone is now.
                int skinned = Array.IndexOf(original, target);
                bind[i] = skinned >= 0 ? bind[skinned] : target.worldToLocalMatrix * b.localToWorldMatrix * bind[i];
                bones[i] = target;
                moved++;
            }

            return moved;
        }

        private static bool IsSoldier(TacticalActor actor) => actor?.TacticalActorDef != null && actor.TacticalActorDef.name == "Soldier_ActorDef";

        /// <summary>Takes a unit's hit box apart and makes it again.</summary>
        private static void Rebuild(TacticalActor actor)
        {
            if (Hitboxes.TryGetValue(actor, out Hitbox old))
            {
                Remove(actor);

                foreach (Piece piece in old.Pieces.Where(p => p.Collider != null))
                {
                    UnityEngine.Object.Destroy(piece.Collider.gameObject);
                }
            }

            Transform hidden = actor.transform.Find(StandardBodyRoot);

            if (hidden != null)
            {
                UnityEngine.Object.Destroy(hidden.gameObject);
            }

            Create(actor);
            ShowBoxesIfOn(actor);
        }

        private const string StandardBodyRoot = "TFTV_StandardBody";

        /// <summary>
        /// The civilian's meshes of the slot skinned to the soldier's bones (a renderer that never draws), each a piece
        /// of the slot's armour item. Returns the mesh names, none if the body has nothing for the slot.
        /// </summary>
        private static List<string> AddCivilianPieces(Hitbox hitbox, Piece model, string slot, TacticalActor actor, Dictionary<string, Transform> bones)
        {
            List<string> made = new List<string>();

            foreach (BodyMesh body in _bodyMeshes.Where(m => m.Slot == slot))
            {
                Transform[] mapped = body.Bones.Select(name => SoldierBone(actor, name, model.Item.ItemDef.name, body.Rig, bones)).ToArray();

                if (mapped.Any(b => b == null))
                {
                    Problem("civbones " + body.Name + NameOf(actor), $"{NameOf(actor)}: no bone for the standard body's {body.Name}: " +
                        $"{string.Join(", ", body.Bones.Where((name, i) => mapped[i] == null))}");
                    continue;
                }

                if (body.Mesh == null)
                {
                    body.Mesh = new Mesh { name = "TFTV_StandardBody_" + body.Name };
                    body.Mesh.vertices = body.Vertices;
                    body.Mesh.boneWeights = body.Weights;
                    body.Mesh.bindposes = body.Bind;
                    body.Mesh.SetTriangles(body.Triangles, 0);
                    body.Mesh.RecalculateBounds();
                }

                Transform root = actor.transform.Find(StandardBodyRoot);

                if (root == null)
                {
                    root = new GameObject(StandardBodyRoot).transform;
                    root.SetParent(actor.transform, false);
                }

                GameObject go = new GameObject("TFTV_StandardBody_" + body.Name) { layer = model.Renderer.gameObject.layer };
                go.transform.SetParent(root, false);
                SkinnedMeshRenderer skin = go.AddComponent<SkinnedMeshRenderer>();
                skin.sharedMesh = body.Mesh;
                skin.bones = mapped;
                skin.rootBone = mapped[0];
                skin.sharedMaterials = new Material[0];
                skin.forceRenderingOff = true;
                skin.updateWhenOffscreen = true;

                GameObject colliderObject = new GameObject(HitColliderName) { layer = model.Host.gameObject.layer };
                colliderObject.AddComponent<Marker>();
                colliderObject.transform.SetParent(model.Host.transform, false);
                MeshCollider collider = colliderObject.AddComponent<MeshCollider>();
                collider.convex = false;
                collider.enabled = false;

                hitbox.Pieces.Add(new Piece
                {
                    Renderer = skin,
                    Skinned = skin,
                    Item = model.Item,
                    Host = model.Host,
                    Hosts = model.Hosts,
                    Collider = collider,
                    Mesh = new Mesh { name = body.Name + "_TFTVStandardBody" },
                    Replace = true,
                    Vanilla = model.Vanilla,
                    Body = true,
                    StandardOnly = true,
                    CapsuleName = "civilian " + body.Name,
                });

                made.Add(body.Name);
            }

            return made;
        }

        private const string AddonArrow = "_Addon => ";

        /// <summary>
        /// The soldier's bone of that name. The meshes are skinned to each item's own copy of a bone,
        /// "#Root_Addon => Human_Torso_BodyPartDef": the soldier's copy for the slot's item is taken (its armour's,
        /// never a hidden Human_* item's, which stays at its rest pose), else any copy. A copy the soldier lacks (helmets
        /// have no jaw) is made under its nearest copy up the skeleton, where the civilian had it: the plain bones sit
        /// away from the drawn body and the jaw on the plain Jaw made the heads' spikes (2026-12-20). The bone itself
        /// only if nothing above has a copy. One the soldier lacks altogether is made under its nearest bone it has.
        /// </summary>
        private static Transform SoldierBone(TacticalActor actor, string name, string itemDef, Dictionary<string, RigBone> rig, Dictionary<string, Transform> bones)
        {
            if (bones.TryGetValue(name, out Transform bone) && bone != null && !(name.StartsWith("#") && name.Contains(" => Human_")))
            {
                return bone;
            }

            int arrow = name.IndexOf(AddonArrow, StringComparison.Ordinal);

            if (name.StartsWith("#") && arrow > 1)
            {
                string prefix = name.Substring(0, arrow + AddonArrow.Length);
                string copy = bones.Keys
                    .Where(k => k.StartsWith(prefix, StringComparison.Ordinal) && bones[k] != null)
                    .OrderByDescending(k => k == prefix + itemDef)
                    .ThenBy(k => k.Substring(prefix.Length).StartsWith("Human_", StringComparison.Ordinal))
                    .FirstOrDefault();

                if (copy != null && !copy.Substring(prefix.Length).StartsWith("Human_", StringComparison.Ordinal))
                {
                    return bones[name] = bones[copy];
                }

                string civilianItem = name.Substring(arrow + AddonArrow.Length);

                if (rig != null && rig.TryGetValue(name, out RigBone self) && rig.TryGetValue(name.Substring(1, arrow - 1), out RigBone plainRig))
                {
                    for (string up = plainRig.Parent; up != null && rig.TryGetValue(up, out RigBone upRig); up = upRig.Parent)
                    {
                        string upCopy = "#" + up + AddonArrow + civilianItem;

                        if (!rig.TryGetValue(upCopy, out RigBone anchorRig)
                            || !bones.Keys.Any(k => k.StartsWith("#" + up + AddonArrow, StringComparison.Ordinal) && bones[k] != null
                                && !k.Substring(up.Length + 1 + AddonArrow.Length).StartsWith("Human_", StringComparison.Ordinal)))
                        {
                            continue;
                        }

                        Transform anchor = SoldierBone(actor, upCopy, itemDef, rig, bones);

                        if (anchor != null)
                        {
                            return bones[name] = MadeBone(anchor, name, anchorRig.World.inverse * self.World);
                        }
                    }
                }

                if (bones.TryGetValue(name.Substring(1, arrow - 1), out Transform plain))
                {
                    return bones[name] = plain;
                }
            }

            if (rig == null || !rig.TryGetValue(name, out RigBone wanted) || wanted.Parent == null || !rig.TryGetValue(wanted.Parent, out RigBone parentRig))
            {
                return null;
            }

            Transform parent = SoldierBone(actor, wanted.Parent, itemDef, rig, bones);

            if (parent == null)
            {
                return null;
            }

            return bones[name] = MadeBone(parent, name, parentRig.World.inverse * wanted.World);
        }

        /// <summary>
        /// The unit's own transforms, without its target dummy's. The dummy (CharacterTargetDummy, the posed copy the game
        /// aims at) keeps a second skeleton under the unit with the same bone names, posed in its idle pose. Enemies are
        /// set up while hidden, with no renderer on, so their standard body was skinned to the dummy's bones: it stood
        /// upright while the unit crouched, and aiming at a crouched New Jericho soldier's face hit the torso and at his back
        /// a leg (Blathergut, v1.1.4.47, 2026-12-21).
        /// </summary>
        private static IEnumerable<Transform> RigTransforms(TacticalActor actor)
        {
            List<Transform> dummyRoots = new List<Transform>();

            try
            {
                CharacterTargetDummy dummy = actor.TargetDummy;
                Transform model = dummy?.PosingModel?.Model != null ? dummy.PosingModel.Model.transform : null;
                Transform rig = dummy?.AddonsManager != null ? dummy.AddonsManager.RigRootContainer : null;

                foreach (Transform root in new[] { model, rig })
                {
                    if (root != null && root != actor.transform)
                    {
                        dummyRoots.Add(root);
                    }
                }
            }
            catch (Exception e)
            {
                Problem("dummyroots" + NameOf(actor), $"{NameOf(actor)}: couldn't find its target dummy's skeleton: {e.Message}");
            }

            Transform[] all = actor.GetComponentsInChildren<Transform>(true);
            List<Transform> own = all.Where(t => t != null && !dummyRoots.Any(t.IsChildOf)).ToList();

            if (_rigLogs < 6 && own.Count < all.Length)
            {
                _rigLogs++;
                TFTVLogger.Always($"[MeshHitbox body] {NameOf(actor)}: {all.Length - own.Count} of {all.Length} transforms are its target dummy's, left out of the body's bones");
            }

            return own;
        }

        private static int _rigLogs;

        /// <summary>A bone of the civilian's the soldier lacks, made under one it has at the civilian's offset.</summary>
        private static Transform MadeBone(Transform parent, string name, Matrix4x4 local)
        {
            string madeName = "TFTV_" + name;
            Transform made = parent.Find(madeName);

            if (made == null)
            {
                made = new GameObject(madeName).transform;
                made.SetParent(parent, false);
                made.localPosition = local.GetColumn(3);
                made.localRotation = local.rotation;
                made.localScale = local.lossyScale;
            }

            return made;
        }
    }
}
