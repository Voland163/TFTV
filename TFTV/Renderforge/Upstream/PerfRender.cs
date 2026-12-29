// Renderforge 1.7.1.0 (9c8802f 2026-12-28) (c) 2026 Morgott, https://github.com/UberMorgott/PhoenixPoint-Mod-Renderforge
// CC BY-NC 4.0, see Renderforge/LICENSE. Changed for TFTV: namespace. Imported by script; don't edit here.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text;
using Base.Cameras;
using Base.Utils;
using HarmonyLib;
using LlockhamIndustries.Decals;
using LlockhamIndustries.Misc;
using PhoenixPoint.Common.Levels.MapGeneration;
using PhoenixPoint.Tactical;
using PhoenixPoint.Tactical.Levels.TacticalLevelLights;
using PhoenixPoint.Tactical.View;
using UnityEngine;
using UnityEngine.Rendering.PostProcessing;
using UnityStandardAssets.ImageEffects;

namespace TFTV.Renderforge
{
    /// <summary>Verified render-path performance fixes:
    /// #2 ObstructFader + __ProcSeeThroughCam + DarkVolumesManager,
    /// #4 ColorGradingRenderer LUT/curve cache (HDR 3D, HDR 2D, LDR 2D),
    /// #5 DynamicDecals auxiliary-camera filter, dead-camera RT pruning, renderersMarked reset, DebugManager log churn.</summary>
    internal static class PerfRender
    {
        // ---- Hit counters reported in PerfFixes.GetStats()
        private static long _seeThroughSkipped;
        private static long _faderUpdateVisibleSkipped;
        private static long _faderParticlesCached;
        private static long _faderSharedMatCountHits;
        private static long _colorGradingSkipped;
        private static long _decalsAuxSkipped;
        private static long _decalsDeadPruned;

        private static int _resetGen;

        // ---- #2 ObstructFader / Sobel / DarkVolumes shared helpers & caches
        private static readonly List<ParticleSystemRenderer> ParticleRendererScratch = new List<ParticleSystemRenderer>(8);
        private static readonly List<Material> SharedMaterialsScratch = new List<Material>(8);
        private static MapPlotDef _lastPlotDef;
        private static string _lastPlotDefName;

        private static readonly Func<ObstructFader, bool> ShouldRemoveInsteadOfFadeFn = CreateShouldRemoveDelegate();
        private static readonly AccessTools.FieldRef<Camera> SobelCameraFieldRef = CreateStaticFieldRef<Camera>(typeof(ObstructFader), "_sobelCamera");

        private static Camera _cachedSobelCam;
        private static ObstructionsFadePostProcess _cachedSobelPp;
        private static bool _sobelSuppressed;

        private sealed class FaderState
        {
            public bool VisApplied;
            public int VisGen;
            public bool LastHidden;
            public bool LastRemoveInstead;
            public bool LastReplacesMat;
            public Material[] LastReplacedMats;
            public Renderer LastRenderer;
        }

        private static ConditionalWeakTable<ObstructFader, FaderState> _faderStates = new ConditionalWeakTable<ObstructFader, FaderState>();

        // ---- #4 ColorGradingRenderer reflection & cache
        internal static readonly Type ColorGradingRendererType = AccessTools.TypeByName("UnityEngine.Rendering.PostProcessing.ColorGradingRenderer");
        internal static readonly MethodInfo RenderHdr3DMethod = ColorGradingRendererType != null
            ? AccessTools.Method(ColorGradingRendererType, "RenderHDRPipeline3D", new[] { typeof(PostProcessRenderContext) }) : null;
        internal static readonly MethodInfo RenderHdr2DMethod = ColorGradingRendererType != null
            ? AccessTools.Method(ColorGradingRendererType, "RenderHDRPipeline2D", new[] { typeof(PostProcessRenderContext) }) : null;
        internal static readonly MethodInfo RenderLdr2DMethod = ColorGradingRendererType != null
            ? AccessTools.Method(ColorGradingRendererType, "RenderLDRPipeline2D", new[] { typeof(PostProcessRenderContext) }) : null;
        internal static readonly MethodInfo ColorGradingReleaseMethod = ColorGradingRendererType != null
            ? AccessTools.Method(ColorGradingRendererType, "Release") : null;

        private static readonly AccessTools.FieldRef<PostProcessRenderContext, PropertySheet> ContextUberSheet =
            CreateFieldRef<PostProcessRenderContext, PropertySheet>("uberSheet");
        private static readonly AccessTools.FieldRef<PostProcessRenderContext, Texture> ContextLogLut =
            CreateFieldRef<PostProcessRenderContext, Texture>("logLut");

        private static readonly int IdLut3D = Shader.PropertyToID("_Lut3D");
        private static readonly int IdLut3DParams = Shader.PropertyToID("_Lut3D_Params");
        private static readonly int IdLut2D = Shader.PropertyToID("_Lut2D");
        private static readonly int IdLut2DParams = Shader.PropertyToID("_Lut2D_Params");
        private static readonly int IdPostExposure = Shader.PropertyToID("_PostExposure");

        internal const int PipelineHdr3D = 1;
        internal const int PipelineHdr2D = 2;
        internal const int PipelineLdr2D = 3;

        private sealed class ColorGradingCache
        {
            public bool Valid;
            public int Gen;
            public int Pipeline;
            public RenderTexture Rt;
            public int RtWidth, RtHeight, RtVolumeDepth;
            public RenderTextureFormat RtFormat;

            public Tonemapper Tonemapper;
            public float ToeStrength, ToeLength, ShoulderStrength, ShoulderLength, ShoulderAngle, ToneGamma;
            public float Temperature, Tint, HueShift, Saturation, Contrast;
            public Color ColorFilter;
            public float MRR, MRG, MRB, MGR, MGG, MGB, MBR, MBG, MBB;
            public Vector4 Lift, Gamma, Gain;
            public float Brightness, LdrLutContribution;
            public Texture LdrLut;
            public int LdrLutW, LdrLutH;
            public ulong CurveHash;
        }

        private static ConditionalWeakTable<object, ColorGradingCache> _colorGradingCaches = new ConditionalWeakTable<object, ColorGradingCache>();

