// Renderforge 1.7.1.0 (9c8802f 2026-12-28) (c) 2026 Morgott, https://github.com/UberMorgott/PhoenixPoint-Mod-Renderforge
// CC BY-NC 4.0, see Renderforge/LICENSE. Changed for TFTV: namespace. Imported by script; don't edit here.
using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Base.Core;
using Base.UI;
using Base.Utils.Maths;
using HarmonyLib;
using I2.Loc;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Utils;
using PhoenixPoint.Geoscape.Core;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.Entities.Interception.Equipments;
using PhoenixPoint.Geoscape.Entities.Sites;
using PhoenixPoint.Geoscape.Interception;
using PhoenixPoint.Geoscape.Interception.Damage;
using PhoenixPoint.Geoscape.Interception.UserInteraction;
using PhoenixPoint.Geoscape.Levels;
using PhoenixPoint.Geoscape.Levels.Factions;
using PhoenixPoint.Geoscape.View;
using PhoenixPoint.Geoscape.View.ViewControllers;
using PhoenixPoint.Geoscape.View.ViewControllers.AircraftEquipment;
using PhoenixPoint.Geoscape.View.ViewControllers.Interception;
using PhoenixPoint.Geoscape.View.ViewModules;
using PhoenixPoint.Geoscape.View.ViewServices;
using PhoenixPoint.Geoscape.View.ViewStates;
using UnityEngine;
using UnityEngine.EventSystems;

namespace TFTV.Renderforge
{
    /// <summary>Wave GC-4 safe Geoscape, Aircraft, Scanner, Interception, Agenda, and Base-tick GC eliminators:
    /// 1) UIStateVehicleSelected.UpdateReachableSitesMarkers (graph/repair-invalidated + OverlapSphereNonAlloc + pooled sets) + DrawPathToSite (zero-alloc),
    /// 2) AircraftTravelTimeController.Update + GeoMap.GetSiteAtPosition + GeoSitePathfinder.GetNeighbours,
    /// 3) GeoScanComponent.DetectSitesInRange + SiteSurroundingsScanner.ExpandSiteScanner (exact per-step semantics, OverlapSphereNonAlloc, TFTV-safe),
    /// 4) UIUtil.FormatTimeRemaining cache (TFTV-safe),
    /// 5) GeoscapeView.UpdateSnap + SelectAtCursor(bool) (OverlapSphereNonAlloc + single-pass closest),
    /// 6) GeoPhoenixBase hourly inner helpers (SoldiersRecoverHealth/Stamina, SoldiersTrain, VehiclesRepair; TFTV-safe),
    /// 7) InterceptionAircraft.IsTargeting + UIModuleInterception.GetEquipmentVisuals (deferred processor order + pooled visuals) + AircraftEquipmentController.UpdateAircraftEquipment + DefaultInterceptionUIHandler cached callbacks/tooltips (TFTV-safe).</summary>
    internal static class PerfGcGeoscape
    {
        private const float ReachableThrottleSec = 0.1f;
        private const float ReachableDeltaKm = 50f;
        private const float TravelTimeFlightThrottleSec = 0.15f;
        private const float TravelTimeFlightDeltaKm = 50f;
        private const int FormatTimeCacheLimit = 512;
        private const int MaxOverlapCapacity = 4096;

        // Bumped on Reset() to invalidate per-instance ConditionalWeakTable caches cleanly.
        private static int _resetGen;
        // Bumped on GeoSite visibility/inspected/state/addon mutations to invalidate reachability & ETA caches immediately.
        private static int _geoSiteGraphVersion;

        // Re-entrancy / context flags (main-thread only).
        private static bool _inUpdateStateCall;

        // Shared Physics.OverlapSphereNonAlloc scratch buffer (auto-grows up to MaxOverlapCapacity).
        private static Collider[] _overlapBuf = new Collider[512];

        // Reusable scratch collections (main-thread only, cleared before/after use and on Reset()).
        private static readonly List<GeoSite> _emptySites = new List<GeoSite>(0);
        private static readonly HashSet<GeoSite> _safeSitesScratch = new HashSet<GeoSite>();
        private static readonly HashSet<GeoSite> _unsafeSitesScratch = new HashSet<GeoSite>();
        private static readonly List<GeoSite> _existingMarkerKeysScratch = new List<GeoSite>(128);
        private static readonly HashSet<GeoSite> _neighbourSeenScratch = new HashSet<GeoSite>();
        private static readonly List<GeoSite> _hiddenAlienBasesScratch = new List<GeoSite>(16);
        private static readonly List<GeoCharacter> _staminaScratch = new List<GeoCharacter>(32);
        private static readonly List<AircraftEquipmentViewContainer> _equipContainerScratch =
            new List<AircraftEquipmentViewContainer>(12);

        // #4 UIUtil.FormatTimeRemaining bounded cache.
        private struct FormatTimeKey : IEquatable<FormatTimeKey>
        {
            internal readonly int FormatterId;
            internal readonly int Value;
            internal readonly byte Mode; // 0 = hours, 1 = wholeDays, 2 = infinite

            internal FormatTimeKey(int formatterId, int value, byte mode)
            {
                FormatterId = formatterId;
                Value = value;
                Mode = mode;
            }

            public bool Equals(FormatTimeKey other)
            {
                return FormatterId == other.FormatterId && Value == other.Value && Mode == other.Mode;
            }

            public override bool Equals(object obj)
            {
                return obj is FormatTimeKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = FormatterId;
                    h = (h * 397) ^ Value;
                    h = (h * 397) ^ Mode;
                    return h;
                }
            }
        }

        private static readonly Dictionary<FormatTimeKey, string> _formatTimeCache =
            new Dictionary<FormatTimeKey, string>(128);
        private static string _formatTimeLang;

        // Per-instance cache states.
        private sealed class VehicleSelectedState
        {
            internal GeoVehicle LastVehicle;
            internal Vector3 LastPos;
            internal float LastRange;
            internal float LastMaxRange;
            internal int LastActiveSitesCount;
            internal int LastSiteGraphVersion;
            internal bool LastChained;
            internal bool LastConsiderRefuel;
            internal bool LastInfFuel;
            internal bool LastRequiresRepair;
            internal int LastDestCount;
            internal int LastDestHash;
            internal GeoSite LastDestTail;
            internal float LastReachableTime;
            internal bool ReachableValid;

            internal int Gen;
        }

        private sealed class TravelTimeCtrlState
        {
            internal GeoVehicle Vehicle;
            internal GeoSite Target;
            internal GeoSite CurrentSite;
            internal GeoSite FinalDestination;
            internal bool Travelling;
            internal bool IsOwnedByViewer;
            internal bool RequiresRepair;
            internal bool InfFuel;
            internal Vector3 VehiclePos;
            internal Vector3 TargetPos;
            internal float RangeRemaining;
            internal float MaximumRange;
            internal float Speed;
            internal int ActiveSitesCount;
            internal int SiteGraphVersion;
            internal long TimeBucket;
            internal float LastEvalTime;
            internal string LastLanguage;
            internal string LastLocKey;
            internal TimeRemainingFormatterDef LastFormatter;
            internal string LastText;
            internal int Gen;
            internal bool Valid;
        }

        private sealed class DeferredEquipmentVisuals : IEnumerable<AircraftEquipmentViewController.AircraftCommonEquipmentVisualData>
        {
            internal readonly List<InterceptionAircraftEquipment> Equips = new List<InterceptionAircraftEquipment>(12);
            internal readonly List<AircraftEquipmentViewController.AircraftCommonEquipmentVisualData> Items =
                new List<AircraftEquipmentViewController.AircraftCommonEquipmentVisualData>(12);
            private UIModuleInterception.IInterceptionUIElementProcessor _processor;
            private bool _isPlayer;
            private bool _processed;

            internal void Reset(UIModuleInterception.IInterceptionUIElementProcessor processor, bool isPlayer)
            {
                Equips.Clear();
                Items.Clear();
                _processor = processor;
                _isPlayer = isPlayer;
                _processed = false;
            }

            internal void Add(InterceptionAircraftEquipment equip, AircraftEquipmentViewController.AircraftCommonEquipmentVisualData data)
            {
                Equips.Add(equip);
                Items.Add(data);
            }

            internal void EnsureProcessed()
            {
                if (_processed)
                    return;
                _processed = true;
                UIModuleInterception.IInterceptionUIElementProcessor proc = _processor;
                if (proc == null)
                    return;

                int count = Equips.Count;
                if (_isPlayer)
                {
                    for (int i = 0; i < count; i++)
                        proc.ProcessPlayerEquipment(Equips[i], Items[i]);
                }
                else
                {
                    for (int i = 0; i < count; i++)
                        proc.ProcessEnemyEquipment(Equips[i], Items[i]);
                }
            }

            public IEnumerator<AircraftEquipmentViewController.AircraftCommonEquipmentVisualData> GetEnumerator()
            {
                EnsureProcessed();
                return Items.GetEnumerator();
            }

            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()
            {
                return GetEnumerator();
            }
        }

        private sealed class InterceptionModuleVisualCache
        {
            internal readonly DeferredEquipmentVisuals PlayerVisuals = new DeferredEquipmentVisuals();
            internal readonly DeferredEquipmentVisuals EnemyVisuals = new DeferredEquipmentVisuals();
            internal readonly Dictionary<InterceptionAircraftEquipment, AircraftEquipmentWeaponViewController.AircraftWeaponVisualData> WeaponData =
                new Dictionary<InterceptionAircraftEquipment, AircraftEquipmentWeaponViewController.AircraftWeaponVisualData>(8);
            internal readonly Dictionary<InterceptionAircraftEquipment, AircraftEquipmentModuleViewController.AircraftModuleVisualData> ModuleData =
                new Dictionary<InterceptionAircraftEquipment, AircraftEquipmentModuleViewController.AircraftModuleVisualData>(8);
            internal string CachedLanguage;
            internal int Gen;
        }

        private sealed class InterceptionEquipCallbacks
        {
            private readonly UIStateInterception _state;
            private readonly InterceptionAircraftEquipment _equipment;
            private readonly InterceptionAircraftWeapon _weapon;
            private readonly InterceptionAircraftModule _module;

            internal readonly Action<AircraftEquipmentViewController> OnClick;
            internal readonly Action<PointerEventData> OnPointerEnter;
            internal readonly Action<PointerEventData> OnPointerExit;
            internal readonly GeoVehicleEquipmentUIData TooltipData = new GeoVehicleEquipmentUIData();

            internal InterceptionEquipCallbacks(UIStateInterception state, InterceptionAircraftEquipment equipment, bool isPlayer)
            {
                _state = state;
                _equipment = equipment;
                _weapon = equipment as InterceptionAircraftWeapon;
                _module = equipment as InterceptionAircraftModule;

                if (isPlayer)
                {
                    if (_weapon != null)
                        OnClick = HandlePlayerWeaponClick;
                    else if (_module != null)
                        OnClick = HandlePlayerModuleClick;
                }
                else
                {
                    OnClick = HandleEnemyTargetClick;
                }

                OnPointerEnter = HandlePointerEnter;
                OnPointerExit = HandlePointerExit;
            }

            private void HandlePlayerWeaponClick(AircraftEquipmentViewController ctrl)
            {
                IInterceptionUserInteraction ui = _state.UserInteraction;
                ui.UserInteractionCore.ClickPlayerWeapon(_weapon);
                ui.ForceUpdateUI();
            }

            private void HandlePlayerModuleClick(AircraftEquipmentViewController ctrl)
            {
                IInterceptionUserInteraction ui = _state.UserInteraction;
                ui.UserInteractionCore.ClickPlayerModule(_module);
                ui.ForceUpdateUI();
            }

            private void HandleEnemyTargetClick(AircraftEquipmentViewController ctrl)
            {
                IInterceptionUserInteraction ui = _state.UserInteraction;
                ui.UserInteractionCore.ClickTarget(_equipment);
                ui.ForceUpdateUI();
            }

            private void HandlePointerEnter(PointerEventData ev)
            {
                IInterceptionUserInteraction ui = _state.UserInteraction;
                ui.UserInteractionCore.HoveredItem = _equipment;
                ui.ForceUpdateUI();
            }

            private void HandlePointerExit(PointerEventData ev)
            {
                IInterceptionUserInteraction ui = _state.UserInteraction;
                if (ui.UserInteractionCore.HoveredEquipment == _equipment)
                    ui.UserInteractionCore.HoveredItem = null;
                ui.ForceUpdateUI();
            }
        }

        private sealed class InterceptionHullCallbacks
        {
            private readonly UIStateInterception _state;
            private readonly InterceptionAircraft _aircraft;

            internal readonly Action<AircraftEquipmentViewController> OnClick;
            internal readonly Action<PointerEventData> OnPointerEnter;
            internal readonly Action<PointerEventData> OnPointerExit;

            internal InterceptionHullCallbacks(UIStateInterception state, InterceptionAircraft aircraft)
            {
                _state = state;
                _aircraft = aircraft;
                OnClick = HandleClick;
                OnPointerEnter = HandlePointerEnter;
                OnPointerExit = HandlePointerExit;
            }

            private void HandleClick(AircraftEquipmentViewController ctrl)
            {
                IInterceptionUserInteraction ui = _state.UserInteraction;
                ui.UserInteractionCore.ClickTarget(_aircraft);
                ui.ForceUpdateUI();
            }

            private void HandlePointerEnter(PointerEventData ev)
            {
                IInterceptionUserInteraction ui = _state.UserInteraction;
                ui.UserInteractionCore.HoveredItem = _aircraft;
                ui.ForceUpdateUI();
            }

            private void HandlePointerExit(PointerEventData ev)
            {
                IInterceptionUserInteraction ui = _state.UserInteraction;
                if (ui.UserInteractionCore.HoveredItem == _aircraft)
                    ui.UserInteractionCore.HoveredItem = null;
                ui.ForceUpdateUI();
            }
        }

        private sealed class InterceptionHandlerCache
        {
            internal UIStateInterception State;
            internal readonly Dictionary<InterceptionAircraftEquipment, InterceptionEquipCallbacks> PlayerEquips =
                new Dictionary<InterceptionAircraftEquipment, InterceptionEquipCallbacks>(8);
            internal readonly Dictionary<InterceptionAircraftEquipment, InterceptionEquipCallbacks> EnemyEquips =
                new Dictionary<InterceptionAircraftEquipment, InterceptionEquipCallbacks>(8);
            internal readonly Dictionary<InterceptionAircraft, InterceptionHullCallbacks> EnemyHulls =
                new Dictionary<InterceptionAircraft, InterceptionHullCallbacks>(2);
            internal int Gen;
        }

