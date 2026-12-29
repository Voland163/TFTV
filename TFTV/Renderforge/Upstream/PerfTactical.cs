// Renderforge 1.7.1.0 (9c8802f 2026-12-28) (c) 2026 Morgott, https://github.com/UberMorgott/PhoenixPoint-Mod-Renderforge
// CC BY-NC 4.0, see Renderforge/LICENSE. Changed for TFTV: namespace. Imported by script; don't edit here.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using Base.Cameras;
using Base.UI;
using Base.Utils;
using HarmonyLib;
using PhoenixPoint.Common.Entities.Characters;
using PhoenixPoint.Common.Utils;
using PhoenixPoint.Tactical;
using PhoenixPoint.Tactical.Cameras;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Entities.Weapons;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.View;
using PhoenixPoint.Tactical.View.ViewStates;
using UnityEngine;
using TacDestructable = PhoenixPoint.Tactical.Levels.Destruction.Destructable;

namespace TFTV.Renderforge
{
    /// <summary>Tactical perf patches (Wave B):
    /// #1 MapObstructions (deferred actors copy, skip unused cave/PB raycasts, pooled buffers/lists, stable scratch sort),
    /// #6 TacticalGroundMarkers dirty-set LateUpdate,
    /// #9 Fracture.VoronoiSplitGeometry exact-length int[2N] bucket + byte[N/3] tri mask + reused List&lt;int&gt;,
    /// #12a UIStateFreeCam.GetVerticalFOVNeededForActor LINQ-free single pass.</summary>
    internal static class PerfTactical
    {
        private static readonly Type _uiStateCharSelectedType =
            AccessTools.TypeByName("PhoenixPoint.Tactical.View.ViewStates.UIStateCharacterSelected");

        // ---------------------------------------------------------------------
        // Stats (verified live via PerfStatus)
        // ---------------------------------------------------------------------
        private static int _moTicks;
        private static int _moCaveRaycastSkipped;
        private static int _moFadeoutCalls;
        private static int _moOverlapSkipped;
        private static int _moHideFloorsCalls;
        private static int _markerLateUpdatesOptimized;
        private static int _fractureCalls;
        private static int _fractureTriBufHits;
        private static int _fractureMaskPoolHits;
        private static int _freeAimFovCalls;

        internal static void Reset()
        {
            // #1 MapObstructions scratch & caches
            _buildingFadeCache.Clear();
            _actorsScratch.Clear();
            _fadersScratch.Clear();
            _toShowScratch.Clear();
            ReleaseVizDict();
            _boxSetPool.Clear();
            _vizBoxesScratch.Clear();
            _vizGroupBoxesTmp.Clear();
            Array.Clear(_overlapBuf, 0, _overlapBuf.Length);
            _destructRenderersScratch.Clear();
            _hitCollidersScratch.Clear();
            _hitBuildingsScratch.Clear();
            _sortedHitsScratch.Clear();
            Array.Clear(_raycastBuf1, 0, _raycastBuf1.Length);
            Array.Clear(_raycastBuf2, 0, _raycastBuf2.Length);
            _cachedMoForMap = null;
            _cachedMoMap = null;
            _inMapObstructionsTick = false;

            // #6 TacticalGroundMarkers dirty table
            _markerStates = new ConditionalWeakTable<TacticalGroundMarkers, MarkerDirtyState>();

            // #9 Fracture pools
            _fractureResult.Clear();
            _fractureTriList.Clear();
            _fractureTriBuf = Array.Empty<int>();
            _fractureMaskPool.Clear();
            _fractureMasksInUse.Clear();
            ReleaseFractureSiteMap();
            _fractureFilterDictPool.Clear();
            _fractureChunkPool.Clear();
            _inFracture = false;
        }

        internal static void AppendStats(StringBuilder sb)
        {
            sb.Append(" moTick=").Append(_moTicks)
              .Append(" moCaveSkip=").Append(_moCaveRaycastSkipped)
              .Append(" moFade=").Append(_moFadeoutCalls)
              .Append(" moOverlapSkip=").Append(_moOverlapSkipped)
              .Append(" moFloors=").Append(_moHideFloorsCalls)
              .Append(" markerLate=").Append(_markerLateUpdatesOptimized)
              .Append(" fracCalls=").Append(_fractureCalls)
              .Append(" fracBufHit=").Append(_fractureTriBufHits)
              .Append(" fracMaskHit=").Append(_fractureMaskPoolHits)
              .Append(" freeAimFov=").Append(_freeAimFovCalls);
        }

        // =====================================================================
        // #1 MapObstructions (MapObstructions.cs:289-304, 389-415, 622-667, 1841-1915, 2137-2258)
        // =====================================================================
        private delegate bool TriggerUpdateFn(MapObstructions inst, out bool verticalChange);
        private delegate bool GetNamedLevelFn(Transform building, ObstructFader elementFader, out int parsedLevel, out Transform levelGroup);
        private delegate bool IsAboveParamFn(MapObstructions inst, Renderer r, float floorY, out float distToFloor);
        private delegate bool GetFaderFn(Component c, out ObstructFader of);
        private delegate bool GetFaderFromRendererCacheFn(int r, out ObstructFader of);
        private delegate bool GetBuildingFn(MapObstructions inst, ObstructFader of, out Transform building, bool triggerVizGroupUpdate);

        private struct IndexedHit
        {
            internal RaycastHit Hit;
            internal int Index;
        }

        private static readonly Comparison<IndexedHit> HitDistanceComparison = CompareIndexedHits;

        private static int CompareIndexedHits(IndexedHit x, IndexedHit y)
        {
            int cmp = x.Hit.distance.CompareTo(y.Hit.distance);
            return cmp != 0 ? cmp : x.Index.CompareTo(y.Index);
        }

        private static bool _moInitDone;
        private static bool _moReady;

        private static AccessTools.FieldRef<MapObstructions, CameraManager> _moCameraRef;
        private static AccessTools.FieldRef<MapObstructions, Transform[]> _moAllBuildingsRef;
        private static AccessTools.FieldRef<MapObstructions, Transform[]> _moAllFakeParcelsRef;
        private static AccessTools.FieldRef<MapObstructions, GameObject> _moAlienFogCeilingRef;
        private static AccessTools.FieldRef<MapObstructions, bool> _moIsCaveRef;
        private static AccessTools.FieldRef<MapObstructions, bool> _moIsPhoenixBaseRef;
        private static AccessTools.FieldRef<MapObstructions, bool> _moLastHiddenWallsRef;
        private static AccessTools.FieldRef<MapObstructions, HashSet<ObstructFader>> _moHiddenFadersRef;

        private static Action<MapObstructions, IEnumerable<TacticalActorBase>> _moTryHideZonesInFirstPerson;
        private static Action<MapObstructions> _moUpdateDirtyBuildings;
        private static Action<MapObstructions> _moRevealAllInstant;
        private static TriggerUpdateFn _moTriggerUpdate;
        private static Action<MapObstructions> _moDisableSobelCam;
        private static Action<MapObstructions> _moEnableAndUpdateSobelCam;
        private static Func<MapObstructions, Vector3, Vector3, RaycastHit[]> _moGetAllToward;
        private static Action<MapObstructions, IEnumerable<Collider>, HashSet<Transform>> _moGetBuildingsFromHits;
        private static Action<MapObstructions, List<TacticalActorBase>, float> _moHideActorsOnUpperFloors;
        private static Action<MapObstructions, ObstructFader> _moShowObstruct;
        private static Func<MapObstructions, ObstructFader, bool, bool, bool> _moHideObstruct;
        private static Func<MapObstructions, Transform, LevelGroupFade> _moParseGroupFade;
        private static Func<MapObstructions, Transform, Renderer, LevelGroupFade> _moGetLevelFade;
        private static GetNamedLevelFn _moGetNamedLevelAndLevelGroupCached;
        private static IsAboveParamFn _moIsAboveParam;
        private static GetFaderFn _moGetFaderFromComponentSlow;
        private static GetFaderFromRendererCacheFn _moGetFaderFromRendererCache;
        private static Func<Renderer, ObstructFader, bool> _moIsHideableTree;
        private static Func<MapObstructions, ObstructFader, float, bool> _moHideSingleObstructOnTargetFloor;
        private static Func<MapObstructions, GameObject, Renderer, bool> _moCanBeIncludedInVizGroup;
        private static Func<MapObstructions, Renderer, ObstructFader, float, bool> _moIsOnOrAboveVisibleFloor;
        private static GetBuildingFn _moGetBuildingFromChildCached;

