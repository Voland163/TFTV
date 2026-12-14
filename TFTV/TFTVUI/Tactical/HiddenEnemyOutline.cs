using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Entities;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.Levels.Mist;
using PhoenixPoint.Tactical.View;
using PhoenixPoint.Tactical.View.ViewStates;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

namespace TFTV.TFTVUI.Tactical
{
    /// <summary>
    /// While a soldier aims a gun, enemies the squad can see but the shooter has no line of fire to (hidden behind a
    /// wall, a container, a pillar...) are drawn as a red silhouette through everything in front of them. It shows
    /// where to aim when shooting through cover that the shot can break.
    ///
    /// "No line of fire" is the game's own test: the enemy is not among the shot's targets from where the shooter
    /// stands (ShootAbility.GetTargetsAt, which allows for stepping out of cover). Only enemies the player's side has
    /// revealed are drawn, so nothing is given away that the squad doesn't already see.
    ///
    /// Enemies that can be shot but are hard to see are drawn too: the line from the shooter to them crosses Mist or
    /// burning tiles (whose smoke hides them), or they stand in either. Weapons that aim at a spot rather than a unit
    /// (grenade launchers, mortars) only get the second kind, enemies standing in Mist or fire: their target search
    /// covers every spot in range and is far too slow to run while aiming (aiming the Armadillo's Purgatory fell
    /// from about 60 to 15-29 fps when it ran, playtest 2026-12-12). An enemy right next to the shooter is plain to
    /// see through the smoke, so it gets no Mist or fire silhouette (Blathergut, 2026-12-13: an Arthron in Mist on
    /// the next tile was painted solid red over the sniper's view); no line of fire still draws it at any range.
    ///
    /// The game has an X-ray hook for units hidden from the camera (XRayComponent), but its renderer side
    /// (HighlightControllerComponent.EnableXRay) is empty. So the silhouette is drawn here: a command buffer on the
    /// tactical camera draws each body part's renderers again, after the scene, in translucent red with depth testing
    /// off. Skinned meshes are drawn with their current pose.
    /// </summary>
    internal static class HiddenEnemyOutline
    {
        internal static bool Enabled = true;

        private static readonly Color SilhouetteColor = new Color(1f, 0.12f, 0.08f, 0.42f);

        /// <summary>How often the hidden set and the drawn renderers are worked out again while aiming.</summary>
        private const float RefreshSeconds = 0.5f;

        private static readonly MethodInfo ShootAbilityGetter = AccessTools.PropertyGetter(typeof(UIStateShoot), "_shootAbility");

        private static readonly List<TacticalActor> Hidden = new List<TacticalActor>();

        private static CommandBuffer _buffer;
        private static Camera _camera;
        private static Material _material;
        private static bool _materialFailed;

        private static ShootAbility _ability;
        private static Vector3 _shooterPos;
        private static float _nextRefresh;
        private static string _lastLogged;

        [HarmonyPatch(typeof(TacticalView), "Update")]
        internal static class TacticalView_Update_HiddenEnemyOutline_Patch
        {
            private static void Postfix(TacticalView __instance)
            {
                try
                {
                    Tick(__instance);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    Clear();
                }
            }
        }

        private static void Tick(TacticalView view)
        {
            ShootAbility ability = Enabled ? AimedShot(view) : null;
            TacticalActor shooter = ability?.TacticalActor;

            if (ability == null || shooter == null || shooter.TacticalFaction == null || !shooter.TacticalFaction.IsControlledByPlayer)
            {
                Clear();
                return;
            }

            bool moved = (shooter.Pos - _shooterPos).sqrMagnitude > 0.01f;

            if (ability != _ability || moved || Time.unscaledTime >= _nextRefresh)
            {
                _ability = ability;
                _shooterPos = shooter.Pos;
                _nextRefresh = Time.unscaledTime + RefreshSeconds;
                FindHidden(view, ability, shooter);
                Rebuild(view);
            }
        }

        private static ShootAbility AimedShot(TacticalView view)
        {
            if (view == null || ShootAbilityGetter == null)
            {
                return null;
            }

            TacticalViewState state;

            try
            {
                state = view.CurrentState;
            }
            catch
            {
                return null;
            }

            return state is UIStateShoot shoot ? ShootAbilityGetter.Invoke(shoot, null) as ShootAbility : null;
        }

        /// <summary>A target search slower than this is logged, so a playtest shows what aiming costs.</summary>
        private const double SlowSearchMs = 20.0;

        /// <summary>Step and heights of the shooter-to-enemy line checked for Mist and fire.</summary>
        private const float ObscuredStep = 0.5f;
        private const float ShooterEyeHeight = 1.2f;
        private const float TargetChestHeight = 0.9f;

        private static readonly TacticalVoxelType[] ObscuringVoxels = { TacticalVoxelType.Mist, TacticalVoxelType.Fire };

