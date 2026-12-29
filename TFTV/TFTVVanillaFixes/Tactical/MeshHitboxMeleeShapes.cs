using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// A melee strike looks for its targets with a sphere, and only takes the hit colliders of a unit's target dummy (the
    /// posed copy): BashAbility.GetTargetsInSphere wants a DamageTracker, which the drawn body's colliders don't give. Our
    /// mesh hit boxes hang on the drawn body, and the dummy's own colliders are emptied while they are on. A capsule is
    /// only shrunk to a dot, still found; a mesh collider is gone. A vehicle is nearly all mesh colliders: after the first
    /// shot at it nothing could strike it, melee Arthrons hopped around a Scarab (Blathergut, v1.1.4.55, 2026-12-29).
    ///
    /// So each unit gets its dummy's own colliders back while the search looks at it, and only then: shots never see them.
    /// The dummy's meshes are kept and moved to a layer nothing looks at: taken away and given back, every second search
    /// missed the vehicle.
    /// </summary>
    internal static partial class MeshHitboxesTacticalVanillaFixes
    {
        private static readonly AccessTools.FieldRef<CharacterTargetDummy, List<Collider>> DummyColliders =
            AccessTools.FieldRefAccess<CharacterTargetDummy, List<Collider>>("_colliders");

        /// <summary>"Ignore Raycast": in none of the game's masks, nor in the physics queries' default one.</summary>
        private const int HiddenLayer = 2;

        /// <summary>Mesh colliders of target dummies out of the way on that layer rather than emptied.</summary>
        private static readonly HashSet<MeshCollider> HiddenMeshes = new HashSet<MeshCollider>();

        private static bool IsOnDummy(MeshCollider mesh)
        {
            CharacterTargetDummy dummy = mesh.GetComponentInParent<TacticalActor>()?.TargetDummy;
            return dummy != null && DummyColliders(dummy)?.Contains(mesh) == true;
        }

        /// <summary>The dummy's emptied colliders, whole again; null when there are none.</summary>
        private static List<Collider> GiveBack(TacticalActorBase target)
        {
            List<Collider> given = null;

            try
            {
                CharacterTargetDummy dummy = Shrunk.Count > 0 ? (target as TacticalActor)?.TargetDummy : null;
                List<Collider> colliders = dummy != null ? DummyColliders(dummy) : null;

                if (colliders == null)
                {
                    return null;
                }

                foreach (Collider c in colliders)
                {
                    if (c != null && Shrunk.TryGetValue(c, out Action restore))
                    {
                        restore();
                        (given = given ?? new List<Collider>()).Add(c);
                    }
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }

            return given;
        }

        private static void TakeAway(List<Collider> given)
        {
            if (given == null)
            {
                return;
            }

            try
            {
                foreach (Collider c in given)
                {
                    if (c != null && Shrunk.ContainsKey(c))
                    {
                        Empty(c);
                    }
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        /// <summary>The search takes one unit after another, and is done with a unit when it asks for the next.</summary>
        private static IEnumerable<TacticalActorBase> WithOwnShapes(IEnumerable<TacticalActorBase> targets)
        {
            foreach (TacticalActorBase target in targets)
            {
                List<Collider> given = GiveBack(target);

                try
                {
                    yield return target;
                }
                finally
                {
                    TakeAway(given);
                }
            }
        }

        [HarmonyPatch(typeof(BashAbility), "GetTargetsInSphere")]
        internal static class BashAbility_GetTargetsInSphere_OwnShapes_Patch
        {
            private static void Prefix(ref IEnumerable<TacticalActorBase> __3)
            {
                if (__3 != null)
                {
                    __3 = WithOwnShapes(__3);
                }
            }
        }
    }
}