        private static readonly ConditionalWeakTable<UIStateVehicleSelected, VehicleSelectedState> _vehicleSelStates =
            new ConditionalWeakTable<UIStateVehicleSelected, VehicleSelectedState>();
        private static readonly ConditionalWeakTable<AircraftTravelTimeController, TravelTimeCtrlState> _travelTimeStates =
            new ConditionalWeakTable<AircraftTravelTimeController, TravelTimeCtrlState>();
        private static readonly ConditionalWeakTable<UIModuleInterception, InterceptionModuleVisualCache> _interceptionModuleCaches =
            new ConditionalWeakTable<UIModuleInterception, InterceptionModuleVisualCache>();
        private static readonly ConditionalWeakTable<object, InterceptionHandlerCache> _interceptionHandlerCaches =
            new ConditionalWeakTable<object, InterceptionHandlerCache>();

        // Cached compiled reflection delegates.
        private static readonly Func<GeoMap, Dictionary<GeoSite, GeoMap.SiteDistanceCache>> _getSiteDistanceCache;
        private static readonly Func<GeoMap.SiteDistanceCache, List<(GeoSite, EarthUnits)>> _getCacheByDistance;
        private static readonly Func<GeoSite, HashSet<GeoSiteAddonDef>> _getSiteAddons;
        private static readonly Func<GeoSite, IList<GeoCharacter>> _getSiteUnits;
        private static readonly Func<GeoVehicle, IList<GeoCharacter>> _getVehicleUnits;
        private static readonly Func<GeoVehicle, List<GeoSite>> _getVehicleDestSites;
        private static readonly Func<GeoAlienFaction, List<GeoAlienBase>> _getAlienBases;

        private static readonly Func<UIStateVehicleSelected, GeoVehicle> _getSelectedVehicle;
        private static readonly Func<GeoscapeViewState, GeoscapeViewContext> _getViewStateContext;
        private static readonly Action<UIStateVehicleSelected, GeoSite, GlobeMarkerType> _setSiteReachabilityMarker;

        private static readonly Action<GeoScanComponent, GeoSite, GeoFaction> _detectSite;
        private static readonly Action<SiteSurroundingsScanner> _determineScannerVisuals;
        private static readonly Action<SiteSurroundingsScanner, GeoSite> _revealAndInspectAlienBase;

        internal static readonly Type DefaultInterceptionHandlerType;
        private static readonly Func<object, UIStateInterception> _getInterceptionHandlerState;

        internal static readonly bool ReachableReady;
        internal static readonly bool ScanDetectReady;
        internal static readonly bool BaseScannerReady;
        internal static readonly bool InterceptionHandlerReady;

        // Hit counters.
        private static long _reachableSkips;
        private static long _reachableRuns;
        private static long _drawPathRuns;
        private static long _travelTimeSkips;
        private static long _travelTimeRuns;
        private static long _siteAtPosHits;
        private static long _pathNeighboursHits;
        private static long _scanDetectRuns;
        private static long _baseScanRuns;
        private static long _fmtTimeHits;
        private static long _fmtTimeMisses;
        private static long _snapHits;
        private static long _selectCursorHits;
        private static long _baseTickHits;
        private static long _interceptionTargetHits;
        private static long _interceptionVisualHits;
        private static long _interceptionEquipCtrlHits;
        private static long _interceptionCbHits;

        static PerfGcGeoscape()
        {
            try
            {
                _getSiteDistanceCache = CompileFieldGetter<GeoMap, Dictionary<GeoSite, GeoMap.SiteDistanceCache>>("_siteDistanceCache");
                _getCacheByDistance = CompileFieldGetter<GeoMap.SiteDistanceCache, List<(GeoSite, EarthUnits)>>("CacheByDistance");
                _getSiteAddons = CompileFieldGetter<GeoSite, HashSet<GeoSiteAddonDef>>("_addons");
                _getSiteUnits = CompileFieldGetter<GeoSite, IList<GeoCharacter>>("_tacUnits");
                _getVehicleUnits = CompileFieldGetter<GeoVehicle, IList<GeoCharacter>>("_tacUnits");
                _getVehicleDestSites = CompileFieldGetter<GeoVehicle, List<GeoSite>>("_destinationSites");
                _getAlienBases = CompileFieldGetter<GeoAlienFaction, List<GeoAlienBase>>("_bases");

                PropertyInfo selVehProp = AccessTools.Property(typeof(UIStateVehicleSelected), "SelectedVehicle");
                MethodInfo selVehGet = selVehProp != null ? selVehProp.GetGetMethod(true) : null;
                if (selVehGet != null)
                {
                    ParameterExpression pState = Expression.Parameter(typeof(UIStateVehicleSelected), "s");
                    _getSelectedVehicle = Expression.Lambda<Func<UIStateVehicleSelected, GeoVehicle>>(
                        Expression.Call(pState, selVehGet), pState).Compile();
                }

                PropertyInfo ctxProp = AccessTools.Property(typeof(GeoscapeViewState), "Context");
                MethodInfo ctxGet = ctxProp != null ? ctxProp.GetGetMethod(true) : null;
                if (ctxGet != null)
                {
                    ParameterExpression pViewState = Expression.Parameter(typeof(GeoscapeViewState), "s");
                    _getViewStateContext = Expression.Lambda<Func<GeoscapeViewState, GeoscapeViewContext>>(
                        Expression.Call(pViewState, ctxGet), pViewState).Compile();
                }

                MethodInfo setMarker = AccessTools.Method(
                    typeof(UIStateVehicleSelected),
                    "SetSiteReachabilityMarker",
                    new[] { typeof(GeoSite), typeof(GlobeMarkerType) });
                if (setMarker != null)
                {
                    ParameterExpression pState = Expression.Parameter(typeof(UIStateVehicleSelected), "s");
                    ParameterExpression pSite = Expression.Parameter(typeof(GeoSite), "site");
                    ParameterExpression pType = Expression.Parameter(typeof(GlobeMarkerType), "type");
                    _setSiteReachabilityMarker = Expression.Lambda<Action<UIStateVehicleSelected, GeoSite, GlobeMarkerType>>(
                        Expression.Call(pState, setMarker, pSite, pType), pState, pSite, pType).Compile();
                }

                ReachableReady = _getSelectedVehicle != null && _getViewStateContext != null && _setSiteReachabilityMarker != null;

                MethodInfo detectSite = AccessTools.Method(
                    typeof(GeoScanComponent),
                    "DetectSite",
                    new[] { typeof(GeoSite), typeof(GeoFaction) });
                if (detectSite != null)
                {
                    ParameterExpression pScan = Expression.Parameter(typeof(GeoScanComponent), "sc");
                    ParameterExpression pSite = Expression.Parameter(typeof(GeoSite), "site");
                    ParameterExpression pFac = Expression.Parameter(typeof(GeoFaction), "fac");
                    _detectSite = Expression.Lambda<Action<GeoScanComponent, GeoSite, GeoFaction>>(
                        Expression.Call(pScan, detectSite, pSite, pFac), pScan, pSite, pFac).Compile();
                }

                ScanDetectReady = _detectSite != null;

                MethodInfo detVis = AccessTools.Method(typeof(SiteSurroundingsScanner), "DetermineScannerVisuals", Type.EmptyTypes);
                MethodInfo revAlien = AccessTools.Method(typeof(SiteSurroundingsScanner), "RevealAndInspectAlienBase", new[] { typeof(GeoSite) });
                if (detVis != null && revAlien != null)
                {
                    ParameterExpression pBaseScan = Expression.Parameter(typeof(SiteSurroundingsScanner), "bs");
                    ParameterExpression pSite = Expression.Parameter(typeof(GeoSite), "site");
                    _determineScannerVisuals = Expression.Lambda<Action<SiteSurroundingsScanner>>(
                        Expression.Call(pBaseScan, detVis), pBaseScan).Compile();
                    _revealAndInspectAlienBase = Expression.Lambda<Action<SiteSurroundingsScanner, GeoSite>>(
                        Expression.Call(pBaseScan, revAlien, pSite), pBaseScan, pSite).Compile();
                    BaseScannerReady = true;
                }

                DefaultInterceptionHandlerType = typeof(UIStateInterception).GetNestedType(
                    "DefaultInterceptionUIHandler",
                    BindingFlags.NonPublic);
                FieldInfo stateField = AccessTools.Field(typeof(InterceptionUIHandler), "_interceptionState");
                if (DefaultInterceptionHandlerType != null && stateField != null)
                {
                    ParameterExpression pObj = Expression.Parameter(typeof(object), "h");
                    _getInterceptionHandlerState = Expression.Lambda<Func<object, UIStateInterception>>(
                        Expression.Field(Expression.Convert(pObj, typeof(InterceptionUIHandler)), stateField),
                        pObj).Compile();
                    InterceptionHandlerReady = true;
                }
            }
            catch (Exception)
            {
                // Graceful fallback: unready flags keep vanilla execution intact.
            }
        }

        private static Func<TInstance, TField> CompileFieldGetter<TInstance, TField>(string fieldName)
        {
            FieldInfo fi = AccessTools.Field(typeof(TInstance), fieldName);
            if (fi == null || !typeof(TField).IsAssignableFrom(fi.FieldType))
                return null;
            ParameterExpression p = Expression.Parameter(typeof(TInstance), "inst");
            Expression body = Expression.Field(p, fi);
            if (fi.FieldType != typeof(TField))
                body = Expression.Convert(body, typeof(TField));
            return Expression.Lambda<Func<TInstance, TField>>(body, p).Compile();
        }

        internal static void BumpSiteGraphVersion()
        {
            unchecked { _geoSiteGraphVersion++; }
        }

        internal static void Reset()
        {
            unchecked
            {
                _resetGen++;
                _geoSiteGraphVersion++;
            }
            _inUpdateStateCall = false;

            Array.Clear(_overlapBuf, 0, _overlapBuf.Length);
            _safeSitesScratch.Clear();
            _unsafeSitesScratch.Clear();
            _existingMarkerKeysScratch.Clear();
            _neighbourSeenScratch.Clear();
            _hiddenAlienBasesScratch.Clear();
            _staminaScratch.Clear();
            _equipContainerScratch.Clear();

            _formatTimeCache.Clear();
            _formatTimeLang = null;
        }

        internal static void AppendStats(StringBuilder sb)
        {
            if (sb == null) return;
            sb.Append(" gcGeo[reach=").Append(_reachableSkips).Append('/').Append(_reachableRuns)
              .Append(",path=").Append(_drawPathRuns)
              .Append(",eta=").Append(_travelTimeSkips).Append('/').Append(_travelTimeRuns)
              .Append(",sap=").Append(_siteAtPosHits)
              .Append(",nbr=").Append(_pathNeighboursHits)
              .Append(",scan=").Append(_scanDetectRuns)
              .Append(",bScan=").Append(_baseScanRuns)
              .Append(",fmt=").Append(_fmtTimeHits).Append('/').Append(_fmtTimeMisses)
              .Append(",snap=").Append(_snapHits)
              .Append(",cur=").Append(_selectCursorHits)
              .Append(",base=").Append(_baseTickHits)
              .Append(",int=").Append(_interceptionTargetHits).Append('/').Append(_interceptionVisualHits)
              .Append('/').Append(_interceptionEquipCtrlHits).Append('/').Append(_interceptionCbHits)
              .Append(']');
        }

        // ------------------------------------------------------------------
        // Shared Geoscape helpers (zero-alloc)
        // ------------------------------------------------------------------

        private static int OverlapSphereGrow(Vector3 pos, float sphereRadius, int layerMask)
        {
            int count = Physics.OverlapSphereNonAlloc(pos, sphereRadius, _overlapBuf, layerMask);
            while (count >= _overlapBuf.Length && _overlapBuf.Length < MaxOverlapCapacity)
            {
                int nextCap = Math.Min(_overlapBuf.Length * 2, MaxOverlapCapacity);
                _overlapBuf = new Collider[nextCap];
                count = Physics.OverlapSphereNonAlloc(pos, sphereRadius, _overlapBuf, layerMask);
            }
            return count;
        }

        private static float SurfaceRangeToSphereRadius(EarthUnits surfaceSearchRange)
        {
            float f = surfaceSearchRange.Value / 6371f;
            float globeRadius = GlobeUnits.GlobeRadius;
            return Mathf.Sqrt(2f * globeRadius * globeRadius - 2f * globeRadius * globeRadius * Mathf.Cos(f));
        }

        private static bool TryGetSiteDistanceCacheList(GeoSite site, out List<(GeoSite, EarthUnits)> list)
        {
            list = null;
            if (site == null || _getSiteDistanceCache == null || _getCacheByDistance == null)
                return false;
            GeoLevelController level = site.GeoLevel;
            GeoMap map = level != null ? level.Map : null;
            if (map == null)
                return false;
            Dictionary<GeoSite, GeoMap.SiteDistanceCache> dict = _getSiteDistanceCache(map);
            GeoMap.SiteDistanceCache entry;
            if (dict == null || !dict.TryGetValue(site, out entry) || entry == null)
                return false;
            list = _getCacheByDistance(entry);
            return list != null;
        }

        private static bool HasRefillAddon(GeoSite site)
        {
            if (site == null) return false;
            if (_getSiteAddons != null)
            {
                HashSet<GeoSiteAddonDef> addons = _getSiteAddons(site);
                if (addons == null || addons.Count == 0)
                    return false;
                foreach (GeoSiteAddonDef addon in addons)
                {
                    if (addon != null && addon.Refill)
                        return true;
                }
                return false;
            }
            foreach (GeoSiteAddonDef addon in site.Addons)
            {
                if (addon != null && addon.Refill)
                    return true;
            }
            return false;
        }

        private static bool SiteHasInspectedRefillInRange(GeoSite originSite, EarthUnits surfaceSearchRange, GeoFaction viewerFaction)
        {
            // Mirrors GeoMap.GetSitesInRange((GeoActor)originSite, surfaceSearchRange, activeOnly: true) which includes self (!excludeCurrentSite).
            if (originSite.GetInspected(viewerFaction) && HasRefillAddon(originSite))
                return true;

            if (surfaceSearchRange <= EarthUnits.Zero)
                return false;

            List<(GeoSite, EarthUnits)> cacheList;
            if (TryGetSiteDistanceCacheList(originSite, out cacheList))
            {
                int count = cacheList.Count;
                for (int i = 0; i < count; i++)
                {
                    (GeoSite site, EarthUnits dist) = cacheList[i];
                    if (!(dist < surfaceSearchRange))
                        break;
                    if (site != null && site.GetInspected(viewerFaction) && HasRefillAddon(site))
                        return true;
                }
                return false;
            }

            // Fallback when distance cache is disabled/unavailable.
            float sphereRadius = SurfaceRangeToSphereRadius(surfaceSearchRange);
            int hits = OverlapSphereGrow(originSite.WorldPosition, sphereRadius, UnityLayers.Sites);
            for (int i = 0; i < hits; i++)
            {
                Collider col = _overlapBuf[i];
                if (col == null) continue;
                GeoSite site = col.gameObject.GetComponentInParent<GeoSite>();
                if (site != null && site.IsActiveSite && site.GetInspected(viewerFaction) && HasRefillAddon(site))
                    return true;
            }
            return false;
        }

