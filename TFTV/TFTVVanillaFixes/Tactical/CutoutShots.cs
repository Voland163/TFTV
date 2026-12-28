using Base.Levels;
using HarmonyLib;
using PhoenixPoint.Tactical.Levels;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Shots and sight lines through the holes of cut-out props (user, 2026-12-16: "it has some holes, so those should allow
    /// bullets to go through").
    ///
    /// A chain-link fence or gate (IN_NoCov_WireFence_2x_B, IN_NoCov_WireSmallGate_1x__A on PX13) is drawn as a flat solid
    /// panel; the wire and its holes are only in a cut-out texture (the shader discards texels whose alpha is under the
    /// material's cutoff). Its collision was the same solid panel, so every shot through the wire hit the fence.
    ///
    /// PropDrawnColliders gives such a prop two drawn-shape colliders on the same object: its solid parts, and its cut-out
    /// parts (double-sided, with the drawn UVs, only where the old collision already was, so cut-out leaves don't start
    /// stopping bullets). This class reads each cut-out material's texture once a mission into an alpha mask (blit to a
    /// render texture, ReadPixels; cut-out textures can't be read directly), and keeps each cut-out collider's triangle to
    /// mask table. A cast that meets a cut-out collider where the texture is a hole (alpha under the cutoff at
    /// RaycastHit.textureCoord) is dropped by the filters StairRampShotFix already wraps: real bullets
    /// (PerceptionComponent.IgnoreSelfFilter) and line of fire, prediction bullets, the free-aim picker
    /// (TacticalMap.IgnoreNonVisibleActors). Those casts are RaycastAll with a filter, so the line goes on to what is behind.
    /// Overlap tests (no hit point) still meet the wire. Log: [Cutout].
    ///
    /// Sight lines too (user, 2026-12-17: "Yes, like shots", after a Priest couldn't mind control a soldier behind a
    /// chain-link fence): vision and every ability's line of sight go through TacticalFactionVision.CastVisibilityLineCheck,
    /// which counts any hit that isn't a window pane or mist as a wall. Its copy below also lets through a cut-out
    /// collider met where its texture has a hole. Before the change the fence blocked sight in vanilla as well: its
    /// collision was the whole panel.
    /// </summary>
    internal static class CutoutShots
    {
        private const int MaxMaskSize = 512;
        private const float MinHoleShare = 0.02f;
        private const float MaxHoleShare = 0.98f;
        private const int MaxPassLogs = 20;

        private static readonly string[] CutoffNames = { "_Cutoff", "_AlphaCutoff", "_Cutout", "_AlphaClip", "_AlphaTestRef" };

        private sealed class Mask
        {
            internal string Name;
            internal int Width;
            internal int Height;
            internal byte[] Alpha;
            internal byte Cutoff;
            internal Vector2 Scale;
            internal Vector2 Offset;
        }

        private static readonly List<Mask> Masks = new List<Mask>();
        private static readonly Dictionary<Material, int> ByMaterial = new Dictionary<Material, int>();

        /// <summary>Cut-out collider (instance id) => mask index of each of its mesh's triangles.</summary>
        private static readonly Dictionary<int, int[]> Colliders = new Dictionary<int, int[]>();

        /// <summary>
        /// Texture reads kept between tactical loads (user, 2026-12-17). Reading a texture back from the graphics card can
        /// stall while a level is loading: on a tester's PC, reloads spent 1.2-2.4 s on 2-4 textures that the first load of
        /// the same mission had read in 20-62 ms. The pixels of a texture asset don't change, so a reload reuses them.
        /// Key: texture name, its size and the size read. Emptied:
        ///  - at the end of each mission start, reads the new mission didn't use are dropped (loading another mission's save
        ///    doesn't keep the old map's textures; a mission uses 2-5, 256 KB each at 512x512);
        ///  - all of them as soon as a level that isn't tactical starts (geoscape, home screen), see <see cref="ForgetReads"/>.
        /// </summary>
        private sealed class PixelRead
        {
            internal byte[] Alpha;
            internal bool UseRed;
            internal bool Used;
        }

        private static readonly Dictionary<string, PixelRead> Reads = new Dictionary<string, PixelRead>();

        internal static int ReadsReused;

        private static int _passed, _hit, _passLogs, _sightPassed, _sightLogs;
        internal static long MaskTicks;

        internal static bool Any => Colliders.Count > 0;

        /// <summary>Casts that went through a hole so far this mission.</summary>
        internal static int HolesPassed => _passed;

        internal static int MaskCount => Masks.Count;

        internal static void Clear()
        {
            if (_passed + _hit > 0)
            {
                TFTVLogger.Always($"[Cutout] last mission: {_passed} casts went through holes, {_hit} met the wire");
            }

            if (_sightPassed > 0)
            {
                TFTVLogger.Always($"[Cutout] last mission: {_sightPassed} sight lines went through holes");
            }

            Masks.Clear();
            ByMaterial.Clear();
            Colliders.Clear();
            _passed = _hit = _passLogs = _sightPassed = _sightLogs = 0;
            MaskTicks = 0;
            ReadsReused = 0;
        }

        /// <summary>End of a mission start: drop the kept texture reads this mission didn't use.</summary>
        internal static void DropUnusedReads()
        {
            List<string> unused = Reads.Where(r => !r.Value.Used).Select(r => r.Key).ToList();

            foreach (string key in unused)
            {
                Reads.Remove(key);
            }

            foreach (PixelRead read in Reads.Values)
            {
                read.Used = false;
            }

            if (unused.Count > 0)
            {
                TFTVLogger.Always($"[Cutout] {unused.Count} texture read(s) from the last mission not used on this one, dropped; {Reads.Count} kept");
            }
        }

        /// <summary>A level that isn't tactical started: empty the kept texture reads.</summary>
        internal static void ForgetReads(string level)
        {
            if (Reads.Count == 0)
            {
                return;
            }

            long bytes = Reads.Values.Sum(r => (long)r.Alpha.Length);
            TFTVLogger.Always($"[Cutout] {Reads.Count} kept texture read(s) ({bytes / 1024} KB) emptied: {level} started");
            Reads.Clear();
        }

        internal static void Register(Collider collider, int[] triangleMasks)
        {
            if (collider != null && triangleMasks != null)
            {
                Colliders[collider.GetInstanceID()] = triangleMasks;
            }
        }

        internal static void ForgetColliders()
        {
            Colliders.Clear();
        }

        /// <summary>
        /// Whether a material is cut out (alpha tested: texels under a cutoff aren't drawn) rather than solid or blended.
        /// </summary>
        internal static bool IsCutout(Material material)
        {
            if (material == null)
            {
                return false;
            }

            string type = material.GetTag("RenderType", false, "");

            return type.IndexOf("Cutout", StringComparison.OrdinalIgnoreCase) >= 0
                || material.IsKeywordEnabled("_ALPHATEST_ON")
                || material.renderQueue >= 2450 && material.renderQueue < 2500;
        }

        /// <summary>Whether a material is blended see-through (glass and the like), not cut out.</summary>
        internal static bool IsTransparent(Material material)
        {
            if (material == null || IsCutout(material))
            {
                return false;
            }

            string type = material.GetTag("RenderType", false, "");

            return material.renderQueue >= 2500
                || type.IndexOf("Transparent", StringComparison.OrdinalIgnoreCase) >= 0
                || material.IsKeywordEnabled("_ALPHABLEND_ON")
                || material.IsKeywordEnabled("_ALPHAPREMULTIPLY_ON");
        }

        /// <summary>The mask of a cut-out material, read once a mission; -1 when it can't be read or isn't really cut out.</summary>
        internal static int MaskFor(Material material)
        {
            if (material == null)
            {
                return -1;
            }

            if (ByMaterial.TryGetValue(material, out int known))
            {
                return known;
            }

            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            int index = -1;

            try
            {
                index = BuildMask(material);
            }
            catch (Exception e)
            {
                TFTVLogger.Always($"[Cutout] {material.name}: mask failed ({e.GetType().Name}: {e.Message}); its cut-out parts stay solid");
            }

            ByMaterial[material] = index;
            MaskTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started;
            return index;
        }

        private static readonly System.Text.RegularExpressions.Regex OpacityMapName = new System.Text.RegularExpressions.Regex(
            "opacity|alpha|mask|cutout|transparen", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private static int BuildMask(Material material)
        {
            string property = PickTexture(material);
            Texture texture = property != null ? material.GetTexture(property) : material.mainTexture;
            string shader = material.shader != null ? material.shader.name : "?";

            if (!(texture is Texture2D))
            {
                TFTVLogger.Always($"[Cutout] {material.name} ({shader}): no 2D texture to read ({string.Join(", ", material.GetTexturePropertyNames())}); its cut-out parts stay solid");
                return -1;
            }

            int width = Mathf.Clamp(texture.width, 1, MaxMaskSize);
            int height = Mathf.Clamp(texture.height, 1, MaxMaskSize);
            string key = $"{texture.name}|{texture.width}x{texture.height}|{width}x{height}";

            bool kept = Reads.TryGetValue(key, out PixelRead read);

            if (!kept)
            {
                read = ReadPixels(texture, width, height);
                Reads[key] = read;
            }
            else
            {
                ReadsReused++;
            }

            read.Used = true;
            byte[] alpha = read.Alpha;
            bool useRed = read.UseRed;

            // No alpha, and nothing says the texture is an opacity map: a plain colour texture, drawn solid. Its red channel
            // was taken for the holes: the nests' rocky coral (ALN_VEG_Coral_Rock_A, _PX_ENV/VertexBlend_Cutout) had "holes in
            // 91 % of it", and units behind a solid coral could be seen, aimed at and hit through it (user, 2026-12-23).
            if (useRed && !OpacityMapName.IsMatch(property ?? "") && !OpacityMapName.IsMatch(texture.name ?? ""))
            {
                TFTVLogger.Always($"[Cutout] {material.name} ({shader}): {property ?? "mainTexture"} {texture.name} has no alpha and isn't an opacity map; its cut-out parts stay solid");
                return -1;
            }

            float cutoffValue = 0.5f;

            foreach (string name in CutoffNames)
            {
                if (material.HasProperty(name))
                {
                    cutoffValue = material.GetFloat(name);
                    break;
                }
            }

            byte cutoff = (byte)Mathf.Clamp(Mathf.RoundToInt(cutoffValue * 255f), 1, 255);
            float holes = alpha.Count(a => a < cutoff) / (float)alpha.Length;

            Vector2 scale = property != null && material.HasProperty(property) ? material.GetTextureScale(property) : material.mainTextureScale;
            Vector2 offset = property != null && material.HasProperty(property) ? material.GetTextureOffset(property) : material.mainTextureOffset;
            bool usable = holes >= MinHoleShare && holes <= MaxHoleShare;

            TFTVLogger.Always($"[Cutout] {material.name} ({shader}): {property ?? "mainTexture"} {texture.name} {texture.width}x{texture.height} {(kept ? "kept from an earlier load" : "read")} at {width}x{height}, " +
                $"{(useRed ? "red" : "alpha")} under {cutoffValue:0.##} = holes in {holes:P0} of it, tiling {scale} offset {offset}" +
                (usable ? "" : "; not used (no real holes), its cut-out parts stay solid"));

            if (!usable)
            {
                return -1;
            }

            Masks.Add(new Mask { Name = material.name, Width = width, Height = height, Alpha = alpha, Cutoff = cutoff, Scale = scale, Offset = offset });
            return Masks.Count - 1;
        }

        /// <summary>A texture's pixels, read back through a render texture (cut-out textures can't be read directly).</summary>
        private static PixelRead ReadPixels(Texture texture, int width, int height)
        {
            RenderTexture target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            RenderTexture previous = RenderTexture.active;
            Color32[] pixels;

            try
            {
                Graphics.Blit(texture, target);
                RenderTexture.active = target;
                Texture2D readable = new Texture2D(width, height, TextureFormat.RGBA32, false, true);
                readable.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                readable.Apply(false);
                pixels = readable.GetPixels32();
                UnityEngine.Object.Destroy(readable);
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
            }

            // Alpha, unless the texture has none (all opaque): then a separate opacity map in red.
            bool useRed = pixels.All(p => p.a == 255);
            return new PixelRead { Alpha = pixels.Select(p => useRed ? p.r : p.a).ToArray(), UseRed = useRed };
        }

        private static string PickTexture(Material material)
        {
            string[] names = material.GetTexturePropertyNames();

            if (names.Contains("_MainTex") && material.GetTexture("_MainTex") != null)
            {
                return "_MainTex";
            }

            foreach (string token in new[] { "Opacity", "Alpha", "Mask", "Albedo", "Diffuse", "Base", "Color" })
            {
                string name = names.FirstOrDefault(n => n.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0 && material.GetTexture(n) != null);

                if (name != null)
                {
                    return name;
                }
            }

            return null;
        }

        /// <summary>Whether this cast result is a cut-out collider met where its texture has a hole.</summary>
        internal static bool IsHole(CastResult result)
        {
            if (Colliders.Count == 0 || !result.HitIsValid || result.Collider == null)
            {
                return false;
            }

            return IsHole(result.Collider, result.Hit, true);
        }

        /// <summary>Whether a ray hit on a cut-out collider is where its texture has a hole ("cut-out" marks a collider of ours).</summary>
        internal static string Describe(Collider collider, RaycastHit hit)
        {
            if (collider == null || !Colliders.ContainsKey(collider.GetInstanceID()))
            {
                return "";
            }

            return IsHole(collider, hit, false) ? " [cut-out: hole here, shots pass]" : " [cut-out: wire here, blocks]";
        }

        private static bool IsHole(Collider collider, RaycastHit hit, bool count)
        {
            try
            {
                if (!Colliders.TryGetValue(collider.GetInstanceID(), out int[] triangles))
                {
                    return false;
                }

                int triangle = hit.triangleIndex;

                if (triangle < 0 || triangle >= triangles.Length || triangles[triangle] < 0)
                {
                    return false;
                }

                Mask mask = Masks[triangles[triangle]];
                Vector2 uv = Vector2.Scale(hit.textureCoord, mask.Scale) + mask.Offset;
                int x = Mathf.Clamp((int)((uv.x - Mathf.Floor(uv.x)) * mask.Width), 0, mask.Width - 1);
                int y = Mathf.Clamp((int)((uv.y - Mathf.Floor(uv.y)) * mask.Height), 0, mask.Height - 1);
                bool hole = mask.Alpha[y * mask.Width + x] < mask.Cutoff;

                if (!count)
                {
                    return hole;
                }

                if (hole)
                {
                    _passed++;

                    if (_passLogs < MaxPassLogs)
                    {
                        _passLogs++;
                        TFTVLogger.Always($"[Cutout] a cast went through a hole in {collider.transform.parent?.name}/{collider.name} ({mask.Name}, uv {uv.x:0.00},{uv.y:0.00})");
                    }
                }
                else
                {
                    _hit++;
                }

                return hole;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return false;
            }
        }

        private static readonly AccessTools.FieldRef<PhysicsCast> VisibilityCast =
            AccessTools.StaticFieldRefAccess<PhysicsCast>(AccessTools.Field(typeof(TacticalFactionVision), "_visibilityCast"));

        /// <summary>A sight line meeting a cut-out collider where its texture has a hole: it goes on.</summary>
        private static bool IsSightHole(CastResult result)
        {
            if (!result.HitIsValid || result.Collider == null || !IsHole(result.Collider, result.Hit, false))
            {
                return false;
            }

            _sightPassed++;

            if (_sightLogs < MaxPassLogs)
            {
                _sightLogs++;
                TFTVLogger.Always($"[Cutout] a sight line went through a hole in {result.Collider.transform.parent?.name}/{result.Collider.name}");
            }

            return true;
        }

        /// <summary>
        /// The game's sight line check, the same line for line, with cut-out holes let through. Runs only while a mission
        /// has cut-out colliders; otherwise the game's own check runs.
        /// </summary>
        [HarmonyPatch(typeof(TacticalFactionVision), "CastVisibilityLineCheck")]
        internal static class TacticalFactionVision_CastVisibilityLineCheck_Cutout_Patch
        {
            private static bool Prefix(float perceptionRange, Vector3 visionPoint, Vector3 dst, float mistPerceptionCost, PhysicsCast visibilityCast, ref bool __result)
            {
                if (Colliders.Count == 0)
                {
                    return true;
                }

                try
                {
                    float distance = (dst - visionPoint).magnitude;

                    if (distance > perceptionRange)
                    {
                        __result = false;
                        return false;
                    }

                    PhysicsCast cast = visibilityCast ?? VisibilityCast();
                    cast.SetLine(visionPoint, dst);
                    cast.Cast();

                    if (cast.Results.Count == 0)
                    {
                        __result = true;
                        return false;
                    }

                    int mist = 0;
                    float factor = 1f;
                    int mistLayer = PhoenixPoint.Common.Utils.UnityLayers.Mist.Index;

                    foreach (CastResult result in cast.Results)
                    {
                        GameObject hit = result.Collider.gameObject;

                        if (hit.CompareTag("WindowPane"))
                        {
                            continue;
                        }

                        if (hit.layer != mistLayer)
                        {
                            if (IsSightHole(result))
                            {
                                continue;
                            }

                            __result = false;
                            return false;
                        }

                        var cost = hit.GetComponent<PhoenixPoint.Tactical.Levels.TacticalLevelLights.VisibilityCostFactor>();

                        if (cost != null)
                        {
                            factor = Mathf.Max(cost.Factor, factor);
                        }

                        mist++;
                    }

                    perceptionRange -= mist * mistPerceptionCost * factor;
                    __result = Base.Utils.Maths.Utl.LesserThanOrEqualTo(distance, perceptionRange, 1E-05f);
                    return false;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    return true;
                }
            }
        }
    }
}
