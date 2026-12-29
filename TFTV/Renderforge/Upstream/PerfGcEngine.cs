// Renderforge 1.7.1.0 (9c8802f 2026-12-28) (c) 2026 Morgott, https://github.com/UberMorgott/PhoenixPoint-Mod-Renderforge
// CC BY-NC 4.0, see Renderforge/LICENSE. Changed for TFTV: namespace. Imported by script; don't edit here.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Base.Core;
using Base.Eventus;
using Base.Input;
using Base.Platforms;
using Base.UI;
using Base.Utils;
using HarmonyLib;
using I2.Loc;
using MaterialDecals;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.Levels;
using PhoenixPoint.Geoscape.View;
using PhoenixPoint.Geoscape.View.ViewControllers;
using PhoenixPoint.Geoscape.View.ViewModules;
using UnityEngine;
using UnityEngine.Rendering;

namespace TFTV.Renderforge
{
    /// <summary>Wave GC-2 always-on Engine/Input/UI/Decals/Clock/Eventus GC allocation eliminators:
    /// 1) Base.Input.InputController zero-delegate chord/action evaluation,
    /// 2) Base.UnityUtil GetRectBounds/GetGuiBounds/GetGuiScreenBounds scratch-buffer reuse,
    /// 3) MaterialDecalsCamera.GetAmbientColors &amp; MaterialDecalComponent.CheckCameraIntersecting buffer reuse,
    /// 4) UIModuleTimeControl.Update minute/day caching + UIModuleStatusBarMessages / StatusBarTimedMessageElementController,
    /// 5) Base.Eventus.EventusManager pooled scratch list &amp; loop-based filter checks.</summary>
    internal static class PerfGcEngine
    {
        private const int MaxPoolLists = 8;

        private static int _resetGen;

        // ---- Hit counters reported in PerfFixes.GetStats()
        private static long _inputFastCalls;
        private static long _guiBoundsHits;
        private static long _guiScreenBoundsHits;
        private static long _decalAmbientHits;
        private static long _decalIntersectHits;
        private static long _decalFarSkips;
        private static long _timeClockSkips;
        private static long _timeClockUpdates;
        private static long _statusBarPollHits;
        private static long _statusBarInactiveSkips;
        private static long _timedMsgSkips;
        private static long _timedMsgUpdates;
        private static long _eventusRaiseHits;
        private static long _eventusPlayHits;
        private static long _eventusDirectHits;

        // ---- 1) Base.Input.InputController cached reflection
        private static readonly AccessTools.FieldRef<InputController, InputController.KeyValue[]> _inputKeyValuesRef =
            CreateFieldRef<InputController, InputController.KeyValue[]>("_keyValues");
        private static readonly AccessTools.FieldRef<InputController, MultiDictionary<InputChord, InputChord>> _inputSuperChordsRef =
            CreateFieldRef<InputController, MultiDictionary<InputChord, InputChord>>("_superChords");
        private static readonly AccessTools.FieldRef<InputController, List<InputController.ActionAxisValue>> _inputActionAxisValuesRef =
            CreateFieldRef<InputController, List<InputController.ActionAxisValue>>("_actionAxisValues");

        internal static readonly MethodInfo InputIsHeldChordMethod = AccessTools.Method(
            typeof(InputController), "IsHeld", new[] { typeof(InputChord), typeof(int), typeof(bool) });
        internal static readonly MethodInfo InputIsHeldActionMethod = AccessTools.Method(
            typeof(InputController), "IsHeld", new[] { typeof(InputAction) });
        internal static readonly MethodInfo InputIsJustPressedActionMethod = AccessTools.Method(
            typeof(InputController), "IsJustPressed", new[] { typeof(InputAction) });
        internal static readonly MethodInfo InputIsJustReleasedChordMethod = AccessTools.Method(
            typeof(InputController), "IsJustReleased", new[] { typeof(InputChord), typeof(bool) });
        internal static readonly MethodInfo InputIsJustReleasedActionMethod = AccessTools.Method(
            typeof(InputController), "IsJustReleased", new[] { typeof(InputAction) });
        internal static readonly MethodInfo InputPrepareAxisEventMethod = AccessTools.Method(
            typeof(InputController), "PrepareAxisEvent", new[] { typeof(InputAction) });
        internal static readonly MethodInfo InputPrepareActionEventMethod = AccessTools.Method(
            typeof(InputController), "PrepareActionEvent", new[] { typeof(InputAction) });

        internal static bool InputReady =>
            _inputKeyValuesRef != null && _inputSuperChordsRef != null;
        internal static bool InputAxisReady =>
            InputReady && _inputActionAxisValuesRef != null;

        // ---- 2) Base.UnityUtil reusable scratch buffers (main-thread only)
        private static readonly List<RectTransform> _rectScratch = new List<RectTransform>(32);
        private static readonly Vector3[] _cornersScratch = new Vector3[4];

        internal static readonly MethodInfo UnityUtilGetRectBoundsMethod = AccessTools.Method(
            typeof(Base.UnityUtil), "GetRectBounds", new[] { typeof(RectTransform) });
        internal static readonly MethodInfo UnityUtilGetGuiBoundsGoMethod = AccessTools.Method(
            typeof(Base.UnityUtil), "GetGuiBounds", new[] { typeof(GameObject) });
        internal static readonly MethodInfo UnityUtilGetGuiBoundsCompMethod = AccessTools.Method(
            typeof(Base.UnityUtil), "GetGuiBounds", new[] { typeof(Component) });
        internal static readonly MethodInfo UnityUtilGetGuiScreenBoundsGoMethod = AccessTools.Method(
            typeof(Base.UnityUtil), "GetGuiScreenBounds", new[] { typeof(GameObject), typeof(Vector2) });
        internal static readonly MethodInfo UnityUtilGetGuiScreenBoundsCompMethod = AccessTools.Method(
            typeof(Base.UnityUtil), "GetGuiScreenBounds", new[] { typeof(Component), typeof(Vector2) });

        // ---- 3) MaterialDecalsCamera & MaterialDecalComponent cached reflection + scratch buffers
        private static readonly Color[] _ambientColors = new Color[3];
        private static readonly Vector3[] _ambientDirs =
        {
            Vector3.up,
            Vector3.forward,
            Vector3.down
        };

        private static readonly Plane[] _frustumPlanes = new Plane[6];
        private static readonly Vector3[] _unitCubeCorners =
        {
            new Vector3(-0.5f, -0.5f, -0.5f),
            new Vector3( 0.5f, -0.5f, -0.5f),
            new Vector3( 0.5f, -0.5f,  0.5f),
            new Vector3(-0.5f, -0.5f,  0.5f),
            new Vector3(-0.5f,  0.5f, -0.5f),
            new Vector3( 0.5f,  0.5f, -0.5f),
            new Vector3( 0.5f,  0.5f,  0.5f),
            new Vector3(-0.5f,  0.5f,  0.5f)
        };
        private static readonly int[] _cubeEdgeA = { 0, 1, 2, 3, 4, 5, 6, 7, 0, 1, 2, 3 };
        private static readonly int[] _cubeEdgeB = { 1, 2, 3, 0, 5, 6, 7, 4, 4, 5, 6, 7 };
        private static readonly Vector3[] _cubeVertsScratch = new Vector3[8];
        private static readonly List<Vector3> _decalPointsScratch = new List<Vector3>(12);
        private static readonly float[] _decalAnglesScratch = new float[12];
        private static readonly List<Vector3> _decalLocalVertsScratch = new List<Vector3>(12);
        private static readonly List<int> _decalTrisScratch = new List<int>(30);

        private static readonly AccessTools.FieldRef<MaterialDecalComponent, Transform> _decalTransformRef =
            CreateFieldRef<MaterialDecalComponent, Transform>("_transformCache");
        private static readonly AccessTools.FieldRef<MaterialDecalComponent, Renderer> _decalRendererRef =
            CreateFieldRef<MaterialDecalComponent, Renderer>("m_renderer");
        private static readonly AccessTools.FieldRef<MaterialDecalComponent, Dictionary<Camera, Mesh>> _decalMeshesRef =
            CreateFieldRef<MaterialDecalComponent, Dictionary<Camera, Mesh>>("_intersectionMeshes");

        internal static readonly MethodInfo DecalGetAmbientColorsMethod = AccessTools.Method(
            typeof(MaterialDecalsCamera), "GetAmbientColors", Type.EmptyTypes);
        internal static readonly MethodInfo DecalCheckCameraIntersectingMethod = AccessTools.Method(
            typeof(MaterialDecalComponent), "CheckCameraIntersecting", new[] { typeof(Camera) });

        internal static bool DecalIntersectReady =>
            _decalTransformRef != null && _decalRendererRef != null && _decalMeshesRef != null;

        // ---- 4a) UIModuleTimeControl cached reflection + HH:mm table + per-instance state
        private static readonly string[] _hhmmTable = new string[24 * 60];
        private static readonly char[] _hhmmChars = new char[5];