        private static void FindHidden(TacticalView view, ShootAbility ability, TacticalActor shooter)
        {
            Hidden.Clear();

            List<TacticalActor> revealed = (view.TacticalLevel?.Map?.GetActors<TacticalActor>() ?? Enumerable.Empty<TacticalActor>())
                .Where(enemy => enemy != null && enemy != shooter && enemy.IsAlive && enemy.InPlay
                    && enemy.RelationTo(shooter) == FactionRelation.Enemy
                    && shooter.TacticalFaction.Vision.IsRevealed(enemy))
                .ToList();

            // A weapon that aims at a spot needs no line of sight, and its target search is far too slow to run here.
            if (AimsAtSpots(ability))
            {
                foreach (TacticalActor enemy in revealed)
                {
                    if (!IsAdjacent(shooter, enemy) && StandsInObscuringVoxel(enemy))
                    {
                        Hidden.Add(enemy);
                    }
                }

                LogChange(shooter, ability, Hidden.Count == 0
                    ? "aims at spots, nobody in Mist or fire"
                    : "aims at spots; in Mist or fire: " + string.Join(", ", Hidden.Select(h => h.DisplayName)));
                return;
            }

            System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
            List<TacticalAbilityTarget> targets = ability.GetTargetsAt(shooter.Pos)?.ToList() ?? new List<TacticalAbilityTarget>();
            watch.Stop();

            if (watch.Elapsed.TotalMilliseconds > SlowSearchMs)
            {
                TFTVLogger.Always($"[HiddenOutline] target search for {ability.Weapon?.WeaponDef?.name ?? ability.TacticalAbilityDef?.name} " +
                    $"took {watch.Elapsed.TotalMilliseconds:0} ms ({targets.Count} targets)");
            }

            HashSet<TacticalActorBase> inSight = new HashSet<TacticalActorBase>(targets.Select(t => t?.GetTargetActor()).Where(a => a != null));
            List<string> obscured = new List<string>();

            foreach (TacticalActor enemy in revealed)
            {
                if (!inSight.Contains(enemy))
                {
                    Hidden.Add(enemy);
                }
                else if (!IsAdjacent(shooter, enemy) && (StandsInObscuringVoxel(enemy) || LineCrossesObscuringVoxel(shooter, enemy)))
                {
                    Hidden.Add(enemy);
                    obscured.Add(enemy.DisplayName);
                }
            }

            LogChange(shooter, ability, Hidden.Count == 0 ? "none hidden"
                : string.Join(", ", Hidden.Select(h => h.DisplayName)) + (obscured.Count > 0 ? $" (in or behind Mist or fire: {string.Join(", ", obscured)})" : ""));
        }

        /// <summary>Largest height gap for two units to count as side by side (one storey is 2.4 m).</summary>
        private const float AdjacentHeightGap = 1.5f;

        /// <summary>
        /// The two units' tile footprints touch, diagonals included, on about the same floor. A footprint is the
        /// unit's nav radius rounded up to whole tiles: 1x1 for soldiers, 3x3 for Chirons, Scylla and the like.
        /// </summary>
        private static bool IsAdjacent(TacticalActor shooter, TacticalActor enemy)
        {
            Vector3 d = enemy.Pos - shooter.Pos;

            if (Mathf.Abs(d.y) > AdjacentHeightGap)
            {
                return false;
            }

            float gap = Mathf.Max(Mathf.Abs(d.x), Mathf.Abs(d.z)) - HalfFootprint(shooter) - HalfFootprint(enemy);
            return gap < TacticalMap.HalfTileSize;
        }

        private static float HalfFootprint(TacticalActor actor)
        {
            float radius = actor.NavigationComponent?.AgentNavSettings.AgentRadius ?? TacticalMap.HalfTileSize;
            float tiles = Mathf.Max(1f, Mathf.Ceil(radius * 2f / (TacticalMap.HalfTileSize * 2f) - 0.01f));
            return tiles * TacticalMap.HalfTileSize;
        }

        /// <summary>The ability targets positions (grenade launchers, mortars, thrown grenades), read from its def.</summary>
        private static bool AimsAtSpots(ShootAbility ability)
        {
            TargetResult? result = ability.TacticalAbilityDef?.TargetingDataDef?.Target?.TargetResult;
            return result == TargetResult.Position || result == TargetResult.ActorAndPosition;
        }