        private static readonly Dictionary<Transform, LevelGroupFade> _buildingFadeCache = new Dictionary<Transform, LevelGroupFade>(32);
        private static readonly List<TacticalActorBase> _actorsScratch = new List<TacticalActorBase>(64);
        private static readonly List<ObstructFader> _fadersScratch = new List<ObstructFader>(128);
        private static readonly List<ObstructFader> _toShowScratch = new List<ObstructFader>(64);
        private static readonly Dictionary<Transform, HashSet<BoxCollider>> _vizDict = new Dictionary<Transform, HashSet<BoxCollider>>(16);
        private static readonly Stack<HashSet<BoxCollider>> _boxSetPool = new Stack<HashSet<BoxCollider>>(16);
        private static readonly List<BoxCollider> _vizBoxesScratch = new List<BoxCollider>(16);
        private static readonly List<BoxCollider> _vizGroupBoxesTmp = new List<BoxCollider>(16);
        private static readonly Collider[] _overlapBuf = new Collider[512];
        private static readonly List<Renderer> _destructRenderersScratch = new List<Renderer>(16);
        private static readonly HashSet<Collider> _hitCollidersScratch = new HashSet<Collider>();
        private static readonly HashSet<Transform> _hitBuildingsScratch = new HashSet<Transform>();
        private static readonly List<IndexedHit> _sortedHitsScratch = new List<IndexedHit>(64);
        private static RaycastHit[] _raycastBuf1 = new RaycastHit[128];
        private static RaycastHit[] _raycastBuf2 = new RaycastHit[128];
        private static MapObstructions _cachedMoForMap;
        private static TacticalMap _cachedMoMap;
        private static bool _inMapObstructionsTick;

        private static T BindDelegate<T>(MethodInfo mi) where T : class
        {
            return mi != null ? Delegate.CreateDelegate(typeof(T), mi, false) as T : null;
        }

        private static AccessTools.FieldRef<TObj, TField> BindFieldRef<TObj, TField>(string name)
        {
            FieldInfo fi = AccessTools.Field(typeof(TObj), name);
            if (fi == null || fi.FieldType != typeof(TField))
                return null;
            return AccessTools.FieldRefAccess<TObj, TField>(fi);
        }

        internal static bool InitMapObstructionsBridge()
        {
            if (_moInitDone)
                return _moReady;
            _moInitDone = true;

            Type t = typeof(MapObstructions);
            if (AccessTools.Method(t, nameof(MapObstructions.Tick), new[]
            {
                typeof(int), typeof(float), typeof(IEnumerable<TacticalActorBase>), typeof(TacticalFaction), typeof(IState<TacticalViewContext>)
            }) == null)
                return false;

            _moCameraRef = BindFieldRef<MapObstructions, CameraManager>("_camera");
            _moAllBuildingsRef = BindFieldRef<MapObstructions, Transform[]>("_allBuildings");
            _moAllFakeParcelsRef = BindFieldRef<MapObstructions, Transform[]>("_allFakeParcels");
            _moAlienFogCeilingRef = BindFieldRef<MapObstructions, GameObject>("_alienFogCeiling");
            _moIsCaveRef = BindFieldRef<MapObstructions, bool>("_isCave");
            _moIsPhoenixBaseRef = BindFieldRef<MapObstructions, bool>("_isPhoenixBase");
            _moLastHiddenWallsRef = BindFieldRef<MapObstructions, bool>("_lastHiddenWalls");
            _moHiddenFadersRef = BindFieldRef<MapObstructions, HashSet<ObstructFader>>("_hiddenFaders");

            _moTryHideZonesInFirstPerson = BindDelegate<Action<MapObstructions, IEnumerable<TacticalActorBase>>>(
                AccessTools.Method(t, "TryHideZonesInFirstPerson", new[] { typeof(IEnumerable<TacticalActorBase>) }));
            _moUpdateDirtyBuildings = BindDelegate<Action<MapObstructions>>(
                AccessTools.Method(t, "UpdateDirtyBuildings", Type.EmptyTypes));
            _moRevealAllInstant = BindDelegate<Action<MapObstructions>>(
                AccessTools.Method(t, "RevealAllInstant", Type.EmptyTypes));
            _moTriggerUpdate = BindDelegate<TriggerUpdateFn>(
                AccessTools.Method(t, "TriggerUpdate", new[] { typeof(bool).MakeByRefType() }));
            _moDisableSobelCam = BindDelegate<Action<MapObstructions>>(
                AccessTools.Method(t, "DisableSobelCam", Type.EmptyTypes));
            _moEnableAndUpdateSobelCam = BindDelegate<Action<MapObstructions>>(
                AccessTools.Method(t, "EnableAndUpdateSobelCam", Type.EmptyTypes));
            _moGetAllToward = BindDelegate<Func<MapObstructions, Vector3, Vector3, RaycastHit[]>>(
                AccessTools.Method(t, "GetAllToward", new[] { typeof(Vector3), typeof(Vector3) }));
            _moGetBuildingsFromHits = BindDelegate<Action<MapObstructions, IEnumerable<Collider>, HashSet<Transform>>>(
                AccessTools.Method(t, "GetBuildingsFromHits", new[] { typeof(IEnumerable<Collider>), typeof(HashSet<Transform>) }));
            _moHideActorsOnUpperFloors = BindDelegate<Action<MapObstructions, List<TacticalActorBase>, float>>(
                AccessTools.Method(t, "HideActorsOnUpperFloors", new[] { typeof(List<TacticalActorBase>), typeof(float) }));
            _moShowObstruct = BindDelegate<Action<MapObstructions, ObstructFader>>(
                AccessTools.Method(t, "ShowObstruct", new[] { typeof(ObstructFader) }));
            _moHideObstruct = BindDelegate<Func<MapObstructions, ObstructFader, bool, bool, bool>>(
                AccessTools.Method(t, "HideObstruct", new[] { typeof(ObstructFader), typeof(bool), typeof(bool) }));
            _moParseGroupFade = BindDelegate<Func<MapObstructions, Transform, LevelGroupFade>>(
                AccessTools.Method(t, "ParseGroupFade", new[] { typeof(Transform) }));
            _moGetLevelFade = BindDelegate<Func<MapObstructions, Transform, Renderer, LevelGroupFade>>(
                AccessTools.Method(t, "GetLevelFade", new[] { typeof(Transform), typeof(Renderer) }));
            _moGetNamedLevelAndLevelGroupCached = BindDelegate<GetNamedLevelFn>(
                AccessTools.Method(t, "GetNamedLevelAndLevelGroupCached", new[]
                {
                    typeof(Transform), typeof(ObstructFader), typeof(int).MakeByRefType(), typeof(Transform).MakeByRefType()
                }));
            _moIsAboveParam = BindDelegate<IsAboveParamFn>(
                AccessTools.Method(t, "IsAboveParam", new[] { typeof(Renderer), typeof(float), typeof(float).MakeByRefType() }));
            _moGetFaderFromComponentSlow = BindDelegate<GetFaderFn>(
                AccessTools.Method(t, "GetFaderFromComponentSlow", new[] { typeof(Component), typeof(ObstructFader).MakeByRefType() }));
            _moGetFaderFromRendererCache = BindDelegate<GetFaderFromRendererCacheFn>(
                AccessTools.Method(t, "GetFaderFromRendererCache", new[] { typeof(int), typeof(ObstructFader).MakeByRefType() }));
            _moIsHideableTree = BindDelegate<Func<Renderer, ObstructFader, bool>>(
                AccessTools.Method(t, "IsHideableTree", new[] { typeof(Renderer), typeof(ObstructFader) }));
            _moHideSingleObstructOnTargetFloor = BindDelegate<Func<MapObstructions, ObstructFader, float, bool>>(
                AccessTools.Method(t, "HideSingleObstructOnTargetFloor", new[] { typeof(ObstructFader), typeof(float) }));
            _moCanBeIncludedInVizGroup = BindDelegate<Func<MapObstructions, GameObject, Renderer, bool>>(
                AccessTools.Method(t, "CanBeIncludedInVizGroup", new[] { typeof(GameObject), typeof(Renderer) }));
            _moIsOnOrAboveVisibleFloor = BindDelegate<Func<MapObstructions, Renderer, ObstructFader, float, bool>>(
                AccessTools.Method(t, "IsOnOrAboveVisibleFloor", new[] { typeof(Renderer), typeof(ObstructFader), typeof(float) }));
            _moGetBuildingFromChildCached = BindDelegate<GetBuildingFn>(
                AccessTools.Method(t, "GetBuildingFromChildCached", new[] { typeof(ObstructFader), typeof(Transform).MakeByRefType(), typeof(bool) }));

            _moReady = _moCameraRef != null
                && _moAllBuildingsRef != null
                && _moAllFakeParcelsRef != null
                && _moAlienFogCeilingRef != null
                && _moIsCaveRef != null
                && _moIsPhoenixBaseRef != null
                && _moLastHiddenWallsRef != null
                && _moHiddenFadersRef != null
                && _moTryHideZonesInFirstPerson != null
                && _moUpdateDirtyBuildings != null
                && _moRevealAllInstant != null
                && _moTriggerUpdate != null
                && _moDisableSobelCam != null
                && _moEnableAndUpdateSobelCam != null
                && _moGetAllToward != null
                && _moGetBuildingsFromHits != null
                && _moHideActorsOnUpperFloors != null
                && _moShowObstruct != null
                && _moHideObstruct != null
                && _moParseGroupFade != null
                && _moGetLevelFade != null
                && _moGetNamedLevelAndLevelGroupCached != null
                && _moIsAboveParam != null
                && _moGetFaderFromComponentSlow != null
                && _moIsHideableTree != null
                && _moHideSingleObstructOnTargetFloor != null
                && _moCanBeIncludedInVizGroup != null
                && _moIsOnOrAboveVisibleFloor != null
                && _moGetBuildingFromChildCached != null;

            return _moReady;
        }