        private sealed class TimeControlState
        {
            internal int Gen;
            internal bool Valid;
            internal int LastHour;
            internal int LastMinute;
            internal int LastYear;
            internal int LastMonth;
            internal int LastDay;
            internal CultureInfo LastCulture;
        }

        private static readonly ConditionalWeakTable<UIModuleTimeControl, TimeControlState> _timeControlStates =
            new ConditionalWeakTable<UIModuleTimeControl, TimeControlState>();

        private static readonly AccessTools.FieldRef<UIModuleTimeControl, Timing> _tcTimingRef =
            CreateFieldRef<UIModuleTimeControl, Timing>("_timing");
        private static readonly AccessTools.FieldRef<UIModuleTimeControl, bool> _tcVisibleRef =
            CreateFieldRef<UIModuleTimeControl, bool>("_isVisible");
        private static readonly AccessTools.FieldRef<UIModuleTimeControl, DateTime> _tcShowingDateRef =
            CreateFieldRef<UIModuleTimeControl, DateTime>("_showingDate");
        private static readonly AccessTools.FieldRef<UIModuleTimeControl, bool> _tcUpdatePausedRef =
            CreateFieldRef<UIModuleTimeControl, bool>("_updatePausedState");
        private static readonly AccessTools.FieldRef<UIModuleTimeControl, bool> _tcUpdateSpeedRef =
            CreateFieldRef<UIModuleTimeControl, bool>("_updateTimeSpeedState");

        private static readonly Action<UIModuleTimeControl> _tcSetPausedState =
            CreateMethodDelegate<Action<UIModuleTimeControl>>(typeof(UIModuleTimeControl), "SetTimerPausedState", Type.EmptyTypes);
        private static readonly Action<UIModuleTimeControl> _tcSetSpeedState =
            CreateMethodDelegate<Action<UIModuleTimeControl>>(typeof(UIModuleTimeControl), "SetTimerSpeedState", Type.EmptyTypes);
        private static readonly Action<UIModuleTimeControl, DateTime> _tcUpdateHourHands =
            CreateMethodDelegate<Action<UIModuleTimeControl, DateTime>>(typeof(UIModuleTimeControl), "UpdateHourHands", new[] { typeof(DateTime) });

        internal static readonly MethodInfo TimeControlUpdateMethod = AccessTools.Method(
            typeof(UIModuleTimeControl), "Update", Type.EmptyTypes);

        internal static bool TimeControlReady =>
            _tcTimingRef != null && _tcVisibleRef != null && _tcShowingDateRef != null
            && _tcUpdatePausedRef != null && _tcUpdateSpeedRef != null
            && _tcSetPausedState != null && _tcSetSpeedState != null && _tcUpdateHourHands != null;

        // ---- 4b) UIModuleStatusBarMessages & StatusBarTimedMessageElementController cached reflection + pool
        private static readonly Stack<List<StatusBarTimedMessageElementController>> _statusBarListPool =
            new Stack<List<StatusBarTimedMessageElementController>>(4);

        private static readonly AccessTools.FieldRef<UIModuleStatusBarMessages, List<StatusBarMessage>> _sbmMessagesQueueRef =
            CreateFieldRef<UIModuleStatusBarMessages, List<StatusBarMessage>>("_messagesQueue");
        private static readonly AccessTools.FieldRef<UIModuleStatusBarMessages, List<StatusBarTimedMessage>> _sbmTimedQueueRef =
            CreateFieldRef<UIModuleStatusBarMessages, List<StatusBarTimedMessage>>("_timedMessageQueue");
        private static readonly AccessTools.FieldRef<UIModuleStatusBarMessages, List<StatusBarMessageElementController>> _sbmLowPrioRef =
            CreateFieldRef<UIModuleStatusBarMessages, List<StatusBarMessageElementController>>("_lowPriorityMessages");

        private static readonly Action<UIModuleStatusBarMessages, StatusBarMessage> _sbmDisplayMessage =
            CreateMethodDelegate<Action<UIModuleStatusBarMessages, StatusBarMessage>>(
                typeof(UIModuleStatusBarMessages), "DisplayMessage", new[] { typeof(StatusBarMessage) });
        private static readonly Action<UIModuleStatusBarMessages, StatusBarTimedMessage> _sbmDisplayTimedMessage =
            CreateMethodDelegate<Action<UIModuleStatusBarMessages, StatusBarTimedMessage>>(
                typeof(UIModuleStatusBarMessages), "DisplayTimedEventMessage", new[] { typeof(StatusBarTimedMessage) });
        private static readonly Action<UIModuleStatusBarMessages, StatusBarMessageElementController> _sbmRemovePoiMarker =
            CreateMethodDelegate<Action<UIModuleStatusBarMessages, StatusBarMessageElementController>>(
                typeof(UIModuleStatusBarMessages), "RemovePointOfInterestMarker", new[] { typeof(StatusBarMessageElementController) });
        private static readonly Action<UIModuleStatusBarMessages, bool> _sbmShowPauseGame =
            CreateMethodDelegate<Action<UIModuleStatusBarMessages, bool>>(
                typeof(UIModuleStatusBarMessages), "ShowPauseGameMessage", new[] { typeof(bool) });
        private static readonly Action<UIModuleStatusBarMessages> _sbmUpdateTimedNav =
            CreateMethodDelegate<Action<UIModuleStatusBarMessages>>(
                typeof(UIModuleStatusBarMessages), "UpdateTimedMessageElementsNavHolder", Type.EmptyTypes);

        internal static readonly MethodInfo StatusBarUpdateMethod = AccessTools.Method(
            typeof(UIModuleStatusBarMessages), "Update", Type.EmptyTypes);

        internal static bool StatusBarReady =>
            _sbmMessagesQueueRef != null && _sbmTimedQueueRef != null && _sbmLowPrioRef != null
            && _sbmDisplayMessage != null && _sbmDisplayTimedMessage != null
            && _sbmRemovePoiMarker != null && _sbmShowPauseGame != null && _sbmUpdateTimedNav != null;

        private sealed class TimedMsgState
        {
            internal int Gen;
            internal bool Valid;
            internal int LastHours;
            internal bool LastExpired;
            internal TimeUnit LastEndAt;
            internal Func<string> LastHandler;
            internal string LastLang;
            internal GeoActor LastActor;
            internal LocalizedTextBind LastSiteName;
            internal string LastSiteNameKey;
        }

        private static readonly ConditionalWeakTable<StatusBarTimedMessageElementController, TimedMsgState> _timedMsgStates =
            new ConditionalWeakTable<StatusBarTimedMessageElementController, TimedMsgState>();

        private static readonly AccessTools.FieldRef<StatusBarTimedMessageElementController, TimeUnit> _tmStartAtRef =
            CreateFieldRef<StatusBarTimedMessageElementController, TimeUnit>("_startAt");
        private static readonly AccessTools.FieldRef<StatusBarTimedMessageElementController, TimeUnit> _tmEndAtRef =
            CreateFieldRef<StatusBarTimedMessageElementController, TimeUnit>("_endAt");
        private static readonly AccessTools.FieldRef<StatusBarTimedMessageElementController, TimeUnit> _tmTotalTimeRef =
            CreateFieldRef<StatusBarTimedMessageElementController, TimeUnit>("_totalTime");
        private static readonly AccessTools.FieldRef<StatusBarTimedMessageElementController, Func<string>> _tmHandlerRef =
            CreateFieldRef<StatusBarTimedMessageElementController, Func<string>>("_updateMessageHandler");
        private static readonly Action<StatusBarTimedMessageElementController, bool> _tmSetExpired =
            CreatePropertySetterDelegate<Action<StatusBarTimedMessageElementController, bool>>(
                typeof(StatusBarTimedMessageElementController), "Expired");

        internal static readonly MethodInfo TimedMsgInitMethod = AccessTools.Method(
            typeof(StatusBarTimedMessageElementController), "Init", new[] { typeof(StatusBarTimedMessage) });
        internal static readonly MethodInfo TimedMsgUpdateTimerMethod = AccessTools.Method(
            typeof(StatusBarTimedMessageElementController), "UpdateTimer", new[] { typeof(Timing) });

        internal static bool TimedMsgReady =>
            _tmStartAtRef != null && _tmEndAtRef != null && _tmTotalTimeRef != null
            && _tmHandlerRef != null && _tmSetExpired != null;

        // ---- 5) Base.Eventus.EventusManager cached reflection + re-entrant scratch list pool
        private static readonly Stack<List<BaseEventDef>> _eventListPool = new Stack<List<BaseEventDef>>(4);

