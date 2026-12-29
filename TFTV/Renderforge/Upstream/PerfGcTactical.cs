// Renderforge 1.7.1.0 (9c8802f 2026-12-28) (c) 2026 Morgott, https://github.com/UberMorgott/PhoenixPoint-Mod-Renderforge
// CC BY-NC 4.0, see Renderforge/LICENSE. Changed for TFTV: namespace. Imported by script; don't edit here.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text;
using Base.Utils;
using Base.Core;
using Base.Entities;
using Base.Entities.Abilities;
using Base.Entities.Statuses;
using Base.Levels;
using Base.Levels.Nav;
using Base.Utils.Maths;
using HarmonyLib;
using PhoenixPoint.Common.Entities.Addons;
using PhoenixPoint.Common.Entities.Characters;
using PhoenixPoint.Common.Utils;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.DamageKeywords;
using PhoenixPoint.Tactical.Entities.Effects.DamageTypes;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Entities.Statuses;
using PhoenixPoint.Tactical.Entities.Weapons;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.Levels.Destruction;
using PhoenixPoint.Tactical.Levels.Mist;
using PhoenixPoint.Tactical.View;
using PhoenixPoint.Tactical.View.ViewStates;
using UnityEngine;
using TacUiUtils = PhoenixPoint.Tactical.UI.Utils;

namespace TFTV.Renderforge
{
    /// <summary>Wave GC-3 Tactical &amp; AI-Turn GC allocation eliminators (gated on PerfFixes.BitGcTactical):
    /// 1. Base.Levels.PhysicsCast.OverlapOrCast: grow-only Results.Capacity.
    /// 2. TacSituationCache: typed side-cache with unboxed comparer for GetPredictionForTargetActor (bypassed when external/TFTV hooks exist).
    /// 3. TacticalPerception.GetBestShootPositionFor + Weapon.GetTargetBodyParts + TacticalMap.IgnoreMeAndNonVisibleActors.
    /// 4. DemolitionBody + TacticalNavigationComponent (OverlapNonAlloc) + TacticalLevelController (LateUpdate / WaitWhileExecutingAbilitiesCrt).
    /// 5. TacticalActorBase.GetDamageMultiplierFor + DamagePayload.CalculateDamageResultForAiTarget.
    /// 6. PhoenixPoint.Tactical.UI.Utils.TiltForTerrain: cache (markerId, pos, mask, areas, ver) + static scratch buffers + NavMesh update invalidation.
    /// 7. TacticalVoxelMatrix.UpdateEntities: single-pass 6-neighbor BFS + per-matrix entity pool &amp; scratch Queue/Lists.</summary>
    internal static class PerfGcTactical
    {
        // ---------------------------------------------------------------------
        // Stats (verified live via PerfStatus)
        // ---------------------------------------------------------------------
        private static int _physCastCapHits;
        private static int _physCastCapSaved;
        private static int _sitCacheActorHits;
        private static int _dummyLockSkipped;
        private static int _bodyPartsHits;
        private static int _ignoreFilterHits;
        private static int _demolitionHits;
        private static int _navWindowHits;
        private static int _navDoorHits;
        private static int _tacLateUpdateHits;
        private static int _waitExecChecks;
        private static int _dmgMultForHits;
        private static int _aiDmgCalcHits;
        private static int _tiltCacheHits;
        private static int _tiltMissRuns;
        private static int _voxelUpdateHits;

        internal static void Reset()
        {
            // #3 SituationCache side-table
            _sitCacheTable = new ConditionalWeakTable<TacSituationCache, Dictionary<PredictionCacheKey, DamagePrediction>>();
            _sitEvictScratch.Clear();
            _predExternalHookState = 0;

            // #4 Dummy lock tracking, body parts BFS, ignore filter cache
            _activeAllMapLocks.Clear();
            _dummySubsetAddDepth = 0;
            _addonBfsQueue.Clear();
            _bodyPartsScratch.Clear();
            _inBodyPartsBfs = false;
            _ignoreFilterCache = new ConditionalWeakTable<TacticalActorBase, Func<CastResult, bool>>();

            // #5 Physics NonAlloc scratch buffers
            Array.Clear(_demolitionBuf, 0, _demolitionBuf.Length);
            _inDemolition = false;
            Array.Clear(_navWindowBuf, 0, _navWindowBuf.Length);
            _destructableScratch.Clear();
            _inNavWindow = false;
            Array.Clear(_navDoorBuf, 0, _navDoorBuf.Length);
            _doorScratch.Clear();
            _inNavDoor = false;

            // #7 TiltForTerrain cache & scratch
            _tiltCache.Clear();
            _tiltVersion++;
            _tiltVertList.Clear();
            _tiltCast.Results.Clear();
            _tiltCast.Reset();
            _inTilt = false;

            // #8 TacticalVoxelMatrix scratch & entity pool
            _voxelEntityPools = new ConditionalWeakTable<TacticalVoxelMatrix, List<TacticalVoxelEntity>>();
            _voxelQueue.Clear();
            _voxelTouchingScratch.Clear();
            _voxelNotTouchingScratch.Clear();
            _inVoxelUpdate = false;
        }

        internal static void AppendStats(StringBuilder sb)
        {
            sb.Append(" pcastCap=").Append(_physCastCapHits).Append('/').Append(_physCastCapSaved)
              .Append(" sitHit=").Append(_sitCacheActorHits)
              .Append(" dummySkip=").Append(_dummyLockSkipped)
              .Append(" bodyParts=").Append(_bodyPartsHits)
              .Append(" ignFilt=").Append(_ignoreFilterHits)
              .Append(" demo=").Append(_demolitionHits)
              .Append(" navWin=").Append(_navWindowHits)
              .Append(" navDoor=").Append(_navDoorHits)
              .Append(" tacLate=").Append(_tacLateUpdateHits)
              .Append(" waitExec=").Append(_waitExecChecks)
              .Append(" dmgMult=").Append(_dmgMultForHits)
              .Append(" aiDmg=").Append(_aiDmgCalcHits)
              .Append(" tilt=").Append(_tiltCacheHits).Append('/').Append(_tiltMissRuns)
              .Append(" voxelUpd=").Append(_voxelUpdateHits);
        }

        private static AccessTools.FieldRef<TObj, TField> CreateFieldRef<TObj, TField>(string fieldName)
        {
            FieldInfo fi = AccessTools.Field(typeof(TObj), fieldName);
            if (fi == null)
                return null;
            try { return AccessTools.FieldRefAccess<TObj, TField>(fi); }
            catch (Exception) { return null; }
        }

        // =====================================================================
        // #2 Base.Levels.PhysicsCast.OverlapOrCast (PhysicsCast.cs:205)
        // =====================================================================
        private static bool _physCastInitDone;
        private static bool _physCastReady;
        internal static MethodInfo ListCastResultSetCapacityMethod;
        internal static MethodInfo EnsureCastResultsCapacityMethod;

        internal static bool InitPhysicsCastBridge()
        {
            if (_physCastInitDone)
                return _physCastReady;
            _physCastInitDone = true;

            if (AccessTools.Method(typeof(PhysicsCast), "OverlapOrCast") == null)
                return false;

            ListCastResultSetCapacityMethod = AccessTools.PropertySetter(typeof(List<CastResult>), nameof(List<CastResult>.Capacity));
            EnsureCastResultsCapacityMethod = AccessTools.Method(typeof(PerfGcTactical), nameof(EnsureCastResultsCapacity));

            _physCastReady = ListCastResultSetCapacityMethod != null && EnsureCastResultsCapacityMethod != null;
            return _physCastReady;
        }

