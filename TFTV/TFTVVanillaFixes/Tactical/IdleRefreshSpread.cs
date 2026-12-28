using Base.Core;
using HarmonyLib;
using PhoenixPoint.Tactical.Entities.Abilities;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// When the map changes (scenery breaks) every unit works out its idle pose again, all in the same frame: 21 units took
    /// 56-94 ms (playtest 2026-12-24). The first <see cref="PerFrame"/> asked for in a frame go at once, as before; the
    /// rest wait their turn, <see cref="PerFrame"/> a frame.
    /// </summary>
    [HarmonyPatch(typeof(IdleAbility), "RefreshIdle")]
    internal static class IdleAbility_RefreshIdle_Spread_Patch
    {
        private const int PerFrame = 4;

        private static int _frame = -1;
        private static int _asked;

        private static void Postfix(ref IEnumerator<NextUpdate> __result)
        {
            if (__result == null)
            {
                return;
            }

            if (_frame != Time.frameCount)
            {
                _frame = Time.frameCount;
                _asked = 0;
            }

            int wait = _asked++ / PerFrame;

            if (wait > 0)
            {
                __result = new Later(__result, wait);
            }
        }

        /// <summary>The same coroutine, some frames later.</summary>
        private sealed class Later : IEnumerator<NextUpdate>
        {
            private readonly IEnumerator<NextUpdate> _inner;
            private int _framesLeft;
            private bool _waiting;

            internal Later(IEnumerator<NextUpdate> inner, int frames)
            {
                _inner = inner;
                _framesLeft = frames;
            }

            public NextUpdate Current => _waiting ? NextUpdate.NextFrame : _inner.Current;

            object IEnumerator.Current => Current;

            public bool MoveNext()
            {
                _waiting = _framesLeft-- > 0;
                return _waiting || _inner.MoveNext();
            }

            public void Reset() => _inner.Reset();

            public void Dispose() => _inner.Dispose();
        }
    }
}