        internal static bool MapObstructionsTickPrefix(
            MapObstructions inst,
            int explosionChunks,
            IEnumerable<TacticalActorBase> actors,
            TacticalFaction currentFaction,
            IState<TacticalViewContext> currentState)
        {
            if (!_moReady || !PerfFixes.IsOn(PerfFixes.BitMapObstructions) || _inMapObstructionsTick)
                return true;

            _inMapObstructionsTick = true;
            _moTicks++;
            try
            {
                // Avoid actors.ToList() until HideActorsOnUpperFloors actually runs.
                _moTryHideZonesInFirstPerson(inst, actors);
                if (explosionChunks == 0)
                    _moUpdateDirtyBuildings(inst);

                CameraManager camMgr = _moCameraRef(inst);
                GameObject fogCeiling = _moAlienFogCeilingRef(inst);
                if (!(camMgr.CurrentBehavior is PlanarScrollCamera))
                {
                    _moRevealAllInstant(inst);
                    if (fogCeiling)
                    {
                        Renderer fogRend = fogCeiling.GetComponentInChildren<Renderer>();
                        fogCeiling.SetActive(fogRend.bounds.min.y < camMgr.transform.position.y);
                    }
                    return false;
                }

                if (fogCeiling != null)
                    fogCeiling.SetActive(false);

                bool verticalChange;
                if (!_moTriggerUpdate(inst, out verticalChange))
                    return false;

                bool isPhoenixBase = _moIsPhoenixBaseRef(inst);
                bool noVizPhoenixBase = isPhoenixBase && !MapObstructions.EnableVizGroupsInPhoenixBases;
                if (noVizPhoenixBase)
                    _moDisableSobelCam(inst);
                else
                    _moEnableAndUpdateSobelCam(inst);

                float floorY = camMgr.FinalTarget.y;
                HashSet<ObstructFader> hiddenFaders = _moHiddenFadersRef(inst);

                if (_moIsCaveRef(inst) || noVizPhoenixBase)
                {
                    // Vanilla runs 1-2 Physics.RaycastAll calls here whose results are completely unused.
                    _moCaveRaycastSkipped++;
                    if (verticalChange)
                    {
                        Transform[] allBuildings = _moAllBuildingsRef(inst);
                        if (allBuildings != null)
                        {
                            for (int i = 0; i < allBuildings.Length; i++)
                                HideUpperFloorsFast(inst, floorY, allBuildings[i]);
                        }
                        if (isPhoenixBase)
                        {
                            Transform[] fakeParcels = _moAllFakeParcelsRef(inst);
                            if (fakeParcels != null)
                            {
                                for (int i = 0; i < fakeParcels.Length; i++)
                                    HideUpperFloorsFast(inst, floorY, fakeParcels[i]);
                            }
                        }
                        HideActorsFast(inst, actors, floorY);
                        ShowAllNotHiddenThisFrameFast(inst, hiddenFaders);
                    }
                }
                else
                {
                    Vector3 eye = camMgr.Camera.transform.position;
                    RaycastHit[] array;
                    RaycastHit[] array2;
                    int count1;
                    int count2;
                    if (currentFaction.IsControlledByPlayer
                        && currentState != null
                        && _uiStateCharSelectedType != null
                        && _uiStateCharSelectedType.IsInstanceOfType(currentState)
                        && (camMgr.CenterWorldPos - camMgr.CursorWorldPos).sqrMagnitude > 0.0001f)
                    {
                        array2 = GetAllTowardFast(inst, eye, camMgr.CursorWorldPos, ref _raycastBuf2, out count2);
                        if (MapObstructions.HideWallsAtCenter)
                        {
                            array = GetAllTowardFast(inst, eye, camMgr.CenterWorldPos, ref _raycastBuf1, out count1);
                        }
                        else
                        {
                            array = array2;
                            count1 = count2;
                        }
                    }
                    else
                    {
                        array2 = array = GetAllTowardFast(inst, eye, camMgr.CenterWorldPos, ref _raycastBuf1, out count1);
                        count2 = count1;
                    }

                    bool anyWallsHidden = false;
                    if (!MapObstructions.SkipWallsHiding && currentFaction.IsControlledByPlayer)
                    {
                        if (FadeoutWallsForHitsFast(inst, camMgr.Camera, array, count1, floorY))
                            anyWallsHidden = true;
                        if (!ReferenceEquals(array, array2) && FadeoutWallsForHitsFast(inst, camMgr.Camera, array2, count2, floorY))
                            anyWallsHidden = true;
                    }

                    ref bool lastHiddenWalls = ref _moLastHiddenWallsRef(inst);
                    if (lastHiddenWalls != anyWallsHidden || anyWallsHidden || verticalChange)
                    {
                        lastHiddenWalls = anyWallsHidden;
                        if (MapObstructions.HideAllFloors || isPhoenixBase)
                        {
                            Transform[] allBuildings = _moAllBuildingsRef(inst);
                            if (allBuildings != null)
                            {
                                for (int i = 0; i < allBuildings.Length; i++)
                                    HideUpperFloorsFast(inst, floorY, allBuildings[i]);
                            }
                        }
                        else
                        {
                            _hitCollidersScratch.Clear();
                            _hitBuildingsScratch.Clear();
                            try
                            {
                                for (int i = 0; i < count1; i++)
                                    _hitCollidersScratch.Add(array[i].collider);
                                if (!ReferenceEquals(array, array2))
                                {
                                    for (int i = 0; i < count2; i++)
                                        _hitCollidersScratch.Add(array2[i].collider);
                                }
                                GetBuildingsFromHitsFast(inst, _hitCollidersScratch, _hitBuildingsScratch);
                                foreach (Transform b in _hitBuildingsScratch)
                                    HideUpperFloorsFast(inst, floorY, b);
                            }
                            finally
                            {
                                _hitCollidersScratch.Clear();
                                _hitBuildingsScratch.Clear();
                            }
                        }

                        HideActorsFast(inst, actors, floorY);
                        ShowAllNotHiddenThisFrameFast(inst, hiddenFaders);
                    }
                }

                foreach (ObstructFader hiddenFader in hiddenFaders)
                    hiddenFader.IsHiddenThisFrameCache = false;

                return false;
            }
            finally
            {
                _inMapObstructionsTick = false;
            }
        }