        private static bool ContainsSiteType(List<GeoSiteType> list, GeoSiteType target)
        {
            if (list == null) return false;
            int count = list.Count;
            for (int i = 0; i < count; i++)
            {
                if (list[i] == target)
                    return true;
            }
            return false;
        }

        private static IList<GeoSite> GetRawDestinationSites(GeoVehicle vehicle)
        {
            if (_getVehicleDestSites != null)
            {
                List<GeoSite> raw = _getVehicleDestSites(vehicle);
                if (raw != null) return raw;
            }
            return vehicle.DestinationSites;
        }

        // ------------------------------------------------------------------
        // #1 UIStateVehicleSelected (UpdateReachableSitesMarkers + DrawPathToSite)
        // ------------------------------------------------------------------

        internal static bool EnterUpdateState()
        {
            bool prev = _inUpdateStateCall;
            _inUpdateStateCall = true;
            return prev;
        }

        internal static void ExitUpdateState(bool prev)
        {
            _inUpdateStateCall = prev;
        }

        private static int ComputeDestSitesHash(IList<GeoSite> sites)
        {
            if (sites == null)
                return 0;
            int count = sites.Count;
            unchecked
            {
                int h = count;
                for (int i = 0; i < count; i++)
                {
                    GeoSite s = sites[i];
                    h = (h * 397) ^ (s != null ? RuntimeHelpers.GetHashCode(s) : 0);
                }
                return h;
            }
        }

