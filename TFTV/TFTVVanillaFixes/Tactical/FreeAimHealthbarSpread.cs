using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.View;
using PhoenixPoint.Tactical.View.ViewStates;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Vanilla: when the reticle goes to another unit, or only to another part of the same unit, free aim puts up or redoes
    /// the health bars of all the unit's parts at once, each with a line traced from the muzzle to the part: 10-35 ms, most
    /// of the hitch on a target change (playtest 2026-12-24, with the bars already reused).
    ///
    /// Now only the part under the reticle, and the one that was under it before, are done there and then. The rest wait and
    /// are done over the next frames, as many as fit in a few ms, those not shown yet first. Every bar goes through the
    /// game's own method with the same values, so what ends up on screen is the same.
    /// </summary>
    internal static partial class FreeAimHealthbarPool
    {
        private const double SpreadMsPerFrame = 3.0;

        private struct WaitingBar
        {
            public IDamageReceiver Part;
            public IDamageReceiver UnderReticle;
            public Vector3 Origin;
        }

        private static readonly List<WaitingBar> Waiting = new List<WaitingBar>();
        private static readonly Dictionary<IDamageReceiver, int> LastDone = new Dictionary<IDamageReceiver, int>();
        private static UIStateFreeCam _waitingState;
        private static bool _spreading;
        private static bool _spreadOff;
        private static int _changeFrame;

        private static double _lateMs, _lateWorstMs;
        private static int _lateBars, _lateFrames, _lateLogs;

        private static readonly AccessTools.FieldRef<UIStateFreeCam, TacticalActorBase> BarsOwner =
            AccessTools.FieldRefAccess<UIStateFreeCam, TacticalActorBase>("_lastHighlightedActor");

        private delegate void DoBar(UIStateFreeCam state, IDamageReceiver part, Vector3 origin, IDamageReceiver underReticle);

        private static readonly DoBar GameDoBar =
            AccessTools.MethodDelegate<DoBar>(AccessTools.Method(typeof(UIStateFreeCam), "CreateOrUpdateAimPointHealthbar"));

        private static void DropWaiting()
        {
            Waiting.Clear();
            _waitingState = null;
        }

        private static bool MustBeNow(UIStateFreeCam state, IDamageReceiver part, IDamageReceiver underReticle)
        {
            if (ReferenceEquals(part, underReticle))
            {
                return true;
            }

            // The part the reticle has just left: its bar goes back to its place with the change.
            if (BarsShown(state).TryGetValue(part, out GameObject shown) && shown != null)
            {
                FreeAimTargetHealthbarUIActorElement bar = shown.GetComponent<FreeAimTargetHealthbarUIActorElement>();
                return bar != null && Highlighted(bar);
            }

            return false;
        }

        /// <summary>Does the waiting bars that fit in this frame, at least one.</summary>
        private static void DoWaiting(UIStateFreeCam state)
        {
            if (Waiting.Count == 0 || Time.frameCount == _changeFrame)
            {
                return;
            }

            TacticalActorBase owner = BarsOwner(state);

            if (state != _waitingState || owner == null || !owner.IsAlive)
            {
                DropWaiting();
                return;
            }

            Stopwatch watch = Stopwatch.StartNew();

            while (Waiting.Count > 0 && watch.Elapsed.TotalMilliseconds < SpreadMsPerFrame)
            {
                WaitingBar next = Waiting[0];
                Waiting.RemoveAt(0);

                if (next.Part != null && next.Part.GetActor() == owner)
                {
                    GameDoBar(state, next.Part, next.Origin, next.UnderReticle);
                    LastDone[next.Part] = Time.frameCount;
                    _lateBars++;
                }
            }

            double ms = watch.Elapsed.TotalMilliseconds;
            _lateMs += ms;
            _lateWorstMs = Math.Max(_lateWorstMs, ms);
            _lateFrames++;

            if (Waiting.Count == 0 && _lateLogs < MaxLogs)
            {
                _lateLogs++;
                TFTVLogger.Always($"[AimBars] {owner.DisplayName}: {_lateBars} bars done after the change, over {_lateFrames} frames, {_lateMs:0.0} ms in all, worst frame {_lateWorstMs:0.0} ms");
            }
        }

        [HarmonyPatch(typeof(UIStateFreeCam), "CreateOrUpdateTargetActorHealthbars")]
        internal static class UIStateFreeCam_CreateOrUpdateTargetActorHealthbars_AimBarsSpread_Patch
        {
            private static void Prefix(UIStateFreeCam __instance)
            {
                DropWaiting();
                _waitingState = __instance;
                _spreading = !_spreadOff;
                _changeFrame = Time.frameCount;
                _lateMs = _lateWorstMs = 0;
                _lateBars = _lateFrames = 0;
            }

            private static void Finalizer()
            {
                _spreading = false;

                // Not shown yet first (never done: 0), then the ones done longest ago, so a moving reticle starves none.
                if (Waiting.Count > 1)
                {
                    List<WaitingBar> ordered = Waiting.OrderBy(w => LastDone.TryGetValue(w.Part, out int frame) ? frame : 0).ToList();
                    Waiting.Clear();
                    Waiting.AddRange(ordered);
                }
            }
        }

        [HarmonyPatch(typeof(UIStateFreeCam), "CreateOrUpdateAimPointHealthbar")]
        internal static class UIStateFreeCam_CreateOrUpdateAimPointHealthbar_AimBarsSpread_Patch
        {
            private static bool Prefix(UIStateFreeCam __instance, IDamageReceiver __0, Vector3 __1, IDamageReceiver __2)
            {
                try
                {
                    if (!_spreading || __0 == null || MustBeNow(__instance, __0, __2))
                    {
                        return true;
                    }

                    _waitingState = __instance;
                    Waiting.Add(new WaitingBar { Part = __0, Origin = __1, UnderReticle = __2 });
                    return false;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    _spreadOff = true;
                    return true;
                }
            }
        }

        /// <summary>The bars are gone (another unit, the reticle left, the aim over): nothing left to do for them.</summary>
        [HarmonyPatch(typeof(UIStateFreeCam), "DestroyAimPointHealthbars")]
        internal static class UIStateFreeCam_DestroyAimPointHealthbars_AimBarsSpread_Patch
        {
            private static void Postfix()
            {
                DropWaiting();
                LastDone.Clear();
            }
        }

        [HarmonyPatch(typeof(UIStateFreeCam), "UpdateState")]
        internal static class UIStateFreeCam_UpdateState_AimBarsSpread_Patch
        {
            private static void Postfix(UIStateFreeCam __instance)
            {
                try
                {
                    DoWaiting(__instance);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    DropWaiting();
                    _spreadOff = true;
                }
            }
        }
    }
}
