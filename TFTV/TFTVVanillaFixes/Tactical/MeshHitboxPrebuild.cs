using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.View;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Pre-builds the mesh hit boxes when the idles freeze for aiming (user, 2026-12-18). Between aims the units idle,
    /// so the first time the reticle reached a group every unit near it was rebuilt in that one frame: up to 76 ms for
    /// 34 meshes. Now, from a moment after the freeze (the game switches the units' hit colliders on as targeting
    /// starts), frozen units are rebuilt nearest the shooter first, a few milliseconds' worth per frame. Their pose
    /// stays still while frozen, so the reticle and the shots then find the boxes ready. Cost line "prebuild" in
    /// [MeshHitbox cost]; per aim "[MeshHitbox] pre-built N units ...".
    /// </summary>
    internal static partial class MeshHitboxesTacticalVanillaFixes
    {
        private const float PrebuildDelaySeconds = 0.1f;
        private const double PrebuildBudgetMs = 4.0;

        /// <summary>
        /// The game's own aim entry makes one frame of 120-145 ms (test 2026-12-19: the same with the hit boxes off and with
        /// the idle freeze off), and the first pre-build step used to land in it, adding 10-20 ms. The pre-build starts
        /// only after a few frames, and on a frame that followed a normal one, so that frame is over.
        /// </summary>
        private const int PrebuildDelayFrames = 4;
        private const float PrebuildCalmFrameSeconds = 0.04f;
        private static int _framesSinceFrozen;
        private static bool _prebuildStarted;

        /// <summary>
        /// The slow frame is the one in which the game switches the units' hit colliders on (test 2026-12-19: the first
        /// pre-build step still landed in it, since the pre-build waits for those colliders). The pre-build starts two
        /// frames after it first sees one switched on.
        /// </summary>
        private const int FramesAfterCollidersOn = 2;
        private static int _collidersOnFrame = -1;

        private static float _frozenSince = -1f;
        private static readonly HashSet<TacticalActor> Prebuilt = new HashSet<TacticalActor>();
        private static readonly List<Hitbox> PrebuildOrder = new List<Hitbox>();
        private static int _prebuildMeshes;
        private static int _prebuildFrames;
        private static double _prebuildMs;
        private static double _prebuildWorstMs;
        private static int _prebuildLogs;

        private static void PrebuildTick(TacticalView view)
        {
            bool frozen = TFTV.TFTVTacticalTempo.IdleFreeze.Active;

            if (!frozen || UserOff || !_onThisMission || Hitboxes.Count == 0)
            {
                if (_frozenSince >= 0f)
                {
                    EndPrebuild();
                }

                return;
            }

            float now = Time.realtimeSinceStartup;

            if (_frozenSince < 0f)
            {
                _frozenSince = now;
                _framesSinceFrozen = 0;
                _prebuildStarted = false;
                _collidersOnFrame = -1;
                Prebuilt.Clear();
                PrebuildOrder.Clear();
                _prebuildMeshes = 0;
                _prebuildFrames = 0;
                _prebuildMs = 0;
                _prebuildWorstMs = 0;
            }

            _framesSinceFrozen++;

            if (!_prebuildStarted)
            {
                if (now - _frozenSince < PrebuildDelaySeconds || _framesSinceFrozen < PrebuildDelayFrames
                    || Time.unscaledDeltaTime > PrebuildCalmFrameSeconds)
                {
                    return;
                }

                if (_collidersOnFrame < 0)
                {
                    if (Hitboxes.Values.Any(h => h.Actor != null && h.Pieces.Any(p => p.Hosts != null && p.Hosts.Any(IsOn))))
                    {
                        _collidersOnFrame = Time.frameCount;
                    }

                    return;
                }

                if (Time.frameCount < _collidersOnFrame + FramesAfterCollidersOn)
                {
                    return;
                }

                _prebuildStarted = true;
            }

            TacticalActor shooter = view?.SelectedActor;

            if (PrebuildOrder.Count == 0)
            {
                Vector3 from = shooter != null ? shooter.Pos : Vector3.zero;
                PrebuildOrder.AddRange(Hitboxes.Values
                    .Where(h => h.Actor != null && h.Actor != shooter)
                    .OrderBy(h => (h.Actor.Pos - from).sqrMagnitude));
            }

            Stopwatch watch = null;
            int meshesBefore = _meshesRebuilt;

            foreach (Hitbox hitbox in PrebuildOrder)
            {
                TacticalActor actor = hitbox.Actor;

                if (actor == null || !actor.IsAlive || Prebuilt.Contains(actor))
                {
                    continue;
                }

                // Already rebuilt since the freeze (the reticle got there first): nothing left to do for it.
                if (hitbox.LastBake >= _frozenSince)
                {
                    Prebuilt.Add(actor);
                    continue;
                }

                // Only a held pose is worth building now, and only once the game has switched a hit collider on
                // (before that every box would come out switched off). Units that freeze later are picked up then.
                if (!TFTV.TFTVTacticalTempo.IdleFreeze.IsFrozen(actor)
                    || !hitbox.Pieces.Any(p => p.Hosts != null && p.Hosts.Any(IsOn)))
                {
                    continue;
                }

                if (watch == null)
                {
                    watch = Stopwatch.StartNew();
                }

                Bake(hitbox);
                Prebuilt.Add(actor);

                if (watch.Elapsed.TotalMilliseconds >= PrebuildBudgetMs)
                {
                    break;
                }
            }

            if (watch == null)
            {
                return;
            }

            watch.Stop();
            Physics.SyncTransforms();
            double ms = watch.Elapsed.TotalMilliseconds;
            int meshes = _meshesRebuilt - meshesBefore;
            _prebuildFrames++;
            _prebuildMeshes += meshes;
            _prebuildMs += ms;
            _prebuildWorstMs = System.Math.Max(_prebuildWorstMs, ms);
            RecordCost(Costs, "prebuild", ms, true, meshes);
            RecordCost(MissionCosts, "prebuild", ms, true, meshes);
        }

        private static void EndPrebuild()
        {
            if (_prebuildFrames > 0 && _prebuildLogs < 40)
            {
                _prebuildLogs++;
                TFTVLogger.Always($"[MeshHitbox] pre-built {Prebuilt.Count} of {PrebuildOrder.Count} units' boxes during that aim: " +
                    $"{_prebuildMeshes} meshes over {_prebuildFrames} frames, {_prebuildMs:0.0} ms in all, worst frame {_prebuildWorstMs:0.0} ms");
            }

            _frozenSince = -1f;
            _prebuildStarted = false;
            Prebuilt.Clear();
            PrebuildOrder.Clear();
        }
    }
}