        private static readonly AccessTools.FieldRef<Dictionary<string, List<BaseEventDef>>> _eventusNameDefsRef =
            CreateStaticFieldRef<Dictionary<string, List<BaseEventDef>>>(typeof(EventusManager), "_eventNameDefs");
        private static readonly AccessTools.FieldRef<EventusManager, Dictionary<Type, EventusManager.EventusHandler>> _eventusListenersRef =
            CreateFieldRef<EventusManager, Dictionary<Type, EventusManager.EventusHandler>>("_listeners");
        private static readonly AccessTools.FieldRef<EventusManager, Action<BaseEventDef, BaseEventContext>> _eventusExecutedRef =
            CreateFieldRef<EventusManager, Action<BaseEventDef, BaseEventContext>>("EventExecuted");

        internal static readonly MethodInfo EventusRaiseEventMethod = AccessTools.Method(
            typeof(EventusManager), "RaiseEvent", new[] { typeof(string), typeof(BaseEventContext) });
        internal static readonly MethodInfo EventusPlayEventsMethod = AccessTools.Method(
            typeof(EventusManager), "PlayEvents",
            new[] { typeof(IEnumerable<BaseEventDef>), typeof(BaseEventContext), typeof(List<BaseEventDef>) });
        internal static readonly MethodInfo EventusPlayEventDirectMethod = AccessTools.Method(
            typeof(EventusManager), "PlayEventDirect", new[] { typeof(BaseEventDef), typeof(BaseEventContext) });

        internal static bool EventusRaiseReady => _eventusNameDefsRef != null;
        internal static bool EventusDirectReady => _eventusListenersRef != null && _eventusExecutedRef != null;

        // ------------------------------------------------------------------
        // Lifecycle & Stats
        // ------------------------------------------------------------------

        internal static void Reset()
        {
            unchecked { _resetGen++; }
            _rectScratch.Clear();
            _decalPointsScratch.Clear();
            _decalLocalVertsScratch.Clear();
            _decalTrisScratch.Clear();
            _statusBarListPool.Clear();
            _eventListPool.Clear();
        }

        internal static void AppendStats(StringBuilder sb)
        {
            if (sb == null) return;
            sb.Append(" gcEng[inp=").Append(_inputFastCalls)
              .Append(",guiB=").Append(_guiBoundsHits)
              .Append(",guiSB=").Append(_guiScreenBoundsHits)
              .Append(",decAmb=").Append(_decalAmbientHits)
              .Append(",decInt=").Append(_decalIntersectHits)
              .Append(",decFar=").Append(_decalFarSkips)
              .Append(",clkSkip=").Append(_timeClockSkips)
              .Append(",clkUpd=").Append(_timeClockUpdates)
              .Append(",sbPoll=").Append(_statusBarPollHits)
              .Append(",sbSkip=").Append(_statusBarInactiveSkips)
              .Append(",tmSkip=").Append(_timedMsgSkips)
              .Append(",tmUpd=").Append(_timedMsgUpdates)
              .Append(",evRaise=").Append(_eventusRaiseHits)
              .Append(",evPlay=").Append(_eventusPlayHits)
              .Append(",evDir=").Append(_eventusDirectHits)
              .Append(']');
        }

        // ------------------------------------------------------------------
        // Reflection Helpers
        // ------------------------------------------------------------------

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

        private static TDelegate CreateMethodDelegate<TDelegate>(Type type, string methodName, Type[] parameters)
            where TDelegate : Delegate
        {
            MethodInfo mi = AccessTools.Method(type, methodName, parameters);
            if (mi == null) return null;
            try { return AccessTools.MethodDelegate<TDelegate>(mi); }
            catch (Exception) { return null; }
        }

        private static TDelegate CreatePropertySetterDelegate<TDelegate>(Type type, string propName)
            where TDelegate : Delegate
        {
            MethodInfo mi = AccessTools.PropertySetter(type, propName);
            if (mi == null) return null;
            try { return AccessTools.MethodDelegate<TDelegate>(mi); }
            catch (Exception) { return null; }
        }

        // ------------------------------------------------------------------
        // 1) Base.Input.InputController (zero delegate allocations)
        // ------------------------------------------------------------------

        private static InputType KeyIsHeld(InputController.KeyValue[] keyValues, InputKey key)
        {
            int hash = key.GetHashCode();
            if ((uint)hash >= (uint)keyValues.Length) return InputType.None;
            InputController.KeyValue kv = keyValues[hash];
            return (kv != null && kv.Value) ? key.GetInputType() : InputType.None;
        }

        private static InputType KeyIsJustPressed(InputController.KeyValue[] keyValues, InputKey key)
        {
            int hash = key.GetHashCode();
            if ((uint)hash >= (uint)keyValues.Length) return InputType.None;
            InputController.KeyValue kv = keyValues[hash];
            return (kv != null && kv.Value && !kv.LastValue) ? key.GetInputType() : InputType.None;
        }

        private static InputType KeyIsJustReleased(InputController.KeyValue[] keyValues, InputKey key)
        {
            int hash = key.GetHashCode();
            if ((uint)hash >= (uint)keyValues.Length) return InputType.None;
            InputController.KeyValue kv = keyValues[hash];
            return (kv != null && !kv.Value && kv.LastValue) ? key.GetInputType() : InputType.None;
        }

        private static InputType KeyHeldOrJustReleased(InputController.KeyValue[] keyValues, InputKey key)
        {
            int hash = key.GetHashCode();
            if ((uint)hash >= (uint)keyValues.Length) return InputType.None;
            InputController.KeyValue kv = keyValues[hash];
            return (kv != null && (kv.Value || kv.LastValue)) ? key.GetInputType() : InputType.None;
        }

        private static InputType AllActiveHeld(InputChord chord, InputController.KeyValue[] keyValues, int keyCount)
        {
            if (chord == null || chord.Keys == null) return InputType.None;
            if (keyCount < 0) keyCount = chord.Keys.Length;
            InputKey lastKey = chord.KeysLast();
            // InputKey overrides == without null handling, so use ReferenceEquals.
            if (ReferenceEquals(lastKey, null)) return InputType.None;
            InputType result = (keyCount <= 0) ? lastKey.GetInputType() : InputType.None;
            InputKey[] keys = chord.Keys;
            for (int i = 0; i < keyCount; i++)
            {
                InputType t = KeyIsHeld(keyValues, keys[i]);
                if (t == InputType.None) return InputType.None;
                result |= t;
            }
            return result;
        }

        private static InputType AllActiveHeldOrJustReleased(InputChord chord, InputController.KeyValue[] keyValues, int keyCount)
        {
            if (chord == null || chord.Keys == null) return InputType.None;
            if (keyCount < 0) keyCount = chord.Keys.Length;
            InputKey lastKey = chord.KeysLast();
            if (ReferenceEquals(lastKey, null)) return InputType.None;
            InputType result = (keyCount <= 0) ? lastKey.GetInputType() : InputType.None;
            InputKey[] keys = chord.Keys;
            for (int i = 0; i < keyCount; i++)
            {
                InputType t = KeyHeldOrJustReleased(keyValues, keys[i]);
                if (t == InputType.None) return InputType.None;
                result |= t;
            }
            return result;
        }

        private static bool SuperChordActiveHeld(
            InputChord chord,
            InputController.KeyValue[] keyValues,
            MultiDictionary<InputChord, InputChord> superChords)
        {
            if (chord == null || !chord.IsSuperChord || superChords == null) return false;
            List<InputChord> list = superChords.GetList(chord);
            for (int i = 0; i < list.Count; i++)
            {
                if (AllActiveHeld(list[i], keyValues, -1) != InputType.None)
                    return true;
            }
            return false;
        }

        private static bool SuperChordActiveHeldOrJustReleased(
            InputChord chord,
            InputController.KeyValue[] keyValues,
            MultiDictionary<InputChord, InputChord> superChords)
        {
            if (chord == null || !chord.IsSuperChord || superChords == null) return false;
            List<InputChord> list = superChords.GetList(chord);
            for (int i = 0; i < list.Count; i++)
            {
                if (AllActiveHeldOrJustReleased(list[i], keyValues, -1) != InputType.None)
                    return true;
            }
            return false;
        }

        private static InputType ChordIsHeld(
            InputChord chord,
            InputController.KeyValue[] keyValues,
            MultiDictionary<InputChord, InputChord> superChords,
            int keyCount,
            bool checkSuperChords)
        {
            InputType t = AllActiveHeld(chord, keyValues, keyCount);
            if (t == InputType.None || !checkSuperChords) return t;
            if (SuperChordActiveHeld(chord, keyValues, superChords)) return InputType.None;
            return t;
        }

        private static InputType ChordIsJustPressed(
            InputChord chord,
            InputController.KeyValue[] keyValues,
            MultiDictionary<InputChord, InputChord> superChords)
        {
            if (chord == null || chord.Keys == null) return InputType.None;
            InputType t = ChordIsHeld(chord, keyValues, superChords, chord.Keys.Length - 1, true);
            if (t != InputType.None)
            {
                InputKey lastKey = chord.KeysLast();
                if (ReferenceEquals(lastKey, null)) return InputType.None;
                InputType t2 = KeyIsJustPressed(keyValues, lastKey);
                t = (t2 != InputType.None) ? (t | t2) : InputType.None;
            }
            return t;
        }