        private static bool StandsInObscuringVoxel(TacticalActor enemy)
        {
            try
            {
                foreach (TacticalVoxelType type in ObscuringVoxels)
                {
                    if (enemy.TacticalPerceptionBase != null && enemy.TacticalPerceptionBase.IsTouchingVoxel(type, null, null))
                    {
                        return true;
                    }
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }

            return false;
        }

        /// <summary>The line from the shooter's eyes to the enemy's chest passes a Mist or burning tile.</summary>
        private static bool LineCrossesObscuringVoxel(TacticalActor shooter, TacticalActor enemy)
        {
            TacticalVoxelMatrix matrix = shooter.TacticalLevel?.VoxelMatrix;

            if (matrix == null)
            {
                return false;
            }

            Vector3 from = shooter.Pos + Vector3.up * ShooterEyeHeight;
            Vector3 to = enemy.Pos + Vector3.up * TargetChestHeight;
            float length = Vector3.Distance(from, to);

            // Skip the shooter's own spot; the enemy's own tile is covered by StandsInObscuringVoxel.
            for (float d = ObscuredStep; d < length - ObscuredStep; d += ObscuredStep)
            {
                TacticalVoxel voxel = matrix.GetVoxel(Vector3.Lerp(from, to, d / length));

                if (voxel == null)
                {
                    continue;
                }

                TacticalVoxelType type = voxel.GetVoxelType();

                if (type == TacticalVoxelType.Mist || type == TacticalVoxelType.Fire)
                {
                    return true;
                }
            }

            return false;
        }

        private static void LogChange(TacticalActor shooter, ShootAbility ability, string what)
        {
            string line = $"[HiddenOutline] {shooter.DisplayName} aiming {ability.Weapon?.WeaponDef?.name ?? ability.TacticalAbilityDef?.name}: {what}";

            if (line != _lastLogged)
            {
                _lastLogged = line;
                TFTVLogger.Always(line);
            }
        }

        private static void Rebuild(TacticalView view)
        {
            Camera camera = view.CameraDirector?.Camera;

            if (Hidden.Count == 0 || camera == null || Material == null)
            {
                Detach();
                return;
            }

            if (_buffer == null)
            {
                _buffer = new CommandBuffer { name = "TFTV hidden enemy silhouettes" };
            }

            _buffer.Clear();
            int drawn = 0;

            foreach (TacticalActor enemy in Hidden)
            {
                IEnumerable<Renderer> renderers;

                try
                {
                    renderers = enemy.GetHighlightableRenderers()?.OfType<Renderer>().ToList();
                }
                catch
                {
                    continue;
                }

                if (renderers == null)
                {
                    continue;
                }

                foreach (Renderer renderer in renderers)
                {
                    if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                    {
                        continue;
                    }

                    int subMeshes = SubMeshCount(renderer);

                    for (int i = 0; i < subMeshes; i++)
                    {
                        _buffer.DrawRenderer(renderer, Material, i, 0);
                        drawn++;
                    }
                }
            }

            if (drawn == 0)
            {
                Detach();
                return;
            }

            if (_camera != camera)
            {
                Detach();
                camera.AddCommandBuffer(CameraEvent.AfterForwardAlpha, _buffer);
                _camera = camera;
            }
        }

        private static int SubMeshCount(Renderer renderer)
        {
            Mesh mesh = renderer is SkinnedMeshRenderer skinned ? skinned.sharedMesh : renderer.GetComponent<MeshFilter>()?.sharedMesh;
            return mesh != null ? Mathf.Max(1, mesh.subMeshCount) : 1;
        }

        /// <summary>Translucent red, drawn over everything: no depth test or depth write, back faces culled.</summary>
        private static Material Material
        {
            get
            {
                if (_material != null || _materialFailed)
                {
                    return _material;
                }

                foreach (string name in new[] { "Hidden/Internal-Colored", "GUI/Text Shader", "Sprites/Default" })
                {
                    Shader shader = Shader.Find(name);

                    if (shader == null)
                    {
                        continue;
                    }

                    _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave, color = SilhouetteColor, renderQueue = 4000 };
                    SetIfPresent("_ZTest", (int)CompareFunction.Always);
                    SetIfPresent("_ZWrite", 0);
                    SetIfPresent("_Cull", (int)CullMode.Back);
                    SetIfPresent("_SrcBlend", (int)BlendMode.SrcAlpha);
                    SetIfPresent("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);

                    TFTVLogger.Always($"[HiddenOutline] silhouettes use shader {name}");
                    return _material;
                }

                _materialFailed = true;
                TFTVLogger.Always("[HiddenOutline] no usable shader found; silhouettes are off");
                return null;
            }
        }

        private static void SetIfPresent(string property, int value)
        {
            if (_material.HasProperty(property))
            {
                _material.SetInt(property, value);
            }
        }

        private static void Detach()
        {
            if (_camera != null && _buffer != null)
            {
                try
                {
                    _camera.RemoveCommandBuffer(CameraEvent.AfterForwardAlpha, _buffer);
                }
                catch
                {
                    // The camera went with the level.
                }
            }

            _camera = null;
        }

        private static void Clear()
        {
            if (_ability == null && _camera == null)
            {
                return;
            }

            Detach();
            Hidden.Clear();
            _ability = null;
            _lastLogged = null;
            _nextRefresh = 0f;
        }
    }
}
