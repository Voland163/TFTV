// Renderforge 1.7.1.0 (9c8802f 2026-12-28) (c) 2026 Morgott, https://github.com/UberMorgott/PhoenixPoint-Mod-Renderforge
// CC BY-NC 4.0, see Renderforge/LICENSE. Changed for TFTV: namespace. Imported by script; don't edit here.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using Base.Cameras;
using Base.Utils;
using HarmonyLib;
using LlockhamIndustries.Decals;
using MaterialDecals;
using PhoenixPoint.Tactical.Levels.TacticalLevelLights;
using PhoenixPoint.Tactical.View;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.PostProcessing;
using UnityEngine.SceneManagement;

namespace TFTV.Renderforge
{
    /// <summary>Verified zero-visual-loss GPU/FPS boosters (BitGpuBoost = 1 &lt;&lt; 15):
    /// 1) MaterialDecalsCamera.OnRenderImage -> Camera.onPreCull/onPreRender gated on SceneDecals.Count &gt; 0,
    /// 2) ScalableAO Deferred DepthNormals strip + PostProcessLayer.SetLegacyCameraFlags stale depth-flag cleanup,
    /// 3) GroundMarker UI point/spot light shadow disable (excludes LevelLight),
    /// 4) DynamicDecals main-camera frustum cull + useOcclusionCulling preservation,
    /// 5) SMAA intermediate RTs ARGBHalf -&gt; ARGB32.</summary>
    internal static class PerfGpuBoost
    {
        private struct SuppressedDecalCam
        {
            public MaterialDecalsCamera Mdc;
            public Camera Cam;
        }

        internal struct SetLegacyFlagsState
        {
            public bool StripSao;
            public bool HadDepthNormalsBefore;
        }

        private struct SavedLightShadow
        {
            public Light Light;
            public LightShadows Original;
        }

        // ---- Stats reported in PerfFixes.GetStats()
        private static long _matDecalsSkipped;
        private static long _matDecalsActivePreRender;
        private static long _saoDepthNormalsStripped;
        private static long _staleDepthFlagsCleared;
        private static long _markerLightsStripped;
        private static long _decalPassCulled;
        private static long _decalPassKept;
        private static long _decalOccRestored;
        private static long _decalWarmups;
        private static long _decalSingleTargetRtSaved;
        private static long _bloomTopUpSkips;
        private static long _smaaArgb32Hits;

        // ---- 1) MaterialDecalsCamera reflection, shader IDs, scratch & state
        internal static readonly MethodInfo MaterialDecalsStartMethod =
            AccessTools.Method(typeof(MaterialDecalsCamera), "Start", Type.EmptyTypes);
        internal static readonly MethodInfo MaterialDecalsOnRenderImageMethod =
            AccessTools.Method(typeof(MaterialDecalsCamera), "OnRenderImage", new[] { typeof(RenderTexture), typeof(RenderTexture) });

        private static readonly AccessTools.FieldRef<HashSet<MaterialDecalComponent>> SceneDecalsRef =
            CreateStaticFieldRef<HashSet<MaterialDecalComponent>>(typeof(MaterialDecalComponent), "SceneDecals");
        private static readonly AccessTools.FieldRef<MaterialDecalsCamera, Camera> MdcCameraRef =
            CreateFieldRef<MaterialDecalsCamera, Camera>("_camera");
        private static readonly AccessTools.FieldRef<MaterialDecalsCamera, Matrix4x4> MdcMatrixRef =
            CreateFieldRef<MaterialDecalsCamera, Matrix4x4>("_cameraToWorldMatrix");
        private static readonly AccessTools.FieldRef<MaterialDecalComponent, Renderer> MdcDecalRendererRef =
            CreateFieldRef<MaterialDecalComponent, Renderer>("m_renderer");

        internal static bool MaterialDecalsReady => SceneDecalsRef != null && MdcCameraRef != null;

        private static readonly int IdCamToWorld = Shader.PropertyToID("_CamToWorld");
        private static readonly int IdAmbientSky = Shader.PropertyToID("_AmbientColorSky");
        private static readonly int IdAmbientEquator = Shader.PropertyToID("_AmbientColorEquator");
        private static readonly int IdAmbientGround = Shader.PropertyToID("_AmbientColorGround");

        private static readonly Color[] AmbientColorsScratch = new Color[3];
        private static readonly Vector3[] AmbientDirs =
        {
            Vector3.up,
            Vector3.forward,
            Vector3.down
        };

        private static readonly List<SuppressedDecalCam> SuppressedDecalCams = new List<SuppressedDecalCam>(2);
        // Cameras where PPv2 or MaterialDecals caused an observed 0 -> 1 DepthNormals transition; foreign bits are never cleared.
        private static readonly List<Camera> OwnedDepthNormalsCams = new List<Camera>(2);
        private static readonly Type[] ForeignDepthNormalsEffectTypes = ResolveForeignDepthNormalsTypes();
        private static readonly List<Component> ForeignEffectScratch = new List<Component>(4);
        private static readonly Camera.CameraCallback PreCullCallback = OnCameraPreCull;
        private static readonly Camera.CameraCallback PreRenderCallback = OnCameraPreRender;
        private static bool _cameraHooksSubscribed;

        // ---- 2) ScalableAO + PostProcessLayer.SetLegacyCameraFlags reflection & state
        private static readonly Type ScalableAOType =
            AccessTools.TypeByName("UnityEngine.Rendering.PostProcessing.ScalableAO");
        internal static readonly MethodInfo ScalableAOGetCameraFlagsMethod = ScalableAOType != null
            ? AccessTools.Method(ScalableAOType, "GetCameraFlags", Type.EmptyTypes) : null;
        internal static readonly MethodInfo SetLegacyCameraFlagsMethod =
            AccessTools.Method(typeof(PostProcessLayer), "SetLegacyCameraFlags", new[] { typeof(PostProcessRenderContext) });

        private static readonly AccessTools.FieldRef<PostProcessLayer, Dictionary<Type, PostProcessBundle>> LayerBundlesRef =
            CreateFieldRef<PostProcessLayer, Dictionary<Type, PostProcessBundle>>("m_Bundles");

        private static bool _stripSaoDepthNormals;

        // ---- 3) GroundMarker UI shadow-casting lights state & scratch
        internal static readonly MethodInfo GroundMarkerSetVisualMethod =
            AccessTools.Method(typeof(GroundMarker), nameof(GroundMarker.SetVisualObject), new[] { typeof(GameObject) });

        private static readonly HashSet<int> SeenMarkerObjects = new HashSet<int>();
        private static readonly List<SavedLightShadow> SavedMarkerLights = new List<SavedLightShadow>(16);
        private static readonly List<Light> LightScratch = new List<Light>(4);

