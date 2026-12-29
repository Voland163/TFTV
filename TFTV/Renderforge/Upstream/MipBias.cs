// Renderforge 1.7.1.0 (9c8802f 2026-12-28) (c) 2026 Morgott, https://github.com/UberMorgott/PhoenixPoint-Mod-Renderforge
// CC BY-NC 4.0, see Renderforge/LICENSE. Changed for TFTV: namespace. Imported by script; don't edit here.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace TFTV.Renderforge
{
    /// <summary>Texture LOD bias under upscaling: Unity 2019.4 has no global mip bias, so every mipmapped Texture2D
    /// gets `mipMapBias = log2(renderW/outW)` (DLSS programming guide) while a reduced-res generation is live, and 0 again on Off.
    /// Vanilla assets ship with 0 (sampled + logged before the first sweep), so "restore" = write 0 back.
    /// UI pin (PixelPerfectUi): textures behind any Sprite get `min(bias, log2(canvasScale))` instead, so the minified
    /// UI (scale 0.667 at 1440p under a 4K reference) samples mip 0 - a runtime atlas without SpriteAtlas padding
    /// otherwise bleeds its neighbour through mip 1 as a 1 px edge line (docs\research\icon-bleed-2026-09-08.md).
    /// Each texture is classified once per instance id (skip / normal / UI, the name read only then); a sweep writes only
    /// textures it has not seen and the classes whose bias changed, so the level-start / +2 s re-sweeps stop re-touching
    /// the ~2.5k textures that already carry the right value (the 9-15 ms hitch).</summary>
    public static class MipBias
    {
        /// <summary>PPCLI switch: {"op":"invoke","type":"Renderforge.MipBias","assembly":"Renderforge","member":"SetEnabled","args":[false]}.</summary>
        public static bool Enabled = true;
        /// <summary>Set by PixelPerfectUi.Apply. Sprite_Create_Patch pins textures created after the last sweep.</summary>
        public static bool UiPin;
        /// <summary>Bias written to UI textures by the last sweep (min of the DLSS bias and the canvas-scale pin).</summary>
        public static float CurrentUiBias { get; private set; }
        private static float wanted, current;
        private static bool sampled;
        private static readonly string[] skipNames = { "lut", "noise", "dither", "ramp", "gradient" };

        private enum Kind : byte { Skip, Normal, Ui }
        private static readonly Dictionary<int, Kind> seen = new Dictionary<int, Kind>();
        // Non-zero original mipMapBias captured before the mod first touches a texture (vanilla textures are 0, so this stays empty).
        private static readonly Dictionary<int, float> origNonZero = new Dictionary<int, float>();
        // Inputs the last Sweep wrote (NaN = nothing written yet): UI bias depends on bias, uiBias, and UiPin.
        private static float writtenBias = float.NaN, writtenUiPin = float.NaN;
        private static bool writtenUiPinOn;
        private static int lastSpriteCount = -1;   // Sprite count at the last sweep (-1 = none yet)
        private static readonly Stopwatch sweepSw = new Stopwatch();
        private static readonly HashSet<Texture2D> uiTexScratch = new HashSet<Texture2D>();
        private static readonly HashSet<int> liveIdsScratch = new HashSet<int>();
        private static readonly List<int> deadIdsScratch = new List<int>();

        private static float Orig(int id)
        {
            float v;
            return origNonZero.Count > 0 && origNonZero.TryGetValue(id, out v) ? v : 0f;
        }

        /// <summary>Idempotent: sweeps only when the effective bias changes.</summary>
        public static void Apply(float bias) => ApplyAndCheck(bias);

        internal static bool ApplyAndCheck(float bias)
        {
            wanted = bias;
            float eff = Enabled ? wanted : 0f;
            if (Mathf.Approximately(eff, current)) return false;
            Sweep(eff, false);
            return true;
        }

        /// <summary>Same bias again, for textures loaded after the last sweep (level start). No-op at 0 unless the UI pin is on.</summary>
        public static void Reapply() { if (current != 0f || UiPin) Sweep(current, false); }

        /// <summary>Unconditional full sweep, every texture re-classified: the UI pin toggled while the DLSS bias did not.</summary>
        public static void Resweep() => Sweep(Enabled ? wanted : 0f, true);

        public static void Reset() => Apply(0f);

        public static string SetEnabled(bool on) { Enabled = on; Apply(wanted); return "mipbias enabled=" + Enabled + " current=" + current.ToString("F3"); }

        /// <summary>Sprite_Create_Patch: capture original bias before first write, mark as UI, and apply current UI pin.</summary>
        internal static void PinUi(Texture2D t)
        {
            if (ReferenceEquals(t, null)) return;
            int id = t.GetInstanceID();
            Kind k;
            if (!seen.TryGetValue(id, out k))
            {
                if (Skip(t.name)) { seen[id] = Kind.Skip; return; }
                float origBias = t.mipMapBias;
                if (origBias != 0f) origNonZero[id] = origBias;
            }
            else if (k == Kind.Skip) return;
            seen[id] = Kind.Ui;
            float orig = Orig(id);
            float ui = float.IsNaN(writtenUiPin) ? CurrentUiBias : writtenUiPin;
            t.mipMapBias = UiPin ? Mathf.Min(orig + current, ui) : orig + current;
        }

        private static void Sweep(float bias, bool full)
        {
            var log = RenderforgeMod.Instance?.Logger;
            try
            {
                sweepSw.Restart();
                var all = Resources.FindObjectsOfTypeAll<Texture2D>();
                if (!sampled) { sampled = true; log?.LogInfo("MipBias: originals max|bias|=" + SampleMax(all).ToString("F3") + " over " + Math.Min(20, all.Length) + " sampled"); }
                if (full) { writtenBias = writtenUiPin = float.NaN; lastSpriteCount = -1; }
                float uiBias = UiPin ? Mathf.Min(0f, Mathf.Log(UiScale(), 2f)) : 0f;
                CurrentUiBias = Mathf.Min(bias, uiBias);
                bool rewriteNormal = !(bias == writtenBias);   // NaN-safe
                bool rewriteUi = rewriteNormal || !(uiBias == writtenUiPin) || UiPin != writtenUiPinOn;
                // Skip the Sprite scan entirely when UiPin is off (no texture is pinned to UI mip 0).
                Sprite[] sprites = UiPin ? Resources.FindObjectsOfTypeAll<Sprite>() : null;
                bool spritesChanged = UiPin && sprites.Length != lastSpriteCount;
                lastSpriteCount = UiPin ? sprites.Length : -1;
                HashSet<Texture2D> ui = null;   // built only when UiPin is on and an unseen texture needs classifying, or sprites changed
                int n = 0, nUi = 0, skipped = 0, added = 0, kept = 0, promoted = 0;
                foreach (var t in all)
                {
                    if (ReferenceEquals(t, null)) continue;
                    int id = t.GetInstanceID();
                    Kind k;
                    if (seen.TryGetValue(id, out k))
                    {
                        if (k == Kind.Skip) { skipped++; continue; }
                        if (full)
                        {
                            if (UiPin)
                            {
                                if (ui == null) ui = UiTextures(sprites);
                                k = ui.Contains(t) ? Kind.Ui : Kind.Normal;
                            }
                            else k = Kind.Normal;
                            seen[id] = k;
                            float orig = Orig(id);
                            t.mipMapBias = k == Kind.Ui ? Mathf.Min(orig + bias, uiBias) : orig + bias;
                            n++;
                            if (k == Kind.Ui) nUi++;
                            continue;
                        }
                        if (k == Kind.Normal && spritesChanged)
                        {
                            if (ui == null) ui = UiTextures(sprites);
                            if (ui.Contains(t))
                            {
                                seen[id] = k = Kind.Ui;
                                float orig = Orig(id);
                                t.mipMapBias = Mathf.Min(orig + bias, uiBias);
                                n++; nUi++; promoted++;
                                continue;
                            }
                        }
                        if (k == Kind.Normal && rewriteNormal) { t.mipMapBias = Orig(id) + bias; n++; }
                        else if (k == Kind.Ui && rewriteUi)
                        {
                            float orig = Orig(id);
                            t.mipMapBias = UiPin ? Mathf.Min(orig + bias, uiBias) : orig + bias;
                            n++; nUi++;
                        }
                        else kept++;
                        continue;
                    }
                    if (t == null || t.mipmapCount <= 1 || Skip(t.name)) { seen[id] = Kind.Skip; skipped++; continue; }
                    float origBias = t.mipMapBias;
                    if (origBias != 0f) origNonZero[id] = origBias;
                    if (UiPin)
                    {
                        if (ui == null) ui = UiTextures(sprites);
                        k = ui.Contains(t) ? Kind.Ui : Kind.Normal;
                    }
                    else k = Kind.Normal;
                    seen[id] = k;
                    t.mipMapBias = k == Kind.Ui ? Mathf.Min(origBias + bias, uiBias) : origBias + bias;
                    n++; added++;
                    if (k == Kind.Ui) nUi++;
                }
                writtenBias = bias; writtenUiPin = uiBias; writtenUiPinOn = UiPin;
                current = bias;
                // More cached ids than live textures = ids of textures a level unloaded: drop them (the level-start sweep).
                int pruned = 0;
                if (seen.Count > all.Length)
                {
                    liveIdsScratch.Clear();
                    deadIdsScratch.Clear();
                    for (int i = 0; i < all.Length; i++)
                    {
                        var t = all[i];
                        if (!ReferenceEquals(t, null)) liveIdsScratch.Add(t.GetInstanceID());
                    }
                    foreach (var id in seen.Keys) if (!liveIdsScratch.Contains(id)) deadIdsScratch.Add(id);
                    for (int i = 0; i < deadIdsScratch.Count; i++)
                    {
                        int id = deadIdsScratch[i];
                        seen.Remove(id);
                        origNonZero.Remove(id);
                    }
                    pruned = deadIdsScratch.Count;
                    liveIdsScratch.Clear();
                    deadIdsScratch.Clear();
                }
                sweepSw.Stop();
                log?.LogInfo("MipBias: bias=" + bias.ToString("F3") + " applied to " + n + " textures (ui=" + CurrentUiBias.ToString("F3") + " on " + nUi + " sprite textures, new " + added + ", promoted " + promoted + ", unchanged " + kept + ", skipped " + skipped + ", pruned " + pruned + (full ? ", full" : "") + ") in " + sweepSw.ElapsedMilliseconds + " ms");
            }
            catch (Exception ex) { log?.LogError("MipBias sweep threw: " + ex.Message); }
            finally
            {
                if (sweepSw.IsRunning) sweepSw.Stop();
                if (Diagnostics.SpikeThresholdMs > 0f)
                    Diagnostics.RecordMipSweep((float)(sweepSw.ElapsedTicks * 1000.0 / Stopwatch.Frequency));
                uiTexScratch.Clear();
                liveIdsScratch.Clear();
                deadIdsScratch.Clear();
            }
        }

        private static HashSet<Texture2D> UiTextures(Sprite[] sprites)
        {
            uiTexScratch.Clear();
            for (int i = 0; i < sprites.Length; i++)
            {
                var s = sprites[i];
                if (s == null) continue;
                var t = s.texture;
                if (t != null) uiTexScratch.Add(t);
            }
            return uiTexScratch;
        }

        /// <summary>Smallest scaleFactor over root ScreenSpaceOverlay canvases = the game's own 4K-reference UI
        /// (a mod canvas with a 1080p reference scales >1 and pins nothing). 1 when none exists yet.</summary>
        private static float UiScale()
        {
            float min = float.MaxValue;
            foreach (var c in Resources.FindObjectsOfTypeAll<Canvas>())
            {
                if (c == null || !c.gameObject.scene.IsValid() || !c.isRootCanvas || c.renderMode != RenderMode.ScreenSpaceOverlay) continue;
                float s = c.scaleFactor;
                if (s > 0f && s < min) min = s;
            }
            return min == float.MaxValue ? 1f : min;
        }

        private static float SampleMax(Texture2D[] all)
        {
            float max = 0f; int seenCount = 0;
            foreach (var t in all)
            {
                if (t == null || t.mipmapCount <= 1) continue;
                max = Mathf.Max(max, Mathf.Abs(t.mipMapBias));
                if (++seenCount >= 20) break;
            }
            return max;
        }

        /// <summary>Shared with Sprite_Create_Patch so a late-created texture the sweep would skip is never pinned either
        /// (otherwise turning the pin off could not restore it).</summary>
        internal static bool Skip(string name)
        {
            foreach (var s in skipNames) if (name.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }
    }
}