        private static InputType ChordIsJustReleased(
            InputChord chord,
            InputController.KeyValue[] keyValues,
            MultiDictionary<InputChord, InputChord> superChords,
            bool checkSuperChords)
        {
            if (chord == null || chord.Keys == null) return InputType.None;
            InputType t = AllActiveHeldOrJustReleased(chord, keyValues, chord.Keys.Length - 1);
            if (t == InputType.None) return InputType.None;
            if (checkSuperChords && SuperChordActiveHeldOrJustReleased(chord, keyValues, superChords))
                return InputType.None;
            InputKey lastKey = chord.KeysLast();
            if (ReferenceEquals(lastKey, null)) return InputType.None;
            InputType t2 = KeyIsJustReleased(keyValues, lastKey);
            return (t2 != InputType.None) ? (t | t2) : InputType.None;
        }

        private static InputType ActionIsHeld(
            InputAction action,
            InputController.KeyValue[] keyValues,
            MultiDictionary<InputChord, InputChord> superChords)
        {
            if (action == null || action.Chords == null) return InputType.None;
            InputChord[] chords = action.Chords;
            for (int i = 0; i < chords.Length; i++)
            {
                InputType t = ChordIsHeld(chords[i], keyValues, superChords, -1, true);
                if (t != InputType.None) return t;
            }
            return InputType.None;
        }

        private static InputType ActionIsJustPressed(
            InputAction action,
            InputController.KeyValue[] keyValues,
            MultiDictionary<InputChord, InputChord> superChords)
        {
            if (action == null || action.Chords == null) return InputType.None;
            InputChord[] chords = action.Chords;
            for (int i = 0; i < chords.Length; i++)
            {
                InputType t = ChordIsJustPressed(chords[i], keyValues, superChords);
                if (t != InputType.None) return t;
            }
            return InputType.None;
        }

        private static InputType ActionIsJustReleased(
            InputAction action,
            InputController.KeyValue[] keyValues,
            MultiDictionary<InputChord, InputChord> superChords)
        {
            if (action == null || action.Chords == null) return InputType.None;
            InputChord[] chords = action.Chords;
            for (int i = 0; i < chords.Length; i++)
            {
                InputType t = ChordIsJustReleased(chords[i], keyValues, superChords, true);
                if (t != InputType.None) return t;
            }
            return InputType.None;
        }