        // ---- 4) DynamicDecals / CameraData reflection & scratch
        private static readonly Type CameraDataType =
            AccessTools.TypeByName("LlockhamIndustries.Decals.CameraData");
        internal static readonly MethodInfo CameraDataUpdateRenderTexturesMethod = CameraDataType != null
            ? AccessTools.Method(CameraDataType, "UpdateRenderTextures", new[] { typeof(Camera), typeof(DynamicDecals), typeof(bool) }) : null;
        internal static readonly MethodInfo CameraDataUpdateShaderReplacementMethod = CameraDataType != null
            ? AccessTools.Method(CameraDataType, "UpdateShaderReplacement", new[] { typeof(Camera), typeof(DynamicDecals) }) : null;
        internal static readonly MethodInfo CameraDataSetupReplacementCameraMethod = CameraDataType != null
            ? AccessTools.Method(CameraDataType, "SetupReplacementCamera", new[] { typeof(Camera), typeof(Camera) }) : null;

        private static readonly AccessTools.FieldRef<DynamicDecals, List<ProjectionData>> DynamicDecalsProjectionsRef =
            CreateFieldRef<DynamicDecals, List<ProjectionData>>("Projections");
        private static readonly Func<bool> XrSettingsEnabled = CreateXrEnabledGetter();
        private static readonly Plane[] DecalFrustumPlanes = new Plane[6];
        private static readonly HashSet<long> WarmedDecalKeys = new HashSet<long>();
        private static int _decalWarmedSceneHandle = int.MinValue;

        // ---- 5) SMAA ARGBHalf -> ARGB32 reflection & shader IDs
        internal static readonly MethodInfo SmaaRenderMethod =
            AccessTools.Method(typeof(SubpixelMorphologicalAntialiasing), "Render", new[] { typeof(PostProcessRenderContext) });

        private static readonly int IdSmaaFlip = Shader.PropertyToID("_SMAA_Flip");
        private static readonly int IdSmaaFlop = Shader.PropertyToID("_SMAA_Flop");
        private static readonly int IdAreaTex = Shader.PropertyToID("_AreaTex");
        private static readonly int IdSearchTex = Shader.PropertyToID("_SearchTex");
        private static readonly int IdBlendTex = Shader.PropertyToID("_BlendTex");

        // ---- 6) BloomRenderer unused top-mip up RT skip (BitSceneBoost)
        private static readonly Type BloomRendererType =
            AccessTools.TypeByName("UnityEngine.Rendering.PostProcessing.BloomRenderer");
        internal static readonly MethodInfo BloomRenderMethod = BloomRendererType != null
            ? AccessTools.Method(BloomRendererType, "Render", new[] { typeof(PostProcessRenderContext) }) : null;
        private static readonly AccessTools.FieldRef<PostProcessRenderContext, PropertySheet> ContextUberSheetRef =
            CreateFieldRef<PostProcessRenderContext, PropertySheet>("uberSheet");
        private static readonly AccessTools.FieldRef<PostProcessRenderContext, Texture> ContextAutoExposureTexRef =
            CreateFieldRef<PostProcessRenderContext, Texture>("autoExposureTexture");
        private static readonly AccessTools.FieldRef<PostProcessRenderContext, int> ContextBloomBufferIdRef =
            CreateFieldRef<PostProcessRenderContext, int>("bloomBufferNameID");

        internal static bool BloomReady => BloomRenderMethod != null
            && ContextUberSheetRef != null
            && ContextAutoExposureTexRef != null
            && ContextBloomBufferIdRef != null;

        private static readonly int[] BloomDownIds = InitBloomIds("_BloomMipDown");
        private static readonly int[] BloomUpIds = InitBloomIds("_BloomMipUp");
        private static readonly int IdAutoExposureTex = Shader.PropertyToID("_AutoExposureTex");
        private static readonly int IdSampleScale = Shader.PropertyToID("_SampleScale");
        private static readonly int IdThreshold = Shader.PropertyToID("_Threshold");
        private static readonly int IdParams = Shader.PropertyToID("_Params");
        private static readonly int IdBloomTex = Shader.PropertyToID("_BloomTex");
        private static readonly int IdColorIntensity = Shader.PropertyToID("_ColorIntensity");
        private static readonly int IdBloomDirtTileOffset = Shader.PropertyToID("_Bloom_DirtTileOffset");
        private static readonly int IdBloomSettings = Shader.PropertyToID("_Bloom_Settings");
        private static readonly int IdBloomColor = Shader.PropertyToID("_Bloom_Color");
        private static readonly int IdBloomDirtTex = Shader.PropertyToID("_Bloom_DirtTex");

        private static int[] InitBloomIds(string prefix)
        {
            var ids = new int[16];
            for (int i = 0; i < 16; i++) ids[i] = Shader.PropertyToID(prefix + i);
            return ids;
        }

        private static AccessTools.FieldRef<T, F> CreateFieldRef<T, F>(string fieldName)
        {
            try { return AccessTools.FieldRefAccess<T, F>(fieldName); }
            catch (Exception) { return null; }
        }

        private static AccessTools.FieldRef<F> CreateStaticFieldRef<F>(Type type, string fieldName)
        {
            FieldInfo fi = AccessTools.Field(type, fieldName);
            if (fi == null) return null;
            try { return AccessTools.StaticFieldRefAccess<F>(fi); }
            catch (Exception) { return null; }
        }

        private static Func<bool> CreateXrEnabledGetter()
        {
            try
            {
                Type t = AccessTools.TypeByName("UnityEngine.XR.XRSettings");
                MethodInfo getter = t != null ? AccessTools.PropertyGetter(t, "enabled") : null;
                return getter != null ? (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), getter) : null;
            }
            catch (Exception) { return null; }
        }

        private static Type[] ResolveForeignDepthNormalsTypes()
        {
            string[] names =
            {
                "AmplifyOcclusionBase",
                "UnityStandardAssets.ImageEffects.EdgeDetection",
                "UnityStandardAssets.ImageEffects.ScreenSpaceAmbientOcclusion"
            };
            var list = new List<Type>(names.Length);
            for (int i = 0; i < names.Length; i++)
            {
                Type t = AccessTools.TypeByName(names[i]);
                if (t != null) list.Add(t);
            }
            return list.ToArray();
        }

        private static bool HasForeignDepthNormalsEffect(Camera cam)
        {
            if (!cam) return false;
            ForeignEffectScratch.Clear();
            try
            {
                for (int i = 0; i < ForeignDepthNormalsEffectTypes.Length; i++)
                {
                    ForeignEffectScratch.Clear();
                    cam.GetComponents(ForeignDepthNormalsEffectTypes[i], ForeignEffectScratch);
                    for (int j = 0; j < ForeignEffectScratch.Count; j++)
                    {
                        Behaviour b = ForeignEffectScratch[j] as Behaviour;
                        if (b != null && b.enabled)
                            return true;
                    }
                }
                return false;
            }
            finally
            {
                ForeignEffectScratch.Clear();
            }
        }

        // ------------------------------------------------------------------
        // Lifecycle & Stats
        // ------------------------------------------------------------------