        // ---- #5 DynamicDecals & CameraData reflection & scratch
        internal static readonly Type CameraDataType = AccessTools.TypeByName("LlockhamIndustries.Decals.CameraData");
        internal static readonly MethodInfo CameraDataUpdateRenderingMethod = CameraDataType != null
            ? AccessTools.Method(CameraDataType, "UpdateRenderingMethod", new[] { typeof(Camera), typeof(DynamicDecals) }) : null;
        private static readonly MethodInfo CameraDataTerminate = CameraDataType != null
            ? AccessTools.Method(CameraDataType, "Terminate", new[] { typeof(Camera) }) : null;
        private static readonly FieldInfo DynamicDecalsCameraDataField = AccessTools.Field(typeof(DynamicDecals), "cameraData");
        private static readonly AccessTools.FieldRef<DebugManager> DebugManagerSingletonRef =
            CreateStaticFieldRef<DebugManager>(typeof(DebugManager), "singleton");
        private static readonly Func<bool> XrEnabledGetter = CreateXrEnabledGetter();

        private delegate bool CollectDecalPruneFn(DynamicDecals sys, bool includeBlocked, int onlyIfCountAbove, List<Camera> keysOut, List<object> dataOut);

        private static readonly CollectDecalPruneFn CollectDecalPrune = CreateCollectDecalPruneThunk();
        private static readonly Action<DynamicDecals, Camera> RemoveDecalCam = CreateRemoveDecalCamThunk();
        private static readonly Action<object, Camera> TerminateDecalData = CreateTerminateDecalDataThunk();

        private static readonly List<Camera> PruneKeysScratch = new List<Camera>(8);
        private static readonly List<object> PruneDataScratch = new List<object>(8);
        private static int _seeThroughPassMask = -1;
        private static int _fogOfWarMask = -1;
        private static bool _clearedRenderersMarked;

        internal static bool ColorGradingBindingsReady => ContextUberSheet != null && ContextLogLut != null;

        private static Func<ObstructFader, bool> CreateShouldRemoveDelegate()
        {
            var mi = AccessTools.Method(typeof(ObstructFader), "ShouldRemoveInsteadOfFade");
            if (mi == null) return null;
            try { return AccessTools.MethodDelegate<Func<ObstructFader, bool>>(mi); }
            catch (Exception) { return null; }
        }

        private static AccessTools.FieldRef<T, F> CreateFieldRef<T, F>(string fieldName)
        {
            try { return AccessTools.FieldRefAccess<T, F>(fieldName); }
            catch (Exception) { return null; }
        }

        private static AccessTools.FieldRef<F> CreateStaticFieldRef<F>(Type type, string fieldName)
        {
            var fi = AccessTools.Field(type, fieldName);
            if (fi == null) return null;
            try { return AccessTools.StaticFieldRefAccess<F>(fi); }
            catch (Exception) { return null; }
        }

        private static Func<bool> CreateXrEnabledGetter()
        {
            try
            {
                var xrType = AccessTools.TypeByName("UnityEngine.XR.XRSettings");
                var getter = xrType != null ? AccessTools.PropertyGetter(xrType, "enabled") : null;
                return getter != null ? (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), getter) : null;
            }
            catch (Exception) { return null; }
        }

        private static CollectDecalPruneFn CreateCollectDecalPruneThunk()
        {
            if (DynamicDecalsCameraDataField == null || CameraDataType == null) return null;
            try
            {
                Type dictType = DynamicDecalsCameraDataField.FieldType;
                Type kvType = typeof(KeyValuePair<,>).MakeGenericType(typeof(Camera), CameraDataType);
                MethodInfo dictCount = dictType.GetProperty("Count")?.GetGetMethod();
                MethodInfo dictGetEnum = dictType.GetMethod("GetEnumerator", Type.EmptyTypes);
                // GetNestedType("Enumerator") returns the open generic definition on Mono; ReturnType is the closed struct.
                Type enumType = dictGetEnum?.ReturnType;
                MethodInfo enumMoveNext = enumType?.GetMethod("MoveNext", Type.EmptyTypes);
                MethodInfo enumCurrent = enumType?.GetProperty("Current")?.GetGetMethod();
                MethodInfo enumDispose = enumType?.GetMethod("Dispose", Type.EmptyTypes);
                MethodInfo kvKey = kvType.GetProperty("Key")?.GetGetMethod();
                MethodInfo kvVal = kvType.GetProperty("Value")?.GetGetMethod();
                MethodInfo pred = AccessTools.Method(typeof(PerfRender), nameof(ShouldPruneDecalCam), new[] { typeof(Camera), typeof(bool) });
                MethodInfo listCamAdd = typeof(List<Camera>).GetMethod("Add", new[] { typeof(Camera) });
                MethodInfo listObjAdd = typeof(List<object>).GetMethod("Add", new[] { typeof(object) });
                MethodInfo listCamCount = typeof(List<Camera>).GetProperty("Count")?.GetGetMethod();
                if (dictCount == null || dictGetEnum == null || enumMoveNext == null || enumCurrent == null
                    || enumDispose == null || kvKey == null || kvVal == null || pred == null
                    || listCamAdd == null || listObjAdd == null || listCamCount == null)
                    return null;

                var dm = new DynamicMethod(
                    "RfCollectDecalPrune",
                    typeof(bool),
                    new[] { typeof(DynamicDecals), typeof(bool), typeof(int), typeof(List<Camera>), typeof(List<object>) },
                    typeof(DynamicDecals),
                    true);
                ILGenerator il = dm.GetILGenerator();
                LocalBuilder locDict = il.DeclareLocal(dictType);
                LocalBuilder locEnum = il.DeclareLocal(enumType);
                LocalBuilder locKv = il.DeclareLocal(kvType);
                LocalBuilder locCam = il.DeclareLocal(typeof(Camera));
                Label lblRetFalse = il.DefineLabel();
                Label lblLoop = il.DefineLabel();
                Label lblEndLoop = il.DefineLabel();

                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, DynamicDecalsCameraDataField);
                il.Emit(OpCodes.Stloc, locDict);
                il.Emit(OpCodes.Ldloc, locDict);
                il.Emit(OpCodes.Brfalse, lblRetFalse);
                il.Emit(OpCodes.Ldloc, locDict);
                il.Emit(OpCodes.Callvirt, dictCount);
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ble, lblRetFalse);