        internal static bool HandleInputIsHeldChord(
            InputController inst, InputChord chord, int keyCount, bool checkSuperChords, ref InputType result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcEngine) || !InputReady)
                return true;
            InputController.KeyValue[] keyValues = _inputKeyValuesRef(inst);
            if (keyValues == null) return true;
            _inputFastCalls++;
            result = ChordIsHeld(chord, keyValues, _inputSuperChordsRef(inst), keyCount, checkSuperChords);
            return false;
        }

        internal static bool HandleInputIsHeldAction(InputController inst, InputAction action, ref InputType result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcEngine) || !InputReady)
                return true;
            InputController.KeyValue[] keyValues = _inputKeyValuesRef(inst);
            if (keyValues == null) return true;
            _inputFastCalls++;
            result = ActionIsHeld(action, keyValues, _inputSuperChordsRef(inst));
            return false;
        }

        internal static bool HandleInputIsJustPressedAction(InputController inst, InputAction action, ref InputType result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcEngine) || !InputReady)
                return true;
            InputController.KeyValue[] keyValues = _inputKeyValuesRef(inst);
            if (keyValues == null) return true;
            _inputFastCalls++;
            result = ActionIsJustPressed(action, keyValues, _inputSuperChordsRef(inst));
            return false;
        }

        internal static bool HandleInputIsJustReleasedChord(
            InputController inst, InputChord chord, bool checkSuperChords, ref InputType result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcEngine) || !InputReady)
                return true;
            InputController.KeyValue[] keyValues = _inputKeyValuesRef(inst);
            if (keyValues == null) return true;
            _inputFastCalls++;
            result = ChordIsJustReleased(chord, keyValues, _inputSuperChordsRef(inst), checkSuperChords);
            return false;
        }

        internal static bool HandleInputIsJustReleasedAction(InputController inst, InputAction action, ref InputType result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcEngine) || !InputReady)
                return true;
            InputController.KeyValue[] keyValues = _inputKeyValuesRef(inst);
            if (keyValues == null) return true;
            _inputFastCalls++;
            result = ActionIsJustReleased(action, keyValues, _inputSuperChordsRef(inst));
            return false;
        }

        internal static bool HandleInputPrepareAxisEvent(InputController inst, InputAction action, ref InputEvent? result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcEngine) || !InputAxisReady)
                return true;
            InputController.KeyValue[] keyValues = _inputKeyValuesRef(inst);
            List<InputController.ActionAxisValue> actionAxisValues = _inputActionAxisValuesRef(inst);
            if (keyValues == null || actionAxisValues == null || action == null)
                return true;

            _inputFastCalls++;
            MultiDictionary<InputChord, InputChord> superChords = _inputSuperChordsRef(inst);
            InputController.ActionAxisValue actionAxisValue = null;
            for (int i = 0; i < actionAxisValues.Count; i++)
            {
                InputController.ActionAxisValue aav = actionAxisValues[i];
                if (aav.InputAction != action) continue;
                InputChord[] chords = action.Chords;
                if (chords != null)
                {
                    for (int c = 0; c < chords.Length; c++)
                    {
                        if (SuperChordActiveHeld(chords[c], keyValues, superChords))
                        {
                            result = null;
                            return false;
                        }
                    }
                }
                actionAxisValue = aav;
                break;
            }

            if (actionAxisValue == null)
            {
                result = null;
                return false;
            }

            result = new InputEvent
            {
                Name = actionAxisValue.InputAction.Name,
                Type = InputEventType.AxisUpdate,
                InputType = actionAxisValue.InputType,
                AxisValue = actionAxisValue.Value,
                AxisChanged = (actionAxisValue.Value != actionAxisValue.LastValue),
                DeviceModel = (actionAxisValue.InputType != InputType.Joystick)
                    ? DeviceModel.KeyboardAndMouse
                    : inst.PlatformInput.GetLastActiveJoystickModel(),
                Hash = action.Hash
            };
            return false;
        }

        internal static bool HandleInputPrepareActionEvent(InputController inst, InputAction action, ref InputEvent? result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcEngine) || !InputReady)
                return true;
            InputController.KeyValue[] keyValues = _inputKeyValuesRef(inst);
            if (keyValues == null || action == null)
                return true;

            _inputFastCalls++;
            MultiDictionary<InputChord, InputChord> superChords = _inputSuperChordsRef(inst);
            InputType inputType = ActionIsJustPressed(action, keyValues, superChords);
            InputEventType eventType = InputEventType.None;
            if (inputType != InputType.None)
            {
                eventType = InputEventType.Pressed;
            }
            else
            {
                inputType = ActionIsJustReleased(action, keyValues, superChords);
                if (inputType != InputType.None)
                    eventType = InputEventType.Released;
            }

            if (eventType == InputEventType.None)
            {
                result = null;
                return false;
            }

            result = new InputEvent
            {
                Name = action.Name,
                Type = eventType,
                InputType = inputType,
                AxisValue = float.NaN,
                DeviceModel = (inputType != InputType.Joystick)
                    ? DeviceModel.KeyboardAndMouse
                    : inst.PlatformInput.GetLastActiveJoystickModel(),
                Hash = action.Hash
            };
            return false;
        }

        // ------------------------------------------------------------------
        // 2) Base.UnityUtil (GetRectBounds / GetGuiBounds / GetGuiScreenBounds)
        // ------------------------------------------------------------------

        internal static bool HandleGetRectBounds(RectTransform rect, ref Bounds result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcEngine) || rect == null)
                return true;

            _guiBoundsHits++;
            rect.GetWorldCorners(_cornersScratch);
            Bounds b = default(Bounds);
            b.min = _cornersScratch[0];
            b.max = _cornersScratch[0];
            b.Encapsulate(_cornersScratch[1]);
            b.Encapsulate(_cornersScratch[2]);
            b.Encapsulate(_cornersScratch[3]);
            result = b;
            return false;
        }

        internal static bool HandleGetGuiBounds(GameObject obj, ref Bounds result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcEngine) || obj == null)
                return true;

            _guiBoundsHits++;
            _rectScratch.Clear();
            try
            {
                obj.GetComponentsInChildren(false, _rectScratch);
                result = ComputeGuiBoundsFromScratch();
            }
            finally
            {
                _rectScratch.Clear();
            }
            return false;
        }

        internal static bool HandleGetGuiBounds(Component comp, ref Bounds result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcEngine) || comp == null)
                return true;

            _guiBoundsHits++;
            _rectScratch.Clear();
            try
            {
                comp.GetComponentsInChildren(false, _rectScratch);
                result = ComputeGuiBoundsFromScratch();
            }
            finally
            {
                _rectScratch.Clear();
            }
            return false;
        }

        private static Bounds ComputeGuiBoundsFromScratch()
        {
            Bounds result = default(Bounds);
            int n = _rectScratch.Count;
            if (n == 0) return result;

            _rectScratch[0].GetWorldCorners(_cornersScratch);
            result.min = _cornersScratch[0];
            result.max = _cornersScratch[0];
            result.Encapsulate(_cornersScratch[1]);
            result.Encapsulate(_cornersScratch[2]);
            result.Encapsulate(_cornersScratch[3]);

            for (int i = 1; i < n; i++)
            {
                _rectScratch[i].GetWorldCorners(_cornersScratch);
                result.Encapsulate(_cornersScratch[0]);
                result.Encapsulate(_cornersScratch[1]);
                result.Encapsulate(_cornersScratch[2]);
                result.Encapsulate(_cornersScratch[3]);
            }
            return result;
        }

        internal static bool HandleGetGuiScreenBounds(GameObject obj, Vector2 referenceResolution, ref Bounds result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcEngine) || obj == null)
                return true;

            _guiScreenBoundsHits++;
            _rectScratch.Clear();
            try
            {
                obj.GetComponentsInChildren(false, _rectScratch);
                result = ComputeGuiScreenBoundsFromScratch(referenceResolution);
            }
            finally
            {
                _rectScratch.Clear();
            }
            return false;
        }

        internal static bool HandleGetGuiScreenBounds(Component comp, Vector2 referenceResolution, ref Bounds result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcEngine) || comp == null)
                return true;

            _guiScreenBoundsHits++;
            _rectScratch.Clear();
            try
            {
                comp.GetComponentsInChildren(false, _rectScratch);
                result = ComputeGuiScreenBoundsFromScratch(referenceResolution);
            }
            finally
            {
                _rectScratch.Clear();
            }
            return false;
        }

        private static Bounds ComputeGuiScreenBoundsFromScratch(Vector2 referenceResolution)
        {
            Bounds result = default(Bounds);
            int n = _rectScratch.Count;
            if (n == 0) return result;

            // Exact vanilla UnityUtil.GetGuiScreenBounds (UnityUtil.cs:565-577) math without RectTransform[] alloc.
            Vector2 sizeDelta = _rectScratch[0].sizeDelta;
            Vector3 initPt = _rectScratch[0].position - new Vector3(sizeDelta.x / 2f, sizeDelta.y / 2f, 0f);
            result.min = initPt;
            result.max = initPt;

            float scaleX = (float)Screen.width / referenceResolution.x;
            float scaleY = (float)Screen.height / referenceResolution.y;
            for (int i = 0; i < n; i++)
            {
                RectTransform rt = _rectScratch[i];
                sizeDelta = rt.sizeDelta;
                sizeDelta.x *= scaleX;
                sizeDelta.y *= scaleY;
                Vector3 half = new Vector3(sizeDelta.x / 2f, sizeDelta.y / 2f, 0f);
                Vector3 pos = rt.position;
                result.Encapsulate(pos - half);
                result.Encapsulate(pos + half);
            }
            return result;
        }

        // ------------------------------------------------------------------
        // 3) MaterialDecalsCamera & MaterialDecalComponent
        // ------------------------------------------------------------------

        internal static bool HandleGetAmbientColors(ref Color[] result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcEngine))
                return true;

            switch (RenderSettings.ambientMode)
            {
                case AmbientMode.Trilight:
                    _ambientColors[0] = RenderSettings.ambientSkyColor;
                    _ambientColors[1] = RenderSettings.ambientEquatorColor;
                    _ambientColors[2] = RenderSettings.ambientGroundColor;
                    _decalAmbientHits++;
                    result = _ambientColors;
                    return false;

                case AmbientMode.Flat:
                    Color sky = RenderSettings.ambientSkyColor;
                    _ambientColors[0] = sky;
                    _ambientColors[1] = sky;
                    _ambientColors[2] = sky;
                    _decalAmbientHits++;
                    result = _ambientColors;
                    return false;

                case AmbientMode.Skybox:
                    RenderSettings.ambientProbe.Evaluate(_ambientDirs, _ambientColors);
                    _decalAmbientHits++;
                    result = _ambientColors;
                    return false;

                default:
                    return true;
            }
        }

        internal static bool HandleCheckCameraIntersecting(MaterialDecalComponent inst, Camera cam)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcEngine) || !DecalIntersectReady)
                return true;
            if (cam == null)
                return true;

            Transform transformCache = _decalTransformRef(inst);
            Dictionary<Camera, Mesh> meshes = _decalMeshesRef(inst);
            if (transformCache == null || meshes == null)
                return true;

            ref Renderer r = ref _decalRendererRef(inst);
            if (!r)
                r = inst.GetComponent<Renderer>();
            if (!r)
                return true;

            Transform camTransform = cam.transform;
            if (Vector3.SqrMagnitude(camTransform.position - transformCache.position) > r.bounds.size.sqrMagnitude)
            {
                _decalFarSkips++;
                return false;
            }

            GeometryUtility.CalculateFrustumPlanes(cam, _frustumPlanes);
            Plane nearPlane = _frustumPlanes[4];
            Matrix4x4 localToWorld = transformCache.localToWorldMatrix;
            Vector3 forwardOffset = camTransform.forward * 0.001f;

            for (int i = 0; i < 8; i++)
                _cubeVertsScratch[i] = localToWorld.MultiplyPoint3x4(_unitCubeCorners[i]);

            _decalPointsScratch.Clear();
            try
            {
                for (int i = 0; i < 12; i++)
                {
                    Vector3 a = _cubeVertsScratch[_cubeEdgeA[i]];
                    Vector3 b = _cubeVertsScratch[_cubeEdgeB[i]];
                    Vector3 dir = b - a;
                    float sqrLen = (a - b).sqrMagnitude;
                    float enter;
                    if (nearPlane.Raycast(new Ray(a, dir), out enter) && enter * enter < sqrLen)
                        _decalPointsScratch.Add(a + dir.normalized * enter + forwardOffset);
                }

                int count = _decalPointsScratch.Count;
                if (count <= 2)
                {
                    _decalFarSkips++;
                    return false;
                }

                // Sort intersection polygon vertices by 360-degree camera-plane angle without delegate/IComparer allocs.
                Vector3 camUp = camTransform.up;
                Vector3 camForward = camTransform.forward;
                Vector3 camRight = camTransform.right;
                Vector3 camPos = camTransform.position;

                for (int i = 0; i < count; i++)
                {
                    Vector3 proj = Vector3.ProjectOnPlane(_decalPointsScratch[i] - camPos, camForward);
                    float ang = Vector3.Angle(proj, camUp);
                    if (Vector3.Angle(proj, camRight) > 90f)
                        ang = 360f - ang;
                    _decalAnglesScratch[i] = ang;
                }

                for (int i = 1; i < count; i++)
                {
                    float keyAng = _decalAnglesScratch[i];
                    Vector3 keyPt = _decalPointsScratch[i];
                    int j = i - 1;
                    while (j >= 0 && _decalAnglesScratch[j] > keyAng)
                    {
                        _decalAnglesScratch[j + 1] = _decalAnglesScratch[j];
                        _decalPointsScratch[j + 1] = _decalPointsScratch[j];
                        j--;
                    }
                    _decalAnglesScratch[j + 1] = keyAng;
                    _decalPointsScratch[j + 1] = keyPt;
                }

                Mesh mesh;
                if (!meshes.TryGetValue(cam, out mesh))
                {
                    mesh = new Mesh();
                    meshes.Add(cam, mesh);
                }

                _decalLocalVertsScratch.Clear();
                Matrix4x4 inv = localToWorld.inverse;
                for (int i = 0; i < count; i++)
                    _decalLocalVertsScratch.Add(inv.MultiplyPoint3x4(_decalPointsScratch[i]));

                _decalTrisScratch.Clear();
                int triCount = count - 2;
                for (int i = 0; i < triCount; i++)
                {
                    _decalTrisScratch.Add(0);
                    _decalTrisScratch.Add(i + 1);
                    _decalTrisScratch.Add(i + 2);
                }

                mesh.Clear();
                mesh.SetVertices(_decalLocalVertsScratch);
                mesh.SetTriangles(_decalTrisScratch, 0);
                inst.RenderIntersectionMesh(localToWorld, cam);
                _decalIntersectHits++;
                return false;
            }
            finally
            {
                _decalPointsScratch.Clear();
                _decalLocalVertsScratch.Clear();
                _decalTrisScratch.Clear();
            }
        }

        // ------------------------------------------------------------------
        // 4a) UIModuleTimeControl.Update
        // ------------------------------------------------------------------

        private static string GetHhMmString(int hour, int minute)
        {
            int idx = hour * 60 + minute;
            string s = _hhmmTable[idx];
            if (s == null)
            {
                _hhmmChars[0] = (char)('0' + (hour / 10));
                _hhmmChars[1] = (char)('0' + (hour % 10));
                _hhmmChars[2] = ':';
                _hhmmChars[3] = (char)('0' + (minute / 10));
                _hhmmChars[4] = (char)('0' + (minute % 10));
                s = new string(_hhmmChars);
                _hhmmTable[idx] = s;
            }
            return s;
        }

        internal static bool HandleTimeControlUpdate(UIModuleTimeControl inst)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcEngine) || !TimeControlReady)
            {
                TimeControlState prev;
                if (inst != null && _timeControlStates.TryGetValue(inst, out prev))
                    prev.Valid = false;
                return true;
            }

            Timing timing = _tcTimingRef(inst);
            if (timing == null || !_tcVisibleRef(inst))
                return false;

            DateTime dateTime = timing.Now.DateTime;
            ref DateTime showingDate = ref _tcShowingDateRef(inst);
            if (showingDate != dateTime)
            {
                showingDate = dateTime;
                TimeControlState state = _timeControlStates.GetOrCreateValue(inst);
                bool valid = state.Valid && state.Gen == _resetGen;

                int hour = dateTime.Hour;
                int minute = dateTime.Minute;
                if (!valid || state.LastHour != hour || state.LastMinute != minute)
                {
                    if (inst.TimerHrsMins != null)
                        inst.TimerHrsMins.text = GetHhMmString(hour, minute);
                    _tcUpdateHourHands(inst, dateTime);
                    state.LastHour = hour;
                    state.LastMinute = minute;
                    _timeClockUpdates++;
                }
                else
                {
                    _timeClockSkips++;
                }

                CultureInfo culture = CultureInfo.CurrentCulture;
                int year = dateTime.Year;
                int month = dateTime.Month;
                int day = dateTime.Day;
                if (!valid || state.LastYear != year || state.LastMonth != month
                    || state.LastDay != day || !ReferenceEquals(state.LastCulture, culture))
                {
                    if (inst.TimerDMY != null)
                        inst.TimerDMY.text = dateTime.ToString("dd.MM.yyyy");
                    state.LastYear = year;
                    state.LastMonth = month;
                    state.LastDay = day;
                    state.LastCulture = culture;
                }

                state.Gen = _resetGen;
                state.Valid = true;
            }

            if (_tcUpdatePausedRef(inst))
            {
                _tcSetPausedState(inst);
                _tcUpdateSpeedRef(inst) = true;
            }
            if (_tcUpdateSpeedRef(inst))
            {
                _tcSetSpeedState(inst);
            }
            return false;
        }

        // ------------------------------------------------------------------
        // 4b) UIModuleStatusBarMessages.Update & StatusBarTimedMessageElementController
        // ------------------------------------------------------------------

        private static List<StatusBarTimedMessageElementController> RentStatusBarList()
        {
            if (_statusBarListPool.Count > 0)
            {
                List<StatusBarTimedMessageElementController> list = _statusBarListPool.Pop();
                list.Clear();
                return list;
            }
            return new List<StatusBarTimedMessageElementController>(8);
        }

        private static void ReturnStatusBarList(List<StatusBarTimedMessageElementController> list)
        {
            list.Clear();
            if (_statusBarListPool.Count < MaxPoolLists)
                _statusBarListPool.Push(list);
        }

        internal static bool HandleStatusBarUpdate(UIModuleStatusBarMessages inst)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcEngine) || !StatusBarReady)
                return true;

            GeoscapeViewContext context = inst.Context;
            if (context == null)
                return false;

            List<StatusBarMessage> msgQueue = _sbmMessagesQueueRef(inst);
            if (msgQueue != null && msgQueue.Count > 0)
            {
                for (int i = 0; i < msgQueue.Count; i++)
                    _sbmDisplayMessage(inst, msgQueue[i]);
                msgQueue.Clear();
            }

            List<StatusBarTimedMessage> timedQueue = _sbmTimedQueueRef(inst);
            if (timedQueue != null && timedQueue.Count > 0)
            {
                for (int i = 0; i < timedQueue.Count; i++)
                    _sbmDisplayTimedMessage(inst, timedQueue[i]);
                timedQueue.Clear();
            }

            GeoLevelController level = context.Level;
            TimeUnit now = level.GameTiming.Now;

            List<StatusBarMessageElementController> lowPrio = _sbmLowPrioRef(inst);
            if (lowPrio != null)
            {
                for (int i = 0; i < lowPrio.Count; i++)
                {
                    StatusBarMessageElementController elem = lowPrio[i];
                    if (elem.ExpiresAt < now)
                    {
                        UnityEngine.Object.Destroy(elem.gameObject);
                        lowPrio.RemoveAt(i);
                        i--;
                    }
                }
                if (lowPrio.Count == 0 && inst.LowPriorityEventsRoot.activeSelf)
                    inst.LowPriorityEventsRoot.SetActive(false);
            }

            if (inst.HighPriorityEventsRoot.activeSelf && inst.HighPriorityEventText.ExpiresAt < now)
            {
                _sbmRemovePoiMarker(inst, inst.HighPriorityEventText);
                inst.HighPriorityEventsRoot.SetActive(false);
            }

            Timing levelTiming = level.Timing;
            bool paused = levelTiming.Paused;
            _sbmShowPauseGame(inst, paused);
            if (paused)
                return false;

            Transform timedRoot = inst.TimedEventRoot;
            if (timedRoot == null || !timedRoot.gameObject.activeInHierarchy)
            {
                _statusBarInactiveSkips++;
                return false;
            }

            _statusBarPollHits++;
            List<StatusBarTimedMessageElementController> buf = RentStatusBarList();
            try
            {
                timedRoot.GetComponentsInChildren(false, buf);
                for (int i = 0; i < buf.Count; i++)
                {
                    StatusBarTimedMessageElementController elem = buf[i];
                    elem.UpdateTimer(levelTiming);
                    if (elem.Expired)
                    {
                        elem.gameObject.SetActive(false);
                        _sbmUpdateTimedNav(inst);
                    }
                }
            }
            finally
            {
                ReturnStatusBarList(buf);
            }
            return false;
        }

        internal static void InvalidateTimedMsgState(StatusBarTimedMessageElementController inst)
        {
            if (inst == null) return;
            TimedMsgState state;
            if (_timedMsgStates.TryGetValue(inst, out state))
                state.Valid = false;
        }

        private static bool IsGeoscapeLogHandler(Func<string> handler)
        {
            Type dt = handler.Method.DeclaringType;
            while (dt != null)
            {
                if (dt == typeof(GeoscapeLog)) return true;
                dt = dt.DeclaringType;
            }
            return false;
        }

        internal static bool HandleTimedMsgUpdateTimer(StatusBarTimedMessageElementController inst, Timing timing)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcEngine) || !TimedMsgReady)
            {
                InvalidateTimedMsgState(inst);
                return true;
            }
            if (timing == null)
                return true;

            TimeUnit startAt = _tmStartAtRef(inst);
            TimeUnit endAt = _tmEndAtRef(inst);
            TimeUnit totalTime = _tmTotalTimeRef(inst);

            inst.TimerValue = (float)((timing.Now - startAt).TimeSpan.TotalHours / totalTime.TimeSpan.TotalHours);
            if (inst.TimerValue >= 1f)
            {
                _tmSetExpired(inst, true);
                inst.TimerValue = 1f;
            }

            Func<string> handler = _tmHandlerRef(inst);
            if (handler == null)
                return false;

            int hoursLeft = Mathf.CeilToInt((float)(endAt - timing.Now).TimeSpan.TotalHours);
            bool expired = inst.Expired;
            string lang = LocalizationManager.CurrentLanguageCode;
            GeoActor actor = inst.ChaseActor;
            GeoSite site = actor as GeoSite;
            LocalizedTextBind siteName = site != null ? site.SiteName : null;
            string siteNameKey = siteName != null ? siteName.LocalizationKey : null;

            TimedMsgState state = _timedMsgStates.GetOrCreateValue(inst);
            if (state.Valid && state.Gen == _resetGen
                && state.LastHours == hoursLeft
                && state.LastExpired == expired
                && state.LastEndAt == endAt
                && ReferenceEquals(state.LastHandler, handler)
                && string.Equals(state.LastLang, lang, StringComparison.Ordinal)
                && ReferenceEquals(state.LastActor, actor)
                && ReferenceEquals(state.LastSiteName, siteName)
                && string.Equals(state.LastSiteNameKey, siteNameKey, StringComparison.Ordinal))
            {
                _timedMsgSkips++;
                return false;
            }

            inst.MessageTextLabel.text = handler();
            state.Gen = _resetGen;
            // Only cache vanilla GeoscapeLog timers whose inputs we track above; unknown dynamic handlers always re-run.
            state.Valid = IsGeoscapeLogHandler(handler);
            state.LastHours = hoursLeft;
            state.LastExpired = expired;
            state.LastEndAt = endAt;
            state.LastHandler = handler;
            state.LastLang = lang;
            state.LastActor = actor;
            state.LastSiteName = siteName;
            state.LastSiteNameKey = siteNameKey;
            _timedMsgUpdates++;
            return false;
        }

        // ------------------------------------------------------------------
        // 5) Base.Eventus.EventusManager
        // ------------------------------------------------------------------

        private static List<BaseEventDef> RentEventList()
        {
            if (_eventListPool.Count > 0)
            {
                List<BaseEventDef> list = _eventListPool.Pop();
                list.Clear();
                return list;
            }
            return new List<BaseEventDef>(8);
        }

        private static void ReturnEventList(List<BaseEventDef> list)
        {
            list.Clear();
            if (_eventListPool.Count < MaxPoolLists)
                _eventListPool.Push(list);
        }

        private static void LogMissingEvent(string eventName, BaseEventContext context)
        {
            object sender = context != null ? context.Sender : null;
            string senderStr = sender != null ? sender.ToString() : string.Empty;
            Debug.LogError(
                string.Concat(
                    string.Concat("Cannot find event with name '", eventName, "' from source '"),
                    senderStr,
                    "'"),
                sender as UnityEngine.Object);
        }

        private static void LogUnmatchedEvent(string eventName, BaseEventContext context)
        {
            object sender = context != null ? context.Sender : null;
            string senderStr = sender != null ? sender.ToString() : string.Empty;
            Debug.LogError(
                string.Concat(
                    string.Concat("Couldn't find match for event ", eventName, " from source '"),
                    senderStr,
                    "'. Check your filters or create appropriate event def."),
                sender as UnityEngine.Object);
        }

        internal static bool HandleEventusRaiseEvent(EventusManager inst, string eventName, BaseEventContext context)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcEngine) || !EventusRaiseReady)
                return true;

            Dictionary<string, List<BaseEventDef>> defsMap = _eventusNameDefsRef();
            if (defsMap == null)
                return true;

            _eventusRaiseHits++;
            List<BaseEventDef> defs;
            if (!defsMap.TryGetValue(eventName, out defs))
            {
                LogMissingEvent(eventName, context);
                return false;
            }

            List<BaseEventDef> played = RentEventList();
            try
            {
                inst.PlayEvents(defs, context, played);
                if (played.Count == 0)
                    LogUnmatchedEvent(eventName, context);
            }
            finally
            {
                ReturnEventList(played);
            }
            return false;
        }

        private static void PlaySingleEvent(
            EventusManager inst,
            BaseEventDef item,
            BaseEventContext context,
            List<BaseEventDef> eventsPlayed)
        {
            BaseEventFilterDef[] filters = item.Filters;
            if (filters == null)
            {
                Debug.LogError(string.Concat("Missing filter in ", item.name, "!"), item);
                return;
            }

            for (int j = 0; j < filters.Length; j++)
            {
                if (!filters[j].ShouldPlayEvent(context))
                    return;
            }

            inst.PlayEventDirect(item, context);
            if (eventsPlayed != null)
                eventsPlayed.Add(item);
        }

        private static void PlayEventsEnumerableFallback(
            EventusManager inst,
            IEnumerable<BaseEventDef> eventsToPlay,
            BaseEventContext context,
            List<BaseEventDef> eventsPlayed)
        {
            using (IEnumerator<BaseEventDef> e = eventsToPlay.GetEnumerator())
            {
                while (e.MoveNext())
                    PlaySingleEvent(inst, e.Current, context, eventsPlayed);
            }
        }

        internal static bool HandleEventusPlayEvents(
            EventusManager inst,
            IEnumerable<BaseEventDef> eventsToPlay,
            BaseEventContext context,
            List<BaseEventDef> eventsPlayed)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcEngine) || eventsToPlay == null)
                return true;

            _eventusPlayHits++;

            List<BaseEventDef> list = eventsToPlay as List<BaseEventDef>;
            if (list != null)
            {
                // Concrete List<T>.Enumerator is a struct (zero alloc) and preserves vanilla's version check on self-aliasing/mutation.
                foreach (BaseEventDef item in list)
                    PlaySingleEvent(inst, item, context, eventsPlayed);
                return false;
            }

            BaseEventDef[] arr = eventsToPlay as BaseEventDef[];
            if (arr != null)
            {
                for (int i = 0; i < arr.Length; i++)
                    PlaySingleEvent(inst, arr[i], context, eventsPlayed);
                return false;
            }

            IList<BaseEventDef> ilist = eventsToPlay as IList<BaseEventDef>;
            if (ilist != null)
            {
                int count = ilist.Count;
                for (int i = 0; i < count; i++)
                    PlaySingleEvent(inst, ilist[i], context, eventsPlayed);
                return false;
            }

            PlayEventsEnumerableFallback(inst, eventsToPlay, context, eventsPlayed);
            return false;
        }

        internal static bool HandleEventusPlayEventDirect(EventusManager inst, BaseEventDef eventDef, BaseEventContext context)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitGcEngine) || !EventusDirectReady || eventDef == null)
                return true;

            Dictionary<Type, EventusManager.EventusHandler> listeners = _eventusListenersRef(inst);
            if (listeners == null)
                return true;

            _eventusDirectHits++;
            if (context == null)
                Debug.LogError(string.Concat("Null context is not allowed for events: ", eventDef.name), eventDef);

            BaseEventFilterDef[] cullFilters = eventDef.CullFilters;
            if (cullFilters != null)
            {
                for (int i = 0; i < cullFilters.Length; i++)
                {
                    if (cullFilters[i].ShouldPlayEvent(context))
                        return false;
                }
            }

            List<BaseEventData> handlers = eventDef.EventDataHandlers;
            if (handlers != null)
            {
                for (int i = 0; i < handlers.Count; i++)
                {
                    BaseEventData handlerData = handlers[i];
                    if (!handlerData.Mute)
                    {
                        EventusManager.EventusHandler listener = listeners[handlerData.GetType()];
                        if (listener != null)
                            listener(handlerData, context);
                    }
                }
            }

            Action<BaseEventDef, BaseEventContext> executed = _eventusExecutedRef(inst);
            if (executed != null)
                executed(eventDef, context);
            return false;
        }
    }

    // ======================================================================
    // Harmony Patches — 1) Base.Input.InputController
    // ======================================================================

    [HarmonyPatch]
    internal static class InputController_IsHeld_Chord_Patch
    {
        static bool Prepare() => PerfGcEngine.InputReady && PerfGcEngine.InputIsHeldChordMethod != null;
        static MethodBase TargetMethod() => PerfGcEngine.InputIsHeldChordMethod;

        static bool Prefix(InputController __instance, InputChord __0, int __1, bool __2, ref InputType __result)
        {
            return PerfGcEngine.HandleInputIsHeldChord(__instance, __0, __1, __2, ref __result);
        }
    }

    [HarmonyPatch]
    internal static class InputController_IsHeld_Action_Patch
    {
        static bool Prepare() => PerfGcEngine.InputReady && PerfGcEngine.InputIsHeldActionMethod != null;
        static MethodBase TargetMethod() => PerfGcEngine.InputIsHeldActionMethod;

        static bool Prefix(InputController __instance, InputAction __0, ref InputType __result)
        {
            return PerfGcEngine.HandleInputIsHeldAction(__instance, __0, ref __result);
        }
    }

    [HarmonyPatch]
    internal static class InputController_IsJustPressed_Action_Patch
    {
        static bool Prepare() => PerfGcEngine.InputReady && PerfGcEngine.InputIsJustPressedActionMethod != null;
        static MethodBase TargetMethod() => PerfGcEngine.InputIsJustPressedActionMethod;

        static bool Prefix(InputController __instance, InputAction __0, ref InputType __result)
        {
            return PerfGcEngine.HandleInputIsJustPressedAction(__instance, __0, ref __result);
        }
    }

    [HarmonyPatch]
    internal static class InputController_IsJustReleased_Chord_Patch
    {
        static bool Prepare() => PerfGcEngine.InputReady && PerfGcEngine.InputIsJustReleasedChordMethod != null;
        static MethodBase TargetMethod() => PerfGcEngine.InputIsJustReleasedChordMethod;

        static bool Prefix(InputController __instance, InputChord __0, bool __1, ref InputType __result)
        {
            return PerfGcEngine.HandleInputIsJustReleasedChord(__instance, __0, __1, ref __result);
        }
    }

    [HarmonyPatch]
    internal static class InputController_IsJustReleased_Action_Patch
    {
        static bool Prepare() => PerfGcEngine.InputReady && PerfGcEngine.InputIsJustReleasedActionMethod != null;
        static MethodBase TargetMethod() => PerfGcEngine.InputIsJustReleasedActionMethod;

        static bool Prefix(InputController __instance, InputAction __0, ref InputType __result)
        {
            return PerfGcEngine.HandleInputIsJustReleasedAction(__instance, __0, ref __result);
        }
    }

    [HarmonyPatch]
    internal static class InputController_PrepareAxisEvent_Patch
    {
        static bool Prepare() => PerfGcEngine.InputAxisReady && PerfGcEngine.InputPrepareAxisEventMethod != null;
        static MethodBase TargetMethod() => PerfGcEngine.InputPrepareAxisEventMethod;

        static bool Prefix(InputController __instance, InputAction __0, ref InputEvent? __result)
        {
            return PerfGcEngine.HandleInputPrepareAxisEvent(__instance, __0, ref __result);
        }
    }

    [HarmonyPatch]
    internal static class InputController_PrepareActionEvent_Patch
    {
        static bool Prepare() => PerfGcEngine.InputReady && PerfGcEngine.InputPrepareActionEventMethod != null;
        static MethodBase TargetMethod() => PerfGcEngine.InputPrepareActionEventMethod;

        static bool Prefix(InputController __instance, InputAction __0, ref InputEvent? __result)
        {
            return PerfGcEngine.HandleInputPrepareActionEvent(__instance, __0, ref __result);
        }
    }

    // ======================================================================
    // Harmony Patches — 2) Base.UnityUtil
    // ======================================================================

    [HarmonyPatch]
    internal static class UnityUtil_GetRectBounds_Patch
    {
        static bool Prepare() => PerfGcEngine.UnityUtilGetRectBoundsMethod != null;
        static MethodBase TargetMethod() => PerfGcEngine.UnityUtilGetRectBoundsMethod;

        static bool Prefix(RectTransform __0, ref Bounds __result)
        {
            return PerfGcEngine.HandleGetRectBounds(__0, ref __result);
        }
    }

    [HarmonyPatch]
    internal static class UnityUtil_GetGuiBounds_GameObject_Patch
    {
        static bool Prepare() => PerfGcEngine.UnityUtilGetGuiBoundsGoMethod != null;
        static MethodBase TargetMethod() => PerfGcEngine.UnityUtilGetGuiBoundsGoMethod;

        static bool Prefix(GameObject __0, ref Bounds __result)
        {
            return PerfGcEngine.HandleGetGuiBounds(__0, ref __result);
        }
    }

    [HarmonyPatch]
    internal static class UnityUtil_GetGuiBounds_Component_Patch
    {
        static bool Prepare() => PerfGcEngine.UnityUtilGetGuiBoundsCompMethod != null;
        static MethodBase TargetMethod() => PerfGcEngine.UnityUtilGetGuiBoundsCompMethod;

        static bool Prefix(Component __0, ref Bounds __result)
        {
            return PerfGcEngine.HandleGetGuiBounds(__0, ref __result);
        }
    }

    [HarmonyPatch]
    internal static class UnityUtil_GetGuiScreenBounds_GameObject_Patch
    {
        static bool Prepare() => PerfGcEngine.UnityUtilGetGuiScreenBoundsGoMethod != null;
        static MethodBase TargetMethod() => PerfGcEngine.UnityUtilGetGuiScreenBoundsGoMethod;

        static bool Prefix(GameObject __0, Vector2 __1, ref Bounds __result)
        {
            return PerfGcEngine.HandleGetGuiScreenBounds(__0, __1, ref __result);
        }
    }

    [HarmonyPatch]
    internal static class UnityUtil_GetGuiScreenBounds_Component_Patch
    {
        static bool Prepare() => PerfGcEngine.UnityUtilGetGuiScreenBoundsCompMethod != null;
        static MethodBase TargetMethod() => PerfGcEngine.UnityUtilGetGuiScreenBoundsCompMethod;

        static bool Prefix(Component __0, Vector2 __1, ref Bounds __result)
        {
            return PerfGcEngine.HandleGetGuiScreenBounds(__0, __1, ref __result);
        }
    }

    // ======================================================================
    // Harmony Patches — 3) MaterialDecalsCamera & MaterialDecalComponent
    // ======================================================================

    [HarmonyPatch]
    internal static class MaterialDecalsCamera_GetAmbientColors_Patch
    {
        static bool Prepare() => PerfGcEngine.DecalGetAmbientColorsMethod != null;
        static MethodBase TargetMethod() => PerfGcEngine.DecalGetAmbientColorsMethod;

        static bool Prefix(ref Color[] __result)
        {
            return PerfGcEngine.HandleGetAmbientColors(ref __result);
        }
    }

    [HarmonyPatch]
    internal static class MaterialDecalComponent_CheckCameraIntersecting_Patch
    {
        static bool Prepare() => PerfGcEngine.DecalIntersectReady && PerfGcEngine.DecalCheckCameraIntersectingMethod != null;
        static MethodBase TargetMethod() => PerfGcEngine.DecalCheckCameraIntersectingMethod;

        static bool Prefix(MaterialDecalComponent __instance, Camera __0)
        {
            return PerfGcEngine.HandleCheckCameraIntersecting(__instance, __0);
        }
    }

    // ======================================================================
    // Harmony Patches — 4) UIModuleTimeControl & UIModuleStatusBarMessages
    // ======================================================================

    [HarmonyPatch]
    internal static class UIModuleTimeControl_Update_Patch
    {
        static bool Prepare() => PerfGcEngine.TimeControlReady && PerfGcEngine.TimeControlUpdateMethod != null;
        static MethodBase TargetMethod() => PerfGcEngine.TimeControlUpdateMethod;

        static bool Prefix(UIModuleTimeControl __instance)
        {
            return PerfGcEngine.HandleTimeControlUpdate(__instance);
        }
    }

    [HarmonyPatch]
    internal static class UIModuleStatusBarMessages_Update_Patch
    {
        static bool Prepare() => PerfGcEngine.StatusBarReady && PerfGcEngine.StatusBarUpdateMethod != null;
        static MethodBase TargetMethod() => PerfGcEngine.StatusBarUpdateMethod;

        static bool Prefix(UIModuleStatusBarMessages __instance)
        {
            return PerfGcEngine.HandleStatusBarUpdate(__instance);
        }
    }

    [HarmonyPatch]
    internal static class StatusBarTimedMessageElementController_Init_Patch
    {
        static bool Prepare() => PerfGcEngine.TimedMsgReady && PerfGcEngine.TimedMsgInitMethod != null;
        static MethodBase TargetMethod() => PerfGcEngine.TimedMsgInitMethod;

        static void Postfix(StatusBarTimedMessageElementController __instance)
        {
            PerfGcEngine.InvalidateTimedMsgState(__instance);
        }
    }

    [HarmonyPatch]
    internal static class StatusBarTimedMessageElementController_UpdateTimer_Patch
    {
        static bool Prepare() => PerfGcEngine.TimedMsgReady && PerfGcEngine.TimedMsgUpdateTimerMethod != null;
        static MethodBase TargetMethod() => PerfGcEngine.TimedMsgUpdateTimerMethod;

        static bool Prefix(StatusBarTimedMessageElementController __instance, Timing __0)
        {
            return PerfGcEngine.HandleTimedMsgUpdateTimer(__instance, __0);
        }
    }

    // ======================================================================
    // Harmony Patches — 5) Base.Eventus.EventusManager
    // ======================================================================

    [HarmonyPatch]
    internal static class EventusManager_RaiseEvent_Patch
    {
        static bool Prepare() => PerfGcEngine.EventusRaiseReady && PerfGcEngine.EventusRaiseEventMethod != null;
        static MethodBase TargetMethod() => PerfGcEngine.EventusRaiseEventMethod;

        static bool Prefix(EventusManager __instance, string __0, BaseEventContext __1)
        {
            return PerfGcEngine.HandleEventusRaiseEvent(__instance, __0, __1);
        }
    }

    [HarmonyPatch]
    internal static class EventusManager_PlayEvents_Patch
    {
        static bool Prepare() => PerfGcEngine.EventusPlayEventsMethod != null;
        static MethodBase TargetMethod() => PerfGcEngine.EventusPlayEventsMethod;

        static bool Prefix(
            EventusManager __instance,
            IEnumerable<BaseEventDef> __0,
            BaseEventContext __1,
            List<BaseEventDef> __2)
        {
            return PerfGcEngine.HandleEventusPlayEvents(__instance, __0, __1, __2);
        }
    }

    [HarmonyPatch]
    internal static class EventusManager_PlayEventDirect_Patch
    {
        static bool Prepare() => PerfGcEngine.EventusDirectReady && PerfGcEngine.EventusPlayEventDirectMethod != null;
        static MethodBase TargetMethod() => PerfGcEngine.EventusPlayEventDirectMethod;

        static bool Prefix(EventusManager __instance, BaseEventDef __0, BaseEventContext __1)
        {
            return PerfGcEngine.HandleEventusPlayEventDirect(__instance, __0, __1);
        }
    }
}