        private static RaycastHit[] GetAllTowardFast(MapObstructions inst, Vector3 eye, Vector3 lookat, ref RaycastHit[] buf, out int count)
        {
            if (!ReferenceEquals(inst, _cachedMoForMap) || !_cachedMoMap)
            {
                _cachedMoForMap = inst;
                _cachedMoMap = inst.GetComponent<TacticalMap>();
            }
            if (!_cachedMoMap)
            {
                RaycastHit[] fallback = _moGetAllToward(inst, eye, lookat);
                count = fallback != null ? fallback.Length : 0;
                return fallback;
            }

            Bounds bounds = _cachedMoMap.Bounds;
            bounds.Expand(-0.5f);
            lookat = new Vector3(
                Mathf.Clamp(lookat.x, bounds.min.x, bounds.max.x),
                lookat.y,
                Mathf.Clamp(lookat.z, bounds.min.z, bounds.max.z));
            Vector3 dir = (lookat - eye).normalized;
            int mask = UnityLayers.BlockingAll | UnityLayers.SeeThroughPass;
            count = Physics.RaycastNonAlloc(eye, dir, buf, 60f, mask, QueryTriggerInteraction.Collide);
            if (count >= buf.Length)
            {
                // Buffer filled: grow for subsequent calls and fall back to RaycastAll once so no hits are truncated.
                int newLen = buf.Length < 1024 ? buf.Length * 2 : buf.Length + 256;
                buf = new RaycastHit[newLen];
                RaycastHit[] full = Physics.RaycastAll(eye, dir, 60f, mask, QueryTriggerInteraction.Collide);
                count = full.Length;
                return full;
            }
            return buf;
        }

        private static void GetBuildingsFromHitsFast(MapObstructions inst, HashSet<Collider> colliders, HashSet<Transform> ioBuildings)
        {
            if (_moGetFaderFromRendererCache == null)
            {
                _moGetBuildingsFromHits(inst, colliders, ioBuildings);
                return;
            }
            foreach (Collider collider in colliders)
            {
                Renderer r;
                ObstructFader of;
                Transform building;
                if (MapObstructions.GetValidRenderer(collider, out r)
                    && _moGetFaderFromRendererCache(r.GetHashCode(), out of)
                    && _moGetBuildingFromChildCached(inst, of, out building, true))
                {
                    ioBuildings.Add(building);
                }
            }
        }

        private static void HideActorsFast(MapObstructions inst, IEnumerable<TacticalActorBase> actors, float floorY)
        {
            if (actors == null)
                return;
            _actorsScratch.Clear();
            try
            {
                if (actors is List<TacticalActorBase> list)
                {
                    int n = list.Count;
                    for (int i = 0; i < n; i++)
                        _actorsScratch.Add(list[i]);
                }
                else if (actors is IList<TacticalActorBase> ilist)
                {
                    int n = ilist.Count;
                    for (int i = 0; i < n; i++)
                        _actorsScratch.Add(ilist[i]);
                }
                else if (actors is HashSet<TacticalActorBase> set)
                {
                    foreach (TacticalActorBase actor in set)
                        _actorsScratch.Add(actor);
                }
                else
                {
                    foreach (TacticalActorBase actor in actors)
                        _actorsScratch.Add(actor);
                }
                _moHideActorsOnUpperFloors(inst, _actorsScratch, floorY);
            }
            finally
            {
                _actorsScratch.Clear();
            }
        }

        private static void ShowAllNotHiddenThisFrameFast(MapObstructions inst, HashSet<ObstructFader> hiddenFaders)
        {
            _toShowScratch.Clear();
            try
            {
                foreach (ObstructFader fader in hiddenFaders)
                {
                    if (!fader.IsHiddenThisFrameCache)
                    {
                        _moShowObstruct(inst, fader);
                        _toShowScratch.Add(fader);
                    }
                }
                for (int i = 0; i < _toShowScratch.Count; i++)
                    hiddenFaders.Remove(_toShowScratch[i]);
            }
            finally
            {
                _toShowScratch.Clear();
            }
        }

        private static void HideUpperFloorsFast(MapObstructions inst, float floorY, Transform building)
        {
            _moHideFloorsCalls++;
            LevelGroupFade levelGroupFade;
            if (MapObstructions.BuildingTranslucent == 0)
            {
                if (!_buildingFadeCache.TryGetValue(building, out levelGroupFade))
                {
                    levelGroupFade = _moParseGroupFade(inst, building);
                    _buildingFadeCache[building] = levelGroupFade;
                }
            }
            else
            {
                levelGroupFade = MapObstructions.BuildingTranslucent != 1
                    ? LevelGroupFade.Always
                    : LevelGroupFade.OnlyWhenImmediatelyAbove;
            }

            int visibleLevel = (int)(floorY / 2.4f + 0.5f);
            _fadersScratch.Clear();
            try
            {
                building.GetComponentsInChildren<ObstructFader>(false, _fadersScratch);
                for (int i = 0; i < _fadersScratch.Count; i++)
                {
                    ObstructFader obstructFader = _fadersScratch[i];
                    Renderer myRenderer = obstructFader.MyRenderer;
                    if (myRenderer.gameObject.CompareTag("Decoration"))
                        continue;

                    int parsedLevel;
                    Transform levelGroup;
                    if (!_moGetNamedLevelAndLevelGroupCached(building, obstructFader, out parsedLevel, out levelGroup))
                    {
                        float distToFloor;
                        if (_moIsAboveParam(inst, myRenderer, floorY, out distToFloor))
                        {
                            bool translucent = levelGroupFade != LevelGroupFade.None
                                && (levelGroupFade == LevelGroupFade.Always || distToFloor < 2.5f);
                            _moHideObstruct(inst, obstructFader, false, !translucent);
                        }
                    }
                    else if (parsedLevel > visibleLevel)
                    {
                        bool translucent = levelGroupFade == LevelGroupFade.Always
                            || (levelGroupFade == LevelGroupFade.OnlyWhenImmediatelyAbove && parsedLevel == visibleLevel + 1);
                        if (!translucent && parsedLevel == visibleLevel + 1)
                        {
                            LevelGroupFade elemFade = _moGetLevelFade(inst, building, myRenderer);
                            translucent = elemFade == LevelGroupFade.Always
                                || (elemFade == LevelGroupFade.OnlyWhenImmediatelyAbove && parsedLevel == visibleLevel + 1);
                        }
                        bool skipFadedShader = MapObstructions.BuildingTranslucent >= 3 || !translucent;
                        _moHideObstruct(inst, obstructFader, false, skipFadedShader);
                    }
                }
            }
            finally
            {
                _fadersScratch.Clear();
            }
        }

        private static bool CollectVIZBoxesFromFader(Camera cam, ObstructFader fader, List<BoxCollider> dst, bool considerNormals)
        {
            dst.Clear();
            if (fader.Fake || !fader.IsInAVizGroup())
                return false;

            List<VizGroup> groups = fader.VizGroups;
            int count = groups.Count;
            bool hasForward = false;
            Vector3 forward = default(Vector3);
            for (int i = 0; i < count; i++)
            {
                VizGroup vizGroup = groups[i];
                if (considerNormals && vizGroup.Normal.sqrMagnitude > 0.1f)
                {
                    if (!hasForward)
                    {
                        forward = cam.transform.forward;
                        hasForward = true;
                    }
                    Vector3 rhs = vizGroup.Transform.InverseTransformVector(forward);
                    if (Vector3.Dot(vizGroup.Normal, rhs) <= 0f)
                        continue;
                }
                _vizGroupBoxesTmp.Clear();
                vizGroup.Transform.GetComponentsInChildren<BoxCollider>(false, _vizGroupBoxesTmp);
                for (int b = 0; b < _vizGroupBoxesTmp.Count; b++)
                    dst.Add(_vizGroupBoxesTmp[b]);
            }
            _vizGroupBoxesTmp.Clear();
            return dst.Count != 0;
        }

        private static void ReleaseVizDict()
        {
            foreach (KeyValuePair<Transform, HashSet<BoxCollider>> kv in _vizDict)
            {
                kv.Value.Clear();
                if (_boxSetPool.Count < 32)
                    _boxSetPool.Push(kv.Value);
            }
            _vizDict.Clear();
        }

