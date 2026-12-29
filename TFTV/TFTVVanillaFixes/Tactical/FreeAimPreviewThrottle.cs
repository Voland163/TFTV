using HarmonyLib;
using PhoenixPoint.Tactical.View.ViewStates;
using System;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Free aim works out everything under the reticle every frame (UIStateFreeCam.UpdateInfoAtRay: the unit or part under
    /// the cursor, the shot target, the damage preview through DamagePredictor.Simulate and the aim-point health bars):
    /// 2-4 ms a frame on average, 36-62 ms in some frames (playtests 2026-12-18/19). The result only changes when the
    /// reticle moves, so (user, 2026-12-19):
    ///   - while the reticle is still, it is worked out again only every half second (a unit may still move or die);
    ///   - while it moves, at most 30 times a second.
    /// The first update of each aim always runs, and so does every one while units near the reticle wait for their hit
    /// boxes (MeshHitboxesTacticalVanillaFixes.AimBoxesPending). Logged per aim: "[AimThrottle] ...".
    /// </summary>
    internal static class FreeAimPreviewThrottle
    {
        private const float StillRefreshSeconds = 0.5f;
        private const float MovingMinSeconds = 1f / 30f;
        private const float SameOriginMetres = 0.002f;
        private const float SameDirectionDegrees = 0.05f;
        private const float SameFov = 0.01f;

        private static UIStateFreeCam _state;
        private static Vector3 _origin;
        private static Vector3 _direction;
        private static float _fov;
        private static float _lastRun;
        private static int _ran;
        private static int _skipped;
        private static int _logs;

        private static void EndAim()
        {
            if (_state != null && _skipped > 0 && _logs < 30)
            {
                _logs++;
                TFTVLogger.Always($"[AimThrottle] that aim worked out the reticle info {_ran} times and skipped {_skipped} unchanged or too close updates");
            }

            _state = null;
            _ran = 0;
            _skipped = 0;
        }

        [HarmonyPatch(typeof(UIStateFreeCam), "UpdateInfoAtRay")]
        internal static class UIStateFreeCam_UpdateInfoAtRay_Throttle_Patch
        {
            [HarmonyPriority(Priority.High)]
            private static bool Prefix(UIStateFreeCam __instance, Ray ray, float fov)
            {
                try
                {
                    float now = Time.unscaledTime;

                    if (__instance != _state)
                    {
                        EndAim();
                        _state = __instance;
                    }
                    else
                    {
                        bool still = (ray.origin - _origin).sqrMagnitude < SameOriginMetres * SameOriginMetres
                            && Vector3.Angle(ray.direction, _direction) < SameDirectionDegrees
                            && Mathf.Abs(fov - _fov) < SameFov;
                        float wait = still ? StillRefreshSeconds : MovingMinSeconds;

                        if (now - _lastRun < wait && !MeshHitboxesTacticalVanillaFixes.AimBoxesPending)
                        {
                            _skipped++;
                            return false;
                        }
                    }

                    _origin = ray.origin;
                    _direction = ray.direction;
                    _fov = fov;
                    _lastRun = now;
                    _ran++;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }

                return true;
            }
        }

        [HarmonyPatch(typeof(UIStateFreeCam), "ExitState")]
        internal static class UIStateFreeCam_ExitState_Throttle_Patch
        {
            private static void Postfix(UIStateFreeCam __instance)
            {
                if (__instance == _state)
                {
                    EndAim();
                }
            }
        }
    }
}
