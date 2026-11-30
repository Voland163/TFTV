using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace TFTV.TFTVTacticalTempo
{
    /// <summary>
    /// Tracks hurt reactions so they can play out before idles freeze and before the next attack.
    ///
    /// A hurt is TacticalActor.DoTriggerHurt: a physics flinch on the RagdollDummy (AddFlinch, blended out over
    /// FlinchTimeout) and PlayReactionAnimation("Hurt"), which overrides the Reaction clip and sets the Animator's
    /// "Reaction" trigger. Both ask GetReactionAnimation("Hurt", damage) for the clip, so a postfix there gives the
    /// clip and its length. A unit counts as reacting until that clip has had time to play (scaled game time, so
    /// slow motion stretches it as it does the animation) and its ragdoll flinch is over.
    /// </summary>
    internal static class HurtReactions
    {
        private const float BlendSeconds = 0.3f;
        private const float MaxReactionSeconds = 4f;

        private sealed class Reaction
        {
            internal float Until;
            internal float StartedAt;
        }

        private static readonly Dictionary<TacticalActor, Reaction> Reactions = new Dictionary<TacticalActor, Reaction>();
        private static readonly FieldInfo RagdollField = AccessTools.Field(typeof(TacticalActor), "_ragdollDummy");

        internal static void OnReactionClip(TacticalActor actor, string reactionType, AnimationClip clip)
        {
            if (actor == null || clip == null || reactionType != "Hurt" || actor.IsDead)
            {
                return;
            }

            float now = Time.time;
            Reactions[actor] = new Reaction { StartedAt = now, Until = now + clip.length + BlendSeconds };

            // Idles held through an attack: a unit that is hit plays its reaction.
            IdleFreeze.OnHurt(actor);
        }

        internal static bool IsReacting(TacticalActor actor)
        {
            if (actor == null || !Reactions.TryGetValue(actor, out Reaction reaction))
            {
                return false;
            }

            float now = Time.time;
            if (actor.IsDead || now - reaction.StartedAt > MaxReactionSeconds)
            {
                Reactions.Remove(actor);
                return false;
            }

            if (now < reaction.Until || IsFlinching(actor))
            {
                return true;
            }

            Reactions.Remove(actor);
            return false;
        }

        internal static bool AnyReacting(out TacticalActor reacting)
        {
            reacting = null;
            if (Reactions.Count == 0)
            {
                return false;
            }

            foreach (TacticalActor actor in new List<TacticalActor>(Reactions.Keys))
            {
                if (IsReacting(actor))
                {
                    reacting = actor;
                    return true;
                }
            }

            return false;
        }

        private static bool IsFlinching(TacticalActor actor)
        {
            try
            {
                return RagdollField?.GetValue(actor) is RagdollDummy dummy && dummy != null && dummy.IsActive;
            }
            catch
            {
                return false;
            }
        }

        internal static void Reset()
        {
            Reactions.Clear();
        }

        [HarmonyPatch(typeof(TacticalActor), nameof(TacticalActor.GetReactionAnimation))]
        internal static class GetReactionAnimationPatch
        {
            private static void Postfix(TacticalActor __instance, string reactionType, AnimationClip __result)
            {
                try
                {
                    OnReactionClip(__instance, reactionType, __result);
                }
                catch (Exception e)
                {
                    Log.Error("could not record a hurt reaction", e);
                }
            }
        }
    }
}