        private static bool FadeoutWallsForHitsFast(MapObstructions inst, Camera cam, RaycastHit[] hits, int hitCount, float floorY)
        {
            _moFadeoutCalls++;
            if (hits == null || hitCount <= 0)
            {
                _moOverlapSkipped++;
                return false;
            }

            bool result = false;
            _sortedHitsScratch.Clear();
            try
            {
                for (int i = 0; i < hitCount; i++)
                    _sortedHitsScratch.Add(new IndexedHit { Hit = hits[i], Index = i });
                if (hitCount > 1)
                    _sortedHitsScratch.Sort(HitDistanceComparison);

                for (int i = 0; i < hitCount; i++)
                {
                    RaycastHit hit = _sortedHitsScratch[i].Hit;
                    Renderer r;
                    if (!MapObstructions.GetValidRenderer(hit.collider, out r))
                        continue;

                    ObstructFader of;
                    if (_moGetFaderFromComponentSlow(r, out of) && _moIsHideableTree(r, of))
                    {
                        if (_moHideSingleObstructOnTargetFloor(inst, of, floorY))
                            result = true;
                        continue;
                    }

                    bool isHidden = (bool)of && of.IsHidden();
                    if (!_moCanBeIncludedInVizGroup(inst, hit.collider.gameObject, r) && !isHidden)
                        break;

                    if ((bool)of
                        && _moIsOnOrAboveVisibleFloor(inst, r, of, floorY)
                        && CollectVIZBoxesFromFader(cam, of, _vizBoxesScratch, true))
                    {
                        Transform building = of.Building;
                        HashSet<BoxCollider> set;
                        if (!_vizDict.TryGetValue(building, out set))
                        {
                            set = _boxSetPool.Count > 0 ? _boxSetPool.Pop() : new HashSet<BoxCollider>();
                            _vizDict[building] = set;
                        }
                        for (int b = 0; b < _vizBoxesScratch.Count; b++)
                            set.Add(_vizBoxesScratch[b]);
                    }
                }

                if (_vizDict.Count == 0)
                {
                    _moOverlapSkipped++;
                    return result;
                }

                foreach (KeyValuePair<Transform, HashSet<BoxCollider>> kv in _vizDict)
                {
                    Transform buildingKey = kv.Key;
                    foreach (BoxCollider box in kv.Value)
                    {
                        int n = MapObstructions.GetVolumeContentsNonAlloc(box, UnityLayers.BlockingAll, _overlapBuf, QueryTriggerInteraction.Collide);
                        int limit = n < _overlapBuf.Length ? n : _overlapBuf.Length;
                        try
                        {
                            for (int j = 0; j < limit; j++)
                            {
                                ObstructFader of2;
                                Transform building2;
                                if (!_moGetFaderFromComponentSlow(_overlapBuf[j], out of2)
                                    || !_moCanBeIncludedInVizGroup(inst, of2.gameObject, of2.MyRenderer)
                                    || !_moGetBuildingFromChildCached(inst, of2, out building2, true)
                                    || building2 != buildingKey)
                                {
                                    continue;
                                }

                                if (of2.transform.childCount > 1 && (bool)of2.GetComponent<TacDestructable>())
                                {
                                    _destructRenderersScratch.Clear();
                                    of2.GetComponentsInChildren<Renderer>(false, _destructRenderersScratch);
                                    if (_destructRenderersScratch.Count > 1)
                                    {
                                        for (int rIdx = 0; rIdx < _destructRenderersScratch.Count; rIdx++)
                                        {
                                            ObstructFader of3;
                                            if (_moGetFaderFromComponentSlow(_destructRenderersScratch[rIdx], out of3)
                                                && _moHideSingleObstructOnTargetFloor(inst, of3, floorY))
                                            {
                                                result = true;
                                            }
                                        }
                                    }
                                    else if (_moHideSingleObstructOnTargetFloor(inst, of2, floorY))
                                    {
                                        result = true;
                                    }
                                }
                                else if (_moHideSingleObstructOnTargetFloor(inst, of2, floorY))
                                {
                                    result = true;
                                }
                            }
                        }
                        finally
                        {
                            if (limit > 0)
                                Array.Clear(_overlapBuf, 0, limit);
                        }
                    }
                }

                return result;
            }
            finally
            {
                _sortedHitsScratch.Clear();
                _vizBoxesScratch.Clear();
                _vizGroupBoxesTmp.Clear();
                _destructRenderersScratch.Clear();
                ReleaseVizDict();
            }
        }

        // =====================================================================
        // #6 TacticalGroundMarkers
        // =====================================================================

        private sealed class MarkerDirtyState
        {
            internal readonly HashSet<GameObject> NewlyPooled = new HashSet<GameObject>();
            internal bool NeedsFullSweep = true;
        }

        private static bool _gmInitDone;
        private static bool _gmReady;
        private static AccessTools.FieldRef<TacticalGroundMarkers, EnumLists<GroundMarkerGroup, GroundMarker>> _gmGroupMarkersRef;
        private static ConditionalWeakTable<TacticalGroundMarkers, MarkerDirtyState> _markerStates =
            new ConditionalWeakTable<TacticalGroundMarkers, MarkerDirtyState>();

        internal static bool InitGroundMarkersBridge()
        {
            if (_gmInitDone)
                return _gmReady;
            _gmInitDone = true;

            Type t = typeof(TacticalGroundMarkers);
            _gmGroupMarkersRef = BindFieldRef<TacticalGroundMarkers, EnumLists<GroundMarkerGroup, GroundMarker>>("_groupMarkers");
            _gmReady = _gmGroupMarkersRef != null
                && AccessTools.Method(t, nameof(TacticalGroundMarkers.ClearGroundMarkers), new[] { typeof(GroundMarkerGroup) }) != null
                && AccessTools.Method(t, nameof(TacticalGroundMarkers.AddGroundMarker), new[] { typeof(GroundMarkerGroup), typeof(GroundMarker), typeof(bool), typeof(float) }) != null
                && AccessTools.Method(t, "LateUpdate", Type.EmptyTypes) != null;
            return _gmReady;
        }

        internal static void ClearGroundMarkersPrefix(TacticalGroundMarkers inst, GroundMarkerGroup group)
        {
            if (!_gmReady || !PerfFixes.IsOn(PerfFixes.BitTacticalCursor))
                return;

            EnumLists<GroundMarkerGroup, GroundMarker> groups = _gmGroupMarkersRef(inst);
            IList<GroundMarker> list;
            if (groups == null || !groups.TryGetValue(group, out list) || list == null || list.Count == 0)
                return;

            MarkerDirtyState state = _markerStates.GetOrCreateValue(inst);
            if (state.NeedsFullSweep)
                return;

            for (int i = 0; i < list.Count; i++)
            {
                GameObject go = list[i]?.VisualObject;
                if (go != null)
                    state.NewlyPooled.Add(go);
            }
        }

        internal static void AddGroundMarkerPostfix(TacticalGroundMarkers inst, GroundMarker marker)
        {
            if (!_gmReady || !PerfFixes.IsOn(PerfFixes.BitTacticalCursor))
                return;

            GameObject go = marker?.VisualObject;
            MarkerDirtyState state;
            if (go != null && _markerStates.TryGetValue(inst, out state) && state.NewlyPooled.Count > 0)
                state.NewlyPooled.Remove(go);
        }

        internal static bool GroundMarkersLateUpdatePrefix(TacticalGroundMarkers inst)
        {
            if (!_gmReady)
                return true;

            MarkerDirtyState state = _markerStates.GetOrCreateValue(inst);
            if (!PerfFixes.IsOn(PerfFixes.BitTacticalCursor))
            {
                state.NeedsFullSweep = true;
                state.NewlyPooled.Clear();
                return true;
            }

            if (state.NeedsFullSweep)
            {
                state.NeedsFullSweep = false;
                state.NewlyPooled.Clear();
                return true;
            }

            if (state.NewlyPooled.Count > 0)
            {
                foreach (GameObject go in state.NewlyPooled)
                {
                    if (go && go.activeSelf)
                        go.SetActive(false);
                }
                state.NewlyPooled.Clear();
            }

            _markerLateUpdatesOptimized++;
            return false;
        }