        internal static void Reset()
        {
            _stripSaoDepthNormals = false;
            WarmedDecalKeys.Clear();
            _decalWarmedSceneHandle = int.MinValue;
            PruneOwnedDepthNormalsCams();
            ForeignEffectScratch.Clear();
            LightScratch.Clear();

            if (!PerfFixes.IsOn(PerfFixes.BitGpuBoost))
            {
                RestoreMaterialDecalsCameras();
                RestoreMarkerLightShadows();
                return;
            }

            // Prune destroyed cameras while keeping active suppressed MaterialDecalsCamera entries intact.
            for (int i = SuppressedDecalCams.Count - 1; i >= 0; i--)
            {
                SuppressedDecalCam entry = SuppressedDecalCams[i];
                if (!entry.Mdc || !entry.Cam)
                {
                    SuppressedDecalCams.RemoveAt(i);
                }
                else if (entry.Mdc.enabled)
                {
                    entry.Mdc.enabled = false;
                }
            }
            // Re-suppress main camera's MaterialDecalsCamera immediately after an OFF -> ON toggle so frame 1 avoids
            // a transition OnRenderImage blit and any owned stale DepthNormals cleanup runs right away.
            if (MaterialDecalsReady)
            {
                Camera mainInst = MainCamera.Instance;
                SuppressCameraMdcIfEnabled(mainInst);
                Camera mainCam = Camera.main;
                if (!ReferenceEquals(mainCam, mainInst))
                    SuppressCameraMdcIfEnabled(mainCam);
            }
            for (int i = SuppressedDecalCams.Count - 1; i >= 0; i--)
                TryClearStaleDepthNormals(SuppressedDecalCams[i].Cam);
            if (SuppressedDecalCams.Count == 0)
            {
                UnsubscribeCameraHooks();
            }

            // Prune destroyed marker lights; clear seen-ID set so old scene IDs do not accumulate.
            for (int i = SavedMarkerLights.Count - 1; i >= 0; i--)
            {
                Light light = SavedMarkerLights[i].Light;
                if (!light)
                    SavedMarkerLights.RemoveAt(i);
                else if (light.shadows != LightShadows.None)
                    light.shadows = LightShadows.None;
            }
            SeenMarkerObjects.Clear();
        }

        internal static void AppendStats(StringBuilder sb)
        {
            if (sb == null) return;
            sb.Append(" | gpu: matDecSkip=").Append(_matDecalsSkipped)
              .Append(" matDecPre=").Append(_matDecalsActivePreRender)
              .Append(" saoDnStrip=").Append(_saoDepthNormalsStripped)
              .Append(" dtmClean=").Append(_staleDepthFlagsCleared)
              .Append(" mkrLight=").Append(_markerLightsStripped)
              .Append(" dynDecCull=").Append(_decalPassCulled)
              .Append(" dynDecKeep=").Append(_decalPassKept)
              .Append(" dynDecOcc=").Append(_decalOccRestored)
              .Append(" decWarm=").Append(_decalWarmups)
              .Append(" decStRt=").Append(_decalSingleTargetRtSaved)
              .Append(" bloomUp=").Append(_bloomTopUpSkips)
              .Append(" smaa32=").Append(_smaaArgb32Hits);
        }

        // ------------------------------------------------------------------
        // 1) MaterialDecalsCamera.OnRenderImage -> onPreCull / onPreRender
        // ------------------------------------------------------------------

        // MaterialDecalComponent has OnEnable + OnDestroy but no OnDisable, so inactive decals (e.g. GeoRangeComponent
        // range rings) remain in SceneDecals. Check both the MonoBehaviour and its MeshRenderer because a disabled
        // MaterialDecalComponent still renders through an enabled MeshRenderer and samples _CameraDepthNormalsTexture.
        private static bool IsMaterialDecalVisible(MaterialDecalComponent decal)
        {
            if (!decal || !decal.gameObject.activeInHierarchy) return false;
            if (decal.enabled) return true;
            Renderer r = MdcDecalRendererRef != null ? MdcDecalRendererRef(decal) : null;
            if (!r) r = decal.GetComponent<MeshRenderer>();
            return r != null && r.enabled;
        }

        private static bool HasActiveMaterialDecals(HashSet<MaterialDecalComponent> decals)
        {
            if (decals == null || decals.Count == 0) return false;
            foreach (MaterialDecalComponent decal in decals)
            {
                if (IsMaterialDecalVisible(decal))
                    return true;
            }
            return false;
        }

        private static bool HasActiveMaterialDecals()
        {
            return SceneDecalsRef != null && HasActiveMaterialDecals(SceneDecalsRef());
        }

        private static void PruneOwnedDepthNormalsCams()
        {
            for (int i = OwnedDepthNormalsCams.Count - 1; i >= 0; i--)
            {
                Camera c = OwnedDepthNormalsCams[i];
                if (!c || (c.depthTextureMode & DepthTextureMode.DepthNormals) == 0)
                    OwnedDepthNormalsCams.RemoveAt(i);
            }
        }

        private static void MarkDepthNormalsOwned(Camera cam)
        {
            if (!cam) return;
            for (int i = OwnedDepthNormalsCams.Count - 1; i >= 0; i--)
            {
                Camera c = OwnedDepthNormalsCams[i];
                if (!c)
                {
                    OwnedDepthNormalsCams.RemoveAt(i);
                    continue;
                }
                if (ReferenceEquals(c, cam)) return;
            }
            OwnedDepthNormalsCams.Add(cam);
        }

        private static bool IsDepthNormalsOwned(Camera cam)
        {
            if (!cam) return false;
            for (int i = OwnedDepthNormalsCams.Count - 1; i >= 0; i--)
            {
                Camera c = OwnedDepthNormalsCams[i];
                if (!c)
                {
                    OwnedDepthNormalsCams.RemoveAt(i);
                    continue;
                }
                if (ReferenceEquals(c, cam)) return true;
            }
            return false;
        }

        private static void ClearDepthNormalsOwned(Camera cam)
        {
            if (!cam) return;
            for (int i = OwnedDepthNormalsCams.Count - 1; i >= 0; i--)
            {
                Camera c = OwnedDepthNormalsCams[i];
                if (!c || ReferenceEquals(c, cam))
                    OwnedDepthNormalsCams.RemoveAt(i);
            }
        }

        private static void TryClearStaleDepthNormals(Camera cam)
        {
            if (!cam || !PerfFixes.IsOn(PerfFixes.BitGpuBoost)) return;
            if ((cam.depthTextureMode & DepthTextureMode.DepthNormals) == 0)
            {
                ClearDepthNormalsOwned(cam);
                return;
            }
            if (!IsDepthNormalsOwned(cam)) return;
            if (FindSuppressedDecalCamIndex(cam) < 0) return;
            if (cam.actualRenderingPath != RenderingPath.DeferredShading) return;
            PostProcessLayer layer = cam.GetComponent<PostProcessLayer>();
            if (layer == null || !layer.haveBundlesBeenInited) return;
            if ((layer.cameraDepthFlags & DepthTextureMode.DepthNormals) != 0) return;
            if (HasActiveMaterialDecals() || UsesClassicDynamicDecals() || HasForeignDepthNormalsEffect(cam)) return;

            cam.depthTextureMode &= ~DepthTextureMode.DepthNormals;
            ClearDepthNormalsOwned(cam);
            _staleDepthFlagsCleared++;
        }

        private static void SuppressCameraMdcIfEnabled(Camera cam)
        {
            if (!cam) return;
            MaterialDecalsCamera mdc = cam.GetComponent<MaterialDecalsCamera>();
            if (mdc != null && mdc.enabled)
                SuppressMaterialDecalsCamera(mdc);
        }