        internal static bool HandleUpdateReachableSitesMarkers(
            UIStateVehicleSelected inst,
            Dictionary<GeoSite, GlobeMarker> reachableMarkers,
            bool vehicleChainedTravel)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcGeoscape) || !ReachableReady)
            {
                VehicleSelectedState prev;
                if (inst != null && _vehicleSelStates.TryGetValue(inst, out prev))
                    prev.ReachableValid = false;
                return true;
            }

            if (inst == null || reachableMarkers == null)
                return true;

            GeoVehicle vehicle = _getSelectedVehicle(inst);
            GeoscapeViewContext ctx = _getViewStateContext != null ? _getViewStateContext(inst) : null;
            if (vehicle == null || ctx == null || ctx.ViewerFaction == null || ctx.View == null || ctx.Map == null)
                return true;

            IList<GeoSite> pendingDestinations = vehicleChainedTravel
                ? GetRawDestinationSites(vehicle)
                : _emptySites;

            Vector3 vehiclePos = vehicle.WorldPosition;
            float rangeVal = vehicle.RangeRemaining.Value;
            float maxRangeVal = vehicle.MaximumRange.Value;
            int activeSitesCount = ctx.Map.ActiveSites.Count;
            int siteGraphVersion = _geoSiteGraphVersion;
            bool considerRefuel = ctx.View.ConsiderBuildingRefuelStation;
            bool infFuel = GeoNavComponent.InfFuel;
            bool requiresRepair = vehicle.RequiresRepair;
            int destCount = pendingDestinations.Count;
            int destHash = ComputeDestSitesHash(pendingDestinations);
            GeoSite destTail = destCount > 0 ? pendingDestinations[destCount - 1] : null;
            float now = Time.unscaledTime;

            VehicleSelectedState state = _vehicleSelStates.GetOrCreateValue(inst);
            if (state.Gen != _resetGen)
            {
                state.Gen = _resetGen;
                state.ReachableValid = false;
            }

            if (_inUpdateStateCall
                && state.ReachableValid
                && ReferenceEquals(state.LastVehicle, vehicle)
                && state.LastActiveSitesCount == activeSitesCount
                && state.LastSiteGraphVersion == siteGraphVersion
                && state.LastMaxRange == maxRangeVal
                && state.LastChained == vehicleChainedTravel
                && state.LastConsiderRefuel == considerRefuel
                && state.LastInfFuel == infFuel
                && state.LastRequiresRepair == requiresRepair
                && state.LastDestCount == destCount
                && state.LastDestHash == destHash
                && ReferenceEquals(state.LastDestTail, destTail))
            {
                float dt = now - state.LastReachableTime;
                if (dt >= 0f && dt <= ReachableThrottleSec
                    && Mathf.Abs(rangeVal - state.LastRange) < ReachableDeltaKm
                    && GeoMap.Distance(vehiclePos, state.LastPos).Value < ReachableDeltaKm)
                {
                    _reachableSkips++;
                    return false;
                }
            }

            GeoFaction viewerFaction = ctx.ViewerFaction;
            EarthUnits remainingRange = viewerFaction.CalculateRemainingPossibleRange(vehicle, vehiclePos, pendingDestinations);

            Vector3 searchOrigin;
            if (vehicleChainedTravel)
            {
                GeoSite anchor = destTail != null ? destTail : vehicle.CurrentSite;
                searchOrigin = anchor != null ? anchor.WorldPosition : vehiclePos;
            }
            else
            {
                searchOrigin = vehiclePos;
            }

            _safeSitesScratch.Clear();
            _unsafeSitesScratch.Clear();
            _existingMarkerKeysScratch.Clear();
            try
            {
                if (remainingRange > EarthUnits.Zero && searchOrigin != Vector3.zero)
                {
                    float sphereRadius = SurfaceRangeToSphereRadius(remainingRange);
                    int hits = OverlapSphereGrow(searchOrigin, sphereRadius, UnityLayers.Sites);
                    for (int i = 0; i < hits; i++)
                    {
                        Collider col = _overlapBuf[i];
                        if (col == null) continue;
                        GeoSite site = col.gameObject.GetComponentInParent<GeoSite>();
                        if (site == null || !site.IsActiveSite || site.State == GeoSiteState.None || !site.GetVisible(viewerFaction))
                            continue;

                        if (infFuel)
                        {
                            _safeSitesScratch.Add(site);
                        }
                        else
                        {
                            if (_safeSitesScratch.Contains(site) || _unsafeSitesScratch.Contains(site))
                                continue;

                            EarthUnits afterFlightRange = remainingRange - GeoMap.Distance(searchOrigin, site.WorldPosition);
                            if (SiteHasInspectedRefillInRange(site, afterFlightRange, viewerFaction))
                                _safeSitesScratch.Add(site);
                            else if (!considerRefuel)
                                _unsafeSitesScratch.Add(site);
                        }
                    }
                }

                // DiffSites without _reachableMarkers.Keys.ToArray() or O(N^2) List.Contains.
                foreach (KeyValuePair<GeoSite, GlobeMarker> kv in reachableMarkers)
                {
                    _existingMarkerKeysScratch.Add(kv.Key);
                }

                int existingCount = _existingMarkerKeysScratch.Count;
                for (int i = 0; i < existingCount; i++)
                {
                    GeoSite site = _existingMarkerKeysScratch[i];
                    if (_unsafeSitesScratch.Contains(site))
                        _setSiteReachabilityMarker(inst, site, GlobeMarkerType.UnsafeReachableSite);
                    else if (_safeSitesScratch.Contains(site))
                        _setSiteReachabilityMarker(inst, site, GlobeMarkerType.ReachableSite);
                    else
                        _setSiteReachabilityMarker(inst, site, GlobeMarkerType.None);
                }

                foreach (GeoSite site in _unsafeSitesScratch)
                {
                    _setSiteReachabilityMarker(inst, site, GlobeMarkerType.UnsafeReachableSite);
                }

                foreach (GeoSite site in _safeSitesScratch)
                {
                    _setSiteReachabilityMarker(inst, site, GlobeMarkerType.ReachableSite);
                }

                foreach (GlobeMarker marker in reachableMarkers.Values)
                {
                    if (marker != null)
                        marker.ResetAnimation();
                }
            }
            finally
            {
                _safeSitesScratch.Clear();
                _unsafeSitesScratch.Clear();
                _existingMarkerKeysScratch.Clear();
            }

            state.LastVehicle = vehicle;
            state.LastPos = vehiclePos;
            state.LastRange = rangeVal;
            state.LastMaxRange = maxRangeVal;
            state.LastActiveSitesCount = activeSitesCount;
            state.LastSiteGraphVersion = siteGraphVersion;
            state.LastChained = vehicleChainedTravel;
            state.LastConsiderRefuel = considerRefuel;
            state.LastInfFuel = infFuel;
            state.LastRequiresRepair = requiresRepair;
            state.LastDestCount = destCount;
            state.LastDestHash = destHash;
            state.LastDestTail = destTail;
            state.LastReachableTime = now;
            state.ReachableValid = true;
            _reachableRuns++;
            return false;
        }

        internal static bool HandleDrawPathToSite(
            UIStateVehicleSelected inst,
            GeoSite site,
            List<Vector3> pathCollection)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcGeoscape) || _getSelectedVehicle == null)
                return true;

            if (site == null)
                return false;

            if (inst == null || pathCollection == null)
                return true;

            GeoVehicle vehicle = _getSelectedVehicle(inst);
            GeoscapeViewContext ctx = _getViewStateContext != null ? _getViewStateContext(inst) : null;
            if (vehicle == null || ctx == null || ctx.View == null)
                return true;

            Vector3 src = vehicle.CurrentSite != null ? vehicle.CurrentSite.WorldPosition : vehicle.WorldPosition;
            bool foundPath;
            IList<SitePathNode> nodes = vehicle.Navigation.FindPath(src, site.WorldPosition, out foundPath);
            pathCollection.Clear();
            if (foundPath)
            {
                int count = nodes.Count;
                for (int i = 0; i < count; i++)
                {
                    pathCollection.Add(nodes[i].Pos.WorldPosition);
                }
                ctx.View.DrawVehiclePathLinks(vehicle, pathCollection);
            }
            else
            {
                ctx.View.ClearPathLinksFor(vehicle);
            }

            _drawPathRuns++;
            return false;
        }

        // ------------------------------------------------------------------
        // #2 AircraftTravelTimeController + GeoMap.GetSiteAtPosition + GeoSitePathfinder
        // ------------------------------------------------------------------

        internal static void InvalidateTravelTimeController(AircraftTravelTimeController ctrl)
        {
            if (ctrl == null) return;
            TravelTimeCtrlState state;
            if (_travelTimeStates.TryGetValue(ctrl, out state))
                state.Valid = false;
        }

        internal static bool HandleAircraftTravelTimeUpdate(
            AircraftTravelTimeController ctrl,
            GeoVehicle vehicle,
            GeoSite target)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcGeoscape))
            {
                InvalidateTravelTimeController(ctrl);
                return true;
            }

            if (ctrl == null || vehicle == null || target == null || ctrl.AircraftTravelTime == null)
                return true;

            GeoSite currentSite = vehicle.CurrentSite;
            GeoSite finalDest = vehicle.FinalDestination;
            bool travelling = vehicle.Travelling;
            bool isOwned = vehicle.IsOwnedByViewer;
            bool requiresRepair = vehicle.RequiresRepair;
            bool infFuel = GeoNavComponent.InfFuel;
            Vector3 vehPos = currentSite != null ? currentSite.WorldPosition : vehicle.WorldPosition;
            Vector3 tgtPos = target.WorldPosition;
            float rangeRem = vehicle.RangeRemaining.Value;
            float maxRange = vehicle.MaximumRange.Value;
            float speed = vehicle.Speed.Value;
            GeoLevelController level = vehicle.GeoLevel;
            int activeSitesCount = (level != null && level.Map != null) ? level.Map.ActiveSites.Count : 0;
            int siteGraphVersion = _geoSiteGraphVersion;

            bool isEstimation = !travelling || finalDest != target;
            // In-game time only affects non-estimation (flying to target) ETA; bucket at 1 in-game minute.
            long timeBucket = (!isEstimation && vehicle.Timing != null)
                ? (vehicle.Timing.Now.TimeSpan.Ticks / TimeSpan.TicksPerMinute)
                : 0L;

            string curLang = LocalizationManager.CurrentLanguage;
            string locKey = ctrl.LocKeyTravelTime;
            TimeRemainingFormatterDef formatter = ctrl.TimeFormatterDef;
            float now = Time.unscaledTime;

            TravelTimeCtrlState state = _travelTimeStates.GetOrCreateValue(ctrl);
            if (state.Gen != _resetGen)
            {
                state.Gen = _resetGen;
                state.Valid = false;
            }

            if (state.Valid
                && ReferenceEquals(state.Vehicle, vehicle)
                && ReferenceEquals(state.Target, target)
                && ReferenceEquals(state.CurrentSite, currentSite)
                && ReferenceEquals(state.FinalDestination, finalDest)
                && state.Travelling == travelling
                && state.IsOwnedByViewer == isOwned
                && state.RequiresRepair == requiresRepair
                && state.InfFuel == infFuel
                && state.TargetPos == tgtPos
                && state.MaximumRange == maxRange
                && state.Speed == speed
                && state.ActiveSitesCount == activeSitesCount
                && state.SiteGraphVersion == siteGraphVersion
                && state.TimeBucket == timeBucket
                && ReferenceEquals(state.LastFormatter, formatter)
                && string.Equals(state.LastLanguage, curLang, StringComparison.Ordinal)
                && string.Equals(state.LastLocKey, locKey, StringComparison.Ordinal))
            {
                bool posAndRangeMatch;
                if (vehPos == state.VehiclePos && rangeRem == state.RangeRemaining)
                {
                    posAndRangeMatch = true;
                }
                else if (isEstimation && travelling)
                {
                    float dt = now - state.LastEvalTime;
                    posAndRangeMatch = dt >= 0f && dt <= TravelTimeFlightThrottleSec
                        && Mathf.Abs(rangeRem - state.RangeRemaining) < TravelTimeFlightDeltaKm
                        && GeoMap.Distance(vehPos, state.VehiclePos).Value < TravelTimeFlightDeltaKm;
                }
                else
                {
                    posAndRangeMatch = false;
                }

                if (posAndRangeMatch)
                {
                    _travelTimeSkips++;
                    return false;
                }
            }

            TimeUnit travelTime = VehicleActionsViewService.GetTravelTimeTo(vehicle, target);
            string formatted = UIUtil.FormatTimeRemaining(travelTime, formatter);
            string label = LocalizationManager.GetTranslation(locKey);
            string fullText = label + " " + formatted;
            if (!string.Equals(state.LastText, fullText, StringComparison.Ordinal)
                || !string.Equals(ctrl.AircraftTravelTime.text, fullText, StringComparison.Ordinal))
            {
                ctrl.AircraftTravelTime.text = fullText;
            }

            state.Vehicle = vehicle;
            state.Target = target;
            state.CurrentSite = currentSite;
            state.FinalDestination = finalDest;
            state.Travelling = travelling;
            state.IsOwnedByViewer = isOwned;
            state.RequiresRepair = requiresRepair;
            state.InfFuel = infFuel;
            state.VehiclePos = vehPos;
            state.TargetPos = tgtPos;
            state.RangeRemaining = rangeRem;
            state.MaximumRange = maxRange;
            state.Speed = speed;
            state.ActiveSitesCount = activeSitesCount;
            state.SiteGraphVersion = siteGraphVersion;
            state.TimeBucket = timeBucket;
            state.LastEvalTime = now;
            state.LastLanguage = curLang;
            state.LastLocKey = locKey;
            state.LastFormatter = formatter;
            state.LastText = fullText;
            state.Valid = true;
            _travelTimeRuns++;
            return false;
        }

        internal static bool HandleGetSiteAtPosition(GlobePos pos, bool activeOnly, ref GeoSite result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcGeoscape))
                return true;

            float sphereRadius = SurfaceRangeToSphereRadius(EarthUnits.One);
            int hits = OverlapSphereGrow(pos.WorldPosition, sphereRadius, UnityLayers.Sites);
            for (int i = 0; i < hits; i++)
            {
                Collider col = _overlapBuf[i];
                if (col == null) continue;
                GeoSite site = col.gameObject.GetComponentInParent<GeoSite>();
                if (site != null && (!activeOnly || site.IsActiveSite) && site.GlobePosition == pos)
                {
                    result = site;
                    _siteAtPosHits++;
                    return false;
                }
            }

            result = null;
            _siteAtPosHits++;
            return false;
        }

        internal static bool HandlePathfinderGetNeighbours(
            INavigatableGeoActor actor,
            List<SitePathNode> neighborsCache,
            SitePathNode currentTarget,
            ref bool firstExpand,
            SitePathNode node,
            ref IEnumerable<SitePathNode> result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcGeoscape) || actor == null || neighborsCache == null)
                return true;

            neighborsCache.Clear();
            EarthUnits range = firstExpand ? actor.RangeRemaining : actor.MaximumRange;
            GeoFaction owner = actor.Owner;
            if (node.Site != null)
            {
                List<(GeoSite, EarthUnits)> cacheList;
                if (!TryGetSiteDistanceCacheList(node.Site, out cacheList))
                    return true;

                firstExpand = false;
                int count = cacheList.Count;
                for (int i = 0; i < count; i++)
                {
                    (GeoSite site, EarthUnits dist) = cacheList[i];
                    if (!(dist < range))
                        break;
                    if (site != null && site.State != GeoSiteState.None && site.GetVisible(owner))
                    {
                        neighborsCache.Add(new SitePathNode { Pos = site.GlobePosition, Site = site });
                    }
                }

                // GeoMap.GetSitesInRange(GeoSite, range) defaults to excludeSelf: false (appends node.Site).
                if (node.Site.State != GeoSiteState.None && node.Site.GetVisible(owner))
                {
                    neighborsCache.Add(new SitePathNode { Pos = node.Site.GlobePosition, Site = node.Site });
                }
            }
            else
            {
                firstExpand = false;
                if (range > EarthUnits.Zero)
                {
                    float sphereRadius = SurfaceRangeToSphereRadius(range);
                    int hits = OverlapSphereGrow(node.Pos.WorldPosition, sphereRadius, UnityLayers.Sites);
                    _neighbourSeenScratch.Clear();
                    try
                    {
                        for (int i = 0; i < hits; i++)
                        {
                            Collider col = _overlapBuf[i];
                            if (col == null) continue;
                            GeoSite site = col.gameObject.GetComponentInParent<GeoSite>();
                            if (site != null && site.IsActiveSite && site.State != GeoSiteState.None
                                && site.GetVisible(owner) && _neighbourSeenScratch.Add(site))
                            {
                                neighborsCache.Add(new SitePathNode { Pos = site.GlobePosition, Site = site });
                            }
                        }
                    }
                    finally
                    {
                        _neighbourSeenScratch.Clear();
                    }
                }
            }

            if (currentTarget.Site == null && GeoMap.Distance(node.Pos.WorldPosition, currentTarget.Pos.WorldPosition) < range)
            {
                bool found = false;
                int count = neighborsCache.Count;
                for (int i = 0; i < count; i++)
                {
                    if (neighborsCache[i].Pos == currentTarget.Pos)
                    {
                        found = true;
                        break;
                    }
                }
                if (!found)
                {
                    neighborsCache.Add(new SitePathNode { Pos = currentTarget.Pos });
                }
            }

            result = neighborsCache;
            _pathNeighboursHits++;
            return false;
        }

        // ------------------------------------------------------------------
        // #3 GeoScanComponent.DetectSitesInRange + SiteSurroundingsScanner.ExpandSiteScanner
        // ------------------------------------------------------------------

        internal static bool HandleDetectSitesInRange(GeoScanComponent scan, GeoActor actor)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcGeoscape) || !ScanDetectReady || scan == null)
                return true;

            if (!scan.DetectionEnabled || actor == null)
                return false;

            GeoRangeComponent rangeComp = scan.Range;
            if (rangeComp == null)
                return true;

            EarthUnits range = rangeComp.Range;
            List<GeoSiteType> sitesToFind = scan.SitesToFind;
            GeoFaction owner = scan.Owner;
            bool excludeSelf = !rangeComp.IncludeSelf;

            // Mirror GeoMap.GetSitesInRange(GeoActor, ...): use distance cache ONLY when actor is GeoSite;
            // non-GeoSite actors (GeoScanner, GeoVehicle) use Physics.OverlapSphereNonAlloc for exact collider intersection.
            GeoSite actorSite = actor as GeoSite;
            List<(GeoSite, EarthUnits)> cacheList;
            if (actorSite != null && TryGetSiteDistanceCacheList(actorSite, out cacheList))
            {
                int count = cacheList.Count;
                for (int i = 0; i < count; i++)
                {
                    (GeoSite site, EarthUnits dist) = cacheList[i];
                    if (!(dist < range))
                        break;
                    if (site != null
                        && site.State != GeoSiteState.None
                        && site.CanBeRevealed
                        && ContainsSiteType(sitesToFind, site.Type))
                    {
                        _detectSite(scan, site, owner);
                    }
                }

                // GeoMap.SitesInRange appends self at the end when !excludeSelf.
                if (!excludeSelf
                    && actorSite.State != GeoSiteState.None
                    && actorSite.CanBeRevealed
                    && ContainsSiteType(sitesToFind, actorSite.Type))
                {
                    _detectSite(scan, actorSite, owner);
                }
            }
            else if (range > EarthUnits.Zero)
            {
                float sphereRadius = SurfaceRangeToSphereRadius(range);
                int hits = OverlapSphereGrow(actor.WorldPosition, sphereRadius, UnityLayers.Sites);
                for (int i = 0; i < hits; i++)
                {
                    Collider col = _overlapBuf[i];
                    if (col == null) continue;
                    GeoSite site = col.gameObject.GetComponentInParent<GeoSite>();
                    if (site == null || !site.IsActiveSite)
                        continue;
                    if (excludeSelf && ReferenceEquals(actor, site))
                        continue;
                    if (site.State != GeoSiteState.None && site.CanBeRevealed && ContainsSiteType(sitesToFind, site.Type))
                    {
                        _detectSite(scan, site, owner);
                    }
                }
            }

            _scanDetectRuns++;
            return false;
        }

        internal static bool HandleExpandSiteScanner(
            SiteSurroundingsScanner scanner,
            Timing time,
            ref IUpdateable siteScannerUpdatable,
            ref NextUpdate result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcGeoscape) || !BaseScannerReady || scanner == null || scanner.Range == null || scanner.Site == null)
                return true;

            GeoRangeComponent rangeComp = scanner.Range;
            rangeComp.RangeIndicatorVisible = rangeComp.Range.Value > 0f && scanner.ScannerEnabled;
            if (scanner.RangeIncrease.Value == 0f || !scanner.ScannerEnabled)
            {
                siteScannerUpdatable = null;
                scanner.Site.RefreshVisuals();
                result = NextUpdate.Never;
                return false;
            }

            float deltaRange = (float)((double)scanner.RangeIncrease.Value * time.Delta.TimeSpan.TotalDays);
            float nextVal = Mathf.Max(0f, Mathf.Min(rangeComp.Range.Value + deltaRange, scanner.MaxRange.Value));
            EarthUnits nextRange = new EarthUnits(nextVal);

            rangeComp.Range = nextRange;
            scanner.Site.RefreshVisuals();
            // Calls vanilla DetermineScannerVisuals -> AlienBasesAvailableInRange so TFTV's Palace Postfix runs intact.
            _determineScannerVisuals(scanner);

            if (scanner.CanRevealPandoranBases)
            {
                CollectAndRevealHiddenAlienBases(scanner, nextRange);
            }

            _baseScanRuns++;
            if (rangeComp.Range.Value > 0f && rangeComp.Range < scanner.MaxRange)
            {
                result = NextUpdate.NextFrame;
                return false;
            }

            siteScannerUpdatable = null;
            result = NextUpdate.Never;
            return false;
        }

        private static void CollectAndRevealHiddenAlienBases(SiteSurroundingsScanner scanner, EarthUnits range)
        {
            GeoSite originSite = scanner.Site;
            GeoFaction owner = originSite.Owner;
            bool includeSelf = scanner.Range.IncludeSelf;

            _hiddenAlienBasesScratch.Clear();
            try
            {
                List<(GeoSite, EarthUnits)> cacheList;
                if (TryGetSiteDistanceCacheList(originSite, out cacheList))
                {
                    if (includeSelf
                        && originSite.Type == GeoSiteType.AlienBase
                        && originSite.State == GeoSiteState.Functioning
                        && !originSite.GetInspected(owner))
                    {
                        _hiddenAlienBasesScratch.Add(originSite);
                    }

                    int count = cacheList.Count;
                    for (int i = 0; i < count; i++)
                    {
                        (GeoSite site, EarthUnits dist) = cacheList[i];
                        if (!(dist < range))
                            break;
                        if (site != null
                            && site.Type == GeoSiteType.AlienBase
                            && site.State == GeoSiteState.Functioning
                            && !site.GetInspected(owner))
                        {
                            _hiddenAlienBasesScratch.Add(site);
                        }
                    }
                }
                else if (range > EarthUnits.Zero)
                {
                    float sphereRadius = SurfaceRangeToSphereRadius(range);
                    int hits = OverlapSphereGrow(originSite.WorldPosition, sphereRadius, UnityLayers.Sites);
                    for (int i = 0; i < hits; i++)
                    {
                        Collider col = _overlapBuf[i];
                        if (col == null) continue;
                        GeoSite site = col.gameObject.GetComponentInParent<GeoSite>();
                        if (site == null || !site.IsActiveSite) continue;
                        if (!includeSelf && ReferenceEquals(site, originSite)) continue;
                        if (site.Type == GeoSiteType.AlienBase
                            && site.State == GeoSiteState.Functioning
                            && !site.GetInspected(owner))
                        {
                            _hiddenAlienBasesScratch.Add(site);
                        }
                    }
                }

                int revealCount = _hiddenAlienBasesScratch.Count;
                for (int i = 0; i < revealCount; i++)
                {
                    _revealAndInspectAlienBase(scanner, _hiddenAlienBasesScratch[i]);
                }
            }
            finally
            {
                _hiddenAlienBasesScratch.Clear();
            }
        }

        // ------------------------------------------------------------------
        // #4 UIUtil.FormatTimeRemaining
        // ------------------------------------------------------------------

        internal static bool HandleFormatTimeRemaining(
            TimeUnit timeLeft,
            TimeRemainingFormatterDef formatter,
            bool onlyWholeDays,
            ref string result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcGeoscape) || formatter == null)
                return true;

            string curLang = LocalizationManager.CurrentLanguage;
            if (!ReferenceEquals(_formatTimeLang, curLang)
                && !string.Equals(_formatTimeLang, curLang, StringComparison.Ordinal))
            {
                _formatTimeCache.Clear();
                _formatTimeLang = curLang;
            }

            byte mode;
            int val;
            if (timeLeft == TimeUnit.Invalid || timeLeft == TimeUnit.Max)
            {
                mode = 2;
                val = 0;
            }
            else
            {
                int hours = Mathf.CeilToInt((float)timeLeft.TimeSpan.TotalHours);
                if (onlyWholeDays)
                {
                    int days = hours / 24;
                    if (hours % 24 != 0)
                        days++;
                    mode = 1;
                    val = days;
                }
                else
                {
                    mode = 0;
                    val = hours;
                }
            }

            var key = new FormatTimeKey(formatter.GetInstanceID(), val, mode);
            string cached;
            if (_formatTimeCache.TryGetValue(key, out cached))
            {
                result = cached;
                _fmtTimeHits++;
                return false;
            }

            string formatted;
            if (mode == 2)
            {
                formatted = formatter.InfiniteText.Localize();
            }
            else if (mode == 1)
            {
                formatted = string.Format(formatter.DaysText.Localize(), val);
            }
            else if (val >= 24)
            {
                int days = val / 24;
                int remHours = val % 24;
                formatted = string.Format(formatter.DaysText.Localize(), days)
                    + string.Format(formatter.HoursText.Localize(), remHours);
            }
            else
            {
                formatted = string.Format(formatter.HoursText.Localize(), val);
            }

            if (_formatTimeCache.Count >= FormatTimeCacheLimit)
                _formatTimeCache.Clear();

            _formatTimeCache[key] = formatted;
            result = formatted;
            _fmtTimeMisses++;
            return false;
        }

        // ------------------------------------------------------------------
        // #5 GeoscapeView.UpdateSnap & SelectAtCursor(bool)
        // ------------------------------------------------------------------

        internal static bool HandleUpdateSnap(
            GeoscapeView view,
            GeoscapeViewContext context,
            GeoActor currentChaseTarget,
            ref GeoActor currentSnapTarget,
            ref float stickySnapTimer)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcGeoscape) || view == null || context == null)
                return true;

            if (currentChaseTarget != null)
                return false;

            Camera cam = view.CameraDirector.Camera;
            RaycastHit hitInfo;
            if (!Physics.Raycast(cam.ScreenPointToRay(context.Input.GetCursorPosition()), out hitInfo, 10000f, UnityLayers.Globe)
                || view.IsCursorOverGui())
            {
                return false;
            }

            Vector3 globePos = hitInfo.point;
            EarthUnits surfaceSearchRange = new EarthUnits(1.5f * view.InteractableFoV.Evaluate(cam.fieldOfView));
            GeoActor bestActor = null;
            float bestDistSq = float.PositiveInfinity;

            if (surfaceSearchRange > EarthUnits.Zero)
            {
                float sphereRadius = SurfaceRangeToSphereRadius(surfaceSearchRange);
                GeoFaction viewerFaction = context.ViewerFaction;

                // Sites first, strict '<' preserves Enumerable.OrderBy stable tie-breaking.
                int siteHits = OverlapSphereGrow(globePos, sphereRadius, UnityLayers.Sites);
                for (int i = 0; i < siteHits; i++)
                {
                    Collider col = _overlapBuf[i];
                    if (col == null) continue;
                    GeoSite site = col.gameObject.GetComponentInParent<GeoSite>();
                    if (site == null || !site.IsActiveSite || !site.GetVisible(viewerFaction))
                        continue;
                    float distSq = (globePos - site.WorldPosition).sqrMagnitude;
                    if (distSq < bestDistSq)
                    {
                        bestDistSq = distSq;
                        bestActor = site;
                    }
                }

                int vehHits = OverlapSphereGrow(globePos, sphereRadius, UnityLayers.Picking);
                for (int i = 0; i < vehHits; i++)
                {
                    Collider col = _overlapBuf[i];
                    if (col == null) continue;
                    GeoVehicle veh = col.gameObject.GetComponentInParent<GeoVehicle>();
                    if (veh == null) continue;
                    float distSq = (globePos - veh.MeshRoot.transform.position).sqrMagnitude;
                    if (distSq < bestDistSq)
                    {
                        bestDistSq = distSq;
                        bestActor = veh;
                    }
                }
            }

            if (bestActor != null)
            {
                if (bestActor != currentSnapTarget || stickySnapTimer > 0f)
                {
                    if (bestActor != currentSnapTarget)
                        stickySnapTimer = 0.4f;
                    currentSnapTarget = bestActor;
                    stickySnapTimer -= Time.deltaTime;
                    view.ChaseTarget(bestActor, false, true);
                }
            }
            else
            {
                currentSnapTarget = null;
                stickySnapTimer = 0.4f;
            }

            _snapHits++;
            return false;
        }

        internal static bool HandleSelectAtCursor(
            GeoscapeView view,
            GeoscapeViewContext context,
            bool selectWithProximation,
            ref GeoscapeSelectionInfo result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcGeoscape) || !selectWithProximation || view == null || context == null)
                return true;

            GeoscapeSelectionInfo info = new GeoscapeSelectionInfo
            {
                GlobePos = Utl.Vector3NaN,
                Actor = null
            };

            Camera cam = view.CameraDirector.Camera;
            RaycastHit hitInfo;
            if (Physics.Raycast(cam.ScreenPointToRay(context.Input.GetCursorPosition()), out hitInfo, 10000f, UnityLayers.Globe)
                && !view.IsCursorOverGui())
            {
                info.GlobePos = hitInfo.point;
                EarthUnits surfaceSearchRange = new EarthUnits(view.InteractableFoV.Evaluate(cam.fieldOfView));
                GeoActor found = null;

                if (surfaceSearchRange > EarthUnits.Zero)
                {
                    float sphereRadius = SurfaceRangeToSphereRadius(surfaceSearchRange);
                    GeoFaction viewerFaction = context.ViewerFaction;

                    int siteHits = OverlapSphereGrow(info.GlobePos, sphereRadius, UnityLayers.Sites);
                    for (int i = 0; i < siteHits; i++)
                    {
                        Collider col = _overlapBuf[i];
                        if (col == null) continue;
                        GeoSite site = col.gameObject.GetComponentInParent<GeoSite>();
                        if (site != null && site.IsActiveSite && site.GetVisible(viewerFaction))
                        {
                            found = site;
                            break;
                        }
                    }

                    if (found == null)
                    {
                        int vehHits = OverlapSphereGrow(info.GlobePos, sphereRadius, UnityLayers.Picking);
                        for (int i = 0; i < vehHits; i++)
                        {
                            Collider col = _overlapBuf[i];
                            if (col == null) continue;
                            GeoVehicle veh = col.gameObject.GetComponentInParent<GeoVehicle>();
                            if (veh != null)
                            {
                                found = veh;
                                break;
                            }
                        }
                    }
                }

                if (found != null)
                    info.Actor = found;

                info.HighlightableObject = hitInfo.transform.GetComponent<HighlightableWorldObject>();
            }

            result = info;
            _selectCursorHits++;
            return false;
        }

        // ------------------------------------------------------------------
        // #6 GeoPhoenixBase hourly inner helpers (TFTV BaseHourlyUpdate-safe)
        // ------------------------------------------------------------------

        private static bool IsSiteInAlienBaseRange(GeoAlienBase alienBase, GeoSite targetSite)
        {
            if (alienBase == null || alienBase.Range == null || targetSite == null)
                return false;
            GeoRangeComponent rangeComp = alienBase.Range;
            GeoSite baseSite = alienBase.Site;
            if (baseSite != null && ReferenceEquals(rangeComp.Actor, baseSite))
            {
                if (ReferenceEquals(baseSite, targetSite))
                    return rangeComp.IncludeSelf;
                if (!targetSite.IsActiveSite)
                    return false;
                List<(GeoSite, EarthUnits)> dummy;
                EarthUnits dist = TryGetSiteDistanceCacheList(baseSite, out dummy)
                    ? GeoMap.Distance(baseSite, targetSite)
                    : GeoMap.Distance(baseSite.WorldPosition, targetSite.WorldPosition);
                return dist < rangeComp.Range;
            }
            if (rangeComp.Actor == null)
                return false;
            if (!rangeComp.IncludeSelf && ReferenceEquals(rangeComp.Actor, targetSite))
                return false;
            return targetSite.IsActiveSite && GeoMap.Distance(rangeComp.Actor, targetSite) < rangeComp.Range;
        }

        internal static bool HandleSoldiersRecoverHealthGlobal(GeoPhoenixBase pxBase)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcGeoscape) || pxBase == null || pxBase.Site == null || pxBase.Stats == null
                || pxBase.Site.GeoLevel == null || pxBase.Site.GeoLevel.Map == null
                || _getSiteUnits == null || _getVehicleUnits == null)
                return true;

            int healHuman = pxBase.Stats.HealSoldiersHP;
            int healMutog = pxBase.Stats.HealMutogHP;
            if (healHuman <= 0 && healMutog <= 0)
            {
                _baseTickHits++;
                return false;
            }

            GeoSite site = pxBase.Site;
            if (healHuman > 0)
                HealMatchingSoldiersInBase(site, true, healHuman);
            if (healMutog > 0)
                HealMatchingSoldiersInBase(site, false, healMutog);

            _baseTickHits++;
            return false;
        }

        private static void HealMatchingSoldiersInBase(GeoSite site, bool human, int amount)
        {
            IList<GeoCharacter> siteUnits = _getSiteUnits(site);
            if (siteUnits != null)
            {
                int uCount = siteUnits.Count;
                for (int i = 0; i < uCount; i++)
                {
                    GeoCharacter ch = siteUnits[i];
                    if (ch != null && (human ? ch.TemplateDef.IsHuman : ch.TemplateDef.IsMutog)
                        && (float)ch.Health.Value != (float)ch.Health.Max)
                    {
                        ch.Heal(amount);
                    }
                }
            }

            IList<GeoVehicle> vehicles = site.GeoLevel.Map.Vehicles;
            int vCount = vehicles.Count;
            for (int v = 0; v < vCount; v++)
            {
                GeoVehicle veh = vehicles[v];
                if (veh == null || !ReferenceEquals(veh.CurrentSite, site) || veh.Travelling)
                    continue;
                IList<GeoCharacter> vehUnits = _getVehicleUnits(veh);
                if (vehUnits == null) continue;
                int vuCount = vehUnits.Count;
                for (int i = 0; i < vuCount; i++)
                {
                    GeoCharacter ch = vehUnits[i];
                    if (ch != null && (human ? ch.TemplateDef.IsHuman : ch.TemplateDef.IsMutog)
                        && (float)ch.Health.Value != (float)ch.Health.Max)
                    {
                        ch.Heal(amount);
                    }
                }
            }
        }

        internal static bool HandleSoldiersRecoverStaminaGlobal(GeoPhoenixBase pxBase)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcGeoscape) || pxBase == null || pxBase.Site == null || pxBase.Stats == null
                || pxBase.Site.GeoLevel == null || pxBase.Site.GeoLevel.Map == null
                || _getSiteUnits == null || _getVehicleUnits == null)
                return true;

            int healStamina = pxBase.Stats.HealSoldiersStamina;
            if (healStamina == 0)
            {
                _baseTickHits++;
                return false;
            }

            GeoSite site = pxBase.Site;
            _staminaScratch.Clear();
            try
            {
                IList<GeoCharacter> siteUnits = _getSiteUnits(site);
                if (siteUnits != null)
                {
                    int uCount = siteUnits.Count;
                    for (int i = 0; i < uCount; i++)
                    {
                        GeoCharacter ch = siteUnits[i];
                        if (ch != null && ch.Fatigue != null && (float)ch.Fatigue.Stamina.Value != (float)ch.Fatigue.Stamina.Max)
                            _staminaScratch.Add(ch);
                    }
                }

                IList<GeoVehicle> vehicles = site.GeoLevel.Map.Vehicles;
                int vCount = vehicles.Count;
                for (int v = 0; v < vCount; v++)
                {
                    GeoVehicle veh = vehicles[v];
                    if (veh == null || !ReferenceEquals(veh.CurrentSite, site) || veh.Travelling)
                        continue;
                    IList<GeoCharacter> vehUnits = _getVehicleUnits(veh);
                    if (vehUnits == null) continue;
                    int vuCount = vehUnits.Count;
                    for (int i = 0; i < vuCount; i++)
                    {
                        GeoCharacter ch = vehUnits[i];
                        if (ch != null && ch.Fatigue != null && (float)ch.Fatigue.Stamina.Value != (float)ch.Fatigue.Stamina.Max)
                            _staminaScratch.Add(ch);
                    }
                }

                int needyCount = _staminaScratch.Count;
                if (needyCount <= 0)
                {
                    _baseTickHits++;
                    return false;
                }

                GeoLevelController level = site.GeoLevel;
                SharedData sharedData = level.SharedData;
                GeoAlienFaction alienFaction = level.AlienFaction;
                if (alienFaction.GameTags.Contains(sharedData.FactionFunctionalityTagDataDef.CitadelBlockingResting))
                {
                    GeoAlienBaseTypeDef citadelType = sharedData.CitadelBaseTypeDef;
                    List<GeoAlienBase> alienBases = _getAlienBases != null ? _getAlienBases(alienFaction) : null;
                    if (alienBases != null)
                    {
                        int bCount = alienBases.Count;
                        for (int b = 0; b < bCount; b++)
                        {
                            GeoAlienBase ab = alienBases[b];
                            if (ab != null && ab.AlienBaseTypeDef == citadelType && IsSiteInAlienBaseRange(ab, site))
                            {
                                _baseTickHits++;
                                return false;
                            }
                        }
                    }
                    else
                    {
                        foreach (GeoAlienBase ab in alienFaction.Bases)
                        {
                            if (ab != null && ab.AlienBaseTypeDef == citadelType && IsSiteInAlienBaseRange(ab, site))
                            {
                                _baseTickHits++;
                                return false;
                            }
                        }
                    }
                }

                for (int i = 0; i < needyCount; i++)
                {
                    _staminaScratch[i].Fatigue.Stamina.AddRestrictedToMax(healStamina);
                }
            }
            finally
            {
                _staminaScratch.Clear();
            }

            _baseTickHits++;
            return false;
        }

        internal static bool HandleSoldiersTrainGlobal(GeoPhoenixBase pxBase)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcGeoscape) || pxBase == null || pxBase.Site == null || pxBase.Stats == null
                || pxBase.Site.GeoLevel == null || pxBase.Site.GeoLevel.Map == null
                || _getSiteUnits == null || _getVehicleUnits == null)
                return true;

            int xp = pxBase.Stats.TrainSoldiersXP;
            if (xp == 0)
            {
                _baseTickHits++;
                return false;
            }

            GeoSite site = pxBase.Site;
            IList<GeoCharacter> siteUnits = _getSiteUnits(site);
            if (siteUnits != null)
            {
                int uCount = siteUnits.Count;
                for (int i = 0; i < uCount; i++)
                {
                    GeoCharacter ch = siteUnits[i];
                    if (ch != null && ch.Progression != null && !ch.Progression.LevelProgression.IsMaxLevel)
                        ch.Progression.LevelProgression.AddExperience(xp);
                }
            }

            IList<GeoVehicle> vehicles = site.GeoLevel.Map.Vehicles;
            int vCount = vehicles.Count;
            for (int v = 0; v < vCount; v++)
            {
                GeoVehicle veh = vehicles[v];
                if (veh == null || !ReferenceEquals(veh.CurrentSite, site) || veh.Travelling)
                    continue;
                IList<GeoCharacter> vehUnits = _getVehicleUnits(veh);
                if (vehUnits == null) continue;
                int vuCount = vehUnits.Count;
                for (int i = 0; i < vuCount; i++)
                {
                    GeoCharacter ch = vehUnits[i];
                    if (ch != null && ch.Progression != null && !ch.Progression.LevelProgression.IsMaxLevel)
                        ch.Progression.LevelProgression.AddExperience(xp);
                }
            }

            _baseTickHits++;
            return false;
        }

        internal static bool HandleVehiclesRepairGlobal(GeoPhoenixBase pxBase)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcGeoscape) || pxBase == null || pxBase.Site == null || pxBase.Stats == null
                || pxBase.Site.GeoLevel == null || pxBase.Site.GeoLevel.Map == null
                || _getSiteUnits == null || _getVehicleUnits == null)
                return true;

            int repairAircraft = pxBase.Stats.RepairAircraftHP;
            int repairVehicles = pxBase.Stats.RepairVehiclesHP;
            GeoSite site = pxBase.Site;
            IList<GeoVehicle> vehicles = site.GeoLevel.Map.Vehicles;
            int vCount = vehicles.Count;

            if (repairAircraft > 0)
            {
                for (int v = 0; v < vCount; v++)
                {
                    GeoVehicle veh = vehicles[v];
                    if (veh == null || !ReferenceEquals(veh.CurrentSite, site) || veh.Travelling)
                        continue;
                    veh.RepairModules(repairAircraft);
                    if (veh.Stats.HitPoints != veh.Stats.MaxHitPoints)
                        veh.RepairAircraftHp(repairAircraft);
                }
            }

            if (repairVehicles > 0)
            {
                IList<GeoCharacter> siteUnits = _getSiteUnits(site);
                if (siteUnits != null)
                {
                    int uCount = siteUnits.Count;
                    for (int i = 0; i < uCount; i++)
                    {
                        GeoCharacter ch = siteUnits[i];
                        if (ch != null && ch.TemplateDef.CheckIsVehicle() && (float)ch.Health.Value != (float)ch.Health.Max)
                            ch.Heal(repairVehicles);
                    }
                }

                for (int v = 0; v < vCount; v++)
                {
                    GeoVehicle veh = vehicles[v];
                    if (veh == null || !ReferenceEquals(veh.CurrentSite, site) || veh.Travelling)
                        continue;
                    IList<GeoCharacter> vehUnits = _getVehicleUnits(veh);
                    if (vehUnits == null) continue;
                    int vuCount = vehUnits.Count;
                    for (int i = 0; i < vuCount; i++)
                    {
                        GeoCharacter ch = vehUnits[i];
                        if (ch != null && ch.TemplateDef.CheckIsVehicle() && (float)ch.Health.Value != (float)ch.Health.Max)
                            ch.Heal(repairVehicles);
                    }
                }
            }

            _baseTickHits++;
            return false;
        }

        // ------------------------------------------------------------------
        // #7 Interception (IsTargeting + GetEquipmentVisuals + UpdateAircraftEquipment + Handler callbacks)
        // ------------------------------------------------------------------

        internal static bool HandleInterceptionIsTargeting(
            InterceptionAircraft aircraft,
            IDamageReceiver damageReceiver,
            ref bool result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcGeoscape) || aircraft == null)
                return true;

            List<InterceptionAircraftEquipment> equipments = aircraft.Equipments;
            int count = equipments.Count;
            for (int i = 0; i < count; i++)
            {
                InterceptionAircraftWeapon weapon = equipments[i] as InterceptionAircraftWeapon;
                if (weapon != null && weapon.Target == damageReceiver)
                {
                    result = true;
                    _interceptionTargetHits++;
                    return false;
                }
            }

            result = false;
            _interceptionTargetHits++;
            return false;
        }

        private static int FindInterceptionTargetIndex(
            IDamageReceiver target,
            InterceptionAircraft playerAircraft,
            InterceptionAircraft enemyAircraft,
            List<InterceptionAircraftEquipment> playerEquipments,
            List<InterceptionAircraftEquipment> enemyEquipments)
        {
            // Exact order of vanilla getAllDamageReceiversIndexed().FirstOrDefault(x => x.Key == target).Value.
            if (ReferenceEquals(target, playerAircraft) || ReferenceEquals(target, enemyAircraft))
                return 0;

            int pCount = playerEquipments.Count;
            for (int i = 0; i < pCount; i++)
            {
                if (ReferenceEquals(playerEquipments[i], target))
                    return i + 1;
            }

            int eCount = enemyEquipments.Count;
            for (int i = 0; i < eCount; i++)
            {
                if (ReferenceEquals(enemyEquipments[i], target))
                    return i + 1;
            }

            return 0;
        }

        private static InterceptionModuleVisualCache GetModuleVisualCache(UIModuleInterception module)
        {
            InterceptionModuleVisualCache cache = _interceptionModuleCaches.GetOrCreateValue(module);
            string curLang = LocalizationManager.CurrentLanguage;
            if (cache.Gen != _resetGen
                || (!ReferenceEquals(cache.CachedLanguage, curLang)
                    && !string.Equals(cache.CachedLanguage, curLang, StringComparison.Ordinal)))
            {
                cache.Gen = _resetGen;
                cache.CachedLanguage = curLang;
                cache.WeaponData.Clear();
                cache.ModuleData.Clear();
            }
            return cache;
        }

        private static void ResetCommonVisualData(
            AircraftEquipmentViewController.AircraftCommonEquipmentVisualData data,
            InterceptionAircraftEquipment equip)
        {
            GeoVehicleEquipmentDef def = equip.EquipmentDef;
            float hp = equip.CurrentHitPoints;
            data.AircraftEquipment = def;
            data.Health = hp;
            data.MaxHealth = def.HitPoints;
            data.AppliedStatuses = hp > 0f ? equip.ParentAircraft.DamageOverTimeEffects : null;
            data.ShockedProgress = -1f;
            data.ShockedTimeLeft = -1f;
            data.EquipmentIndex = 0;
            data.IsTargeted = false;
            data.IsFriendlyModule = true;
            data.ActionToActivate = null;
            data.OnClickHandler = null;
            data.OnPointerEntered = null;
            data.OnPointerExited = null;
            data.TooltipData = null;
            data.MainState = default;
            data.TutorialState = default;
            data.SelectionState = default;
        }

        private static AircraftEquipmentWeaponViewController.AircraftWeaponVisualData GetOrPopulateWeaponVisual(
            InterceptionModuleVisualCache cache,
            InterceptionAircraftWeapon weapon)
        {
            AircraftEquipmentWeaponViewController.AircraftWeaponVisualData data;
            if (!cache.WeaponData.TryGetValue(weapon, out data))
            {
                data = new AircraftEquipmentWeaponViewController.AircraftWeaponVisualData(weapon);
                cache.WeaponData[weapon] = data;
            }
            else
            {
                ResetCommonVisualData(data, weapon);
                data.WeaponDef = weapon.WeaponDef;
                data.Ammo = weapon.CurrentAmmo;
                data.RefillingProgress = Mathf.Clamp01(weapon.RechargeTimeout.RelativeTime);
                data.HasTarget = weapon.Target != null;
                data.GuidanceSystemDisabled = weapon.IsGuidanceCountermeasured();
                data.OverrideGuidance = weapon.GuidanceOverride;
            }
            data.TargetIndex = -1;
            data.TargetHotkey = null;
            return data;
        }

        private static AircraftEquipmentModuleViewController.AircraftModuleVisualData GetOrPopulateModuleVisual(
            InterceptionModuleVisualCache cache,
            InterceptionAircraftModule mod)
        {
            AircraftEquipmentModuleViewController.AircraftModuleVisualData data;
            if (!cache.ModuleData.TryGetValue(mod, out data))
            {
                data = new AircraftEquipmentModuleViewController.AircraftModuleVisualData(mod);
                cache.ModuleData[mod] = data;
            }
            else
            {
                ResetCommonVisualData(data, mod);
                data.ModuleDef = mod.ModuleDef;
                data.CurrentCharges = mod.CurrentAmmo;
                data.MaxCharges = mod.ModuleDef.AmmoCount;
                data.TargetIndex = 0;
                data.HasTarget = false;
            }
            Timeout currentTimeout = mod.CurrentTimeout;
            if (!mod.IsShocked && currentTimeout.IsRunning)
            {
                data.EffectProgress = 1f - currentTimeout.RelativeTime;
                data.EffectTimeLeft = currentTimeout.TimeLeft;
            }
            else
            {
                data.EffectProgress = -1f;
                data.EffectTimeLeft = -1f;
            }
            return data;
        }

        internal static bool HandleGetEquipmentVisuals(
            UIModuleInterception module,
            InterceptionAircraft playerAircraft,
            InterceptionAircraft enemyAircraft,
            ref IEnumerable<AircraftEquipmentViewController.AircraftCommonEquipmentVisualData> playerEquipmentVisuals,
            ref IEnumerable<AircraftEquipmentViewController.AircraftCommonEquipmentVisualData> enemyEquipmentVisuals,
            UIModuleInterception.IInterceptionUIElementProcessor processor)
        {
            // Keep one-shot radial control (processor == null) on vanilla owned snapshots.
            if (!PerfFixes.IsOn(PerfFixes.BitGcGeoscape) || module == null || playerAircraft == null || enemyAircraft == null || processor == null)
                return true;

            List<InterceptionAircraftEquipment> playerEquips = playerAircraft.Equipments;
            List<InterceptionAircraftEquipment> enemyEquips = enemyAircraft.Equipments;
            List<string> actionsSelect = module.ActionsToSelectEquipments;
            List<string> actionsTarget = module.ActionsToTargetEnemy;

            InterceptionModuleVisualCache cache = GetModuleVisualCache(module);
            cache.PlayerVisuals.Reset(processor, isPlayer: true);
            cache.EnemyVisuals.Reset(processor, isPlayer: false);

            int pCount = playerEquips.Count;
            for (int i = 0; i < pCount; i++)
            {
                InterceptionAircraftEquipment key = playerEquips[i];
                int eqIndex = i + 1;
                AircraftEquipmentViewController.AircraftCommonEquipmentVisualData data = null;

                if (key.IsWeapon)
                {
                    InterceptionAircraftWeapon weapon = key as InterceptionAircraftWeapon;
                    var weaponData = GetOrPopulateWeaponVisual(cache, weapon);
                    data = weaponData;
                    if (weapon != null && weapon.Target != null)
                    {
                        int targetIdx = FindInterceptionTargetIndex(weapon.Target, playerAircraft, enemyAircraft, playerEquips, enemyEquips);
                        weaponData.TargetIndex = targetIdx;
                        weaponData.TargetHotkey = actionsTarget[targetIdx];
                    }
                }
                if (key.IsModule)
                {
                    InterceptionAircraftModule mod = key as InterceptionAircraftModule;
                    data = GetOrPopulateModuleVisual(cache, mod);
                }

                if (key.IsShocked)
                {
                    Timeout disabledTimeout = key.DisabledTimeout;
                    data.ShockedProgress = disabledTimeout.RelativeTime;
                    data.ShockedTimeLeft = disabledTimeout.TimeLeft;
                }

                data.EquipmentIndex = eqIndex;
                data.IsTargeted = key.IsTargeted();
                data.IsFriendlyModule = true;
                if (eqIndex >= 0 && eqIndex < actionsSelect.Count)
                    data.ActionToActivate = actionsSelect[eqIndex];

                // Defer processor.ProcessPlayerEquipment until enumeration/UpdateAircraftEquipment so ProcessEnemyHull runs first (vanilla order).
                cache.PlayerVisuals.Add(key, data);
            }

            int eCount = enemyEquips.Count;
            for (int i = 0; i < eCount; i++)
            {
                InterceptionAircraftEquipment key = enemyEquips[i];
                int eqIndex = i + 1;
                AircraftEquipmentViewController.AircraftCommonEquipmentVisualData data = null;

                if (key.IsWeapon)
                {
                    InterceptionAircraftWeapon weapon = key as InterceptionAircraftWeapon;
                    var weaponData = GetOrPopulateWeaponVisual(cache, weapon);
                    data = weaponData;
                    if (weapon != null && weapon.Target != null)
                    {
                        int targetIdx = FindInterceptionTargetIndex(weapon.Target, playerAircraft, enemyAircraft, playerEquips, enemyEquips);
                        weaponData.TargetIndex = targetIdx;
                        weaponData.TargetHotkey = actionsSelect[targetIdx];
                    }
                }
                else if (key.IsModule)
                {
                    InterceptionAircraftModule mod = key as InterceptionAircraftModule;
                    data = GetOrPopulateModuleVisual(cache, mod);
                }

                if (eqIndex >= 0 && eqIndex < actionsTarget.Count)
                    data.ActionToActivate = actionsTarget[eqIndex];

                if (key.IsShocked)
                {
                    Timeout disabledTimeout = key.DisabledTimeout;
                    data.ShockedProgress = disabledTimeout.RelativeTime;
                    data.ShockedTimeLeft = disabledTimeout.TimeLeft;
                }

                data.EquipmentIndex = eqIndex;
                data.IsTargeted = key.IsTargeted();
                data.IsFriendlyModule = false;

                // Defer processor.ProcessEnemyEquipment until enumeration/UpdateAircraftEquipment (vanilla order).
                cache.EnemyVisuals.Add(key, data);
            }

            playerEquipmentVisuals = cache.PlayerVisuals;
            enemyEquipmentVisuals = cache.EnemyVisuals;
            _interceptionVisualHits++;
            return false;
        }

        internal static bool HandleUpdateAircraftEquipment(
            AircraftEquipmentController ctrl,
            List<AircraftEquipmentViewContainer> equipmentViewContainers,
            AircraftEquipmentViewController.AircraftCommonEquipmentVisualData hull,
            IEnumerable<AircraftEquipmentViewController.AircraftCommonEquipmentVisualData> equipmentData)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcGeoscape) || ctrl == null || equipmentViewContainers == null)
                return true;

            DeferredEquipmentVisuals deferred = equipmentData as DeferredEquipmentVisuals;
            IList<AircraftEquipmentViewController.AircraftCommonEquipmentVisualData> list =
                deferred != null ? (IList<AircraftEquipmentViewController.AircraftCommonEquipmentVisualData>)deferred.Items : equipmentData as IList<AircraftEquipmentViewController.AircraftCommonEquipmentVisualData>;
            if (list == null)
                return true;

            ctrl.Hull.SetEquipmentData(hull);
            if (deferred != null)
                deferred.EnsureProcessed();
            equipmentViewContainers.Clear();

            Transform container = ctrl.EquipmentContainer;
            AircraftEquipmentViewContainer prefab = ctrl.EquipmentPrefab;
            _equipContainerScratch.Clear();
            try
            {
                int childCount = container.childCount;
                for (int i = 0; i < childCount; i++)
                {
                    AircraftEquipmentViewContainer comp = container.GetChild(i).GetComponent<AircraftEquipmentViewContainer>();
                    if ((bool)comp)
                        _equipContainerScratch.Add(comp);
                }

                int existingCount = _equipContainerScratch.Count;
                int count = list.Count;
                for (int i = 0; i < count; i++)
                {
                    AircraftEquipmentViewContainer item;
                    if (i < existingCount)
                    {
                        item = _equipContainerScratch[i];
                        if (!item.gameObject.activeSelf)
                            item.gameObject.SetActive(true);
                    }
                    else
                    {
                        item = UnityEngine.Object.Instantiate(prefab, container);
                        if (!item.gameObject.activeSelf)
                            item.gameObject.SetActive(true);
                    }

                    equipmentViewContainers.Add(item);
                    AircraftEquipmentViewController.AircraftCommonEquipmentVisualData eq = list[i];
                    var weaponData = eq as AircraftEquipmentWeaponViewController.AircraftWeaponVisualData;
                    if (weaponData != null)
                    {
                        item.SetEquipment(weaponData);
                    }
                    else
                    {
                        var modData = eq as AircraftEquipmentModuleViewController.AircraftModuleVisualData;
                        if (modData != null)
                            item.SetEquipment(modData);
                    }
                }

                for (int j = count; j < existingCount; j++)
                {
                    _equipContainerScratch[j].gameObject.SetActive(false);
                }
            }
            finally
            {
                _equipContainerScratch.Clear();
            }

            _interceptionEquipCtrlHits++;
            return false;
        }

        private static bool IsInterceptionEquipmentFunctional(InterceptionAircraftEquipment equipment)
        {
            bool hasAmmo = equipment.HasAmmo;
            if (equipment.ModuleDef != null)
                hasAmmo |= equipment.ModuleDef.AmmoCount == 0;
            return !equipment.IsDead && !equipment.ParentAircraft.IsDead && hasAmmo;
        }

        private static InterceptionHandlerCache GetHandlerCache(object handler)
        {
            InterceptionHandlerCache cache = _interceptionHandlerCaches.GetOrCreateValue(handler);
            if (cache.Gen != _resetGen)
            {
                cache.Gen = _resetGen;
                cache.State = null;
                cache.PlayerEquips.Clear();
                cache.EnemyEquips.Clear();
                cache.EnemyHulls.Clear();
            }
            if (cache.State == null)
                cache.State = _getInterceptionHandlerState(handler);
            return cache;
        }

        private static GeoVehicleEquipmentUIData PopulateEquipmentTooltipData(
            GeoVehicleEquipmentUIData data,
            InterceptionAircraftEquipment equipment)
        {
            data.AircraftEquipmentDef = equipment.EquipmentDef;
            data.CurrentHP = equipment.CurrentHitPoints;
            data.CurrentAmmo = -1;
            data.CurrentCharges = -1;
            data.CurrentPreparationTime = -1;
            data.CurrentEffectDuration = -1;
            data.AccuracyModification = 0;
            data.OverrideGuidance = null;

            if (equipment.IsWeapon)
            {
                data.CurrentAmmo = equipment.CurrentAmmo;
                InterceptionAircraftWeapon weapon = (InterceptionAircraftWeapon)equipment;
                data.OverrideGuidance = weapon.GuidanceOverride;
                data.AccuracyModification = Mathf.RoundToInt(weapon.AccuracyModifier);
            }
            if (equipment.IsModule)
            {
                data.CurrentCharges = equipment.CurrentAmmo;
            }
            return data;
        }

        internal static bool HandleProcessPlayerEquipment(
            object handler,
            InterceptionAircraftEquipment equipment,
            AircraftEquipmentViewController.AircraftCommonEquipmentVisualData visualData)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcGeoscape) || !InterceptionHandlerReady || handler == null || equipment == null || visualData == null)
                return true;

            InterceptionHandlerCache cache = GetHandlerCache(handler);
            UIStateInterception state = cache.State;
            if (state == null)
                return true;

            InterceptionEquipCallbacks cbs;
            if (!cache.PlayerEquips.TryGetValue(equipment, out cbs))
            {
                cbs = new InterceptionEquipCallbacks(state, equipment, true);
                cache.PlayerEquips[equipment] = cbs;
            }

            visualData.OnClickHandler = null;
            visualData.OnPointerEntered = null;
            visualData.OnPointerExited = null;

            bool functional = IsInterceptionEquipmentFunctional(equipment);
            if (functional)
            {
                if (equipment.IsWeapon)
                    ((AircraftEquipmentWeaponViewController.AircraftWeaponVisualData)visualData).OnClickHandler = cbs.OnClick;
                if (equipment.IsModule)
                    ((AircraftEquipmentModuleViewController.AircraftModuleVisualData)visualData).OnClickHandler = cbs.OnClick;
            }

            visualData.OnPointerEntered = cbs.OnPointerEnter;
            visualData.OnPointerExited = cbs.OnPointerExit;

            visualData.MainState = AircraftEquipmentViewController.AnimatorMainState.Idle;
            if (!functional)
                visualData.MainState = AircraftEquipmentViewController.AnimatorMainState.Disabled;

            InterceptionAircraftWeapon asWeapon = equipment as InterceptionAircraftWeapon;
            if (asWeapon != null && asWeapon.Target == null && asWeapon.CanActivate)
                visualData.MainState = AircraftEquipmentViewController.AnimatorMainState.Ready;

            InterceptionUserInteractionCore core = state.UserInteraction.UserInteractionCore;
            if (core.SelectedWeapon != null && !IsInterceptionEquipmentFunctional(core.SelectedWeapon))
                core.ClearSelection();

            visualData.SelectionState = AircraftEquipmentViewController.AnimatorSelectionState.Idle;
            if (core.HoveredEquipment == equipment && functional && equipment.CurrentAmmo > 0)
                visualData.SelectionState = AircraftEquipmentViewController.AnimatorSelectionState.Hovered;
            if (core.SelectedWeapon == equipment)
                visualData.SelectionState = AircraftEquipmentViewController.AnimatorSelectionState.Pressed;

            if (equipment == core.HoveredEquipment)
                visualData.TooltipData = PopulateEquipmentTooltipData(cbs.TooltipData, equipment);

            _interceptionCbHits++;
            return false;
        }

        internal static bool HandleProcessEnemyEquipment(
            object handler,
            InterceptionAircraftEquipment equipment,
            AircraftEquipmentViewController.AircraftCommonEquipmentVisualData visualData)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcGeoscape) || !InterceptionHandlerReady || handler == null || equipment == null || visualData == null)
                return true;

            InterceptionHandlerCache cache = GetHandlerCache(handler);
            UIStateInterception state = cache.State;
            if (state == null)
                return true;

            InterceptionEquipCallbacks cbs;
            if (!cache.EnemyEquips.TryGetValue(equipment, out cbs))
            {
                cbs = new InterceptionEquipCallbacks(state, equipment, false);
                cache.EnemyEquips[equipment] = cbs;
            }

            visualData.OnClickHandler = cbs.OnClick;
            visualData.OnPointerEntered = cbs.OnPointerEnter;
            visualData.OnPointerExited = cbs.OnPointerExit;

            visualData.MainState = AircraftEquipmentViewController.AnimatorMainState.Idle;
            if (!IsInterceptionEquipmentFunctional(equipment))
                visualData.MainState = AircraftEquipmentViewController.AnimatorMainState.Disabled;

            InterceptionUserInteractionCore core = state.UserInteraction.UserInteractionCore;
            visualData.SelectionState = AircraftEquipmentViewController.AnimatorSelectionState.Idle;
            InterceptionAircraftWeapon hoveredWeapon = core.HoveredEquipment as InterceptionAircraftWeapon;
            if (hoveredWeapon != null && hoveredWeapon.Target == equipment)
                visualData.SelectionState = AircraftEquipmentViewController.AnimatorSelectionState.Hovered;

            if (core.SelectedWeapon != null)
            {
                if (core.HoveredEquipment == equipment)
                    visualData.SelectionState = AircraftEquipmentViewController.AnimatorSelectionState.Hovered;
                if (core.SelectedWeapon.Target == equipment)
                    visualData.SelectionState = AircraftEquipmentViewController.AnimatorSelectionState.Pressed;
            }

            if (equipment == core.HoveredEquipment)
                visualData.TooltipData = PopulateEquipmentTooltipData(cbs.TooltipData, equipment);

            _interceptionCbHits++;
            return false;
        }

        internal static bool HandleProcessEnemyHull(
            object handler,
            InterceptionAircraft aircraft,
            AircraftEquipmentViewController.AircraftCommonEquipmentVisualData visualData)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcGeoscape) || !InterceptionHandlerReady || handler == null || aircraft == null || visualData == null)
                return true;

            InterceptionHandlerCache cache = GetHandlerCache(handler);
            UIStateInterception state = cache.State;
            if (state == null)
                return true;

            InterceptionHullCallbacks cbs;
            if (!cache.EnemyHulls.TryGetValue(aircraft, out cbs))
            {
                cbs = new InterceptionHullCallbacks(state, aircraft);
                cache.EnemyHulls[aircraft] = cbs;
            }

            visualData.OnClickHandler = cbs.OnClick;
            visualData.OnPointerEntered = cbs.OnPointerEnter;
            visualData.OnPointerExited = cbs.OnPointerExit;

            visualData.MainState = AircraftEquipmentViewController.AnimatorMainState.Idle;
            if (aircraft.IsDead)
                visualData.MainState = AircraftEquipmentViewController.AnimatorMainState.Disabled;

            InterceptionUserInteractionCore core = state.UserInteraction.UserInteractionCore;
            visualData.SelectionState = AircraftEquipmentViewController.AnimatorSelectionState.Idle;
            InterceptionAircraftWeapon hoveredWeapon = core.HoveredEquipment as InterceptionAircraftWeapon;
            if (hoveredWeapon != null && hoveredWeapon.Target == aircraft)
                visualData.SelectionState = AircraftEquipmentViewController.AnimatorSelectionState.Hovered;

            if (core.SelectedWeapon != null)
            {
                if (core.HoveredItem == aircraft)
                    visualData.SelectionState = AircraftEquipmentViewController.AnimatorSelectionState.Hovered;
                if (core.SelectedWeapon.Target == aircraft)
                    visualData.SelectionState = AircraftEquipmentViewController.AnimatorSelectionState.Pressed;
            }

            _interceptionCbHits++;
            return false;
        }
    }

    // ======================================================================
    // Harmony Patches — #1 UIStateVehicleSelected & GeoSite graph invalidation
    // ======================================================================

    [HarmonyPatch(typeof(GeoSite), nameof(GeoSite.SetVisible), new[] { typeof(GeoFaction), typeof(bool) })]
    internal static class GeoSite_SetVisible_GraphVersion_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(GeoSite), nameof(GeoSite.SetVisible), new[] { typeof(GeoFaction), typeof(bool) }) != null;
        static void Postfix() => PerfGcGeoscape.BumpSiteGraphVersion();
    }

    [HarmonyPatch(typeof(GeoSite), nameof(GeoSite.SetInspected), new[] { typeof(GeoFaction), typeof(bool) })]
    internal static class GeoSite_SetInspected_GraphVersion_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(GeoSite), nameof(GeoSite.SetInspected), new[] { typeof(GeoFaction), typeof(bool) }) != null;
        static void Postfix() => PerfGcGeoscape.BumpSiteGraphVersion();
    }

    [HarmonyPatch]
    internal static class GeoSite_StateSetter_GraphVersion_Patch
    {
        private static readonly MethodInfo Target = AccessTools.PropertySetter(typeof(GeoSite), nameof(GeoSite.State));
        static bool Prepare() => Target != null;
        static MethodBase TargetMethod() => Target;
        static void Postfix() => PerfGcGeoscape.BumpSiteGraphVersion();
    }

    [HarmonyPatch(typeof(GeoSite), nameof(GeoSite.AddAddon), new[] { typeof(GeoSiteAddonDef) })]
    internal static class GeoSite_AddAddon_GraphVersion_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(GeoSite), nameof(GeoSite.AddAddon), new[] { typeof(GeoSiteAddonDef) }) != null;
        static void Postfix() => PerfGcGeoscape.BumpSiteGraphVersion();
    }

    [HarmonyPatch(typeof(GeoSite), nameof(GeoSite.RemoveAddon), new[] { typeof(GeoSiteAddonDef) })]
    internal static class GeoSite_RemoveAddon_GraphVersion_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(GeoSite), nameof(GeoSite.RemoveAddon), new[] { typeof(GeoSiteAddonDef) }) != null;
        static void Postfix() => PerfGcGeoscape.BumpSiteGraphVersion();
    }

    [HarmonyPatch(typeof(UIStateVehicleSelected), "UpdateState")]
    internal static class UIStateVehicleSelected_UpdateState_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(UIStateVehicleSelected), "UpdateState") != null;

        static void Prefix(out bool __state)
        {
            __state = PerfGcGeoscape.EnterUpdateState();
        }

        static void Finalizer(bool __state)
        {
            PerfGcGeoscape.ExitUpdateState(__state);
        }
    }

    [HarmonyPatch(typeof(UIStateVehicleSelected), "UpdateReachableSitesMarkers")]
    internal static class UIStateVehicleSelected_UpdateReachableSitesMarkers_Patch
    {
        static bool Prepare() =>
            PerfGcGeoscape.ReachableReady
            && AccessTools.Method(typeof(UIStateVehicleSelected), "UpdateReachableSitesMarkers") != null
            && AccessTools.Field(typeof(UIStateVehicleSelected), "_reachableMarkers") != null
            && AccessTools.Field(typeof(UIStateVehicleSelected), "_vehicleChainedTravel") != null;

        static bool Prefix(
            UIStateVehicleSelected __instance,
            Dictionary<GeoSite, GlobeMarker> ____reachableMarkers,
            bool ____vehicleChainedTravel)
        {
            return PerfGcGeoscape.HandleUpdateReachableSitesMarkers(__instance, ____reachableMarkers, ____vehicleChainedTravel);
        }
    }

    [HarmonyPatch(typeof(UIStateVehicleSelected), "DrawPathToSite")]
    internal static class UIStateVehicleSelected_DrawPathToSite_Patch
    {
        static bool Prepare() =>
            PerfGcGeoscape.ReachableReady
            && AccessTools.Method(typeof(UIStateVehicleSelected), "DrawPathToSite", new[] { typeof(GeoSite) }) != null
            && AccessTools.Field(typeof(UIStateVehicleSelected), "_pathCollection") != null;

        static bool Prefix(
            UIStateVehicleSelected __instance,
            GeoSite site,
            List<Vector3> ____pathCollection)
        {
            return PerfGcGeoscape.HandleDrawPathToSite(__instance, site, ____pathCollection);
        }
    }

    // ======================================================================
    // Harmony Patches — #2 AircraftTravelTimeController & GeoSitePathfinder
    // ======================================================================

    [HarmonyPatch(typeof(AircraftTravelTimeController), "Update")]
    internal static class AircraftTravelTimeController_Update_Patch
    {
        static bool Prepare() =>
            AccessTools.Method(typeof(AircraftTravelTimeController), "Update") != null
            && AccessTools.Field(typeof(AircraftTravelTimeController), "_vehicle") != null
            && AccessTools.Field(typeof(AircraftTravelTimeController), "_target") != null;

        static bool Prefix(
            AircraftTravelTimeController __instance,
            GeoVehicle ____vehicle,
            GeoSite ____target)
        {
            return PerfGcGeoscape.HandleAircraftTravelTimeUpdate(__instance, ____vehicle, ____target);
        }
    }

    [HarmonyPatch(typeof(AircraftTravelTimeController), "Unbind")]
    internal static class AircraftTravelTimeController_Unbind_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(AircraftTravelTimeController), "Unbind") != null;

        static void Postfix(AircraftTravelTimeController __instance)
        {
            PerfGcGeoscape.InvalidateTravelTimeController(__instance);
        }
    }

    [HarmonyPatch(typeof(GeoMap), nameof(GeoMap.GetSiteAtPosition), new[] { typeof(GlobePos), typeof(bool) })]
    internal static class GeoMap_GetSiteAtPosition_Patch
    {
        static bool Prepare() =>
            AccessTools.Method(typeof(GeoMap), nameof(GeoMap.GetSiteAtPosition), new[] { typeof(GlobePos), typeof(bool) }) != null;

        static bool Prefix(GlobePos pos, bool activeOnly, ref GeoSite __result)
        {
            return PerfGcGeoscape.HandleGetSiteAtPosition(pos, activeOnly, ref __result);
        }
    }

    [HarmonyPatch(typeof(GeoSitePathfinder), "GetNeighbours", new[] { typeof(SitePathNode) })]
    internal static class GeoSitePathfinder_GetNeighbours_Patch
    {
        static bool Prepare() =>
            AccessTools.Method(typeof(GeoSitePathfinder), "GetNeighbours", new[] { typeof(SitePathNode) }) != null
            && AccessTools.Field(typeof(GeoSitePathfinder), "_actor") != null
            && AccessTools.Field(typeof(GeoSitePathfinder), "_neighborsCache") != null
            && AccessTools.Field(typeof(GeoSitePathfinder), "_currentTarget") != null
            && AccessTools.Field(typeof(GeoSitePathfinder), "_firstExpand") != null;

        static bool Prefix(
            INavigatableGeoActor ____actor,
            List<SitePathNode> ____neighborsCache,
            SitePathNode ____currentTarget,
            ref bool ____firstExpand,
            SitePathNode node,
            ref IEnumerable<SitePathNode> __result)
        {
            return PerfGcGeoscape.HandlePathfinderGetNeighbours(
                ____actor, ____neighborsCache, ____currentTarget, ref ____firstExpand, node, ref __result);
        }
    }

    // ======================================================================
    // Harmony Patches — #3 GeoScanComponent & SiteSurroundingsScanner
    // ======================================================================

    [HarmonyPatch(typeof(GeoScanComponent), "DetectSitesInRange")]
    internal static class GeoScanComponent_DetectSitesInRange_Patch
    {
        static bool Prepare() =>
            PerfGcGeoscape.ScanDetectReady
            && AccessTools.Method(typeof(GeoScanComponent), "DetectSitesInRange") != null
            && AccessTools.Field(typeof(GeoScanComponent), "_actor") != null;

        static bool Prefix(GeoScanComponent __instance, GeoActor ____actor)
        {
            return PerfGcGeoscape.HandleDetectSitesInRange(__instance, ____actor);
        }
    }

    [HarmonyPatch(typeof(SiteSurroundingsScanner), "ExpandSiteScanner", new[] { typeof(Timing) })]
    internal static class SiteSurroundingsScanner_ExpandSiteScanner_Patch
    {
        static bool Prepare() =>
            PerfGcGeoscape.BaseScannerReady
            && AccessTools.Method(typeof(SiteSurroundingsScanner), "ExpandSiteScanner", new[] { typeof(Timing) }) != null
            && AccessTools.Field(typeof(SiteSurroundingsScanner), "_siteScannerUpdatable") != null;

        static bool Prefix(
            SiteSurroundingsScanner __instance,
            Timing time,
            ref IUpdateable ____siteScannerUpdatable,
            ref NextUpdate __result)
        {
            return PerfGcGeoscape.HandleExpandSiteScanner(__instance, time, ref ____siteScannerUpdatable, ref __result);
        }
    }

    // ======================================================================
    // Harmony Patches — #4 UIUtil.FormatTimeRemaining
    // ======================================================================

    [HarmonyPatch(typeof(UIUtil), nameof(UIUtil.FormatTimeRemaining), new[] { typeof(TimeUnit), typeof(TimeRemainingFormatterDef), typeof(bool) })]
    internal static class UIUtil_FormatTimeRemaining_Patch
    {
        static bool Prepare() =>
            AccessTools.Method(typeof(UIUtil), nameof(UIUtil.FormatTimeRemaining),
                new[] { typeof(TimeUnit), typeof(TimeRemainingFormatterDef), typeof(bool) }) != null;

        static bool Prefix(
            TimeUnit timeLeft,
            TimeRemainingFormatterDef formatter,
            bool onlyWholeDays,
            ref string __result)
        {
            return PerfGcGeoscape.HandleFormatTimeRemaining(timeLeft, formatter, onlyWholeDays, ref __result);
        }
    }

    // ======================================================================
    // Harmony Patches — #5 GeoscapeView.UpdateSnap & SelectAtCursor
    // ======================================================================

    [HarmonyPatch(typeof(GeoscapeView), "UpdateSnap")]
    internal static class GeoscapeView_UpdateSnap_Patch
    {
        static bool Prepare() =>
            AccessTools.Method(typeof(GeoscapeView), "UpdateSnap") != null
            && AccessTools.Field(typeof(GeoscapeView), "_context") != null
            && AccessTools.Field(typeof(GeoscapeView), "_currentChaseTarget") != null
            && AccessTools.Field(typeof(GeoscapeView), "_currentSnapTarget") != null
            && AccessTools.Field(typeof(GeoscapeView), "_stickySnapTimer") != null;

        static bool Prefix(
            GeoscapeView __instance,
            GeoscapeViewContext ____context,
            GeoActor ____currentChaseTarget,
            ref GeoActor ____currentSnapTarget,
            ref float ____stickySnapTimer)
        {
            return PerfGcGeoscape.HandleUpdateSnap(
                __instance, ____context, ____currentChaseTarget, ref ____currentSnapTarget, ref ____stickySnapTimer);
        }
    }

    [HarmonyPatch(typeof(GeoscapeView), nameof(GeoscapeView.SelectAtCursor), new[] { typeof(bool) })]
    internal static class GeoscapeView_SelectAtCursor_Patch
    {
        static bool Prepare() =>
            AccessTools.Method(typeof(GeoscapeView), nameof(GeoscapeView.SelectAtCursor), new[] { typeof(bool) }) != null
            && AccessTools.Field(typeof(GeoscapeView), "_context") != null;

        static bool Prefix(
            GeoscapeView __instance,
            GeoscapeViewContext ____context,
            bool selectWithProximation,
            ref GeoscapeSelectionInfo __result)
        {
            return PerfGcGeoscape.HandleSelectAtCursor(__instance, ____context, selectWithProximation, ref __result);
        }
    }

    // ======================================================================
    // Harmony Patches — #6 GeoPhoenixBase hourly inner helpers
    // ======================================================================

    [HarmonyPatch(typeof(GeoPhoenixBase), "SoldiersRecoverHealthGlobal")]
    internal static class GeoPhoenixBase_SoldiersRecoverHealthGlobal_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(GeoPhoenixBase), "SoldiersRecoverHealthGlobal") != null;

        static bool Prefix(GeoPhoenixBase __instance) => PerfGcGeoscape.HandleSoldiersRecoverHealthGlobal(__instance);
    }

    [HarmonyPatch(typeof(GeoPhoenixBase), "SoldiersRecoverStaminaGlobal")]
    internal static class GeoPhoenixBase_SoldiersRecoverStaminaGlobal_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(GeoPhoenixBase), "SoldiersRecoverStaminaGlobal") != null;

        static bool Prefix(GeoPhoenixBase __instance) => PerfGcGeoscape.HandleSoldiersRecoverStaminaGlobal(__instance);
    }

    [HarmonyPatch(typeof(GeoPhoenixBase), "SoldiersTrainGlobal")]
    internal static class GeoPhoenixBase_SoldiersTrainGlobal_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(GeoPhoenixBase), "SoldiersTrainGlobal") != null;

        static bool Prefix(GeoPhoenixBase __instance) => PerfGcGeoscape.HandleSoldiersTrainGlobal(__instance);
    }

    [HarmonyPatch(typeof(GeoPhoenixBase), "VehiclesRepairGlobal")]
    internal static class GeoPhoenixBase_VehiclesRepairGlobal_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(GeoPhoenixBase), "VehiclesRepairGlobal") != null;

        static bool Prefix(GeoPhoenixBase __instance) => PerfGcGeoscape.HandleVehiclesRepairGlobal(__instance);
    }

    // ======================================================================
    // Harmony Patches — #7 Interception (IsTargeting, GetEquipmentVisuals, UpdateAircraftEquipment, Handler)
    // ======================================================================

    [HarmonyPatch(typeof(InterceptionAircraft), nameof(InterceptionAircraft.IsTargeting), new[] { typeof(IDamageReceiver) })]
    internal static class InterceptionAircraft_IsTargeting_Patch
    {
        static bool Prepare() =>
            AccessTools.Method(typeof(InterceptionAircraft), nameof(InterceptionAircraft.IsTargeting), new[] { typeof(IDamageReceiver) }) != null;

        static bool Prefix(InterceptionAircraft __instance, IDamageReceiver damageReceiver, ref bool __result)
        {
            return PerfGcGeoscape.HandleInterceptionIsTargeting(__instance, damageReceiver, ref __result);
        }
    }

    [HarmonyPatch(typeof(UIModuleInterception), "GetEquipmentVisuals")]
    internal static class UIModuleInterception_GetEquipmentVisuals_Patch
    {
        static bool Prepare() => AccessTools.Method(typeof(UIModuleInterception), "GetEquipmentVisuals") != null;

        static bool Prefix(
            UIModuleInterception __instance,
            InterceptionAircraft playerAircraft,
            InterceptionAircraft enemyAircraft,
            ref IEnumerable<AircraftEquipmentViewController.AircraftCommonEquipmentVisualData> playerEquipmentVisuals,
            ref IEnumerable<AircraftEquipmentViewController.AircraftCommonEquipmentVisualData> enemyEquipmentVisuals,
            UIModuleInterception.IInterceptionUIElementProcessor processor)
        {
            return PerfGcGeoscape.HandleGetEquipmentVisuals(
                __instance, playerAircraft, enemyAircraft, ref playerEquipmentVisuals, ref enemyEquipmentVisuals, processor);
        }
    }

    [HarmonyPatch(typeof(AircraftEquipmentController), nameof(AircraftEquipmentController.UpdateAircraftEquipment))]
    internal static class AircraftEquipmentController_UpdateAircraftEquipment_Patch
    {
        static bool Prepare() =>
            AccessTools.Method(typeof(AircraftEquipmentController), nameof(AircraftEquipmentController.UpdateAircraftEquipment)) != null
            && AccessTools.Field(typeof(AircraftEquipmentController), "_equipmentViewContainers") != null;

        static bool Prefix(
            AircraftEquipmentController __instance,
            List<AircraftEquipmentViewContainer> ____equipmentViewContainers,
            AircraftEquipmentViewController.AircraftCommonEquipmentVisualData hull,
            IEnumerable<AircraftEquipmentViewController.AircraftCommonEquipmentVisualData> equipmentData)
        {
            return PerfGcGeoscape.HandleUpdateAircraftEquipment(__instance, ____equipmentViewContainers, hull, equipmentData);
        }
    }

    [HarmonyPatch]
    internal static class DefaultInterceptionUIHandler_ProcessPlayerEquipment_Patch
    {
        private static readonly MethodInfo Target = PerfGcGeoscape.DefaultInterceptionHandlerType != null
            ? AccessTools.Method(PerfGcGeoscape.DefaultInterceptionHandlerType, "ProcessPlayerEquipment",
                new[] { typeof(InterceptionAircraftEquipment), typeof(AircraftEquipmentViewController.AircraftCommonEquipmentVisualData) })
            : null;

        static bool Prepare() => PerfGcGeoscape.InterceptionHandlerReady && Target != null;

        static MethodBase TargetMethod() => Target;

        static bool Prefix(
            object __instance,
            InterceptionAircraftEquipment equipment,
            AircraftEquipmentViewController.AircraftCommonEquipmentVisualData visualData)
        {
            return PerfGcGeoscape.HandleProcessPlayerEquipment(__instance, equipment, visualData);
        }
    }

    [HarmonyPatch]
    internal static class DefaultInterceptionUIHandler_ProcessEnemyEquipment_Patch
    {
        private static readonly MethodInfo Target = PerfGcGeoscape.DefaultInterceptionHandlerType != null
            ? AccessTools.Method(PerfGcGeoscape.DefaultInterceptionHandlerType, "ProcessEnemyEquipment",
                new[] { typeof(InterceptionAircraftEquipment), typeof(AircraftEquipmentViewController.AircraftCommonEquipmentVisualData) })
            : null;

        static bool Prepare() => PerfGcGeoscape.InterceptionHandlerReady && Target != null;

        static MethodBase TargetMethod() => Target;

        static bool Prefix(
            object __instance,
            InterceptionAircraftEquipment equipment,
            AircraftEquipmentViewController.AircraftCommonEquipmentVisualData visualData)
        {
            return PerfGcGeoscape.HandleProcessEnemyEquipment(__instance, equipment, visualData);
        }
    }

    [HarmonyPatch]
    internal static class DefaultInterceptionUIHandler_ProcessEnemyHull_Patch
    {
        private static readonly MethodInfo Target = PerfGcGeoscape.DefaultInterceptionHandlerType != null
            ? AccessTools.Method(PerfGcGeoscape.DefaultInterceptionHandlerType, "ProcessEnemyHull",
                new[] { typeof(InterceptionAircraft), typeof(AircraftEquipmentViewController.AircraftCommonEquipmentVisualData) })
            : null;

        static bool Prepare() => PerfGcGeoscape.InterceptionHandlerReady && Target != null;

        static MethodBase TargetMethod() => Target;

        static bool Prefix(
            object __instance,
            InterceptionAircraft aircraft,
            AircraftEquipmentViewController.AircraftCommonEquipmentVisualData visualData)
        {
            return PerfGcGeoscape.HandleProcessEnemyHull(__instance, aircraft, visualData);
        }
    }
}