        // =====================================================================
        // #9 Fracture.VoronoiSplitGeometry (Fracture.cs:280-374)
        // =====================================================================
#pragma warning disable CS0649 // populated via DynamicMethod IL from private Fracture.Tri
        private struct TriData
        {
            public int Prev;
            public MeshFilter Filter;
            public int Submesh;
            public int Index;
            public int A;
            public int B;
            public int C;
            public int R;
        }
#pragma warning restore CS0649

        private sealed class FastChunk
        {
            internal Transform BodyTransform;
            internal MeshFilter Filter;
            internal byte[][] TriMasks;
            internal int SubMeshCount;
        }

        private delegate bool ReadVoxelFn(object gridObj, int idx, out int voronoiSite, out int lastTri);
        private delegate void ReadTriFn(int idx, out TriData dst);
        private delegate void CreateColliderFn(int voxIndex, Vector3Int gridMin, Vector3Int gridSz, object gridObj, float voxelSize, Transform body, bool spheres);

        private static bool _fracInitDone;
        private static bool _fracReady;
        private static int _mainThreadId;
        internal static MethodInfo FractureVoronoiMethod;
        private static ReadVoxelFn _readVoxel;
        private static ReadTriFn _readTri;
        private static CreateColliderFn _createCollider;

        private static readonly List<Transform> _fractureResult = new List<Transform>(32);
        private static readonly List<int> _fractureTriList = new List<int>(4096);
        private static int[] _fractureTriBuf = Array.Empty<int>();
        private static readonly List<byte[]> _fractureMaskPool = new List<byte[]>(64);
        private static readonly List<byte[]> _fractureMasksInUse = new List<byte[]>(64);
        private static readonly Dictionary<int, Dictionary<MeshFilter, FastChunk>> _fractureSiteMap =
            new Dictionary<int, Dictionary<MeshFilter, FastChunk>>(32);
        private static readonly Stack<Dictionary<MeshFilter, FastChunk>> _fractureFilterDictPool =
            new Stack<Dictionary<MeshFilter, FastChunk>>(32);
        private static readonly Stack<FastChunk> _fractureChunkPool = new Stack<FastChunk>(32);
        private static bool _inFracture;

        internal static bool InitFractureBridge()
        {
            if (_fracInitDone)
                return _fracReady;
            _fracInitDone = true;
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;

            try
            {
                Type fracType = typeof(Fracture);
                Type tvoxType = fracType.GetNestedType("TVox", BindingFlags.NonPublic);
                Type triType = fracType.GetNestedType("Tri", BindingFlags.NonPublic);
                if (tvoxType == null || triType == null)
                    return false;

                Type tvoxArrType = tvoxType.MakeArrayType();
                MethodInfo voronoi = AccessTools.Method(fracType, "VoronoiSplitGeometry", new[]
                {
                    typeof(float), typeof(Vector3Int), typeof(Vector3Int), tvoxArrType, typeof(Vector3Int[]), typeof(bool), typeof(Transform)
                });
                MethodInfo createCol = AccessTools.Method(fracType, "CreateCollider", new[]
                {
                    typeof(int), typeof(Vector3Int), typeof(Vector3Int), tvoxArrType, typeof(float), typeof(Transform), typeof(bool)
                });
                FieldInfo fTris = AccessTools.Field(fracType, "_tris");
                if (voronoi == null || createCol == null || fTris == null)
                    return false;

                FieldInfo fVoronoiSite = AccessTools.Field(tvoxType, "VoronoiSite");
                FieldInfo fLastTri = AccessTools.Field(tvoxType, "LastTri");
                if (fVoronoiSite == null || fLastTri == null)
                    return false;

                FieldInfo fTriPrev = AccessTools.Field(triType, "Prev");
                FieldInfo fTriFilter = AccessTools.Field(triType, "Filter");
                FieldInfo fTriSubmesh = AccessTools.Field(triType, "Submesh");
                FieldInfo fTriIndex = AccessTools.Field(triType, "Index");
                FieldInfo fTriA = AccessTools.Field(triType, "A");
                FieldInfo fTriB = AccessTools.Field(triType, "B");
                FieldInfo fTriC = AccessTools.Field(triType, "C");
                FieldInfo fTriR = AccessTools.Field(triType, "R");
                MethodInfo listGetItem = fTris.FieldType.GetProperty("Item")?.GetGetMethod();
                if (fTriPrev == null || fTriFilter == null || fTriSubmesh == null || fTriIndex == null
                    || fTriA == null || fTriB == null || fTriC == null || fTriR == null || listGetItem == null)
                    return false;

                // Thunk 1: bool ReadVoxel(object gridObj, int idx, out int voronoiSite, out int lastTri)
                var dmVox = new DynamicMethod(
                    "RfFractureReadVoxel",
                    typeof(bool),
                    new[] { typeof(object), typeof(int), typeof(int).MakeByRefType(), typeof(int).MakeByRefType() },
                    fracType,
                    true);
                ILGenerator ilVox = dmVox.GetILGenerator();
                LocalBuilder voxLoc = ilVox.DeclareLocal(tvoxType);
                ilVox.Emit(OpCodes.Ldarg_0);
                ilVox.Emit(OpCodes.Castclass, tvoxArrType);
                ilVox.Emit(OpCodes.Ldarg_1);
                ilVox.Emit(OpCodes.Ldelem, tvoxType);
                ilVox.Emit(OpCodes.Stloc, voxLoc);
                ilVox.Emit(OpCodes.Ldarg_2);
                ilVox.Emit(OpCodes.Ldloca_S, voxLoc);
                ilVox.Emit(OpCodes.Ldfld, fVoronoiSite);
                ilVox.Emit(OpCodes.Stind_I4);
                ilVox.Emit(OpCodes.Ldarg_3);
                ilVox.Emit(OpCodes.Ldloca_S, voxLoc);
                ilVox.Emit(OpCodes.Ldfld, fLastTri);
                ilVox.Emit(OpCodes.Stind_I4);
                ilVox.Emit(OpCodes.Ldloca_S, voxLoc);
                ilVox.Emit(OpCodes.Ldfld, fLastTri);
                ilVox.Emit(OpCodes.Ldc_I4_0);
                ilVox.Emit(OpCodes.Cgt);
                ilVox.Emit(OpCodes.Ret);
                _readVoxel = (ReadVoxelFn)dmVox.CreateDelegate(typeof(ReadVoxelFn));

                // Thunk 2: void ReadTri(int idx, out TriData dst)
                var dmTri = new DynamicMethod(
                    "RfFractureReadTri",
                    typeof(void),
                    new[] { typeof(int), typeof(TriData).MakeByRefType() },
                    fracType,
                    true);
                ILGenerator ilTri = dmTri.GetILGenerator();
                LocalBuilder triLoc = ilTri.DeclareLocal(triType);
                ilTri.Emit(OpCodes.Ldsfld, fTris);
                ilTri.Emit(OpCodes.Ldarg_0);
                ilTri.Emit(OpCodes.Callvirt, listGetItem);
                ilTri.Emit(OpCodes.Stloc, triLoc);
                Type dstType = typeof(TriData);
                EmitCopyField(ilTri, triLoc, fTriPrev, dstType.GetField(nameof(TriData.Prev)));
                EmitCopyField(ilTri, triLoc, fTriFilter, dstType.GetField(nameof(TriData.Filter)));
                EmitCopyField(ilTri, triLoc, fTriSubmesh, dstType.GetField(nameof(TriData.Submesh)));
                EmitCopyField(ilTri, triLoc, fTriIndex, dstType.GetField(nameof(TriData.Index)));
                EmitCopyField(ilTri, triLoc, fTriA, dstType.GetField(nameof(TriData.A)));
                EmitCopyField(ilTri, triLoc, fTriB, dstType.GetField(nameof(TriData.B)));
                EmitCopyField(ilTri, triLoc, fTriC, dstType.GetField(nameof(TriData.C)));
                EmitCopyField(ilTri, triLoc, fTriR, dstType.GetField(nameof(TriData.R)));
                ilTri.Emit(OpCodes.Ret);
                _readTri = (ReadTriFn)dmTri.CreateDelegate(typeof(ReadTriFn));

                // Thunk 3: void CreateCollider(int, Vector3Int, Vector3Int, object, float, Transform, bool)
                var dmCol = new DynamicMethod(
                    "RfFractureCreateCollider",
                    typeof(void),
                    new[] { typeof(int), typeof(Vector3Int), typeof(Vector3Int), typeof(object), typeof(float), typeof(Transform), typeof(bool) },
                    fracType,
                    true);
                ILGenerator ilCol = dmCol.GetILGenerator();
                ilCol.Emit(OpCodes.Ldarg_0);
                ilCol.Emit(OpCodes.Ldarg_1);
                ilCol.Emit(OpCodes.Ldarg_2);
                ilCol.Emit(OpCodes.Ldarg_3);
                ilCol.Emit(OpCodes.Castclass, tvoxArrType);
                ilCol.Emit(OpCodes.Ldarg_S, (byte)4);
                ilCol.Emit(OpCodes.Ldarg_S, (byte)5);
                ilCol.Emit(OpCodes.Ldarg_S, (byte)6);
                ilCol.Emit(OpCodes.Call, createCol);
                ilCol.Emit(OpCodes.Ret);
                _createCollider = (CreateColliderFn)dmCol.CreateDelegate(typeof(CreateColliderFn));

                FractureVoronoiMethod = voronoi;
                _fracReady = true;
                return true;
            }
            catch
            {
                _fracReady = false;
                return false;
            }
        }