        internal static void EnsureCastResultsCapacity(List<CastResult> results, int hitCount)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcTactical))
            {
                results.Capacity = hitCount;
                return;
            }

            _physCastCapHits++;
            if (results.Capacity < hitCount)
                results.Capacity = hitCount;
            else
                _physCastCapSaved++;
        }

        // =====================================================================
        // #3 TacSituationCache + PredictionCacheKey + UIStateFreeCam eviction
        // =====================================================================
        private sealed class PredictionCacheKeyComparer : IEqualityComparer<PredictionCacheKey>
        {
            internal static readonly PredictionCacheKeyComparer Instance = new PredictionCacheKeyComparer();

            public bool Equals(PredictionCacheKey x, PredictionCacheKey y)
            {
                return EqualityComparer<Weapon>.Default.Equals(x.Weapon, y.Weapon)
                    && EqualityComparer<TacticalAbility>.Default.Equals(x.Ability, y.Ability)
                    && x.ShooterPos.Equals(y.ShooterPos)
                    && EqualityComparer<TacticalAbilityTarget>.Default.Equals(x.Target, y.Target)
                    && x.SimulationMode == y.SimulationMode
                    && Utl.Equals(x.ProjectilesSpreadMultiplier, y.ProjectilesSpreadMultiplier);
            }

            public int GetHashCode(PredictionCacheKey obj) => ComputePredictionKeyHash(in obj);
        }

        private static bool _sitCacheInitDone;
        private static bool _sitCacheReady;
        private static bool _freeCamEvictInitDone;
        private static bool _freeCamEvictReady;
        private static Func<UIStateFreeCam, TacticalViewContext> _freeCamContextGetter;
        private static AccessTools.FieldRef<UIStateShoot, TacticalAbility> _shootStateAbilityRef;
        private static MethodInfo _getPredTargetActorMethod;
        private static MethodInfo[] _damagePredictorSimulateMethods;
        // 0 = unchecked, 1 = safe (no external hooks), -1 = external hook present (bypass shortcut).
        private static int _predExternalHookState;

        private static ConditionalWeakTable<TacSituationCache, Dictionary<PredictionCacheKey, DamagePrediction>> _sitCacheTable =
            new ConditionalWeakTable<TacSituationCache, Dictionary<PredictionCacheKey, DamagePrediction>>();
        private static readonly List<PredictionCacheKey> _sitEvictScratch = new List<PredictionCacheKey>(16);

        internal static bool InitSituationCacheBridge()
        {
            if (_sitCacheInitDone)
                return _sitCacheReady;
            _sitCacheInitDone = true;

            _getPredTargetActorMethod = AccessTools.Method(
                typeof(TacSituationCache),
                nameof(TacSituationCache.GetPredictionForTargetActor),
                new[] { typeof(Weapon), typeof(float), typeof(Vector3), typeof(TacticalAbilityTarget), typeof(bool), typeof(int), typeof(TacticalAbility) });

            List<MethodInfo> simMethods = new List<MethodInfo>(4);
            List<MethodInfo> declared = AccessTools.GetDeclaredMethods(typeof(DamagePredictor));
            for (int i = 0; i < declared.Count; i++)
            {
                if (declared[i].Name == nameof(DamagePredictor.Simulate))
                    simMethods.Add(declared[i]);
            }
            _damagePredictorSimulateMethods = simMethods.ToArray();

            _sitCacheReady = AccessTools.Method(typeof(TacSituationCache), nameof(TacSituationCache.Invalidate)) != null
                && _getPredTargetActorMethod != null;
            return _sitCacheReady;
        }

        private static bool HasAnyPatchExcept(Patches info, Type ownPatchType)
        {
            if (info == null)
                return false;
            return HasForeignPatch(info.Prefixes, ownPatchType)
                || HasForeignPatch(info.Postfixes, ownPatchType)
                || HasForeignPatch(info.Transpilers, ownPatchType)
                || HasForeignPatch(info.Finalizers, ownPatchType);
        }

        private static bool HasForeignPatch(IList<Patch> patches, Type ownPatchType)
        {
            if (patches == null)
                return false;
            for (int i = 0; i < patches.Count; i++)
            {
                MethodInfo pm = patches[i].PatchMethod;
                if (ownPatchType == null || pm == null || pm.DeclaringType != ownPatchType)
                    return true;
            }
            return false;
        }

        private static bool HasExternalPredictionHooks()
        {
            int state = _predExternalHookState;
            if (state != 0)
                return state < 0;

            bool external = false;
            if (_getPredTargetActorMethod != null)
            {
                external = HasAnyPatchExcept(
                    Harmony.GetPatchInfo(_getPredTargetActorMethod),
                    typeof(PerfGcTactical_TacSituationCache_GetPredictionForTargetActor_Patch));
            }

            if (!external && _damagePredictorSimulateMethods != null)
            {
                for (int i = 0; i < _damagePredictorSimulateMethods.Length; i++)
                {
                    if (HasAnyPatchExcept(Harmony.GetPatchInfo(_damagePredictorSimulateMethods[i]), null))
                    {
                        external = true;
                        break;
                    }
                }
            }

            _predExternalHookState = external ? -1 : 1;
            return external;
        }

        internal static bool InitFreeCamEvictBridge()
        {
            if (_freeCamEvictInitDone)
                return _freeCamEvictReady;
            _freeCamEvictInitDone = true;

            if (!InitSituationCacheBridge())
                return false;

            if (AccessTools.Method(typeof(UIStateFreeCam), "UpdatePredictionsForDamageReceiver", new[] { typeof(IDamageReceiver) }) == null)
                return false;

            PropertyInfo ctxProp = AccessTools.Property(typeof(UIStateFreeCam), "Context");
            MethodInfo ctxGetter = ctxProp != null ? ctxProp.GetGetMethod(true) : null;
            if (ctxGetter == null)
                return false;

            try { _freeCamContextGetter = AccessTools.MethodDelegate<Func<UIStateFreeCam, TacticalViewContext>>(ctxGetter); }
            catch (Exception) { _freeCamContextGetter = null; }

            _shootStateAbilityRef = CreateFieldRef<UIStateShoot, TacticalAbility>("_ability");
            _freeCamEvictReady = _freeCamContextGetter != null && _shootStateAbilityRef != null;
            return _freeCamEvictReady;
        }

        internal static int ComputePredictionKeyHash(in PredictionCacheKey k)
        {
            unchecked
            {
                int h = -1797941576;
                h = h * -1521134295 + ((object)k.Weapon != null ? k.Weapon.GetHashCode() : 0);
                h = h * -1521134295 + ((object)k.Ability != null ? k.Ability.GetHashCode() : 0);
                h = h * -1521134295 + k.ShooterPos.GetHashCode();
                h = h * -1521134295 + (k.Target != null ? k.Target.GetHashCode() : 0);
                h = h * -1521134295 + (k.SimulationMode ? 1231 : 1237);
                h = h * -1521134295 + k.ProjectilesSpreadMultiplier.GetHashCode();
                return h;
            }
        }

        internal static void TacSituationCacheInvalidatePostfix(TacSituationCache inst)
        {
            // Always keep side-cache and terrain-tilt version coherent even when toggled off.
            _tiltVersion++;
            if (inst != null && _sitCacheTable.TryGetValue(inst, out Dictionary<PredictionCacheKey, DamagePrediction> dict))
                dict.Clear();
        }

        internal static void FreeCamUpdatePredictionsPrefix(UIStateFreeCam inst)
        {
            if (inst == null || inst.AbilityTarget == null)
                return;

            TacticalViewContext ctx = _freeCamContextGetter(inst);
            TacSituationCache sitCache = ctx != null && ctx.LevelController != null ? ctx.LevelController.SituationCache : null;
            if (sitCache == null || !_sitCacheTable.TryGetValue(sitCache, out Dictionary<PredictionCacheKey, DamagePrediction> dict) || dict.Count == 0)
                return;

            ShootAbility shootAbility = _shootStateAbilityRef(inst) as ShootAbility;
            Weapon weapon = shootAbility != null ? shootAbility.Weapon : null;

            _sitEvictScratch.Clear();
            foreach (KeyValuePair<PredictionCacheKey, DamagePrediction> kv in dict)
            {
                PredictionCacheKey key = kv.Key;
                if (key.Weapon == weapon && key.Target != null && key.Target.HasPositionToApply)
                    _sitEvictScratch.Add(key);
            }
            for (int i = 0; i < _sitEvictScratch.Count; i++)
                dict.Remove(_sitEvictScratch[i]);
            _sitEvictScratch.Clear();
        }

        private static Dictionary<PredictionCacheKey, DamagePrediction> GetOrCreateSitSideCache(TacSituationCache inst)
        {
            if (!_sitCacheTable.TryGetValue(inst, out Dictionary<PredictionCacheKey, DamagePrediction> dict))
            {
                dict = new Dictionary<PredictionCacheKey, DamagePrediction>(16, PredictionCacheKeyComparer.Instance);
                _sitCacheTable.Add(inst, dict);
            }
            return dict;
        }

        internal static bool GetPredictionForTargetActorPrefix(
            TacSituationCache inst,
            Weapon weapon,
            float projectilesSpreadMultiplier,
            Vector3 shooterPosition,
            TacticalAbilityTarget target,
            bool simulation,
            TacticalAbility ability,
            ref DamagePrediction __result,
            out bool __state)
        {
            __state = false;
            if (!PerfFixes.IsOn(PerfFixes.BitGcTactical)
                || inst == null
                || inst.TacLevel == null
                || inst.TacLevel.View == null
                || HasExternalPredictionHooks())
            {
                return true;
            }

            PredictionCacheKey key = ability != null
                ? new PredictionCacheKey
                {
                    Ability = ability,
                    ShooterPos = shooterPosition,
                    Target = target,
                    SimulationMode = simulation
                }
                : new PredictionCacheKey
                {
                    Weapon = weapon,
                    ShooterPos = shooterPosition,
                    Target = target,
                    SimulationMode = simulation,
                    ProjectilesSpreadMultiplier = projectilesSpreadMultiplier
                };

            if (_sitCacheTable.TryGetValue(inst, out Dictionary<PredictionCacheKey, DamagePrediction> dict)
                && dict.TryGetValue(key, out DamagePrediction cached)
                && cached != null
                && cached.Simulations >= inst.TacLevel.View.DamageSimulationsLimit)
            {
                _sitCacheActorHits++;
                __result = cached;
                return false;
            }

            __state = true;
            return true;
        }

        internal static void GetPredictionForTargetActorPostfix(
            TacSituationCache inst,
            Weapon weapon,
            float projectilesSpreadMultiplier,
            Vector3 shooterPosition,
            TacticalAbilityTarget target,
            bool simulation,
            TacticalAbility ability,
            DamagePrediction __result,
            bool __state)
        {
            if (!__state || __result == null || !PerfFixes.IsOn(PerfFixes.BitGcTactical))
                return;
            if (inst == null || inst.TacLevel == null || inst.TacLevel.View == null)
                return;
            if (__result.Simulations < inst.TacLevel.View.DamageSimulationsLimit)
                return;

            PredictionCacheKey key = ability != null
                ? new PredictionCacheKey
                {
                    Ability = ability,
                    ShooterPos = shooterPosition,
                    Target = target,
                    SimulationMode = simulation
                }
                : new PredictionCacheKey
                {
                    Weapon = weapon,
                    ShooterPos = shooterPosition,
                    Target = target,
                    SimulationMode = simulation,
                    ProjectilesSpreadMultiplier = projectilesSpreadMultiplier
                };

            GetOrCreateSitSideCache(inst)[key] = __result;
        }

        // =====================================================================
        // #4a MultiForceDummyTargetableLock nesting guard + GetBestShootPositionFor
        // =====================================================================
        private delegate bool GetActorsMapInspectorFn(IEnumerable<TacticalActor> source, out BaseMap map);

        private struct AllMapLockInfo
        {
            internal BaseMap Map;
            internal int ActorsVersion;
        }

        private sealed class GetActorsInspector<TIter> where TIter : class
        {
            private readonly AccessTools.FieldRef<TIter, BaseMap> _mapRef;
            private readonly AccessTools.FieldRef<TIter, Func<TacticalActor, bool>> _predRef;
            private readonly AccessTools.FieldRef<TIter, Func<TacticalActor, bool>> _pred3Ref;

            internal GetActorsInspector(
                AccessTools.FieldRef<TIter, BaseMap> mapRef,
                AccessTools.FieldRef<TIter, Func<TacticalActor, bool>> predRef,
                AccessTools.FieldRef<TIter, Func<TacticalActor, bool>> pred3Ref)
            {
                _mapRef = mapRef;
                _predRef = predRef;
                _pred3Ref = pred3Ref;
            }

            internal bool TryGetMap(IEnumerable<TacticalActor> source, out BaseMap map)
            {
                TIter iter = source as TIter;
                if (iter != null && _predRef(iter) == null && _pred3Ref(iter) == null)
                {
                    map = _mapRef(iter);
                    return map != null;
                }
                map = null;
                return false;
            }
        }

        private static bool _dummyLockInitDone;
        private static bool _dummyLockReady;
        private static GetActorsMapInspectorFn _inspectGetActorsMap;
        internal static MethodInfo BaseMapGetTacticalActorsMethod;
        internal static ConstructorInfo DummyLockCtorMethod;
        internal static MethodInfo AcquireDummyLockIfNeededMethod;

        private static int _mapActorsVersion;
        private static int _dummySubsetAddDepth;
        private static readonly Dictionary<MultiForceDummyTargetableLock, AllMapLockInfo> _activeAllMapLocks =
            new Dictionary<MultiForceDummyTargetableLock, AllMapLockInfo>(8);

        private static GetActorsMapInspectorFn BuildGetActorsInspector<TIter>() where TIter : class
        {
            AccessTools.FieldRef<TIter, BaseMap> mapRef = CreateFieldRef<TIter, BaseMap>("<>4__this");
            AccessTools.FieldRef<TIter, Func<TacticalActor, bool>> predRef = CreateFieldRef<TIter, Func<TacticalActor, bool>>("predicate");
            AccessTools.FieldRef<TIter, Func<TacticalActor, bool>> pred3Ref = CreateFieldRef<TIter, Func<TacticalActor, bool>>("<>3__predicate");
            if (mapRef == null || predRef == null || pred3Ref == null)
                return null;
            GetActorsInspector<TIter> inspector = new GetActorsInspector<TIter>(mapRef, predRef, pred3Ref);
            return inspector.TryGetMap;
        }

        internal static bool InitDummyLockBridge()
        {
            if (_dummyLockInitDone)
                return _dummyLockReady;
            _dummyLockInitDone = true;

            MethodInfo getActorsOpen = AccessTools.Method(typeof(BaseMap), nameof(BaseMap.GetActors));
            if (getActorsOpen == null || !getActorsOpen.IsGenericMethodDefinition)
                return false;

            IteratorStateMachineAttribute smAttr = getActorsOpen.GetCustomAttribute<IteratorStateMachineAttribute>();
            Type openIterType = smAttr != null ? smAttr.StateMachineType : null;
            if (openIterType == null || !openIterType.IsGenericTypeDefinition)
                return false;

            try
            {
                Type closedIterType = openIterType.MakeGenericType(typeof(TacticalActor));
                MethodInfo builder = AccessTools.Method(typeof(PerfGcTactical), nameof(BuildGetActorsInspector));
                if (builder == null)
                    return false;
                _inspectGetActorsMap = (GetActorsMapInspectorFn)builder.MakeGenericMethod(closedIterType).Invoke(null, null);
                BaseMapGetTacticalActorsMethod = getActorsOpen.MakeGenericMethod(typeof(TacticalActor));
            }
            catch (Exception)
            {
                _inspectGetActorsMap = null;
                BaseMapGetTacticalActorsMethod = null;
            }

            DummyLockCtorMethod = AccessTools.Constructor(typeof(MultiForceDummyTargetableLock), new[] { typeof(IEnumerable<TacticalActor>) });
            AcquireDummyLockIfNeededMethod = AccessTools.Method(typeof(PerfGcTactical), nameof(AcquireDummyLockIfNeeded));

            _dummyLockReady = _inspectGetActorsMap != null
                && BaseMapGetTacticalActorsMethod != null
                && DummyLockCtorMethod != null
                && AcquireDummyLockIfNeededMethod != null
                && AccessTools.Method(typeof(TacticalPerception), nameof(TacticalPerception.GetBestShootPositionFor)) != null
                && AccessTools.Method(typeof(MultiForceDummyTargetableLock), nameof(MultiForceDummyTargetableLock.Add), new[] { typeof(IEnumerable<TacticalActor>) }) != null
                && AccessTools.Method(typeof(MultiForceDummyTargetableLock), nameof(MultiForceDummyTargetableLock.Add), new[] { typeof(IEnumerable<TacticalActorBase>) }) != null
                && AccessTools.Method(typeof(MultiForceDummyTargetableLock), nameof(MultiForceDummyTargetableLock.Dispose)) != null
                && AccessTools.Method(typeof(BaseMap), nameof(BaseMap.RegisterActor)) != null
                && AccessTools.Method(typeof(BaseMap), nameof(BaseMap.UnregisterActor)) != null
                && AccessTools.Method(typeof(TacticalPerceptionBase), nameof(TacticalPerceptionBase.SetInteractable), new[] { typeof(bool) }) != null;
            return _dummyLockReady;
        }

        internal static void OnMapActorsChanged()
        {
            _mapActorsVersion++;
        }

        internal static void DummyLockAddBasePrefix() => _dummySubsetAddDepth++;

        internal static void DummyLockAddBaseFinalizer()
        {
            if (_dummySubsetAddDepth > 0)
                _dummySubsetAddDepth--;
        }

        internal static void DummyLockAddActorsPrefix(IEnumerable<TacticalActor> actors, out BaseMap __state)
        {
            if (_dummySubsetAddDepth == 0 && actors != null && _inspectGetActorsMap(actors, out BaseMap map))
                __state = map;
            else
                __state = null;
        }

        internal static void DummyLockAddActorsPostfix(MultiForceDummyTargetableLock inst, BaseMap __state)
        {
            if (__state != null && inst != null)
            {
                _activeAllMapLocks[inst] = new AllMapLockInfo
                {
                    Map = __state,
                    ActorsVersion = _mapActorsVersion
                };
            }
        }

        internal static void DummyLockDisposePrefix(MultiForceDummyTargetableLock inst)
        {
            if (inst != null && _activeAllMapLocks.Count > 0)
                _activeAllMapLocks.Remove(inst);
        }

        private static bool HasActiveAllMapLock(BaseMap map)
        {
            if (map == null || _activeAllMapLocks.Count == 0)
                return false;

            int ver = _mapActorsVersion;
            foreach (KeyValuePair<MultiForceDummyTargetableLock, AllMapLockInfo> kv in _activeAllMapLocks)
            {
                if (kv.Value.Map == map && kv.Value.ActorsVersion == ver)
                    return true;
            }
            return false;
        }

        internal static MultiForceDummyTargetableLock AcquireDummyLockIfNeeded(BaseMap map)
        {
            if (PerfFixes.IsOn(PerfFixes.BitGcTactical) && HasActiveAllMapLock(map))
            {
                _dummyLockSkipped++;
                return null;
            }
            return new MultiForceDummyTargetableLock(map.GetActors<TacticalActor>());
        }

        // =====================================================================
        // #4b Weapon.GetTargetBodyParts (Weapon.cs:746-778)
        // =====================================================================
        private static bool _bodyPartsInitDone;
        private static bool _bodyPartsReady;
        private static bool _inBodyPartsBfs;
        private static readonly Queue<Addon> _addonBfsQueue = new Queue<Addon>(32);
        private static readonly List<BodyPartAspect> _bodyPartsScratch = new List<BodyPartAspect>(16);
        private static readonly BodyPartAspect[] _emptyBodyParts = new BodyPartAspect[0];

        internal static bool InitBodyPartsBridge()
        {
            if (_bodyPartsInitDone)
                return _bodyPartsReady;
            _bodyPartsInitDone = true;

            _bodyPartsReady = AccessTools.Method(typeof(Weapon), nameof(Weapon.GetTargetBodyParts), new[] { typeof(TacticalActorBase) }) != null;
            return _bodyPartsReady;
        }

        internal static bool GetTargetBodyPartsPrefix(Weapon weapon, TacticalActorBase targetActor, ref IEnumerable<BodyPartAspect> __result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcTactical) || _inBodyPartsBfs || weapon == null || targetActor == null)
                return true;

            CharacterBodyState bodyState = targetActor.GetComponent<CharacterBodyState>();
            if (bodyState == null)
            {
                _bodyPartsHits++;
                __result = _emptyBodyParts;
                return false;
            }

            PhoenixPoint.Common.Entities.CharacterAddonsManager addonsMgr = bodyState.CharacterAddonsManager;
            if (addonsMgr == null || addonsMgr.RootAddon == null)
                return true;

            BodyPartAspect[] result;
            _inBodyPartsBfs = true;
            try
            {
                // Exact Addon.GetEnumerator() BFS order without per-call Queue<Addon>(20) or iterator allocations.
                _addonBfsQueue.Clear();
                _bodyPartsScratch.Clear();
                _addonBfsQueue.Enqueue(addonsMgr.RootAddon);
                while (_addonBfsQueue.Count > 0)
                {
                    Addon nextAddon = _addonBfsQueue.Dequeue();
                    TacticalItem tacItem = nextAddon as TacticalItem;
                    if (tacItem != null && tacItem.IsBodyPart)
                    {
                        BodyPartAspect bp = tacItem.BodyPartAspect;
                        if (bp != null && bp.OwnerItem.IsVisible)
                            _bodyPartsScratch.Add(bp);
                    }

                    List<Addon.AddonSlotImpl> slots = nextAddon.ProvidedSlots;
                    int slotCount = slots.Count;
                    for (int i = 0; i < slotCount; i++)
                    {
                        Addon.AddonSlotImpl slot = slots[i];
                        if (slot.StrongAddon != null)
                            _addonBfsQueue.Enqueue(slot.StrongAddon);
                        List<Addon> weakAddons = slot._weakAddons;
                        int weakCount = weakAddons.Count;
                        for (int j = 0; j < weakCount; j++)
                            _addonBfsQueue.Enqueue(weakAddons[j]);
                    }
                }

                TacticalPerceptionDef perceptionDef = targetActor.TacticalPerceptionBase != null
                    ? targetActor.TacticalPerceptionBase.TacticalPerceptionBaseDef as TacticalPerceptionDef
                    : null;
                if (perceptionDef != null && _bodyPartsScratch.Count > 0 && _bodyPartsScratch[0].OwnerItem.ParentItemSlot.ItemSlotDef != perceptionDef.DefaultAimSlot)
                {
                    for (int i = 1; i < _bodyPartsScratch.Count; i++)
                    {
                        if (_bodyPartsScratch[i].OwnerItem.ParentItemSlot.ItemSlotDef == perceptionDef.DefaultAimSlot)
                        {
                            BodyPartAspect defaultBp = _bodyPartsScratch[i];
                            _bodyPartsScratch.RemoveAt(i);
                            _bodyPartsScratch.Insert(0, defaultBp);
                            break;
                        }
                    }
                }

                BodyPartGroup targetGroup = weapon.WeaponDef.TargetBodyPartGroup;
                if (targetGroup != BodyPartGroup.None && _bodyPartsScratch.Count > 0)
                {
                    int write = 0;
                    for (int i = 0; i < _bodyPartsScratch.Count; i++)
                    {
                        if (_bodyPartsScratch[i].BodyPartAspectDef.Group == targetGroup)
                        {
                            if (write != i)
                                _bodyPartsScratch[write] = _bodyPartsScratch[i];
                            write++;
                        }
                    }
                    if (write < _bodyPartsScratch.Count)
                        _bodyPartsScratch.RemoveRange(write, _bodyPartsScratch.Count - write);
                }

                if (_bodyPartsScratch.Count == 0)
                {
                    result = _emptyBodyParts;
                }
                else
                {
                    if (weapon.WeaponDef.TargetBodyPartsOrder == TargetOrderType.RandomOrder)
                        Base.UnityUtil.Shuffle(_bodyPartsScratch);
                    // Preserve caller ownership across suspended GetShootTargets iterators with a single exact-sized array.
                    result = _bodyPartsScratch.ToArray();
                }
            }
            finally
            {
                _bodyPartsScratch.Clear();
                _addonBfsQueue.Clear();
                _inBodyPartsBfs = false;
            }

            _bodyPartsHits++;
            __result = result;
            return false;
        }

        // =====================================================================
        // #4c TacticalMap.IgnoreMeAndNonVisibleActors (TacticalMap.cs:681-686)
        // =====================================================================
        private sealed class ViewerIgnoreFilter
        {
            private readonly TacticalActorBase _viewer;
            internal readonly Func<CastResult, bool> Delegate;

            internal ViewerIgnoreFilter(TacticalActorBase viewer)
            {
                _viewer = viewer;
                Delegate = Evaluate;
            }

            private bool Evaluate(CastResult r)
            {
                // Call through IgnoreNonVisibleActors so mod postfixes (e.g. TFTV stair ramps / cutout holes) run.
                if (!TacticalMap.IgnoreNonVisibleActors(_viewer, r))
                    return false;
                Collider col = r.Collider;
                ActorComponent ac = col.GetComponentInParent<ActorComponent>();
                if (ac != null && ac == _viewer)
                    return false;
                return !col.CompareTag("WindowPane");
            }
        }

        private static bool _ignoreFilterInitDone;
        private static bool _ignoreFilterReady;
        private static ConditionalWeakTable<TacticalActorBase, Func<CastResult, bool>> _ignoreFilterCache =
            new ConditionalWeakTable<TacticalActorBase, Func<CastResult, bool>>();

        internal static bool InitIgnoreFilterBridge()
        {
            if (_ignoreFilterInitDone)
                return _ignoreFilterReady;
            _ignoreFilterInitDone = true;

            _ignoreFilterReady = AccessTools.Method(
                typeof(TacticalMap),
                nameof(TacticalMap.IgnoreMeAndNonVisibleActors),
                new[] { typeof(TacticalActorBase), typeof(ActorComponent[]) }) != null;
            return _ignoreFilterReady;
        }

        internal static bool IgnoreMeAndNonVisibleActorsPrefix(
            TacticalActorBase viewerActor,
            ActorComponent[] additionalIgnoredActors,
            ref Func<CastResult, bool> __result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcTactical)
                || viewerActor == null
                || (additionalIgnoredActors != null && additionalIgnoredActors.Length != 0))
            {
                return true;
            }

            if (!_ignoreFilterCache.TryGetValue(viewerActor, out Func<CastResult, bool> cached))
            {
                cached = new ViewerIgnoreFilter(viewerActor).Delegate;
                _ignoreFilterCache.Add(viewerActor, cached);
            }

            _ignoreFilterHits++;
            __result = cached;
            return false;
        }

        // =====================================================================
        // #5a DemolitionBody.DestroyEverythingYouTouch (DemolitionBody.cs:34-81)
        // =====================================================================
        private static bool _demolitionInitDone;
        private static bool _demolitionReady;
        private static AccessTools.FieldRef<DemolitionBody, TacticalActor> _demolitionSelfActorRef;
        private static readonly Collider[] _demolitionBuf = new Collider[64];
        private static bool _inDemolition;

        internal static bool InitDemolitionBridge()
        {
            if (_demolitionInitDone)
                return _demolitionReady;
            _demolitionInitDone = true;

            if (AccessTools.Method(typeof(DemolitionBody), "DestroyEverythingYouTouch") == null)
                return false;

            _demolitionSelfActorRef = CreateFieldRef<DemolitionBody, TacticalActor>("_selfActor");
            _demolitionReady = _demolitionSelfActorRef != null;
            return _demolitionReady;
        }

        internal static bool DemolitionDestroyPrefix(DemolitionBody inst)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcTactical) || _inDemolition || inst == null)
                return true;

            Vector3 pos = inst.transform.position;
            float height = inst.Height;
            float radius = inst.Radius;
            int layerMask = UnityLayers.FloorWallsAll | UnityLayers.Default;
            int count = Physics.OverlapCapsuleNonAlloc(pos, pos + new Vector3(0f, height, 0f), radius, _demolitionBuf, layerMask);
            if (count >= _demolitionBuf.Length)
            {
                Array.Clear(_demolitionBuf, 0, _demolitionBuf.Length);
                return true;
            }

            _demolitionHits++;
            _inDemolition = true;
            try
            {
                TacticalActor selfActor = _demolitionSelfActorRef(inst);
                bool canDamageActors = selfActor == null || selfActor.DuringOwnTurn;
                float force = inst.Force;
                float actorsHeight = inst.ActorsHeight;
                float actorsRadiusSq = inst.ActorsRadius * inst.ActorsRadius;

                for (int i = 0; i < count; i++)
                {
                    Collider collider = _demolitionBuf[i];
                    if (collider == null)
                        continue;

                    IDamagableObject dmgObj = collider.gameObject.GetComponent<IDamagableObject>();
                    if (dmgObj != null && dmgObj.GetToughness() < force)
                    {
                        int steps = (int)(height / radius);
                        for (int j = 0; j < steps; j++)
                            dmgObj.ApplyDamage(pos + new Vector3(0f, radius * j, 0f), radius, force);
                    }

                    if (!canDamageActors)
                        continue;

                    TacticalActor actor = collider.gameObject.GetComponent<TacticalActor>();
                    if (actor == null || actor == selfActor)
                        continue;

                    Vector3 actorPos = actor.transform.position;
                    if (actorPos.y > pos.y + actorsHeight || actorPos.y < pos.y)
                        continue;

                    Vector3 delta = actorPos - pos;
                    if (delta.sqrMagnitude < actorsRadiusSq)
                    {
                        Vector3 dir = delta.normalized;
                        actor.ApplyDamage(new DamageResult
                        {
                            ArmorDamage = force,
                            HealthDamage = force,
                            ImpactForce = dir * force,
                            ImpactHit = new CastHit
                            {
                                Collider = collider,
                                Normal = -dir,
                                Point = collider.transform.position
                            },
                            DamageOrigin = pos,
                            Source = inst
                        });
                    }
                }
            }
            finally
            {
                Array.Clear(_demolitionBuf, 0, count);
                _inDemolition = false;
            }

            return false;
        }

        // =====================================================================
        // #5b TacticalNavigationComponent.TriggerWindowBreak / GetOverlappingDoors
        // =====================================================================
        private static bool _navOverlapInitDone;
        private static bool _navOverlapReady;
        private static readonly Collider[] _navWindowBuf = new Collider[128];
        private static readonly List<DestructableBase> _destructableScratch = new List<DestructableBase>(8);
        private static bool _inNavWindow;
        private static readonly Collider[] _navDoorBuf = new Collider[128];
        private static readonly List<SlidingDoor> _doorScratch = new List<SlidingDoor>(8);
        private static readonly SlidingDoor[] _emptyDoors = new SlidingDoor[0];
        private static bool _inNavDoor;

        internal static bool InitNavOverlapBridge()
        {
            if (_navOverlapInitDone)
                return _navOverlapReady;
            _navOverlapInitDone = true;

            _navOverlapReady = AccessTools.Method(typeof(TacticalNavigationComponent), "TriggerWindowBreak", new[] { typeof(Vector3), typeof(Vector3), typeof(Vector3) }) != null
                && AccessTools.Method(typeof(TacticalNavigationComponent), "GetOverlappingDoors", new[] { typeof(Vector3), typeof(Vector3), typeof(Vector3), typeof(SlidingDoor[]).MakeByRefType() }) != null;
            return _navOverlapReady;
        }

        internal static bool TriggerWindowBreakPrefix(TacticalNavigationComponent inst, Vector3 center, Vector3 min, Vector3 max)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcTactical) || _inNavWindow || inst == null)
                return true;

            TacticalActor tacActor = inst.TacticalActor;
            int count = Physics.OverlapBoxNonAlloc(center, (max - min) / 4f, _navWindowBuf, tacActor.Rot, UnityLayers.Objects, QueryTriggerInteraction.Ignore);
            if (count >= _navWindowBuf.Length)
            {
                Array.Clear(_navWindowBuf, 0, _navWindowBuf.Length);
                return true;
            }

            _navWindowHits++;
            _inNavWindow = true;
            try
            {
                bool brokeAny = false;
                for (int i = 0; i < count; i++)
                {
                    Collider collider = _navWindowBuf[i];
                    if (collider == null || !collider.CompareTag("WindowPane"))
                        continue;

                    _destructableScratch.Clear();
                    collider.GetComponentsInChildren(_destructableScratch);
                    for (int j = 0; j < _destructableScratch.Count; j++)
                    {
                        DestructableBase d = _destructableScratch[j];
                        d.ApplyDamage(center, tacActor.transform.forward, 100f);
                        brokeAny = true;
                        Debug.Log(string.Concat(tacActor, " broke window ", d));
                    }
                    _destructableScratch.Clear();
                }

                if (brokeAny)
                    TacticalFactionVision.IncrementKnownCounterToAll(tacActor, KnownState.Located, 1, notifyChange: true);
            }
            finally
            {
                _destructableScratch.Clear();
                Array.Clear(_navWindowBuf, 0, count);
                _inNavWindow = false;
            }

            return false;
        }

        internal static bool GetOverlappingDoorsPrefix(TacticalNavigationComponent inst, Vector3 center, Vector3 min, Vector3 max, ref SlidingDoor[] doors, ref bool __result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcTactical) || _inNavDoor || inst == null)
                return true;

            Vector3 extents = TacticalNavigationComponent.GetDoorsTestBoxExtents(min, max);
            int count = Physics.OverlapBoxNonAlloc(center, extents, _navDoorBuf, inst.TacticalActor.Rot, UnityLayers.Objects);
            if (count >= _navDoorBuf.Length)
            {
                Array.Clear(_navDoorBuf, 0, _navDoorBuf.Length);
                return true;
            }

            _navDoorHits++;
            _inNavDoor = true;
            try
            {
                _doorScratch.Clear();
                for (int i = 0; i < count; i++)
                {
                    Collider col = _navDoorBuf[i];
                    if (col == null)
                        continue;
                    SlidingDoor door = col.gameObject.GetComponentInParent<SlidingDoor>();
                    if ((bool)door)
                        _doorScratch.Add(door);
                }

                if (_doorScratch.Count == 0)
                {
                    doors = _emptyDoors;
                    __result = false;
                }
                else
                {
                    doors = _doorScratch.ToArray();
                    __result = true;
                }
            }
            finally
            {
                _doorScratch.Clear();
                Array.Clear(_navDoorBuf, 0, count);
                _inNavDoor = false;
            }

            return false;
        }

        // =====================================================================
        // #5c TacticalLevelController.LateUpdate & WaitWhileExecutingAbilitiesCrt
        // =====================================================================
        private static bool _tacLevelInitDone;
        private static bool _tacLevelReady;
        private static AccessTools.FieldRef<BaseMap, List<ActorComponent>> _baseMapActorsRef;

        internal static bool InitTacLevelBridge()
        {
            if (_tacLevelInitDone)
                return _tacLevelReady;
            _tacLevelInitDone = true;

            _baseMapActorsRef = CreateFieldRef<BaseMap, List<ActorComponent>>("_actors");
            _tacLevelReady = _baseMapActorsRef != null
                && AccessTools.Method(typeof(TacticalLevelController), "LateUpdate") != null
                && AccessTools.Method(typeof(TacticalLevelController), nameof(TacticalLevelController.WaitWhileExecutingAbilitiesCrt), new[] { typeof(TacticalAbility), typeof(bool) }) != null;
            return _tacLevelReady;
        }

        internal static bool TacticalLevelLateUpdatePrefix(TacticalLevelController inst)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcTactical) || inst == null || inst.Map == null)
                return true;

            _tacLateUpdateHits++;
            List<ActorComponent> actors = _baseMapActorsRef(inst.Map);
            for (int i = 0; i < actors.Count; i++)
            {
                TacticalActorBase actor = actors[i] as TacticalActorBase;
                if (actor != null && (bool)actor.TacticalPerceptionBase && actor.AddonsManager != null)
                    actor.TacticalPerceptionBase.RefreshCollidersMode();
            }
            return false;
        }

        internal static bool WaitWhileExecutingAbilitiesPrefix(
            TacticalLevelController inst,
            TacticalAbility ignoreAbility,
            bool ignoreReactions,
            ref IEnumerator<NextUpdate> __result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcTactical) || inst == null || inst.Map == null)
                return true;

            __result = WaitWhileExecutingAbilitiesFast(inst.Map, ignoreAbility, ignoreReactions);
            return false;
        }

        private static IEnumerator<NextUpdate> WaitWhileExecutingAbilitiesFast(BaseMap map, TacticalAbility ignoreAbility, bool ignoreReactions)
        {
            List<ActorComponent> actors = _baseMapActorsRef(map);
            while (AnyActorExecutingAbility(actors, ignoreAbility, ignoreReactions))
            {
                yield return NextUpdate.NextFrame;
            }
        }

        private static bool AnyActorExecutingAbility(List<ActorComponent> actors, TacticalAbility ignoreAbility, bool ignoreReactions)
        {
            _waitExecChecks++;
            for (int i = 0; i < actors.Count; i++)
            {
                TacticalActor actor = actors[i] as TacticalActor;
                if (actor == null)
                    continue;

                List<TacticalAbility> executing = actor.ExecutingAbilities;
                for (int j = 0; j < executing.Count; j++)
                {
                    TacticalAbility ab = executing[j];
                    if ((ignoreAbility == null || ab != ignoreAbility)
                        && !(ab is IdleAbility)
                        && (!ignoreReactions || !(ab is TacticalHurtReactionAbility)))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        // =====================================================================
        // #6 TacticalActorBase.GetDamageMultiplier* + DamagePayload.CalculateDamageResultForAiTarget
        // =====================================================================
        private static bool _dmgMultInitDone;
        private static bool _dmgMultReady;
        private static bool _aiDmgCalcInitDone;
        private static bool _aiDmgCalcReady;
        private static AccessTools.FieldRef<ActorComponent, List<Ability>> _actorAbilitiesRef;
        private static AccessTools.FieldRef<DamageMultiplierStatus, string> _dmgMultStatusTargetSlotRef;
        private static AccessTools.FieldRef<CharacterBodyState, HashSet<ItemSlot>> _bodyHealthSlotsRef;

        internal static bool InitDamageMultipliersBridge()
        {
            if (_dmgMultInitDone)
                return _dmgMultReady;
            _dmgMultInitDone = true;

            _actorAbilitiesRef = CreateFieldRef<ActorComponent, List<Ability>>("<Abilities>k__BackingField");
            _dmgMultStatusTargetSlotRef = CreateFieldRef<DamageMultiplierStatus, string>("_targetSlotName");

            _dmgMultReady = _actorAbilitiesRef != null
                && _dmgMultStatusTargetSlotRef != null
                && AccessTools.Method(typeof(TacticalActorBase), nameof(TacticalActorBase.GetDamageMultiplierFor), new[] { typeof(DamageTypeBaseEffectDef), typeof(object) }) != null;
            return _dmgMultReady;
        }

        internal static bool InitAiDamageCalcBridge()
        {
            if (_aiDmgCalcInitDone)
                return _aiDmgCalcReady;
            _aiDmgCalcInitDone = true;

            _bodyHealthSlotsRef = CreateFieldRef<CharacterBodyState, HashSet<ItemSlot>>("_healthSlots");
            _aiDmgCalcReady = _bodyHealthSlotsRef != null
                && AccessTools.Method(typeof(DamagePayload), nameof(DamagePayload.CalculateDamageResultForAiTarget), new[] { typeof(TacticalActorBase), typeof(IDamageReceiver), typeof(DamageResult).MakeByRefType() }) != null;
            return _aiDmgCalcReady;
        }

        private static bool HasAnyTargetSlotName(TacStatus tacStatus)
        {
            Type t = tacStatus.GetType();
            if (t == typeof(DamageMultiplierStatus))
                return !string.IsNullOrEmpty(_dmgMultStatusTargetSlotRef((DamageMultiplierStatus)tacStatus));
            if (t == typeof(TacStatus))
                return tacStatus.Target != null;

            using (IEnumerator<string> e = tacStatus.GetTargetSlotsNames().GetEnumerator())
            {
                return e.MoveNext();
            }
        }

        internal static bool GetDamageMultiplierForPrefix(
            TacticalActorBase inst,
            DamageTypeBaseEffectDef damageType,
            object source,
            ref float __result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcTactical) || inst == null)
                return true;

            _dmgMultForHits++;
            const int incomingFlag = (int)DamageMultiplierType.Incoming;
            bool hasDamageType = damageType != null;
            float num = 1f;

            List<Ability> abilities = _actorAbilitiesRef(inst);
            int abCount = abilities.Count;
            for (int i = 0; i < abCount; i++)
            {
                Ability ab = abilities[i];
                if (ab is TacticalAbility)
                {
                    IDamageMultiplier dm = ab as IDamageMultiplier;
                    if (dm != null
                        && ((int)dm.MultiplierType & incomingFlag) == incomingFlag
                        && (!hasDamageType || dm.AffectsDamageType(damageType)))
                    {
                        num *= dm.GetMultiplier(source, inst);
                    }
                }
            }

            StatusComponent statusComp = inst.Status;
            if (statusComp != null)
            {
                List<Status> statuses = statusComp.Statuses;
                int stCount = statuses.Count;
                for (int i = 0; i < stCount; i++)
                {
                    Status st = statuses[i];
                    IDamageMultiplier dm = st as IDamageMultiplier;
                    if (dm != null
                        && ((int)dm.MultiplierType & incomingFlag) == incomingFlag
                        && (!hasDamageType || dm.AffectsDamageType(damageType)))
                    {
                        TacStatus tacStatus = st as TacStatus;
                        if (tacStatus == null || !HasAnyTargetSlotName(tacStatus))
                            num *= dm.GetMultiplier(source, inst);
                    }
                }
            }

            __result = num;
            return false;
        }

        internal static bool CalculateDamageResultForAiTargetPrefix(
            DamagePayload inst,
            TacticalActorBase targetActorBase,
            IDamageReceiver receiver,
            ref DamageResult damageResult)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcTactical) || inst == null)
                return true;

            _aiDmgCalcHits++;
            List<DamageKeywordPair> keywords = inst.DamageKeywords;
            int count = keywords.Count;
            TacticalActor tacticalActor = receiver as TacticalActor;

            for (int i = 0; i < count; i++)
            {
                DamageKeywordPair item = keywords[i];
                if (!item.DamageKeywordDef.UseForAiVulnerabilityCheck)
                    continue;

                float keywordValue = item.Value * receiver.GetDamageMultiplierFor(item.DamageKeywordDef.DamageTypeDef, inst);
                float armor = 0f;
                if (tacticalActor != null)
                {
                    HashSet<ItemSlot> healthSlots = _bodyHealthSlotsRef(tacticalActor.BodyState);
                    foreach (ItemSlot healthSlot in healthSlots)
                        armor = Mathf.Max(armor, healthSlot.GetArmor());
                }
                else
                {
                    armor = receiver.GetArmor();
                }

                armor -= inst.GenerateArmourPiercingAmount();
                item.DamageKeywordDef.ApplyAiEvaluationEffect(targetActorBase, keywordValue, armor, ref damageResult);
            }

            return false;
        }

        // =====================================================================
        // #7 PhoenixPoint.Tactical.UI.Utils.TiltForTerrain (Utils.cs:145-230)
        // =====================================================================
        private struct TiltCacheEntry
        {
            internal Vector3 Pos;
            internal int Mask;
            internal NavAreas Areas;
            internal int Version;
        }

        private static bool _tiltInitDone;
        private static bool _tiltReady;
        private static int _tiltVersion;
        private static bool _inTilt;
        private static readonly Dictionary<int, TiltCacheEntry> _tiltCache = new Dictionary<int, TiltCacheEntry>(64);
        private static readonly PhysicsCast _tiltCast = new PhysicsCast();
        private static readonly float[] _tiltHeights = new float[5];
        private static readonly List<Vector3> _tiltVertList = new List<Vector3>(8);
        private static readonly int _tiltXId = Shader.PropertyToID("_TiltX");
        private static readonly int _tiltZId = Shader.PropertyToID("_TiltZ");

        internal static bool InitTiltForTerrainBridge()
        {
            if (_tiltInitDone)
                return _tiltReady;
            _tiltInitDone = true;

            _tiltReady = AccessTools.Method(
                typeof(TacUiUtils),
                nameof(TacUiUtils.TiltForTerrain),
                new[] { typeof(TacticalViewContext), typeof(GroundMarker), typeof(LayerMask) }) != null
                && AccessTools.Method(
                    typeof(TacticalNavLinkCreator),
                    nameof(TacticalNavLinkCreator.UpdateNavLinks),
                    new[] { typeof(Bounds) }) != null;
            return _tiltReady;
        }

        internal static void InvalidateTiltCache()
        {
            _tiltVersion++;
        }

        private static float GetNavHeightAtFast(TacticalViewContext context, Vector3 center, LayerMask mask, NavAreas areas)
        {
            float navHeight = context.Map.GetNavHeightAt(center, areas);
            if (!float.IsNaN(navHeight))
                return navHeight;

            _tiltCast.Reset();
            _tiltCast.LayerMask = mask;
            _tiltCast.SetLine(center + Vector3.up * 1.5f, center - Vector3.up * 1.5f);
            if (_tiltCast.CastAndReset() && _tiltCast.Results[0].HitIsValid)
                return _tiltCast.Results[0].Point.y;
            return center.y;
        }

        private static void SegmentObjectFast(Transform objectTransform, float[] heights)
        {
            int childCount = objectTransform.childCount;
            for (int i = 0; i < childCount; i++)
                SegmentObjectFast(objectTransform.GetChild(i), heights);

            MeshFilter mf = objectTransform.GetComponent<MeshFilter>();
            if (mf == null)
                return;

            Mesh sharedMesh = mf.sharedMesh;
            if (sharedMesh == null)
                return;

            int vertexCount = sharedMesh.vertexCount;
            if (heights.Length != vertexCount)
            {
                MeshRenderer mr = objectTransform.GetComponent<MeshRenderer>();
                if (mr != null)
                {
                    Material mat = mr.material;
                    if (mat != null)
                    {
                        float tiltZ = (heights[1] + heights[2] - heights[4] - heights[3]) * 0.5f;
                        float tiltX = (heights[1] - heights[2] + heights[4] - heights[3]) * 0.5f;
                        mat.SetFloat(_tiltXId, tiltX);
                        mat.SetFloat(_tiltZId, tiltZ);
                    }
                }
                return;
            }

            _tiltVertList.Clear();
            sharedMesh.GetVertices(_tiltVertList);
            if (_tiltVertList.Count == vertexCount)
            {
                for (int i = 0; i < vertexCount; i++)
                {
                    Vector3 v = _tiltVertList[i];
                    v.z = -heights[i];
                    _tiltVertList[i] = v;
                }
                mf.mesh.SetVertices(_tiltVertList);
            }
            _tiltVertList.Clear();
        }

        internal static bool TiltForTerrainPrefix(TacticalViewContext context, GroundMarker marker, LayerMask mask)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcTactical) || _inTilt || context == null || marker == null || marker.VisualObject == null)
                return true;

            GameObject vis = marker.VisualObject;
            int id = vis.GetInstanceID();
            Vector3 position = vis.transform.position;
            NavAreas areas = marker.Areas;
            int maskVal = mask.value;

            if (_tiltCache.TryGetValue(id, out TiltCacheEntry cached)
                && cached.Pos == position
                && cached.Mask == maskVal
                && cached.Areas.AreaMask == areas.AreaMask
                && cached.Version == _tiltVersion)
            {
                _tiltCacheHits++;
                return false;
            }

            _tiltMissRuns++;
            _inTilt = true;
            try
            {
                _tiltCast.Reset();
                _tiltCast.LayerMask = mask;
                _tiltCast.SetLine(position + Vector3.up * 1.5f, position - Vector3.up * 1.5f);
                if (_tiltCast.CastAndReset() && _tiltCast.Results[0].HitIsValid)
                {
                    Vector3 point = _tiltCast.Results[0].Point;
                    const float offset = 0.95f * 0.5f;
                    float h4 = GetNavHeightAtFast(context, point + (Vector3.left + Vector3.forward) * offset, mask, areas) - point.y;
                    float h1 = GetNavHeightAtFast(context, point + (Vector3.right + Vector3.forward) * offset, mask, areas) - point.y;
                    float h3 = GetNavHeightAtFast(context, point + (Vector3.left + Vector3.back) * offset, mask, areas) - point.y;
                    float h2 = GetNavHeightAtFast(context, point + (Vector3.right + Vector3.back) * offset, mask, areas) - point.y;

                    _tiltHeights[0] = 0f;
                    _tiltHeights[1] = h1;
                    _tiltHeights[2] = h2;
                    _tiltHeights[3] = h3;
                    _tiltHeights[4] = h4;
                    SegmentObjectFast(vis.transform, _tiltHeights);

                    if (_tiltCache.Count >= 512)
                        _tiltCache.Clear();
                    _tiltCache[id] = new TiltCacheEntry
                    {
                        Pos = position,
                        Mask = maskVal,
                        Areas = areas,
                        Version = _tiltVersion
                    };
                }
            }
            finally
            {
                _tiltVertList.Clear();
                _inTilt = false;
            }

            return false;
        }

        // =====================================================================
        // #8 TacticalVoxelMatrix.UpdateEntities (TacticalVoxelMatrix.cs:544-593)
        // =====================================================================
        private static bool _voxelInitDone;
        private static bool _voxelReady;
        private static bool _inVoxelUpdate;
        private static AccessTools.FieldRef<TacticalVoxelMatrix, int> _voxelVisitedRef;
        private static AccessTools.FieldRef<TacticalVoxelMatrix, List<TacticalVoxelEntity>> _voxelEntitiesRef;
        private static AccessTools.FieldRef<TacticalVoxelMatrix, TacticalVoxel[]> _voxelArrayRef;
        private static AccessTools.FieldRef<TacticalVoxelMatrix, Vector3Int> _voxelDimsRef;
        private static AccessTools.FieldRef<TacticalVoxelMatrix, PhysicsCast> _voxelCastRef;

        private static ConditionalWeakTable<TacticalVoxelMatrix, List<TacticalVoxelEntity>> _voxelEntityPools =
            new ConditionalWeakTable<TacticalVoxelMatrix, List<TacticalVoxelEntity>>();
        private static readonly Queue<TacticalVoxel> _voxelQueue = new Queue<TacticalVoxel>(64);
        private static readonly List<TacticalVoxel> _voxelTouchingScratch = new List<TacticalVoxel>(64);
        private static readonly List<TacticalVoxel> _voxelNotTouchingScratch = new List<TacticalVoxel>(64);

        // Exact _neighborsMasks order: Forward, Back, Right, Left (0..3 horizontal), Up, Down (4..5 vertical).
        private static readonly Vector3Int[] _voxelDirsInt =
        {
            new Vector3Int(0, 0, 1),
            new Vector3Int(0, 0, -1),
            new Vector3Int(1, 0, 0),
            new Vector3Int(-1, 0, 0),
            new Vector3Int(0, 1, 0),
            new Vector3Int(0, -1, 0)
        };

        private static readonly Vector3[] _voxelDirsVec =
        {
            Vector3.forward,
            Vector3.back,
            Vector3.right,
            Vector3.left,
            Vector3.up,
            Vector3.down
        };

        internal static bool InitVoxelEntitiesBridge()
        {
            if (_voxelInitDone)
                return _voxelReady;
            _voxelInitDone = true;

            if (AccessTools.Method(typeof(TacticalVoxelMatrix), "UpdateEntities") == null)
                return false;

            _voxelVisitedRef = CreateFieldRef<TacticalVoxelMatrix, int>("_visitedRefCount");
            _voxelEntitiesRef = CreateFieldRef<TacticalVoxelMatrix, List<TacticalVoxelEntity>>("_entities");
            _voxelArrayRef = CreateFieldRef<TacticalVoxelMatrix, TacticalVoxel[]>("_voxels");
            _voxelDimsRef = CreateFieldRef<TacticalVoxelMatrix, Vector3Int>("_dimensions");
            _voxelCastRef = CreateFieldRef<TacticalVoxelMatrix, PhysicsCast>("_floorsWallsCast");

            _voxelReady = _voxelVisitedRef != null
                && _voxelEntitiesRef != null
                && _voxelArrayRef != null
                && _voxelDimsRef != null
                && _voxelCastRef != null;
            return _voxelReady;
        }

        internal static bool UpdateEntitiesPrefix(TacticalVoxelMatrix inst)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcTactical) || _inVoxelUpdate || inst == null)
                return true;

            TacticalVoxel[] voxels = _voxelArrayRef(inst);
            List<TacticalVoxelEntity> entities = _voxelEntitiesRef(inst);
            PhysicsCast floorsWallsCast = _voxelCastRef(inst);
            if (voxels == null || entities == null || floorsWallsCast == null)
                return true;

            _voxelUpdateHits++;
            _inVoxelUpdate = true;
            try
            {
                int visitedRefCount = ++_voxelVisitedRef(inst);
                List<TacticalVoxelEntity> entityPool = _voxelEntityPools.GetOrCreateValue(inst);
                for (int i = 0; i < entities.Count; i++)
                {
                    TacticalVoxelEntity oldEntity = entities[i];
                    if (oldEntity != null)
                    {
                        if (oldEntity.Voxels != null)
                            oldEntity.Voxels.Clear();
                        oldEntity.MinIndices = default;
                        oldEntity.MaxIndices = default;
                        oldEntity.IsTouchingGround = false;
                        entityPool.Add(oldEntity);
                    }
                }
                entities.Clear();
                Vector3Int dim = _voxelDimsRef(inst);
                int dimX = dim.x;
                int dimY = dim.y;
                int dimZ = dim.z;
                float blobHeight = inst.BlobHeight;
                float halfBlobHeight = blobHeight * 0.5f;

                _voxelQueue.Clear();
                int total = voxels.Length;
                for (int vIdx = 0; vIdx < total; vIdx++)
                {
                    TacticalVoxel root = voxels[vIdx];
                    if (root == null || root.VisitedRefCount == visitedRefCount)
                        continue;

                    root.VisitedRefCount = visitedRefCount;
                    if (root.IsEmpty())
                        continue;

                    TacticalVoxelType rootType = root.GetVoxelType();
                    TacticalVoxelEntity entity;
                    List<TacticalVoxel> entityVoxels;
                    int poolLast = entityPool.Count - 1;
                    if (poolLast >= 0)
                    {
                        entity = entityPool[poolLast];
                        entityPool.RemoveAt(poolLast);
                        entityVoxels = entity.Voxels;
                        if (entityVoxels == null)
                        {
                            entityVoxels = new List<TacticalVoxel>();
                            entity.Voxels = entityVoxels;
                        }
                    }
                    else
                    {
                        entity = new TacticalVoxelEntity();
                        entityVoxels = new List<TacticalVoxel>();
                        entity.Voxels = entityVoxels;
                    }
                    entities.Add(entity);

                    _voxelQueue.Enqueue(root);
                    while (_voxelQueue.Count > 0)
                    {
                        TacticalVoxel cur = _voxelQueue.Dequeue();
                        entityVoxels.Add(cur);

                        Vector3Int curIdx = cur.Indices;
                        Vector3 rayOrigin = cur.Position + Vector3.up * (cur.Scale.y * 0.5f);
                        float scaleY = cur.Scale.y;
                        int horizCount = 0;

                        for (int d = 0; d < 6; d++)
                        {
                            Vector3Int dir = _voxelDirsInt[d];
                            int nx = curIdx.x + dir.x;
                            int ny = curIdx.y + dir.y;
                            int nz = curIdx.z + dir.z;
                            if (nx < 0 || nx >= dimX || ny < 0 || ny >= dimY || nz < 0 || nz >= dimZ)
                                continue;

                            TacticalVoxel neighbor = voxels[ny + dimY * (nx + dimX * nz)];
                            if (neighbor == null)
                                continue;

                            TacticalVoxelType nType = neighbor.GetVoxelType();
                            bool typeMatch = (nType == TacticalVoxelType.Empty && (rootType == TacticalVoxelType.Empty || rootType == TacticalVoxelType.All))
                                || (nType & rootType) != TacticalVoxelType.Empty;
                            if (!typeMatch)
                                continue;

                            floorsWallsCast.Ray = new Ray(rayOrigin, _voxelDirsVec[d]);
                            floorsWallsCast.MaxDistance = d >= 4 ? scaleY : 1f;
                            if (floorsWallsCast.Cast())
                                continue;

                            if (d < 4)
                                horizCount++;

                            if (neighbor.VisitedRefCount != visitedRefCount)
                            {
                                _voxelQueue.Enqueue(neighbor);
                                neighbor.VisitedRefCount = visitedRefCount;
                            }
                        }

                        cur.SetIsBorder(horizCount != 4);
                    }

                    // Inline PopulateEntityMetaData using pooled scratch lists.
                    _voxelTouchingScratch.Clear();
                    _voxelNotTouchingScratch.Clear();
                    Vector3Int minIndices = new Vector3Int(int.MaxValue, int.MaxValue, int.MaxValue);
                    Vector3Int maxIndices = new Vector3Int(int.MinValue, int.MinValue, int.MinValue);
                    bool anyTouching = false;

                    int evCount = entityVoxels.Count;
                    for (int i = 0; i < evCount; i++)
                    {
                        TacticalVoxel voxel = entityVoxels[i];
                        Vector3Int vi = voxel.Indices;
                        if (minIndices.x > vi.x) minIndices.x = vi.x;
                        if (maxIndices.x < vi.x) maxIndices.x = vi.x;
                        if (minIndices.y > vi.y) minIndices.y = vi.y;
                        if (maxIndices.y < vi.y) maxIndices.y = vi.y;
                        if (minIndices.z > vi.z) minIndices.z = vi.z;
                        if (maxIndices.z < vi.z) maxIndices.z = vi.z;

                        floorsWallsCast.MaxDistance = blobHeight;
                        floorsWallsCast.Ray = new Ray(voxel.Position + Vector3.up * halfBlobHeight, Vector3.down);
                        if (floorsWallsCast.Cast())
                        {
                            anyTouching = true;
                            _voxelTouchingScratch.Add(voxel);
                        }
                        else
                        {
                            _voxelNotTouchingScratch.Add(voxel);
                        }
                    }

                    entity.MinIndices = minIndices;
                    entity.MaxIndices = maxIndices;
                    entity.IsTouchingGround = anyTouching;

                    for (int i = 0; i < _voxelTouchingScratch.Count; i++)
                        _voxelTouchingScratch[i].SetTouchingGround(touching: true);
                    for (int i = 0; i < _voxelNotTouchingScratch.Count; i++)
                        _voxelNotTouchingScratch[i].SetTouchingGround(touching: false);
                }
            }
            finally
            {
                _voxelQueue.Clear();
                _voxelTouchingScratch.Clear();
                _voxelNotTouchingScratch.Clear();
                _inVoxelUpdate = false;
            }

            return false;
        }
    }

    // =========================================================================
    // Harmony patch entries (auto-discovered via PatchAll; each gracefully no-ops)
    // =========================================================================

    [HarmonyPatch(typeof(PhysicsCast), "OverlapOrCast")]
    internal static class PerfGcTactical_PhysicsCast_OverlapOrCast_Patch
    {
        static bool Prepare() => PerfGcTactical.InitPhysicsCastBridge();

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            List<CodeInstruction> codes = new List<CodeInstruction>(instructions);
            MethodInfo setCap = PerfGcTactical.ListCastResultSetCapacityMethod;
            MethodInfo helper = PerfGcTactical.EnsureCastResultsCapacityMethod;
            if (setCap == null || helper == null)
                return codes;

            for (int i = 0; i < codes.Count; i++)
            {
                if (codes[i].opcode == OpCodes.Callvirt && Equals(codes[i].operand, setCap))
                {
                    codes[i].opcode = OpCodes.Call;
                    codes[i].operand = helper;
                }
            }
            return codes;
        }
    }

    [HarmonyPatch(typeof(TacSituationCache), nameof(TacSituationCache.Invalidate))]
    internal static class PerfGcTactical_TacSituationCache_Invalidate_Patch
    {
        static bool Prepare() => PerfGcTactical.InitSituationCacheBridge();
        static void Postfix(TacSituationCache __instance) => PerfGcTactical.TacSituationCacheInvalidatePostfix(__instance);
    }

    [HarmonyPatch(typeof(UIStateFreeCam), "UpdatePredictionsForDamageReceiver", new[] { typeof(IDamageReceiver) })]
    internal static class PerfGcTactical_UIStateFreeCam_UpdatePredictions_Patch
    {
        static bool Prepare() => PerfGcTactical.InitFreeCamEvictBridge();
        static void Prefix(UIStateFreeCam __instance) => PerfGcTactical.FreeCamUpdatePredictionsPrefix(__instance);
    }

    [HarmonyPatch(
        typeof(TacSituationCache),
        nameof(TacSituationCache.GetPredictionForTargetActor),
        new[] { typeof(Weapon), typeof(float), typeof(Vector3), typeof(TacticalAbilityTarget), typeof(bool), typeof(int), typeof(TacticalAbility) })]
    internal static class PerfGcTactical_TacSituationCache_GetPredictionForTargetActor_Patch
    {
        static bool Prepare() => PerfGcTactical.InitSituationCacheBridge();

        static bool Prefix(
            TacSituationCache __instance,
            Weapon weapon,
            float projectilesSpreadMultiplier,
            Vector3 shooterPosition,
            TacticalAbilityTarget target,
            bool simulation,
            TacticalAbility ability,
            ref DamagePrediction __result,
            out bool __state)
        {
            return PerfGcTactical.GetPredictionForTargetActorPrefix(
                __instance, weapon, projectilesSpreadMultiplier, shooterPosition, target, simulation, ability, ref __result, out __state);
        }

        static void Postfix(
            TacSituationCache __instance,
            Weapon weapon,
            float projectilesSpreadMultiplier,
            Vector3 shooterPosition,
            TacticalAbilityTarget target,
            bool simulation,
            TacticalAbility ability,
            DamagePrediction __result,
            bool __state)
        {
            PerfGcTactical.GetPredictionForTargetActorPostfix(
                __instance, weapon, projectilesSpreadMultiplier, shooterPosition, target, simulation, ability, __result, __state);
        }
    }

    [HarmonyPatch(typeof(BaseMap), nameof(BaseMap.RegisterActor))]
    internal static class PerfGcTactical_BaseMap_RegisterActor_Patch
    {
        static bool Prepare() => PerfGcTactical.InitDummyLockBridge();
        static void Postfix() => PerfGcTactical.OnMapActorsChanged();
    }

    [HarmonyPatch(typeof(BaseMap), nameof(BaseMap.UnregisterActor))]
    internal static class PerfGcTactical_BaseMap_UnregisterActor_Patch
    {
        static bool Prepare() => PerfGcTactical.InitDummyLockBridge();
        static void Postfix() => PerfGcTactical.OnMapActorsChanged();
    }

    [HarmonyPatch(typeof(TacticalPerceptionBase), nameof(TacticalPerceptionBase.SetInteractable), new[] { typeof(bool) })]
    internal static class PerfGcTactical_TacticalPerceptionBase_SetInteractable_Patch
    {
        static bool Prepare() => PerfGcTactical.InitDummyLockBridge();
        static void Postfix() => PerfGcTactical.OnMapActorsChanged();
    }

    [HarmonyPatch(typeof(MultiForceDummyTargetableLock), nameof(MultiForceDummyTargetableLock.Add), new[] { typeof(IEnumerable<TacticalActorBase>) })]
    internal static class PerfGcTactical_DummyLock_AddBase_Patch
    {
        static bool Prepare() => PerfGcTactical.InitDummyLockBridge();
        static void Prefix() => PerfGcTactical.DummyLockAddBasePrefix();
        static void Finalizer() => PerfGcTactical.DummyLockAddBaseFinalizer();
    }

    [HarmonyPatch(typeof(MultiForceDummyTargetableLock), nameof(MultiForceDummyTargetableLock.Add), new[] { typeof(IEnumerable<TacticalActor>) })]
    internal static class PerfGcTactical_DummyLock_AddActors_Patch
    {
        static bool Prepare() => PerfGcTactical.InitDummyLockBridge();

        // Run before TFTV DeadTargetCollider prefix replaces __0 with .Where().ToList().
        [HarmonyPriority(Priority.High)]
        static void Prefix(IEnumerable<TacticalActor> actors, out BaseMap __state) =>
            PerfGcTactical.DummyLockAddActorsPrefix(actors, out __state);

        static void Postfix(MultiForceDummyTargetableLock __instance, BaseMap __state) =>
            PerfGcTactical.DummyLockAddActorsPostfix(__instance, __state);
    }

    [HarmonyPatch(typeof(MultiForceDummyTargetableLock), nameof(MultiForceDummyTargetableLock.Dispose))]
    internal static class PerfGcTactical_DummyLock_Dispose_Patch
    {
        static bool Prepare() => PerfGcTactical.InitDummyLockBridge();
        static void Prefix(MultiForceDummyTargetableLock __instance) => PerfGcTactical.DummyLockDisposePrefix(__instance);
    }

    [HarmonyPatch(typeof(TacticalPerception), nameof(TacticalPerception.GetBestShootPositionFor))]
    internal static class PerfGcTactical_TacticalPerception_GetBestShootPositionFor_Patch
    {
        static bool Prepare() => PerfGcTactical.InitDummyLockBridge();

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            List<CodeInstruction> codes = new List<CodeInstruction>(instructions);
            MethodInfo getActors = PerfGcTactical.BaseMapGetTacticalActorsMethod;
            ConstructorInfo lockCtor = PerfGcTactical.DummyLockCtorMethod;
            MethodInfo helper = PerfGcTactical.AcquireDummyLockIfNeededMethod;
            if (getActors == null || lockCtor == null || helper == null)
                return codes;

            for (int i = 0; i + 2 < codes.Count; i++)
            {
                if (codes[i].opcode == OpCodes.Ldnull
                    && codes[i + 1].opcode == OpCodes.Callvirt
                    && Equals(codes[i + 1].operand, getActors)
                    && codes[i + 2].opcode == OpCodes.Newobj
                    && Equals(codes[i + 2].operand, lockCtor))
                {
                    codes[i].opcode = OpCodes.Call;
                    codes[i].operand = helper;
                    codes[i + 1].opcode = OpCodes.Nop;
                    codes[i + 1].operand = null;
                    codes[i + 2].opcode = OpCodes.Nop;
                    codes[i + 2].operand = null;
                }
            }
            return codes;
        }
    }

    [HarmonyPatch(typeof(Weapon), nameof(Weapon.GetTargetBodyParts), new[] { typeof(TacticalActorBase) })]
    internal static class PerfGcTactical_Weapon_GetTargetBodyParts_Patch
    {
        static bool Prepare() => PerfGcTactical.InitBodyPartsBridge();
        static bool Prefix(Weapon __instance, TacticalActorBase targetActor, ref IEnumerable<BodyPartAspect> __result) =>
            PerfGcTactical.GetTargetBodyPartsPrefix(__instance, targetActor, ref __result);
    }

    [HarmonyPatch(typeof(TacticalMap), nameof(TacticalMap.IgnoreMeAndNonVisibleActors), new[] { typeof(TacticalActorBase), typeof(ActorComponent[]) })]
    internal static class PerfGcTactical_TacticalMap_IgnoreMeAndNonVisibleActors_Patch
    {
        static bool Prepare() => PerfGcTactical.InitIgnoreFilterBridge();

        // Low priority so other mods' Prefixes run before our cached replacement.
        [HarmonyPriority(Priority.Low)]
        static bool Prefix(TacticalActorBase viewerActor, ActorComponent[] additionalIgnoredActors, ref Func<CastResult, bool> __result) =>
            PerfGcTactical.IgnoreMeAndNonVisibleActorsPrefix(viewerActor, additionalIgnoredActors, ref __result);
    }

    [HarmonyPatch(typeof(DemolitionBody), "DestroyEverythingYouTouch")]
    internal static class PerfGcTactical_DemolitionBody_Destroy_Patch
    {
        static bool Prepare() => PerfGcTactical.InitDemolitionBridge();
        static bool Prefix(DemolitionBody __instance) => PerfGcTactical.DemolitionDestroyPrefix(__instance);
    }

    [HarmonyPatch(typeof(TacticalNavigationComponent), "TriggerWindowBreak", new[] { typeof(Vector3), typeof(Vector3), typeof(Vector3) })]
    internal static class PerfGcTactical_TacticalNav_TriggerWindowBreak_Patch
    {
        static bool Prepare() => PerfGcTactical.InitNavOverlapBridge();
        static bool Prefix(TacticalNavigationComponent __instance, Vector3 center, Vector3 min, Vector3 max) =>
            PerfGcTactical.TriggerWindowBreakPrefix(__instance, center, min, max);
    }

    [HarmonyPatch(
        typeof(TacticalNavigationComponent),
        "GetOverlappingDoors",
        new[] { typeof(Vector3), typeof(Vector3), typeof(Vector3), typeof(SlidingDoor[]) },
        new[] { ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Out })]
    internal static class PerfGcTactical_TacticalNav_GetOverlappingDoors_Patch
    {
        static bool Prepare() => PerfGcTactical.InitNavOverlapBridge();
        static bool Prefix(TacticalNavigationComponent __instance, Vector3 center, Vector3 min, Vector3 max, ref SlidingDoor[] doors, ref bool __result) =>
            PerfGcTactical.GetOverlappingDoorsPrefix(__instance, center, min, max, ref doors, ref __result);
    }

    [HarmonyPatch(typeof(TacticalLevelController), "LateUpdate")]
    internal static class PerfGcTactical_TacticalLevel_LateUpdate_Patch
    {
        static bool Prepare() => PerfGcTactical.InitTacLevelBridge();
        static bool Prefix(TacticalLevelController __instance) => PerfGcTactical.TacticalLevelLateUpdatePrefix(__instance);
    }

    [HarmonyPatch(typeof(TacticalLevelController), nameof(TacticalLevelController.WaitWhileExecutingAbilitiesCrt), new[] { typeof(TacticalAbility), typeof(bool) })]
    internal static class PerfGcTactical_TacticalLevel_WaitWhileExecutingAbilities_Patch
    {
        static bool Prepare() => PerfGcTactical.InitTacLevelBridge();
        static bool Prefix(TacticalLevelController __instance, TacticalAbility ignoreAbility, bool ignoreReactions, ref IEnumerator<NextUpdate> __result) =>
            PerfGcTactical.WaitWhileExecutingAbilitiesPrefix(__instance, ignoreAbility, ignoreReactions, ref __result);
    }

    [HarmonyPatch(typeof(TacticalActorBase), nameof(TacticalActorBase.GetDamageMultiplierFor), new[] { typeof(DamageTypeBaseEffectDef), typeof(object) })]
    internal static class PerfGcTactical_TacticalActorBase_GetDamageMultiplierFor_Patch
    {
        static bool Prepare() => PerfGcTactical.InitDamageMultipliersBridge();
        static bool Prefix(TacticalActorBase __instance, DamageTypeBaseEffectDef damageType, object source, ref float __result) =>
            PerfGcTactical.GetDamageMultiplierForPrefix(__instance, damageType, source, ref __result);
    }

    [HarmonyPatch(
        typeof(DamagePayload),
        nameof(DamagePayload.CalculateDamageResultForAiTarget),
        new[] { typeof(TacticalActorBase), typeof(IDamageReceiver), typeof(DamageResult) },
        new[] { ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Ref })]
    internal static class PerfGcTactical_DamagePayload_CalculateDamageResultForAiTarget_Patch
    {
        static bool Prepare() => PerfGcTactical.InitAiDamageCalcBridge();

        // Low priority so mod Prefixes (e.g. TFTVAIHitChance) run first.
        [HarmonyPriority(Priority.Low)]
        static bool Prefix(DamagePayload __instance, TacticalActorBase targetActorBase, IDamageReceiver receiver, ref DamageResult damageResult) =>
            PerfGcTactical.CalculateDamageResultForAiTargetPrefix(__instance, targetActorBase, receiver, ref damageResult);
    }

    [HarmonyPatch(typeof(TacUiUtils), nameof(TacUiUtils.TiltForTerrain), new[] { typeof(TacticalViewContext), typeof(GroundMarker), typeof(LayerMask) })]
    internal static class PerfGcTactical_UiUtils_TiltForTerrain_Patch
    {
        static bool Prepare() => PerfGcTactical.InitTiltForTerrainBridge();
        static bool Prefix(TacticalViewContext context, GroundMarker marker, LayerMask mask) =>
            PerfGcTactical.TiltForTerrainPrefix(context, marker, mask);
    }

    [HarmonyPatch(typeof(TacticalNavLinkCreator), nameof(TacticalNavLinkCreator.UpdateNavLinks), new[] { typeof(Bounds) })]
    internal static class PerfGcTactical_TacticalNavLinkCreator_UpdateNavLinks_Patch
    {
        static bool Prepare() => PerfGcTactical.InitTiltForTerrainBridge();
        static void Postfix() => PerfGcTactical.InvalidateTiltCache();
    }

    [HarmonyPatch(typeof(TacticalVoxelMatrix), "UpdateEntities")]
    internal static class PerfGcTactical_TacticalVoxelMatrix_UpdateEntities_Patch
    {
        static bool Prepare() => PerfGcTactical.InitVoxelEntitiesBridge();
        static bool Prefix(TacticalVoxelMatrix __instance) => PerfGcTactical.UpdateEntitiesPrefix(__instance);
    }
}