        private static bool UsesClassicDynamicDecals()
        {
            if (!DynamicDecals.Initialized) return false;
            DynamicDecals sys = DynamicDecals.System;
            return sys != null && sys.Settings != null && sys.Settings.Replacement == ShaderReplacementType.Mobile;
        }

        private static int FindSuppressedDecalCamIndex(Camera cam)
        {
            for (int i = SuppressedDecalCams.Count - 1; i >= 0; i--)
            {
                SuppressedDecalCam entry = SuppressedDecalCams[i];
                if (!entry.Mdc || !entry.Cam)
                {
                    SuppressedDecalCams.RemoveAt(i);
                    continue;
                }
                if (ReferenceEquals(entry.Cam, cam))
                    return i;
            }
            if (SuppressedDecalCams.Count == 0)
                UnsubscribeCameraHooks();
            return -1;
        }

        private static void SubscribeCameraHooks()
        {
            if (_cameraHooksSubscribed) return;
            Camera.onPreCull += PreCullCallback;
            Camera.onPreRender += PreRenderCallback;
            _cameraHooksSubscribed = true;
        }

        private static void UnsubscribeCameraHooks()
        {
            if (!_cameraHooksSubscribed) return;
            Camera.onPreCull -= PreCullCallback;
            Camera.onPreRender -= PreRenderCallback;
            _cameraHooksSubscribed = false;
        }

        private static void RestoreMaterialDecalsCameras()
        {
            UnsubscribeCameraHooks();
            for (int i = 0; i < SuppressedDecalCams.Count; i++)
            {
                MaterialDecalsCamera mdc = SuppressedDecalCams[i].Mdc;
                if (mdc) mdc.enabled = true;
            }
            SuppressedDecalCams.Clear();
        }

        private static void SuppressMaterialDecalsCamera(MaterialDecalsCamera mdc)
        {
            if (!mdc || !MaterialDecalsReady) return;
            Camera cam = MdcCameraRef(mdc);
            if (!cam) cam = mdc.GetComponent<Camera>();
            if (!cam) return;

            bool found = false;
            for (int i = SuppressedDecalCams.Count - 1; i >= 0; i--)
            {
                SuppressedDecalCam entry = SuppressedDecalCams[i];
                if (!entry.Mdc || !entry.Cam)
                {
                    SuppressedDecalCams.RemoveAt(i);
                    continue;
                }
                if (ReferenceEquals(entry.Mdc, mdc))
                {
                    if (!ReferenceEquals(entry.Cam, cam))
                    {
                        entry.Cam = cam;
                        SuppressedDecalCams[i] = entry;
                    }
                    found = true;
                }
            }
            if (!found)
            {
                SuppressedDecalCams.Add(new SuppressedDecalCam
                {
                    Mdc = mdc,
                    Cam = cam
                });
            }

            // Disabling the MonoBehaviour removes it from Unity's OnRenderImage chain (eliminates intermediate RT + Blit).
            mdc.enabled = false;
            SubscribeCameraHooks();
        }