        private static void EmitCopyField(ILGenerator il, LocalBuilder srcLoc, FieldInfo srcField, FieldInfo dstField)
        {
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldloca_S, srcLoc);
            il.Emit(OpCodes.Ldfld, srcField);
            il.Emit(OpCodes.Stfld, dstField);
        }

        private static byte[] RentTriMask(int triCount)
        {
            int bestIdx = -1;
            int bestLen = int.MaxValue;
            for (int i = 0; i < _fractureMaskPool.Count; i++)
            {
                int len = _fractureMaskPool[i].Length;
                if (len >= triCount && len < bestLen)
                {
                    bestLen = len;
                    bestIdx = i;
                    if (len == triCount)
                        break;
                }
            }

            byte[] buf;
            if (bestIdx >= 0)
            {
                int last = _fractureMaskPool.Count - 1;
                buf = _fractureMaskPool[bestIdx];
                _fractureMaskPool[bestIdx] = _fractureMaskPool[last];
                _fractureMaskPool.RemoveAt(last);
                if (triCount > 0)
                    Array.Clear(buf, 0, triCount);
                _fractureMaskPoolHits++;
            }
            else
            {
                buf = new byte[triCount];
            }

            _fractureMasksInUse.Add(buf);
            return buf;
        }

        private static void ReleaseFractureSiteMap()
        {
            foreach (KeyValuePair<int, Dictionary<MeshFilter, FastChunk>> siteKv in _fractureSiteMap)
            {
                Dictionary<MeshFilter, FastChunk> filterDict = siteKv.Value;
                foreach (KeyValuePair<MeshFilter, FastChunk> chunkKv in filterDict)
                {
                    FastChunk c = chunkKv.Value;
                    c.BodyTransform = null;
                    c.Filter = null;
                    if (c.TriMasks != null)
                        Array.Clear(c.TriMasks, 0, c.SubMeshCount);
                    c.SubMeshCount = 0;
                    if (_fractureChunkPool.Count < 64)
                        _fractureChunkPool.Push(c);
                }
                filterDict.Clear();
                if (_fractureFilterDictPool.Count < 32)
                    _fractureFilterDictPool.Push(filterDict);
            }
            _fractureSiteMap.Clear();
        }

        internal static bool VoronoiSplitGeometryPrefix(
            float voxelSize,
            Vector3Int gridMin,
            Vector3Int gridSz,
            object grid,
            bool sphereColliders,
            Transform root,
            ref Transform[] __result)
        {
            if (!_fracReady
                || !PerfFixes.IsOn(PerfFixes.BitFracture)
                || _inFracture
                || Thread.CurrentThread.ManagedThreadId != _mainThreadId)
            {
                return true;
            }

            _inFracture = true;
            _fractureCalls++;
            try
            {
                _fractureResult.Clear();
                if (root == null)
                {
                    root = new GameObject().transform;
                    root.name = "Debris";
                    root.transform.position = (Vector3)gridMin * voxelSize;
                }

                Vector3Int coord = Vector3Int.zero;
                for (coord.z = 0; coord.z < gridSz.z; coord.z++)
                {
                    for (coord.y = 0; coord.y < gridSz.y; coord.y++)
                    {
                        for (coord.x = 0; coord.x < gridSz.x; coord.x++)
                        {
                            int voronoiSite;
                            int lastTri;
                            if (!_readVoxel(grid, Boxify.GridIdx(coord, gridSz), out voronoiSite, out lastTri))
                                continue;

                            Dictionary<MeshFilter, FastChunk> filterDict;
                            if (!_fractureSiteMap.TryGetValue(voronoiSite, out filterDict))
                            {
                                filterDict = _fractureFilterDictPool.Count > 0
                                    ? _fractureFilterDictPool.Pop()
                                    : new Dictionary<MeshFilter, FastChunk>(8);
                                _fractureSiteMap[voronoiSite] = filterDict;
                            }

                            for (int num = lastTri; num > 0;)
                            {
                                TriData tri;
                                _readTri(num, out tri);
                                num = tri.Prev;

                                FastChunk chunk;
                                if (!filterDict.TryGetValue(tri.Filter, out chunk))
                                {
                                    Mesh sharedMesh = tri.Filter.sharedMesh;
                                    int subMeshCount = sharedMesh.subMeshCount;
                                    chunk = _fractureChunkPool.Count > 0 ? _fractureChunkPool.Pop() : new FastChunk();
                                    chunk.BodyTransform = Fracture.CloneIntoChunk(tri.Filter, voronoiSite, out chunk.Filter);
                                    chunk.BodyTransform.parent = root;
                                    if (chunk.TriMasks == null || chunk.TriMasks.Length < subMeshCount)
                                        chunk.TriMasks = new byte[subMeshCount][];
                                    chunk.SubMeshCount = subMeshCount;
                                    for (int i = 0; i < subMeshCount; i++)
                                    {
                                        int indexCount = (int)sharedMesh.GetIndexCount(i);
                                        chunk.TriMasks[i] = RentTriMask((indexCount + 2) / 3);
                                    }
                                    filterDict[tri.Filter] = chunk;
                                }

                                chunk.TriMasks[tri.Submesh][tri.Index / 3] = 1;
                                _createCollider(tri.A, gridMin, gridSz, grid, voxelSize, chunk.BodyTransform, sphereColliders);
                                _createCollider(tri.B, gridMin, gridSz, grid, voxelSize, chunk.BodyTransform, sphereColliders);
                                _createCollider(tri.C, gridMin, gridSz, grid, voxelSize, chunk.BodyTransform, sphereColliders);
                                _createCollider(tri.R, gridMin, gridSz, grid, voxelSize, chunk.BodyTransform, sphereColliders);
                            }
                        }
                    }
                }

                foreach (KeyValuePair<int, Dictionary<MeshFilter, FastChunk>> siteKv in _fractureSiteMap)
                {
                    foreach (KeyValuePair<MeshFilter, FastChunk> chunkKv in siteKv.Value)
                    {
                        MeshFilter key = chunkKv.Key;
                        FastChunk chunk = chunkKv.Value;
                        Mesh mesh = chunk.Filter.mesh;
                        for (int j = 0; j < chunk.SubMeshCount; j++)
                        {
                            byte[] triMask = chunk.TriMasks[j];
                            key.sharedMesh.GetTriangles(_fractureTriList, j);
                            int count = _fractureTriList.Count;
                            int needed = count * 2;
                            if (_fractureTriBuf.Length < needed)
                                _fractureTriBuf = new int[Math.Max(needed, 4096)];
                            else
                                _fractureTriBufHits++;
                            int[] array = _fractureTriBuf;
                            _fractureTriList.CopyTo(array, 0);
                            for (int k = 0, t = 0; k < count; k += 3, t++)
                            {
                                if (triMask[t] == 0)
                                {
                                    array[k + 1] = array[k];
                                    array[k + 2] = array[k];
                                }
                            }
                            _fractureTriList.CopyTo(array, count);
                            for (int l = 0; l < count; l += 3)
                            {
                                int num2 = l + count;
                                array[num2 + 1] = array[l + 2];
                                array[num2 + 2] = array[l + 1];
                            }
                            mesh.SetTriangles(array, 0, needed, j, true, 0);
                        }
                        _fractureResult.Add(chunk.BodyTransform);
                    }
                }

                __result = _fractureResult.ToArray();
                return false;
            }
            finally
            {
                for (int i = 0; i < _fractureMasksInUse.Count; i++)
                {
                    if (_fractureMaskPool.Count < 64)
                        _fractureMaskPool.Add(_fractureMasksInUse[i]);
                }
                _fractureMasksInUse.Clear();
                ReleaseFractureSiteMap();
                _fractureResult.Clear();
                _fractureTriList.Clear();
                _inFracture = false;
            }
        }