                il.Emit(OpCodes.Ldloc, locDict);
                il.Emit(OpCodes.Callvirt, dictGetEnum);
                il.Emit(OpCodes.Stloc, locEnum);

                il.MarkLabel(lblLoop);
                il.Emit(OpCodes.Ldloca, locEnum);
                il.Emit(OpCodes.Call, enumMoveNext);
                il.Emit(OpCodes.Brfalse, lblEndLoop);

                il.Emit(OpCodes.Ldloca, locEnum);
                il.Emit(OpCodes.Call, enumCurrent);
                il.Emit(OpCodes.Stloc, locKv);
                il.Emit(OpCodes.Ldloca, locKv);
                il.Emit(OpCodes.Call, kvKey);
                il.Emit(OpCodes.Stloc, locCam);

                il.Emit(OpCodes.Ldloc, locCam);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, pred);
                il.Emit(OpCodes.Brfalse, lblLoop);

                il.Emit(OpCodes.Ldarg_3);
                il.Emit(OpCodes.Ldloc, locCam);
                il.Emit(OpCodes.Callvirt, listCamAdd);
                il.Emit(OpCodes.Ldarg_S, (byte)4);
                il.Emit(OpCodes.Ldloca, locKv);
                il.Emit(OpCodes.Call, kvVal);
                il.Emit(OpCodes.Callvirt, listObjAdd);
                il.Emit(OpCodes.Br, lblLoop);

                il.MarkLabel(lblEndLoop);
                il.Emit(OpCodes.Ldloca, locEnum);
                il.Emit(OpCodes.Call, enumDispose);
                il.Emit(OpCodes.Ldarg_3);
                il.Emit(OpCodes.Callvirt, listCamCount);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Cgt);
                il.Emit(OpCodes.Ret);

                il.MarkLabel(lblRetFalse);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ret);
                return (CollectDecalPruneFn)dm.CreateDelegate(typeof(CollectDecalPruneFn));
            }
            catch (Exception) { return null; }
        }

        private static Action<DynamicDecals, Camera> CreateRemoveDecalCamThunk()
        {
            if (DynamicDecalsCameraDataField == null) return null;
            try
            {
                MethodInfo dictRemove = DynamicDecalsCameraDataField.FieldType.GetMethod("Remove", new[] { typeof(Camera) });
                if (dictRemove == null) return null;
                var dm = new DynamicMethod(
                    "RfRemoveDecalCam",
                    typeof(void),
                    new[] { typeof(DynamicDecals), typeof(Camera) },
                    typeof(DynamicDecals),
                    true);
                ILGenerator il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, DynamicDecalsCameraDataField);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Callvirt, dictRemove);
                il.Emit(OpCodes.Pop);
                il.Emit(OpCodes.Ret);
                return (Action<DynamicDecals, Camera>)dm.CreateDelegate(typeof(Action<DynamicDecals, Camera>));
            }
            catch (Exception) { return null; }
        }

        private static Action<object, Camera> CreateTerminateDecalDataThunk()
        {
            if (CameraDataType == null || CameraDataTerminate == null) return null;
            try
            {
                var dm = new DynamicMethod(
                    "RfTerminateDecalData",
                    typeof(void),
                    new[] { typeof(object), typeof(Camera) },
                    typeof(DynamicDecals),
                    true);
                ILGenerator il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, CameraDataType);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Callvirt, CameraDataTerminate);
                il.Emit(OpCodes.Ret);
                return (Action<object, Camera>)dm.CreateDelegate(typeof(Action<object, Camera>));
            }
            catch (Exception) { return null; }
        }

        internal static bool ShouldPruneDecalCam(Camera cam, bool includeBlocked)
        {
            return !cam || (includeBlocked && IsBlockedAuxCamera(cam));
        }

        internal static string GetPlotDefName(MapPlotDef def)
        {
            if (!ReferenceEquals(def, _lastPlotDef))
            {
                _lastPlotDef = def;
                _lastPlotDefName = def != null ? def.name : null;
            }
            return _lastPlotDefName;
        }

        internal static int GetSharedMaterialCount(Renderer r)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitObstructFader) || r == null)
                return r.sharedMaterials.Length;
            SharedMaterialsScratch.Clear();
            try
            {
                r.GetSharedMaterials(SharedMaterialsScratch);
                _faderSharedMatCountHits++;
                return SharedMaterialsScratch.Count;
            }
            finally
            {
                SharedMaterialsScratch.Clear();
            }
        }

        internal static void Reset()
        {
            _resetGen++;
            _faderStates = new ConditionalWeakTable<ObstructFader, FaderState>();
            _colorGradingCaches = new ConditionalWeakTable<object, ColorGradingCache>();
            ParticleRendererScratch.Clear();
            SharedMaterialsScratch.Clear();
            _lastPlotDef = null;
            _lastPlotDefName = null;

            // If we suppressed the Sobel camera and the fix is now off (toggle/disable), restore it immediately.
            if (_sobelSuppressed && !PerfFixes.IsOn(PerfFixes.BitObstructFader))
            {
                Camera sobel = GetSobelCameraField();
                if (sobel != null)
                {
                    SetSobelCamEnabled(sobel, true);
                    ObstructFader.SyncSobelCamToMainCam(sobel);
                }
                _sobelSuppressed = false;
            }
            if (!GetSobelCameraField())
            {
                _cachedSobelCam = null;
                _cachedSobelPp = null;
                _sobelSuppressed = false;
            }

            if (PerfFixes.IsOn(PerfFixes.BitDynamicDecals))
            {
                PruneDecalCameras(includeBlocked: true);
            }
            else if (_clearedRenderersMarked)
            {
                _clearedRenderersMarked = false;
                if (DynamicDecals.Initialized)
                    DynamicDecals.System?.MarkRenderers();
            }
        }

        internal static void AppendStats(StringBuilder sb)
        {
            sb.Append(" | render: seeThroughSkip=").Append(_seeThroughSkipped)
              .Append(" faderVisSkip=").Append(_faderUpdateVisibleSkipped)
              .Append(" faderPartHit=").Append(_faderParticlesCached)
              .Append(" faderMatCnt=").Append(_faderSharedMatCountHits)
              .Append(" lutSkip=").Append(_colorGradingSkipped)
              .Append(" decalsAuxSkip=").Append(_decalsAuxSkipped)
              .Append(" decalsPruned=").Append(_decalsDeadPruned);
        }

        // =========================================================================
        // #2 ObstructFader + __ProcSeeThroughCam + DarkVolumesManager
        // =========================================================================

        private static bool ShouldRemoveInsteadOfFade(ObstructFader fader)
        {
            if (ShouldRemoveInsteadOfFadeFn != null) return ShouldRemoveInsteadOfFadeFn(fader);
            if (fader.ForceHiddenInsteadOfFaded || fader.IsSkipFaded()) return true;
            return fader.MyRenderer is ParticleSystemRenderer;
        }

        private static Camera GetSobelCameraField()
        {
            if (SobelCameraFieldRef == null) return null;
            Camera cam = SobelCameraFieldRef();
            return cam ? cam : null;
        }

        private static void SetSobelCamEnabled(Camera cam, bool enabled)
        {
            if (!ReferenceEquals(cam, _cachedSobelCam))
            {
                _cachedSobelCam = cam;
                _cachedSobelPp = cam.GetComponent<ObstructionsFadePostProcess>();
            }
            cam.enabled = enabled;
            if (_cachedSobelPp != null) _cachedSobelPp.enabled = enabled;
        }

        private static void RefreshParticleChildren(ObstructFader fader, bool enable)
        {
            ParticleRendererScratch.Clear();
            try
            {
                fader.GetComponentsInChildren(false, ParticleRendererScratch);
                for (int i = 0; i < ParticleRendererScratch.Count; i++)
                {
                    ParticleSystemRenderer r = ParticleRendererScratch[i];
                    if (r != null)
                        r.enabled = enable;
                }
            }
            finally
            {
                ParticleRendererScratch.Clear();
            }
        }

        internal static bool HandleUpdateParticleChildren(ObstructFader fader)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitObstructFader)) return true;
            RefreshParticleChildren(fader, !fader.IsHidden());
            _faderParticlesCached++;
            return false;
        }

        internal static bool HandleUpdateVisiblePrefix(ObstructFader fader, float visible, float speed, out bool ranVanilla)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitObstructFader) || !fader.MyRenderer)
            {
                ranVanilla = true;
                return true;
            }

            bool hidden = fader.IsHidden();
            bool removeInstead = ShouldRemoveInsteadOfFade(fader);
            bool replaces = fader.ReplacesMaterialsAndLayer;
            FaderState state = _faderStates.GetOrCreateValue(fader);

            if (state.VisApplied
                && state.VisGen == _resetGen
                && visible <= 0f
                && speed < 0f
                && hidden
                && !removeInstead
                && state.LastHidden == hidden
                && state.LastRemoveInstead == removeInstead
                && state.LastReplacesMat == replaces
                && ReferenceEquals(state.LastReplacedMats, fader.ReplacedMaterials)
                && ReferenceEquals(state.LastRenderer, fader.MyRenderer))
            {
                // Keep active child particles suppressed even if activated after the wall hid (ObstructFader.cs:793-815).
                RefreshParticleChildren(fader, false);
                _faderUpdateVisibleSkipped++;
                ranVanilla = false;
                return false;
            }

            ranVanilla = true;
            return true;
        }

        internal static void HandleUpdateVisiblePostfix(ObstructFader fader, float visible, bool ranVanilla)
        {
            if (!ranVanilla || !PerfFixes.IsOn(PerfFixes.BitObstructFader) || !fader.MyRenderer) return;
            if (visible > 0f && visible < 1f) return;

            FaderState state = _faderStates.GetOrCreateValue(fader);
            state.VisApplied = true;
            state.VisGen = _resetGen;
            state.LastHidden = fader.IsHidden();
            state.LastRemoveInstead = ShouldRemoveInsteadOfFade(fader);
            state.LastReplacesMat = fader.ReplacesMaterialsAndLayer;
            state.LastReplacedMats = fader.ReplacedMaterials;
            state.LastRenderer = fader.MyRenderer;
        }

        internal static void HandleMapObstructionsTickPostfix(CameraManager camera, bool isPhoenixBase, HashSet<ObstructFader> hiddenFaders)
        {
            Camera cam = GetSobelCameraField();
            if (cam == null) { _sobelSuppressed = false; return; }

            bool validContext = camera != null
                && camera.CurrentBehavior is PlanarScrollCamera
                && !(isPhoenixBase && !MapObstructions.EnableVizGroupsInPhoenixBases);

            if (!PerfFixes.IsOn(PerfFixes.BitObstructFader))
            {
                if (_sobelSuppressed)
                {
                    _sobelSuppressed = false;
                    if (validContext)
                    {
                        SetSobelCamEnabled(cam, true);
                        ObstructFader.SyncSobelCamToMainCam(cam);
                    }
                }
                return;
            }

            if (!validContext) { _sobelSuppressed = false; return; }

            bool needSobel = false;
            if (hiddenFaders != null && hiddenFaders.Count > 0)
            {
                foreach (ObstructFader f in hiddenFaders)
                {
                    if (f != null && f.IsHidden() && !ShouldRemoveInsteadOfFade(f))
                    {
                        needSobel = true;
                        break;
                    }
                }
            }

            if (!needSobel)
            {
                if (cam.enabled)
                {
                    SetSobelCamEnabled(cam, false);
                    _sobelSuppressed = true;
                }
                if (!cam.enabled) _seeThroughSkipped++;
            }
            else
            {
                if (!cam.enabled)
                {
                    SetSobelCamEnabled(cam, true);
                    ObstructFader.SyncSobelCamToMainCam(cam);
                }
                _sobelSuppressed = false;
            }
        }

        // =========================================================================
        // #4 ColorGradingRenderer LUT + Curve Cache (HDR 3D, HDR 2D, LDR 2D)
        // =========================================================================

        private static unsafe bool TryHashCurves(ColorGrading s, bool hdr, out ulong hash)
        {
            hash = 14695981039346656037UL;
            if (!HashSpline(s.hueVsHueCurve.value, ref hash)
                || !HashSpline(s.hueVsSatCurve.value, ref hash)
                || !HashSpline(s.satVsSatCurve.value, ref hash)
                || !HashSpline(s.lumVsSatCurve.value, ref hash))
                return false;

            if (!hdr)
            {
                if (!HashSpline(s.masterCurve.value, ref hash)
                    || !HashSpline(s.redCurve.value, ref hash)
                    || !HashSpline(s.greenCurve.value, ref hash)
                    || !HashSpline(s.blueCurve.value, ref hash))
                    return false;
            }
            return true;
        }

        private static unsafe bool HashSpline(Spline spline, ref ulong hash)
        {
            if (spline == null) return false;
            float[] data = spline.cachedData;
            if (data == null || data.Length < 128) return false;
            for (int i = 0; i < 128; i++)
            {
                float v = data[i];
                uint bits = v == 0f ? 0u : *(uint*)&v;
                hash ^= bits;
                hash *= 1099511628211UL;
            }
            return true;
        }

        private static void InvalidateColorGradingCache(object renderer)
        {
            ColorGradingCache cache;
            if (renderer != null && _colorGradingCaches.TryGetValue(renderer, out cache))
                cache.Valid = false;
        }

        internal static bool HandleColorGradingPrefix(
            PostProcessEffectRenderer<ColorGrading> renderer,
            PostProcessRenderContext context,
            RenderTexture rt,
            int pipeline,
            out bool shouldRecord)
        {
            if (renderer == null)
            {
                shouldRecord = false;
                return true;
            }

            if (!PerfFixes.IsOn(PerfFixes.BitColorGrading) || !ColorGradingBindingsReady || context == null)
            {
                InvalidateColorGradingCache(renderer);
                shouldRecord = false;
                return true;
            }

            ColorGrading s = renderer.settings;
            PropertySheet uberSheet = ContextUberSheet(context);
            if (s == null || uberSheet == null)
            {
                InvalidateColorGradingCache(renderer);
                shouldRecord = false;
                return true;
            }

            bool hdr = pipeline != PipelineLdr2D;
            Texture ldrLut = hdr ? null : s.ldrLut.value;
            if (ldrLut is RenderTexture)
            {
                // Dynamic/blended RenderTexture user LUT overwrites m_InternalLdrLut; invalidate before bypassing cache.
                InvalidateColorGradingCache(renderer);
                shouldRecord = false;
                return true;
            }

            ulong curveHash;
            if (!TryHashCurves(s, hdr, out curveHash))
            {
                InvalidateColorGradingCache(renderer);
                shouldRecord = false;
                return true;
            }

            ColorGradingCache cache = _colorGradingCaches.GetOrCreateValue(renderer);
            if (cache.Valid
                && cache.Gen == _resetGen
                && cache.Pipeline == pipeline
                && rt != null
                && rt.IsCreated()
                && ReferenceEquals(rt, cache.Rt)
                && rt.width == cache.RtWidth
                && rt.height == cache.RtHeight
                && rt.volumeDepth == cache.RtVolumeDepth
                && rt.format == cache.RtFormat
                && MatchesSnapshot(cache, s, hdr, ldrLut, curveHash))
            {
                BindCachedLut(context, uberSheet, rt, pipeline, s);
                _colorGradingSkipped++;
                shouldRecord = false;
                return false;
            }

            cache.Valid = false;
            shouldRecord = true;
            return true;
        }

        internal static void HandleColorGradingPostfix(
            PostProcessEffectRenderer<ColorGrading> renderer,
            RenderTexture rt,
            int pipeline,
            bool shouldRecord)
        {
            if (!shouldRecord || renderer == null || rt == null || !rt.IsCreated()) return;
            ColorGrading s = renderer.settings;
            if (s == null) return;

            bool hdr = pipeline != PipelineLdr2D;
            ulong curveHash;
            if (!TryHashCurves(s, hdr, out curveHash)) return;

            Texture ldrLut = hdr ? null : s.ldrLut.value;
            ColorGradingCache cache = _colorGradingCaches.GetOrCreateValue(renderer);
            StoreSnapshot(cache, s, rt, pipeline, hdr, ldrLut, curveHash);
        }

        internal static void HandleColorGradingRelease(object renderer)
        {
            if (renderer != null) _colorGradingCaches.Remove(renderer);
        }

        private static bool MatchesSnapshot(ColorGradingCache c, ColorGrading s, bool hdr, Texture ldrLut, ulong curveHash)
        {
            if (c.CurveHash != curveHash) return false;
            if (c.Temperature != s.temperature.value || c.Tint != s.tint.value) return false;
            Color cf = s.colorFilter.value;
            if (c.ColorFilter.r != cf.r || c.ColorFilter.g != cf.g || c.ColorFilter.b != cf.b || c.ColorFilter.a != cf.a) return false;
            if (c.HueShift != s.hueShift.value || c.Saturation != s.saturation.value || c.Contrast != s.contrast.value) return false;
            if (c.MRR != s.mixerRedOutRedIn.value || c.MRG != s.mixerRedOutGreenIn.value || c.MRB != s.mixerRedOutBlueIn.value) return false;
            if (c.MGR != s.mixerGreenOutRedIn.value || c.MGG != s.mixerGreenOutGreenIn.value || c.MGB != s.mixerGreenOutBlueIn.value) return false;
            if (c.MBR != s.mixerBlueOutRedIn.value || c.MBG != s.mixerBlueOutGreenIn.value || c.MBB != s.mixerBlueOutBlueIn.value) return false;
            if (!c.Lift.Equals(s.lift.value) || !c.Gamma.Equals(s.gamma.value) || !c.Gain.Equals(s.gain.value)) return false;

            if (hdr)
            {
                Tonemapper tm = s.tonemapper.value;
                if (c.Tonemapper != tm) return false;
                if (tm == Tonemapper.Custom)
                {
                    if (c.ToeStrength != s.toneCurveToeStrength.value
                        || c.ToeLength != s.toneCurveToeLength.value
                        || c.ShoulderStrength != s.toneCurveShoulderStrength.value
                        || c.ShoulderLength != s.toneCurveShoulderLength.value
                        || c.ShoulderAngle != s.toneCurveShoulderAngle.value
                        || c.ToneGamma != s.toneCurveGamma.value)
                        return false;
                }
            }
            else
            {
                if (c.Brightness != s.brightness.value || c.LdrLutContribution != s.ldrLutContribution.value) return false;
                if (!ReferenceEquals(c.LdrLut, ldrLut)) return false;
                if (ldrLut != null && (c.LdrLutW != ldrLut.width || c.LdrLutH != ldrLut.height)) return false;
            }
            return true;
        }

        private static void StoreSnapshot(ColorGradingCache c, ColorGrading s, RenderTexture rt, int pipeline, bool hdr, Texture ldrLut, ulong curveHash)
        {
            c.Pipeline = pipeline;
            c.Gen = _resetGen;
            c.Rt = rt;
            c.RtWidth = rt.width;
            c.RtHeight = rt.height;
            c.RtVolumeDepth = rt.volumeDepth;
            c.RtFormat = rt.format;

            c.Temperature = s.temperature.value;
            c.Tint = s.tint.value;
            c.ColorFilter = s.colorFilter.value;
            c.HueShift = s.hueShift.value;
            c.Saturation = s.saturation.value;
            c.Contrast = s.contrast.value;
            c.MRR = s.mixerRedOutRedIn.value;
            c.MRG = s.mixerRedOutGreenIn.value;
            c.MRB = s.mixerRedOutBlueIn.value;
            c.MGR = s.mixerGreenOutRedIn.value;
            c.MGG = s.mixerGreenOutGreenIn.value;
            c.MGB = s.mixerGreenOutBlueIn.value;
            c.MBR = s.mixerBlueOutRedIn.value;
            c.MBG = s.mixerBlueOutGreenIn.value;
            c.MBB = s.mixerBlueOutBlueIn.value;
            c.Lift = s.lift.value;
            c.Gamma = s.gamma.value;
            c.Gain = s.gain.value;
            c.CurveHash = curveHash;

            if (hdr)
            {
                c.Tonemapper = s.tonemapper.value;
                c.ToeStrength = s.toneCurveToeStrength.value;
                c.ToeLength = s.toneCurveToeLength.value;
                c.ShoulderStrength = s.toneCurveShoulderStrength.value;
                c.ShoulderLength = s.toneCurveShoulderLength.value;
                c.ShoulderAngle = s.toneCurveShoulderAngle.value;
                c.ToneGamma = s.toneCurveGamma.value;
                c.LdrLut = null;
                c.LdrLutW = 0;
                c.LdrLutH = 0;
            }
            else
            {
                c.Brightness = s.brightness.value;
                c.LdrLutContribution = s.ldrLutContribution.value;
                c.LdrLut = ldrLut;
                c.LdrLutW = ldrLut != null ? ldrLut.width : 0;
                c.LdrLutH = ldrLut != null ? ldrLut.height : 0;
            }
            c.Valid = true;
        }

        private static void BindCachedLut(PostProcessRenderContext context, PropertySheet uberSheet, RenderTexture rt, int pipeline, ColorGrading s)
        {
            if (pipeline == PipelineHdr3D)
            {
                uberSheet.EnableKeyword("COLOR_GRADING_HDR_3D");
                uberSheet.properties.SetTexture(IdLut3D, rt);
                uberSheet.properties.SetVector(IdLut3DParams, new Vector2(1f / (float)rt.width, (float)rt.width - 1f));
                uberSheet.properties.SetFloat(IdPostExposure, RuntimeUtilities.Exp2(s.postExposure.value));
                ContextLogLut(context) = rt;
            }
            else if (pipeline == PipelineHdr2D)
            {
                uberSheet.EnableKeyword("COLOR_GRADING_HDR_2D");
                uberSheet.properties.SetVector(IdLut2DParams, new Vector3(1f / (float)rt.width, 1f / (float)rt.height, (float)rt.height - 1f));
                uberSheet.properties.SetTexture(IdLut2D, rt);
                uberSheet.properties.SetFloat(IdPostExposure, RuntimeUtilities.Exp2(s.postExposure.value));
            }
            else
            {
                uberSheet.EnableKeyword("COLOR_GRADING_LDR_2D");
                uberSheet.properties.SetVector(IdLut2DParams, new Vector3(1f / (float)rt.width, 1f / (float)rt.height, (float)rt.height - 1f));
                uberSheet.properties.SetTexture(IdLut2D, rt);
            }
        }

        // =========================================================================
        // #5 DynamicDecals + CameraData
        // =========================================================================

        private static int GetSeeThroughPassMask()
        {
            if (_seeThroughPassMask == -1) _seeThroughPassMask = LayerMask.GetMask("SeeThroughPass");
            return _seeThroughPassMask;
        }

        private static int GetFogOfWarMask()
        {
            if (_fogOfWarMask == -1) _fogOfWarMask = LayerMask.GetMask("FogOfWar");
            return _fogOfWarMask;
        }

        internal static bool IsBlockedAuxCamera(Camera cam)
        {
            if (!cam) return true;
            if (ReferenceEquals(cam, DlssDriver.Instance?.PresentCamera)) return true;
            if (ReferenceEquals(cam, GetSobelCameraField())) return true;
            int mask = cam.cullingMask;
            if (mask == 0 || cam.orthographic) return true;
            int seeThrough = GetSeeThroughPassMask();
            if (seeThrough != 0 && mask == seeThrough) return true;
            int fow = GetFogOfWarMask();
            if (fow != 0 && mask == fow) return true;
            return false;
        }

        internal static bool HandleDecalsCameraCallback(Camera cam, bool allowPeriodicPrune)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitDynamicDecals)) return true;
            if (IsBlockedAuxCamera(cam))
            {
                _decalsAuxSkipped++;
                return false;
            }
            if (allowPeriodicPrune && (Time.frameCount & 127) == 0)
                PruneDecalCameras(includeBlocked: false, onlyIfCountAbove: 1);
            return true;
        }

        internal static void PruneDecalCameras(bool includeBlocked, int onlyIfCountAbove = 0)
        {
            if (!DynamicDecals.Initialized || CollectDecalPrune == null || RemoveDecalCam == null) return;
            DynamicDecals sys = DynamicDecals.System;
            if (sys == null) return;

            PruneKeysScratch.Clear();
            PruneDataScratch.Clear();
            try
            {
                if (!CollectDecalPrune(sys, includeBlocked, onlyIfCountAbove, PruneKeysScratch, PruneDataScratch))
                    return;

                for (int i = 0; i < PruneKeysScratch.Count; i++)
                {
                    Camera cam = PruneKeysScratch[i];
                    object data = PruneDataScratch[i];
                    bool dead = !cam;
                    if (data != null && TerminateDecalData != null)
                    {
                        try { TerminateDecalData(data, dead ? null : cam); }
                        catch (Exception) { }
                    }
                    RemoveDecalCam(sys, cam);
                    if (dead) _decalsDeadPruned++;
                }
            }
            finally
            {
                PruneKeysScratch.Clear();
                PruneDataScratch.Clear();
            }
        }

        internal static void NoteClearedRenderersMarked() => _clearedRenderersMarked = true;

        internal static bool ConsumeClearedRenderersMarked()
        {
            if (!_clearedRenderersMarked) return false;
            _clearedRenderersMarked = false;
            return true;
        }

        internal static bool HandleCameraDataUpdateRenderingMethod(Camera cam, DynamicDecals sys, ShaderReplacement currentReplacement)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitDynamicDecals)) return true;
            if (DebugManagerSingletonRef != null && DebugManagerSingletonRef() != null) return true;

            bool vr = (XrEnabledGetter != null && XrEnabledGetter()) && cam.stereoTargetEye != StereoTargetEyeMask.None;
            ShaderReplacement desired = vr
                ? ShaderReplacement.TriplePass
                : (SystemInfo.supportedRenderTargetCount < 3 ? ShaderReplacement.DoublePass : ShaderReplacement.SinglePass);

            switch (sys.Settings.Replacement)
            {
                case ShaderReplacementType.VR:
                    desired = ShaderReplacement.SingleTarget;
                    break;
                case ShaderReplacementType.Mobile:
                    desired = ShaderReplacement.Classic;
                    break;
            }

            // Steady state: skip the 5 DebugManager.Log(..., enum.ToString()) calls; let vanilla handle actual switches.
            return currentReplacement != desired;
        }
    }

    // ---- #2 Harmony Patches

    [HarmonyPatch(typeof(ObstructFader), "UpdateParticleChildren")]
    internal static class ObstructFader_UpdateParticleChildren_Patch
    {
        static bool Prefix(ObstructFader __instance) => PerfRender.HandleUpdateParticleChildren(__instance);
    }

    [HarmonyPatch(typeof(ObstructFader), "UpdateVisible")]
    internal static class ObstructFader_UpdateVisible_Patch
    {
        static bool Prefix(ObstructFader __instance, float ____visible, float ____speed, out bool __state)
            => PerfRender.HandleUpdateVisiblePrefix(__instance, ____visible, ____speed, out __state);

        static void Postfix(ObstructFader __instance, float ____visible, bool __state)
            => PerfRender.HandleUpdateVisiblePostfix(__instance, ____visible, __state);
    }

    [HarmonyPatch(typeof(ObstructFader), "UpdateSobelFader")]
    internal static class ObstructFader_UpdateSobelFader_Patch
    {
        private static readonly MethodInfo SharedMaterialsGetter =
            AccessTools.PropertyGetter(typeof(Renderer), nameof(Renderer.sharedMaterials));
        private static readonly MethodInfo GetCountHelper =
            AccessTools.Method(typeof(PerfRender), nameof(PerfRender.GetSharedMaterialCount), new[] { typeof(Renderer) });

        static bool Prepare() => SharedMaterialsGetter != null && GetCountHelper != null;

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var codes = new List<CodeInstruction>(instructions);
            for (int i = 0; i < codes.Count - 1; i++)
            {
                if (codes[i].opcode == OpCodes.Callvirt
                    && Equals(codes[i].operand, SharedMaterialsGetter)
                    && codes[i + 1].opcode == OpCodes.Ldlen)
                {
                    int removeCount = (i + 2 < codes.Count && codes[i + 2].opcode == OpCodes.Conv_I4) ? 3 : 2;
                    var replacement = new CodeInstruction(OpCodes.Call, GetCountHelper);
                    replacement.labels.AddRange(codes[i].labels);
                    replacement.blocks.AddRange(codes[i].blocks);
                    codes.RemoveRange(i, removeCount);
                    codes.Insert(i, replacement);
                    break;
                }
            }
            return codes;
        }
    }

    [HarmonyPatch(typeof(DarkVolumesManager), nameof(DarkVolumesManager.IsPositionHidden))]
    internal static class DarkVolumesManager_IsPositionHidden_Patch
    {
        static bool Prefix(
            List<Collider> ____volumes,
            MapPlot ____plot,
            Dictionary<string, List<Vector3>> ____revealedPositions,
            Vector3 position,
            ref bool __result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitObstructFader)) return true;
            if (____volumes == null || ____plot == null || ____plot.MapPlotDef == null || ____revealedPositions == null) return true;
            int count = ____volumes.Count;
            if (count == 0) { __result = false; return false; }

            List<Vector3> revealed = null;
            bool lookedUp = false;
            for (int i = 0; i < count; i++)
            {
                Collider volume = ____volumes[i];
                if (!volume || !volume.bounds.Contains(position)) continue;

                if (!lookedUp)
                {
                    lookedUp = true;
                    string plotName = PerfRender.GetPlotDefName(____plot.MapPlotDef);
                    if (plotName != null)
                        ____revealedPositions.TryGetValue(plotName, out revealed);
                }
                if (revealed == null || !revealed.Contains(volume.transform.position))
                {
                    __result = true;
                    return false;
                }
            }
            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(MapObstructions), nameof(MapObstructions.Tick))]
    internal static class MapObstructions_Tick_Sobel_Patch
    {
        static void Postfix(CameraManager ____camera, bool ____isPhoenixBase, HashSet<ObstructFader> ____hiddenFaders)
            => PerfRender.HandleMapObstructionsTickPostfix(____camera, ____isPhoenixBase, ____hiddenFaders);
    }

    // ---- #4 Harmony Patches (ColorGradingRenderer is internal in Unity.Postprocessing.Runtime)

    [HarmonyPatch]
    internal static class ColorGradingRenderer_RenderHDRPipeline3D_Patch
    {
        static bool Prepare() => PerfRender.RenderHdr3DMethod != null && PerfRender.ColorGradingBindingsReady;
        static MethodBase TargetMethod() => PerfRender.RenderHdr3DMethod;

        static bool Prefix(PostProcessEffectRenderer<ColorGrading> __instance, PostProcessRenderContext context, RenderTexture ___m_InternalLogLut, out bool __state)
            => PerfRender.HandleColorGradingPrefix(__instance, context, ___m_InternalLogLut, PerfRender.PipelineHdr3D, out __state);

        static void Postfix(PostProcessEffectRenderer<ColorGrading> __instance, RenderTexture ___m_InternalLogLut, bool __state)
            => PerfRender.HandleColorGradingPostfix(__instance, ___m_InternalLogLut, PerfRender.PipelineHdr3D, __state);
    }

    [HarmonyPatch]
    internal static class ColorGradingRenderer_RenderHDRPipeline2D_Patch
    {
        static bool Prepare() => PerfRender.RenderHdr2DMethod != null && PerfRender.ColorGradingBindingsReady;
        static MethodBase TargetMethod() => PerfRender.RenderHdr2DMethod;

        static bool Prefix(PostProcessEffectRenderer<ColorGrading> __instance, PostProcessRenderContext context, RenderTexture ___m_InternalLdrLut, out bool __state)
            => PerfRender.HandleColorGradingPrefix(__instance, context, ___m_InternalLdrLut, PerfRender.PipelineHdr2D, out __state);

        static void Postfix(PostProcessEffectRenderer<ColorGrading> __instance, RenderTexture ___m_InternalLdrLut, bool __state)
            => PerfRender.HandleColorGradingPostfix(__instance, ___m_InternalLdrLut, PerfRender.PipelineHdr2D, __state);
    }

    [HarmonyPatch]
    internal static class ColorGradingRenderer_RenderLDRPipeline2D_Patch
    {
        static bool Prepare() => PerfRender.RenderLdr2DMethod != null && PerfRender.ColorGradingBindingsReady;
        static MethodBase TargetMethod() => PerfRender.RenderLdr2DMethod;

        static bool Prefix(PostProcessEffectRenderer<ColorGrading> __instance, PostProcessRenderContext context, RenderTexture ___m_InternalLdrLut, out bool __state)
            => PerfRender.HandleColorGradingPrefix(__instance, context, ___m_InternalLdrLut, PerfRender.PipelineLdr2D, out __state);

        static void Postfix(PostProcessEffectRenderer<ColorGrading> __instance, RenderTexture ___m_InternalLdrLut, bool __state)
            => PerfRender.HandleColorGradingPostfix(__instance, ___m_InternalLdrLut, PerfRender.PipelineLdr2D, __state);
    }

    [HarmonyPatch]
    internal static class ColorGradingRenderer_Release_Patch
    {
        static bool Prepare() => PerfRender.ColorGradingReleaseMethod != null;
        static MethodBase TargetMethod() => PerfRender.ColorGradingReleaseMethod;
        static void Postfix(object __instance) => PerfRender.HandleColorGradingRelease(__instance);
    }

    // ---- #5 Harmony Patches (DynamicDecals + internal CameraData)

    [HarmonyPatch(typeof(DynamicDecals), "SuperLateUpdate")]
    internal static class DynamicDecals_SuperLateUpdate_Patch
    {
        static bool Prefix(Camera __0) => PerfRender.HandleDecalsCameraCallback(__0, allowPeriodicPrune: true);
    }

    [HarmonyPatch(typeof(DynamicDecals), "PreRender")]
    internal static class DynamicDecals_PreRender_Patch
    {
        static bool Prefix(Camera __0) => PerfRender.HandleDecalsCameraCallback(__0, allowPeriodicPrune: false);
    }

    [HarmonyPatch(typeof(DynamicDecals), nameof(DynamicDecals.OrderRenderers))]
    internal static class DynamicDecals_OrderRenderers_Patch
    {
        static void Postfix(DynamicDecals __instance, ref bool ___renderersMarked)
        {
            if (PerfFixes.IsOn(PerfFixes.BitDynamicDecals))
            {
                if (___renderersMarked)
                {
                    ___renderersMarked = false;
                    PerfRender.NoteClearedRenderersMarked();
                }
            }
            else if (PerfRender.ConsumeClearedRenderersMarked())
            {
                __instance.MarkRenderers();
            }
        }
    }

    [HarmonyPatch(typeof(DynamicDecals), "UpdateSystemPath")]
    internal static class DynamicDecals_UpdateSystemPath_Patch
    {
        static bool Prefix(DynamicDecals __instance)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitDynamicDecals)) return true;
            Camera camera = MainCamera.Instance;
            if (camera == null) camera = Camera.current;
            if (camera == null) return false;
            RenderingPath path = camera.actualRenderingPath;
            if (path == RenderingPath.Forward || path == RenderingPath.DeferredShading)
            {
                SystemPath systemPath = path == RenderingPath.DeferredShading ? SystemPath.Deferred : SystemPath.Forward;
                if (__instance.renderingPath != systemPath)
                {
                    __instance.renderingPath = systemPath;
                    __instance.UpdateRenderers();
                }
            }
            else
            {
                Debug.LogWarning("Current Rendering Path not supported! Please use either Forward or Deferred");
            }
            return false;
        }
    }

    [HarmonyPatch]
    internal static class CameraData_UpdateRenderingMethod_Patch
    {
        static bool Prepare() => PerfRender.CameraDataUpdateRenderingMethod != null;
        static MethodBase TargetMethod() => PerfRender.CameraDataUpdateRenderingMethod;

        static bool Prefix(Camera __0, DynamicDecals __1, ShaderReplacement ___replacement)
            => PerfRender.HandleCameraDataUpdateRenderingMethod(__0, __1, ___replacement);
    }
}