        internal static void HandleMaterialDecalsStartPostfix(MaterialDecalsCamera mdc)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGpuBoost)) return;
            SuppressMaterialDecalsCamera(mdc);
        }

        internal static bool HandleMaterialDecalsOnRenderImagePrefix(MaterialDecalsCamera mdc, out bool hadDepthNormalsBefore)
        {
            hadDepthNormalsBefore = true;
            if (mdc && MaterialDecalsReady)
            {
                Camera cam = MdcCameraRef(mdc);
                if (!cam) cam = mdc.GetComponent<Camera>();
                if (cam)
                    hadDepthNormalsBefore = (cam.depthTextureMode & DepthTextureMode.DepthNormals) != 0;
            }
            if (!PerfFixes.IsOn(PerfFixes.BitGpuBoost)) return true;
            // Suppress for all subsequent frames, but let this single transition frame finish its Blit so it never flashes black.
            SuppressMaterialDecalsCamera(mdc);
            return true;
        }

        internal static void HandleMaterialDecalsOnRenderImagePostfix(MaterialDecalsCamera mdc, bool hadDepthNormalsBefore)
        {
            // Only mark ownership after observing an actual 0 -> 1 DepthNormals write by OnRenderImage.
            if (hadDepthNormalsBefore || !mdc || !MaterialDecalsReady) return;
            Camera cam = MdcCameraRef(mdc);
            if (!cam) cam = mdc.GetComponent<Camera>();
            if (cam && (cam.depthTextureMode & DepthTextureMode.DepthNormals) != 0)
                MarkDepthNormalsOwned(cam);
        }

        private static void OnCameraPreCull(Camera cam)
        {
            if (SuppressedDecalCams.Count == 0 || !cam) return;
            if (!PerfFixes.IsOn(PerfFixes.BitGpuBoost))
            {
                RestoreMaterialDecalsCameras();
                return;
            }

            for (int i = SuppressedDecalCams.Count - 1; i >= 0; i--)
            {
                SuppressedDecalCam entry = SuppressedDecalCams[i];
                if (!entry.Mdc || !entry.Cam)
                {
                    SuppressedDecalCams.RemoveAt(i);
                    continue;
                }
                if (!ReferenceEquals(entry.Cam, cam)) continue;
                if (!entry.Mdc.gameObject.activeInHierarchy) continue;

                HashSet<MaterialDecalComponent> decals = SceneDecalsRef();
                if (!HasActiveMaterialDecals(decals))
                {
                    if ((cam.depthTextureMode & DepthTextureMode.DepthNormals) == 0)
                        ClearDepthNormalsOwned(cam);
                    _matDecalsSkipped++;
                    return;
                }

                if ((cam.depthTextureMode & DepthTextureMode.DepthNormals) == 0)
                {
                    cam.depthTextureMode |= DepthTextureMode.DepthNormals;
                    MarkDepthNormalsOwned(cam);
                }
                if (entry.Mdc.enableCameraIntersectionMesh)
                {
                    foreach (MaterialDecalComponent decal in decals)
                    {
                        if (IsMaterialDecalVisible(decal))
                            decal.CheckCameraIntersecting(cam);
                    }
                }
                return;
            }
            if (SuppressedDecalCams.Count == 0) UnsubscribeCameraHooks();
        }

        private static void OnCameraPreRender(Camera cam)
        {
            if (SuppressedDecalCams.Count == 0 || !cam || !PerfFixes.IsOn(PerfFixes.BitGpuBoost)) return;

            for (int i = SuppressedDecalCams.Count - 1; i >= 0; i--)
            {
                SuppressedDecalCam entry = SuppressedDecalCams[i];
                if (!entry.Mdc || !entry.Cam)
                {
                    SuppressedDecalCams.RemoveAt(i);
                    continue;
                }
                if (!ReferenceEquals(entry.Cam, cam)) continue;
                if (!entry.Mdc.gameObject.activeInHierarchy) continue;

                HashSet<MaterialDecalComponent> decals = SceneDecalsRef();
                if (!HasActiveMaterialDecals(decals)) return;

                if ((cam.depthTextureMode & DepthTextureMode.DepthNormals) == 0)
                {
                    cam.depthTextureMode |= DepthTextureMode.DepthNormals;
                    MarkDepthNormalsOwned(cam);
                }
                Matrix4x4 camToWorld = cam.cameraToWorldMatrix;
                if (MdcMatrixRef != null) MdcMatrixRef(entry.Mdc) = camToWorld;
                Shader.SetGlobalMatrix(IdCamToWorld, camToWorld);

                // Reuse PerfGcEngine's zero-GC ambient buffer when BitGcEngine is active; fall back to local scratch otherwise.
                Color[] ambient = null;
                if (!PerfGcEngine.HandleGetAmbientColors(ref ambient) && ambient != null && ambient.Length >= 3)
                {
                    Shader.SetGlobalColor(IdAmbientSky, ambient[0]);
                    Shader.SetGlobalColor(IdAmbientEquator, ambient[1]);
                    Shader.SetGlobalColor(IdAmbientGround, ambient[2]);
                }
                else if (TrySampleAmbientColors(AmbientColorsScratch))
                {
                    Shader.SetGlobalColor(IdAmbientSky, AmbientColorsScratch[0]);
                    Shader.SetGlobalColor(IdAmbientEquator, AmbientColorsScratch[1]);
                    Shader.SetGlobalColor(IdAmbientGround, AmbientColorsScratch[2]);
                }

                _matDecalsActivePreRender++;
                return;
            }
            if (SuppressedDecalCams.Count == 0) UnsubscribeCameraHooks();
        }

        private static bool TrySampleAmbientColors(Color[] dst)
        {
            switch (RenderSettings.ambientMode)
            {
                case AmbientMode.Trilight:
                    dst[0] = RenderSettings.ambientSkyColor;
                    dst[1] = RenderSettings.ambientEquatorColor;
                    dst[2] = RenderSettings.ambientGroundColor;
                    return true;
                case AmbientMode.Flat:
                    Color sky = RenderSettings.ambientSkyColor;
                    dst[0] = sky;
                    dst[1] = sky;
                    dst[2] = sky;
                    return true;
                case AmbientMode.Skybox:
                    RenderSettings.ambientProbe.Evaluate(AmbientDirs, dst);
                    return true;
                default:
                    return false;
            }
        }

        // ------------------------------------------------------------------
        // 2) ScalableAO Deferred DepthNormals strip + SetLegacyCameraFlags cleanup
        // ------------------------------------------------------------------

        internal static void HandleSetLegacyCameraFlagsPrefix(
            PostProcessLayer layer,
            PostProcessRenderContext context,
            out SetLegacyFlagsState state)
        {
            _stripSaoDepthNormals = false;
            state = default(SetLegacyFlagsState);
            if (layer == null || context == null || context.camera == null)
                return;

            Camera cam = context.camera;
            bool hadDn = (cam.depthTextureMode & DepthTextureMode.DepthNormals) != 0;
            state.HadDepthNormalsBefore = hadDn;
            if (!hadDn) ClearDepthNormalsOwned(cam);

            if (!PerfFixes.IsOn(PerfFixes.BitGpuBoost))
                return;

            // Deferred HDR AmbientOnly SAO uses Passes 1 & 3 (_CameraGBufferTexture2 + _CameraDepthTexture), never DepthNormals.
            if (cam.actualRenderingPath == RenderingPath.DeferredShading && cam.allowHDR && LayerBundlesRef != null)
            {
                Dictionary<Type, PostProcessBundle> bundles = LayerBundlesRef(layer);
                PostProcessBundle aoBundle;
                if (bundles != null && bundles.TryGetValue(typeof(AmbientOcclusion), out aoBundle) && aoBundle != null)
                {
                    AmbientOcclusion ao = aoBundle.settings as AmbientOcclusion;
                    if (ao != null && ao.ambientOnly.value)
                    {
                        _stripSaoDepthNormals = true;
                        state.StripSao = true;
                    }
                }
            }
        }

        internal static void HandleScalableAOGetCameraFlagsPostfix(ref DepthTextureMode result)
        {
            if (_stripSaoDepthNormals && PerfFixes.IsOn(PerfFixes.BitGpuBoost) && (result & DepthTextureMode.DepthNormals) != 0)
            {
                result &= ~DepthTextureMode.DepthNormals;
                _saoDepthNormalsStripped++;
            }
        }

        internal static void HandleSetLegacyCameraFlagsPostfix(
            PostProcessLayer layer,
            PostProcessRenderContext context,
            SetLegacyFlagsState state)
        {
            _stripSaoDepthNormals = false;
            if (layer == null || context == null)
                return;

            Camera cam = context.camera;
            if (cam == null) return;

            bool hasDnNow = (cam.depthTextureMode & DepthTextureMode.DepthNormals) != 0;
            if (!state.HadDepthNormalsBefore && hasDnNow)
                MarkDepthNormalsOwned(cam);
            else if (!hasDnNow)
                ClearDepthNormalsOwned(cam);

            if (!PerfFixes.IsOn(PerfFixes.BitGpuBoost) || !hasDnNow)
                return;

            // Only clear DepthNormals when PPv2 or MaterialDecals caused the observed 0 -> 1 transition;
            // never clear a DepthNormals bit of foreign/unknown origin.
            if (!IsDepthNormalsOwned(cam))
                return;
            if (!state.StripSao && FindSuppressedDecalCamIndex(cam) < 0)
                return;
            if (cam.actualRenderingPath != RenderingPath.DeferredShading)
                return;
            if ((layer.cameraDepthFlags & DepthTextureMode.DepthNormals) != 0)
                return;
            if (HasActiveMaterialDecals() || UsesClassicDynamicDecals() || HasForeignDepthNormalsEffect(cam))
                return;

            cam.depthTextureMode &= ~DepthTextureMode.DepthNormals;
            ClearDepthNormalsOwned(cam);
            _staleDepthFlagsCleared++;
        }

        // ------------------------------------------------------------------
        // 3) GroundMarker UI point/spot light shadow disable
        // ------------------------------------------------------------------

        private static void RestoreMarkerLightShadows()
        {
            for (int i = 0; i < SavedMarkerLights.Count; i++)
            {
                SavedLightShadow entry = SavedMarkerLights[i];
                if (entry.Light) entry.Light.shadows = entry.Original;
            }
            SavedMarkerLights.Clear();
            SeenMarkerObjects.Clear();
        }

        internal static void HandleGroundMarkerSetVisualPostfix(GameObject instance)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGpuBoost))
            {
                if (SavedMarkerLights.Count > 0) RestoreMarkerLightShadows();
                return;
            }
            if (!instance) return;
            if (!SeenMarkerObjects.Add(instance.GetInstanceID())) return;
            if (instance.GetComponent<LevelLight>() != null) return;

            LightScratch.Clear();
            try
            {
                instance.GetComponentsInChildren(true, LightScratch);
                int count = LightScratch.Count;
                for (int i = 0; i < count; i++)
                {
                    Light light = LightScratch[i];
                    if (!light) continue;
                    if (light.type != LightType.Point && light.type != LightType.Spot) continue;
                    if (light.shadows == LightShadows.None) continue;
                    if (light.GetComponent<LevelLight>() != null || light.GetComponentInParent<LevelLight>() != null) continue;

                    SavedMarkerLights.Add(new SavedLightShadow { Light = light, Original = light.shadows });
                    light.shadows = LightShadows.None;
                    _markerLightsStripped++;
                }
            }
            finally
            {
                LightScratch.Clear();
            }
        }

        // ------------------------------------------------------------------
        // 4) DynamicDecals main-cam frustum cull + SingleTarget RT fix + warm-up
        // ------------------------------------------------------------------

        // Matches CameraData.VRCamera(Camera) predicate (CameraData.cs:112-123) plus cam.stereoEnabled.
        private static bool IsVrCamera(Camera cam)
        {
            if (!cam) return false;
            if (cam.stereoEnabled) return true;
            if (cam.cameraType == CameraType.SceneView || cam.cameraType == CameraType.Preview) return false;
            return XrSettingsEnabled != null && XrSettingsEnabled() && cam.stereoTargetEye != StereoTargetEyeMask.None;
        }

        // CameraData.UpdateRenderTextures checks maskBuffer == null even in SingleTarget mode (which only creates depthBuffer),
        // causing per-frame RT release/realloc when SingleTarget is active. Keep VR cameras and eye buffers on vanilla.
        internal static bool HandleUpdateRenderTextures(
            Camera cam,
            bool forceNewTextures,
            ShaderReplacement replacement,
            RenderTexture depthBuffer,
            RenderTexture depthEye)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGpuBoost) || replacement != ShaderReplacement.SingleTarget || forceNewTextures || !cam || IsVrCamera(cam) || depthEye != null)
                return true;
            if (depthBuffer != null && depthBuffer.IsCreated() && depthBuffer.width == cam.pixelWidth && depthBuffer.height == cam.pixelHeight)
            {
                _decalSingleTargetRtSaved++;
                return false;
            }
            return true;
        }

        internal static bool HandleCameraDataUpdateShaderReplacement(
            Camera source,
            DynamicDecals sys,
            ShaderReplacement replacement,
            out long startTicks,
            out bool wasWarmup)
        {
            startTicks = 0L;
            wasWarmup = false;

            if (!PerfFixes.IsOn(PerfFixes.BitGpuBoost) || !source || sys == null || DynamicDecalsProjectionsRef == null)
            {
                if (Diagnostics.SpikeThresholdMs > 0f && sys != null && sys.ShaderReplacement)
                    startTicks = Stopwatch.GetTimestamp();
                return true;
            }
            if (!sys.ShaderReplacement || IsVrCamera(source))
                return true;

            List<ProjectionData> projections = DynamicDecalsProjectionsRef(sys);
            if (projections == null || projections.Count == 0)
                return true;

            // Let one replacement pass execute per (camera, renderingPath, replacementMode) per scene so RenderWithShader
            // PSOs warm up before gameplay pans; cleared in Reset() for clean cold A/B runs.
            int sceneHandle = SceneManager.GetActiveScene().handle;
            if (sceneHandle != _decalWarmedSceneHandle)
            {
                WarmedDecalKeys.Clear();
                _decalWarmedSceneHandle = sceneHandle;
            }
            long warmKey = ((long)source.GetInstanceID() << 16)
                | (((long)(int)source.actualRenderingPath & 0xFF) << 8)
                | ((long)(int)replacement & 0xFF);
            if (WarmedDecalKeys.Add(warmKey))
            {
                _decalWarmups++;
                wasWarmup = true;
                if (Diagnostics.SpikeThresholdMs > 0f) startTicks = Stopwatch.GetTimestamp();
                return true;
            }

            GeometryUtility.CalculateFrustumPlanes(source, DecalFrustumPlanes);
            int cullingMask = source.cullingMask;

            int groupCount = projections.Count;
            for (int i = 0; i < groupCount; i++)
            {
                ProjectionData group = projections[i];
                if (group == null) continue;
                List<ProjectionRenderer> instances = group.instances;
                if (instances == null) continue;

                int instCount = instances.Count;
                for (int j = 0; j < instCount; j++)
                {
                    ProjectionRenderer pr = instances[j];
                    if (!pr) continue;
                    MeshRenderer mr = pr.Renderer;
                    if (!mr || !mr.enabled || !mr.gameObject.activeInHierarchy) continue;
                    if ((cullingMask & (1 << mr.gameObject.layer)) == 0) continue;

                    Bounds bounds = mr.bounds;
                    bounds.Expand(0.05f);
                    if (GeometryUtility.TestPlanesAABB(DecalFrustumPlanes, bounds))
                    {
                        _decalPassKept++;
                        if (Diagnostics.SpikeThresholdMs > 0f) startTicks = Stopwatch.GetTimestamp();
                        return true;
                    }
                }
            }

            _decalPassCulled++;
            return false;
        }

        internal static void HandleCameraDataUpdateShaderReplacementPostfix(Camera source, long startTicks, bool wasWarmup)
        {
            if (startTicks == 0L) return;
            float ms = (float)((Stopwatch.GetTimestamp() - startTicks) * 1000.0 / Stopwatch.Frequency);
            Diagnostics.RecordDecalReplace(ms, wasWarmup, source ? source.name : null);
        }

        internal static void HandleSetupReplacementCameraPostfix(Camera source, Camera target)
        {
            if (!source || !target) return;
            if (PerfFixes.IsOn(PerfFixes.BitGpuBoost) && !source.stereoEnabled && source.useOcclusionCulling)
            {
                target.useOcclusionCulling = true;
                _decalOccRestored++;
            }
        }

        // ------------------------------------------------------------------
        // 6) BloomRenderer unused top-mip up RT skip (BitSceneBoost)
        // ------------------------------------------------------------------

        internal static bool HandleBloomRender(PostProcessEffectRenderer<Bloom> renderer, PostProcessRenderContext context)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitSceneBoost) || !BloomReady || renderer == null || context == null)
                return true;
            Bloom s = renderer.settings;
            if (s == null) return true;

            CommandBuffer command = context.command;
            command.BeginSample("BloomPyramid");
            PropertySheet propertySheet = context.propertySheets.Get(context.resources.shaders.bloom);
            propertySheet.properties.SetTexture(IdAutoExposureTex, ContextAutoExposureTexRef(context));

            float anamorphic = Mathf.Clamp(s.anamorphicRatio.value, -1f, 1f);
            float anamorphicNeg = anamorphic < 0f ? -anamorphic : 0f;
            float anamorphicPos = anamorphic > 0f ? anamorphic : 0f;
            int tw = Mathf.FloorToInt(context.screenWidth / (2f - anamorphicNeg));
            int th = Mathf.FloorToInt(context.screenHeight / (2f - anamorphicPos));
            bool singlePassDoubleWide = context.stereoActive
                && context.stereoRenderingMode == PostProcessRenderContext.StereoRenderingMode.SinglePass
                && context.camera.stereoTargetEye == StereoTargetEyeMask.Both;
            int halfWidth = singlePassDoubleWide ? tw * 2 : tw;

            float logs = Mathf.Log(Mathf.Max(tw, th), 2f) + Mathf.Min(s.diffusion.value, 10f) - 10f;
            int logsFloor = Mathf.FloorToInt(logs);
            int iterations = Mathf.Clamp(logsFloor, 1, 16);
            float sampleScale = 0.5f + logs - logsFloor;
            propertySheet.properties.SetFloat(IdSampleScale, sampleScale);

            float lthresh = Mathf.GammaToLinearSpace(s.threshold.value);
            float knee = lthresh * s.softKnee.value + 1e-5f;
            propertySheet.properties.SetVector(IdThreshold, new Vector4(lthresh, lthresh - knee, knee * 2f, 0.25f / knee));
            propertySheet.properties.SetVector(IdParams, new Vector4(Mathf.GammaToLinearSpace(s.clamp.value), 0f, 0f, 0f));

            int qualityOffset = s.fastMode.value ? 1 : 0;
            bool skipTopUp = iterations > 1 || !context.IsDebugOverlayEnabled(DebugOverlay.BloomBuffer);
            RenderTargetIdentifier lastDown = context.source;
            for (int i = 0; i < iterations; i++)
            {
                int mipDown = BloomDownIds[i];
                int mipUp = BloomUpIds[i];
                int pass = i == 0 ? qualityOffset : 2 + qualityOffset;
                context.GetScreenSpaceTemporaryRT(command, mipDown, 0, context.sourceFormat, RenderTextureReadWrite.Default, FilterMode.Bilinear, halfWidth, th);
                if (!skipTopUp || i < iterations - 1)
                    context.GetScreenSpaceTemporaryRT(command, mipUp, 0, context.sourceFormat, RenderTextureReadWrite.Default, FilterMode.Bilinear, halfWidth, th);
                command.BlitFullscreenTriangle(lastDown, mipDown, propertySheet, pass);
                lastDown = mipDown;
                halfWidth = (singlePassDoubleWide && halfWidth / 2 % 2 > 0) ? (1 + halfWidth / 2) : (halfWidth / 2);
                halfWidth = Mathf.Max(halfWidth, 1);
                th = Mathf.Max(th / 2, 1);
            }

            int lastUp = BloomDownIds[iterations - 1];
            for (int i = iterations - 2; i >= 0; i--)
            {
                int lowMip = BloomDownIds[i];
                int mipUp = BloomUpIds[i];
                command.SetGlobalTexture(IdBloomTex, lowMip);
                command.BlitFullscreenTriangle(lastUp, mipUp, propertySheet, 4 + qualityOffset);
                lastUp = mipUp;
            }

            Color linearColor = s.color.value.linear;
            float intensity = RuntimeUtilities.Exp2(s.intensity.value / 10f) - 1f;
            Vector4 shaderSettings = new Vector4(sampleScale, intensity, s.dirtIntensity.value, iterations);

            if (context.IsDebugOverlayEnabled(DebugOverlay.BloomThreshold))
            {
                context.PushDebugOverlay(command, context.source, propertySheet, 6);
            }
            else if (context.IsDebugOverlayEnabled(DebugOverlay.BloomBuffer))
            {
                propertySheet.properties.SetVector(IdColorIntensity, new Vector4(linearColor.r, linearColor.g, linearColor.b, intensity));
                context.PushDebugOverlay(command, BloomUpIds[0], propertySheet, 7 + qualityOffset);
            }

            Texture dirtTexture = s.dirtTexture.value == null ? RuntimeUtilities.blackTexture : s.dirtTexture.value;
            float dirtRatio = (float)dirtTexture.width / dirtTexture.height;
            float screenRatio = (float)context.screenWidth / context.screenHeight;
            Vector4 dirtTileOffset = new Vector4(1f, 1f, 0f, 0f);
            if (dirtRatio > screenRatio)
            {
                dirtTileOffset.x = screenRatio / dirtRatio;
                dirtTileOffset.z = (1f - dirtTileOffset.x) * 0.5f;
            }
            else if (screenRatio > dirtRatio)
            {
                dirtTileOffset.y = dirtRatio / screenRatio;
                dirtTileOffset.w = (1f - dirtTileOffset.y) * 0.5f;
            }

            PropertySheet uberSheet = ContextUberSheetRef(context);
            if (s.fastMode.value)
                uberSheet.EnableKeyword("BLOOM_LOW");
            else
                uberSheet.EnableKeyword("BLOOM");
            uberSheet.properties.SetVector(IdBloomDirtTileOffset, dirtTileOffset);
            uberSheet.properties.SetVector(IdBloomSettings, shaderSettings);
            uberSheet.properties.SetColor(IdBloomColor, linearColor);
            uberSheet.properties.SetTexture(IdBloomDirtTex, dirtTexture);

            command.SetGlobalTexture(IdBloomTex, lastUp);
            for (int j = 0; j < iterations; j++)
            {
                if (BloomDownIds[j] != lastUp)
                    command.ReleaseTemporaryRT(BloomDownIds[j]);
                if ((!skipTopUp || j < iterations - 1) && BloomUpIds[j] != lastUp)
                    command.ReleaseTemporaryRT(BloomUpIds[j]);
            }

            command.EndSample("BloomPyramid");
            ContextBloomBufferIdRef(context) = lastUp;
            if (skipTopUp) _bloomTopUpSkips++;
            return false;
        }

        // ------------------------------------------------------------------
        // 5) SMAA intermediate RTs ARGBHalf -> ARGB32
        // ------------------------------------------------------------------

        internal static bool HandleSmaaRender(SubpixelMorphologicalAntialiasing inst, PostProcessRenderContext context)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGpuBoost) || inst == null || context == null)
                return true;
            if (context.sourceFormat == RenderTextureFormat.ARGB32)
                return true;

            PropertySheet propertySheet = context.propertySheets.Get(context.resources.shaders.subpixelMorphologicalAntialiasing);
            propertySheet.properties.SetTexture(IdAreaTex, context.resources.smaaLuts.area);
            propertySheet.properties.SetTexture(IdSearchTex, context.resources.smaaLuts.search);
            CommandBuffer command = context.command;
            bool allowDynRes = context.camera.allowDynamicResolution;
            int quality = (int)inst.quality;

            command.BeginSample("SubpixelMorphologicalAntialiasing");
            command.GetTemporaryRT(
                IdSmaaFlip, context.width, context.height, 0, FilterMode.Bilinear,
                RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear, 1,
                false, RenderTextureMemoryless.None, allowDynRes);
            command.GetTemporaryRT(
                IdSmaaFlop, context.width, context.height, 0, FilterMode.Bilinear,
                RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear, 1,
                false, RenderTextureMemoryless.None, allowDynRes);
            command.BlitFullscreenTriangle(context.source, IdSmaaFlip, propertySheet, quality, true);
            command.BlitFullscreenTriangle(IdSmaaFlip, IdSmaaFlop, propertySheet, 3 + quality);
            command.SetGlobalTexture(IdBlendTex, IdSmaaFlop);
            command.BlitFullscreenTriangle(context.source, context.destination, propertySheet, 6);
            command.ReleaseTemporaryRT(IdSmaaFlip);
            command.ReleaseTemporaryRT(IdSmaaFlop);
            command.EndSample("SubpixelMorphologicalAntialiasing");

            _smaaArgb32Hits++;
            return false;
        }
    }

    // ======================================================================
    // Harmony Patches — 1) MaterialDecalsCamera
    // ======================================================================

    [HarmonyPatch]
    internal static class MaterialDecalsCamera_Start_GpuBoost_Patch
    {
        static bool Prepare() => PerfGpuBoost.MaterialDecalsReady && PerfGpuBoost.MaterialDecalsStartMethod != null;
        static MethodBase TargetMethod() => PerfGpuBoost.MaterialDecalsStartMethod;

        static void Postfix(MaterialDecalsCamera __instance)
            => PerfGpuBoost.HandleMaterialDecalsStartPostfix(__instance);
    }

    [HarmonyPatch]
    internal static class MaterialDecalsCamera_OnRenderImage_GpuBoost_Patch
    {
        static bool Prepare() => PerfGpuBoost.MaterialDecalsReady && PerfGpuBoost.MaterialDecalsOnRenderImageMethod != null;
        static MethodBase TargetMethod() => PerfGpuBoost.MaterialDecalsOnRenderImageMethod;

        static bool Prefix(MaterialDecalsCamera __instance, out bool __state)
            => PerfGpuBoost.HandleMaterialDecalsOnRenderImagePrefix(__instance, out __state);

        static void Postfix(MaterialDecalsCamera __instance, bool __state)
            => PerfGpuBoost.HandleMaterialDecalsOnRenderImagePostfix(__instance, __state);
    }

    // ======================================================================
    // Harmony Patches — 2) ScalableAO + PostProcessLayer.SetLegacyCameraFlags
    // ======================================================================

    [HarmonyPatch]
    internal static class ScalableAO_GetCameraFlags_GpuBoost_Patch
    {
        static bool Prepare() => PerfGpuBoost.ScalableAOGetCameraFlagsMethod != null;
        static MethodBase TargetMethod() => PerfGpuBoost.ScalableAOGetCameraFlagsMethod;

        static void Postfix(ref DepthTextureMode __result)
            => PerfGpuBoost.HandleScalableAOGetCameraFlagsPostfix(ref __result);
    }

    [HarmonyPatch]
    internal static class PostProcessLayer_SetLegacyCameraFlags_GpuBoost_Patch
    {
        static bool Prepare() => PerfGpuBoost.SetLegacyCameraFlagsMethod != null;
        static MethodBase TargetMethod() => PerfGpuBoost.SetLegacyCameraFlagsMethod;

        static void Prefix(PostProcessLayer __instance, PostProcessRenderContext __0, out PerfGpuBoost.SetLegacyFlagsState __state)
            => PerfGpuBoost.HandleSetLegacyCameraFlagsPrefix(__instance, __0, out __state);

        static void Postfix(PostProcessLayer __instance, PostProcessRenderContext __0, PerfGpuBoost.SetLegacyFlagsState __state)
            => PerfGpuBoost.HandleSetLegacyCameraFlagsPostfix(__instance, __0, __state);
    }

    // ======================================================================
    // Harmony Patches — 3) GroundMarker UI Lights
    // ======================================================================

    [HarmonyPatch]
    internal static class GroundMarker_SetVisualObject_GpuBoost_Patch
    {
        static bool Prepare() => PerfGpuBoost.GroundMarkerSetVisualMethod != null;
        static MethodBase TargetMethod() => PerfGpuBoost.GroundMarkerSetVisualMethod;

        static void Postfix(GameObject __0)
            => PerfGpuBoost.HandleGroundMarkerSetVisualPostfix(__0);
    }

    // ======================================================================
    // Harmony Patches — 4) DynamicDecals / CameraData
    // ======================================================================

    [HarmonyPatch]
    internal static class CameraData_UpdateRenderTextures_GpuBoost_Patch
    {
        static bool Prepare() => PerfGpuBoost.CameraDataUpdateRenderTexturesMethod != null;
        static MethodBase TargetMethod() => PerfGpuBoost.CameraDataUpdateRenderTexturesMethod;

        static bool Prefix(Camera __0, bool __2, ShaderReplacement ___replacement, RenderTexture ___depthBuffer, RenderTexture ___depthEye)
            => PerfGpuBoost.HandleUpdateRenderTextures(__0, __2, ___replacement, ___depthBuffer, ___depthEye);
    }

    [HarmonyPatch]
    internal static class CameraData_UpdateShaderReplacement_GpuBoost_Patch
    {
        private struct ReplacementState
        {
            internal long StartTicks;
            internal bool WasWarmup;
        }

        static bool Prepare() => PerfGpuBoost.CameraDataUpdateShaderReplacementMethod != null;
        static MethodBase TargetMethod() => PerfGpuBoost.CameraDataUpdateShaderReplacementMethod;

        static bool Prefix(Camera __0, DynamicDecals __1, ShaderReplacement ___replacement, out ReplacementState __state)
        {
            bool run = PerfGpuBoost.HandleCameraDataUpdateShaderReplacement(__0, __1, ___replacement, out long startTicks, out bool wasWarmup);
            __state = new ReplacementState { StartTicks = startTicks, WasWarmup = wasWarmup };
            return run;
        }

        static void Postfix(Camera __0, ReplacementState __state)
            => PerfGpuBoost.HandleCameraDataUpdateShaderReplacementPostfix(__0, __state.StartTicks, __state.WasWarmup);
    }

    [HarmonyPatch]
    internal static class CameraData_SetupReplacementCamera_GpuBoost_Patch
    {
        static bool Prepare() => PerfGpuBoost.CameraDataSetupReplacementCameraMethod != null;
        static MethodBase TargetMethod() => PerfGpuBoost.CameraDataSetupReplacementCameraMethod;

        static void Postfix(Camera __0, Camera __1)
            => PerfGpuBoost.HandleSetupReplacementCameraPostfix(__0, __1);
    }

    // ======================================================================
    // Harmony Patches — 5) SMAA ARGBHalf -> ARGB32
    // ======================================================================

    [HarmonyPatch]
    internal static class SubpixelMorphologicalAntialiasing_Render_GpuBoost_Patch
    {
        static bool Prepare() => PerfGpuBoost.SmaaRenderMethod != null;
        static MethodBase TargetMethod() => PerfGpuBoost.SmaaRenderMethod;

        static bool Prefix(SubpixelMorphologicalAntialiasing __instance, PostProcessRenderContext __0)
            => PerfGpuBoost.HandleSmaaRender(__instance, __0);
    }

    // ======================================================================
    // Harmony Patches — 6) BloomRenderer unused top-mip up RT skip
    // ======================================================================

    [HarmonyPatch]
    internal static class BloomRenderer_Render_SceneBoost_Patch
    {
        static bool Prepare() => PerfGpuBoost.BloomReady;
        static MethodBase TargetMethod() => PerfGpuBoost.BloomRenderMethod;

        static bool Prefix(PostProcessEffectRenderer<Bloom> __instance, PostProcessRenderContext __0)
            => PerfGpuBoost.HandleBloomRender(__instance, __0);
    }
}