        // =====================================================================
        // #12a UIStateFreeCam.GetVerticalFOVNeededForActor (UIStateFreeCam.cs:228-237)
        // =====================================================================
        private static bool _fovInitDone;
        private static bool _fovReady;
        private static AccessTools.FieldRef<UIStateFreeCam, TacticalActor> _freeCamControlledActorRef;
        private static AccessTools.FieldRef<UIStateShoot, TacticalAbility> _shootStateAbilityRef;
        private static AccessTools.FieldRef<CharacterBodyState, HashSet<ItemSlot>> _bodyHealthSlotsRef;

        internal static bool InitFreeAimFovBridge()
        {
            if (_fovInitDone)
                return _fovReady;
            _fovInitDone = true;

            _freeCamControlledActorRef = BindFieldRef<UIStateFreeCam, TacticalActor>("_controlledActor");
            _shootStateAbilityRef = BindFieldRef<UIStateShoot, TacticalAbility>("_ability");
            _bodyHealthSlotsRef = BindFieldRef<CharacterBodyState, HashSet<ItemSlot>>("_healthSlots");
            _fovReady = _freeCamControlledActorRef != null
                && _shootStateAbilityRef != null
                && AccessTools.Method(typeof(UIStateFreeCam), "GetVerticalFOVNeededForActor", new[] { typeof(Vector3), typeof(TacticalActorBase) }) != null;
            return _fovReady;
        }

        private static void ConsiderAimPoint(Transform aimPoint, ref bool hasAny, ref Vector3 bestPos)
        {
            Vector3 pos = aimPoint.position;
            // >= preserves OrderBy(v => v.y).Last() stable tie-break; NaN check matches float.CompareTo.
            if (!hasAny || pos.y >= bestPos.y || float.IsNaN(bestPos.y))
            {
                bestPos = pos;
                hasAny = true;
            }
        }

        internal static bool GetVerticalFovPrefix(UIStateFreeCam inst, Vector3 viewPoint, TacticalActorBase targetActor, ref float __result)
        {
            if (!_fovReady || !PerfFixes.IsOn(PerfFixes.BitFreeAimFov))
                return true;

            _freeAimFovCalls++;
            bool hasAny = false;
            Vector3 bestPos = default(Vector3);
            Type actorType = targetActor.GetType();
            if (actorType == typeof(TacticalActor) && _bodyHealthSlotsRef != null)
            {
                CharacterBodyState body = ((TacticalActor)targetActor).BodyState;
                HashSet<ItemSlot> slots = body != null ? _bodyHealthSlotsRef(body) : null;
                if (slots != null)
                {
                    foreach (ItemSlot slot in slots)
                    {
                        if (slot.HasAttachedAddons)
                            ConsiderAimPoint(slot.GetAimPoint(), ref hasAny, ref bestPos);
                    }
                }
            }
            else if (actorType == typeof(TacticalActorBase))
            {
                ConsiderAimPoint(targetActor.GetAimPoint(), ref hasAny, ref bestPos);
            }
            else
            {
                foreach (Transform aimPoint in targetActor.GetAimPoints())
                    ConsiderAimPoint(aimPoint, ref hasAny, ref bestPos);
            }
            if (!hasAny)
                throw new InvalidOperationException("Sequence contains no elements");

            Vector3 vector = bestPos - viewPoint;
            Vector3 to = targetActor.Pos - viewPoint;
            float num = vector.y - to.y;
            vector.y += num * 1.3f - num;
            float b = Vector3.Angle(vector, to);

            TacticalActor controlledActor = _freeCamControlledActorRef(inst);
            ShootAbility shootAbility = _shootStateAbilityRef(inst) as ShootAbility;
            Weapon selectedWeapon = controlledActor.Equipments.SelectedWeapon;
            __result = Mathf.Max(
                TacticalActor.ConsoleVar_WeaponSpread
                    * selectedWeapon.GetWeaponSpread(
                        shootAbility.AttackType,
                        selectedWeapon.GetAllSpreadMultipliers(controlledActor),
                        controlledActor.CharacterStats.GetAccuracy())
                    * (2f * shootAbility.ShootAbilityDef.ProjectileSpreadMultiplier)
                    * 1.1f,
                b);
            return false;
        }
    }

    // =========================================================================
    // Harmony patch entries (auto-discovered via PatchAll; each gracefully no-ops)
    // =========================================================================

    [HarmonyPatch(typeof(MapObstructions), nameof(MapObstructions.Tick))]
    internal static class PerfTactical_MapObstructions_Tick_Patch
    {
        static bool Prepare() => PerfTactical.InitMapObstructionsBridge();
        static bool Prefix(
            MapObstructions __instance,
            int explosionChunks,
            IEnumerable<TacticalActorBase> actors,
            TacticalFaction currentFaction,
            IState<TacticalViewContext> currentState)
        {
            return PerfTactical.MapObstructionsTickPrefix(__instance, explosionChunks, actors, currentFaction, currentState);
        }
    }

    [HarmonyPatch(typeof(TacticalGroundMarkers), nameof(TacticalGroundMarkers.ClearGroundMarkers), new[] { typeof(GroundMarkerGroup) })]
    internal static class PerfTactical_TacticalGroundMarkers_Clear_Patch
    {
        static bool Prepare() => PerfTactical.InitGroundMarkersBridge();
        static void Prefix(TacticalGroundMarkers __instance, GroundMarkerGroup group) => PerfTactical.ClearGroundMarkersPrefix(__instance, group);
    }

    [HarmonyPatch(typeof(TacticalGroundMarkers), nameof(TacticalGroundMarkers.AddGroundMarker), new[] { typeof(GroundMarkerGroup), typeof(GroundMarker), typeof(bool), typeof(float) })]
    internal static class PerfTactical_TacticalGroundMarkers_Add_Patch
    {
        static bool Prepare() => PerfTactical.InitGroundMarkersBridge();
        static void Postfix(TacticalGroundMarkers __instance, GroundMarker marker) => PerfTactical.AddGroundMarkerPostfix(__instance, marker);
    }

    [HarmonyPatch(typeof(TacticalGroundMarkers), "LateUpdate")]
    internal static class PerfTactical_TacticalGroundMarkers_LateUpdate_Patch
    {
        static bool Prepare() => PerfTactical.InitGroundMarkersBridge();
        static bool Prefix(TacticalGroundMarkers __instance) => PerfTactical.GroundMarkersLateUpdatePrefix(__instance);
    }

    [HarmonyPatch]
    internal static class PerfTactical_Fracture_VoronoiSplitGeometry_Patch
    {
        static bool Prepare() => PerfTactical.InitFractureBridge();
        static MethodBase TargetMethod() => PerfTactical.FractureVoronoiMethod;
        static bool Prefix(
            float voxelSize,
            Vector3Int gridMin,
            Vector3Int gridSz,
            object grid,
            bool sphereColliders,
            Transform root,
            ref Transform[] __result)
        {
            return PerfTactical.VoronoiSplitGeometryPrefix(voxelSize, gridMin, gridSz, grid, sphereColliders, root, ref __result);
        }
    }

    [HarmonyPatch(typeof(UIStateFreeCam), "GetVerticalFOVNeededForActor")]
    internal static class PerfTactical_UIStateFreeCam_GetVerticalFOV_Patch
    {
        static bool Prepare() => PerfTactical.InitFreeAimFovBridge();
        static bool Prefix(UIStateFreeCam __instance, Vector3 viewPoint, TacticalActorBase targetActor, ref float __result)
        {
            return PerfTactical.GetVerticalFovPrefix(__instance, viewPoint, targetActor, ref __result);
        }
    }
}
