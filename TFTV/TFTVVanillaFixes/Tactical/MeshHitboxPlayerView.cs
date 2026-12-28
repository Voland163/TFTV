using Base.Core;
using Base.Input;
using Base.Levels;
using Base.UI;
using HarmonyLib;
using PhoenixPoint.Common.Game;
using PhoenixPoint.Common.Utils;
using PhoenixPoint.Common.View.ViewControllers;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Entities.Weapons;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.View;
using PhoenixPoint.Tactical.View.ViewModules;
using PhoenixPoint.Tactical.View.ViewStates;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Player view of the hit shapes (user, 2026-12-22): while a shot is being aimed, the part of the target a projectile
    /// from the muzzle can land on is drawn see-through on top of everything, in one tone, brighter on the body part under
    /// the free-aim reticle. What cover, scenery or another unit blocks is not drawn (user, 2026-12-23), so with nothing
    /// exposed nothing shows. It is traced against the shapes the shot is resolved against: the mesh hit boxes (and the
    /// standard body) when Freeze Idles While Aiming is on, the game's own colliders when it is off, and whatever game
    /// collider is still in use beside the mesh boxes (held weapons, for instance).
    ///
    /// A copy of the game's Free Aim button at the right end of the ability panel's header, with a tooltip naming the key;
    /// not in free aim, which locks and hides the mouse. A rebindable key (TFTVToggleHitShapes, made in
    /// TFTVDefsInjectedOnlyOnce) works in both. It also brings up the red silhouettes of enemies behind cover
    /// (HiddenEnemyOutline; user, 2026-12-23): the first press shows those, the second the hit shapes too, the third hides
    /// both. With the option TacticalTempoSettings.HitShapesWhileHeld both show only while it is held. Off by default; the choice lasts for the
    /// session. Keyboard only: a mod-added gamepad binding never fires (see pp-input-actions-and-bindings).
    ///
    /// Drawn with Graphics.DrawMesh every frame, so nothing is added to the scene (no renderer for the game, or the
    /// Ctrl+Shift+F11 dev overlay, to pick up) and nothing has to be cleaned up.
    /// </summary>
    internal static partial class MeshHitboxesTacticalVanillaFixes
    {
        internal const string HitShapesActionName = "TFTVToggleHitShapes";

        private const string HitShapesButtonKey = "TFTV_HITSHAPES_BUTTON";
        private const string HitShapesTooltipKey = "TFTV_HITSHAPES_TOOLTIP";
        private const string HitShapesTooltipHoldKey = "TFTV_HITSHAPES_TOOLTIP_HOLD";
        private const string HitShapesHoldKey = "TFTV_HITSHAPES_HOLD";

        /// <summary>0: nothing; 1: enemies with no line of fire in red (HiddenEnemyOutline); 2: those and the hit shapes.</summary>
        private static int _aimViewStage;
        private static bool _hitShapesOn => _aimViewStage == 2;

        /// <summary>Whether the red silhouettes of enemies behind cover are wanted (user, 2026-12-23: with this key, not always).</summary>
        internal static bool HiddenEnemiesShown => _aimViewStage > 0;

        private static TacticalView _hitShapesView;
        private static InputController _hitShapesInput;

        private static GameObject _hitShapesButton;
        private static Image _hitShapesOnTint;
        private static Text _hitShapesLabel;
        private static UITooltipText _hitShapesTip;
        private static string _hitShapesKeyShown;
        private static int _aimViewStageShown = -1;
        private static bool _hitShapesHoldShown;
        private static int _hitShapesPlaceLogs;

        private static TacticalActorBase _shapesTarget;
        private static float _shapesCollected = -10f;
        private static readonly List<KeyValuePair<Collider, object>> ShapesColliders = new List<KeyValuePair<Collider, object>>();
        private static readonly Dictionary<Collider, object> ShapesParts = new Dictionary<Collider, object>();

        private static readonly System.Reflection.FieldInfo ViewStatesField = AccessTools.Field(typeof(TacticalView), "_statesStack");

        internal static object StatesStackOf(TacticalView view) => ViewStatesField?.GetValue(view);

        private static System.Reflection.MethodInfo _shootTargetGetter;

        /// <summary>The shoot state's chosen target (a non-public property), looked up on first use so a missing member can't break the class.</summary>
        private static TacticalActorBase ShootTargetActor(UIStateShoot shoot)
        {
            if (_shootTargetGetter == null)
            {
                _shootTargetGetter = AccessTools.PropertyGetter(typeof(UIStateShoot), "_abilityTargetActor");
            }

            return _shootTargetGetter?.Invoke(shoot, null) as TacticalActorBase;
        }
        private static readonly AccessTools.FieldRef<UIStateFreeCam, TacticalActorBase> FreeCamHighlighted =
            AccessTools.FieldRefAccess<UIStateFreeCam, TacticalActorBase>("_lastHighlightedActor");
        private static readonly AccessTools.FieldRef<UIStateFreeCam, TacticalActor> FreeCamShooter =
            AccessTools.FieldRefAccess<UIStateFreeCam, TacticalActor>("_controlledActor");

        /// <summary>Called every frame from TacticalView.Update (MeshHitboxMarks).</summary>
        private static void HitShapesTick(TacticalView view)
        {
            try
            {
                _hitShapesView = view;
                EnsureHitShapesInput();

                // CurrentState throws until the view has made its state stack (the first frames of a mission load).
                UIStateShoot shoot = view != null && StatesStackOf(view) != null ? view.CurrentState as UIStateShoot : null;
                ShowHitShapesButton(view, shoot != null && !(shoot is UIStateFreeCam));

                if (shoot != null)
                {
                    EnsureHitShapesBinding();
                }

                UpdateHeldKey(shoot != null);

                if (!_hitShapesOn || shoot == null)
                {
                    _shapesTarget = null;
                    ClearReach();
                    HoldTargetDummy(null);
                    return;
                }

                TacticalActorBase target = null;
                TacticalActorBase shooter = null;
                IDamageReceiver picked = null;

                if (shoot is UIStateFreeCam freeCam)
                {
                    shooter = FreeCamShooter(freeCam);
                    picked = freeCam.SelectedDamageReceiver;
                    target = picked?.GetActor();

                    if (target == null || target == shooter)
                    {
                        picked = null;
                        target = FreeCamHighlighted(freeCam);
                    }
                }

                if (target == null)
                {
                    target = ShootTargetActor(shoot);
                }

                if (target == null || !target.IsAlive || target == shooter)
                {
                    _shapesTarget = null;
                    ClearReach();
                    HoldTargetDummy(null);
                    return;
                }

                // Free aim switches the targets' hit colliders on itself; before it, they are off, so the shapes are put
                // up the way free aim does it (the target dummy posed and on), and the mesh hit boxes baked onto them.
                HoldTargetDummy(shoot is UIStateFreeCam ? null : target as TacticalActor);

                if (target != _shapesTarget || Time.realtimeSinceStartup - _shapesCollected > 0.5f)
                {
                    CollectHitShapes(target);
                }

                TraceReachableParts(view, shoot, target);
                DrawSilhouette(picked);
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        private static MultiForceDummyTargetableLock _shapesDummyLock;
        private static TacticalActor _shapesDummyActor;

        /// <summary>
        /// Keeps <paramref name="actor"/>'s target dummy on (the game's own refcounted lock, as free aim and the damage
        /// preview take it), releasing the one held before; null releases. The mesh hit boxes are baked on taking it and
        /// every 0.5 s after.
        /// </summary>
        private static void HoldTargetDummy(TacticalActor actor)
        {
            if (actor != null && actor == _shapesDummyActor)
            {
                if (Hitboxes.TryGetValue(actor, out Hitbox held) && Time.realtimeSinceStartup - held.LastBake > 0.5f)
                {
                    Bake(held);
                }

                return;
            }

            if (_shapesDummyLock != null)
            {
                try
                {
                    _shapesDummyLock.Dispose();
                }
                catch (Exception)
                {
                    // The unit may be gone (mission over).
                }

                _shapesDummyLock = null;
            }

            _shapesDummyActor = actor;

            if (actor == null || actor.TargetDummy == null)
            {
                return;
            }

            _shapesDummyLock = new MultiForceDummyTargetableLock(new[] { actor });
            _shapesTarget = null;

            if (Hitboxes.TryGetValue(actor, out Hitbox hitbox))
            {
                Bake(hitbox);
            }
        }

        /// <summary>A press: nothing, then the enemies behind cover, then the hit shapes too, then nothing again.</summary>
        private static void NextAimViewStage(string how) => SetAimViewStage(_hitShapesHoldMode ? (_aimViewStage > 0 ? 0 : 2) : (_aimViewStage + 1) % 3, how);

        private static void SetAimViewStage(int stage, string how)
        {
            _aimViewStage = stage;
            _shapesTarget = null;
            TFTVLogger.Always($"[HitShapes] {(stage == 2 ? "enemies behind cover and hit shapes shown" : stage == 1 ? "enemies behind cover shown" : "hidden")} ({how}; mesh hit boxes {(Hitboxes.Count > 0 ? "on" : "off")} this mission)");
        }

        private static bool _hitShapesHoldMode;
        private static bool _hitShapesHeld;

        /// <summary>
        /// With the option on: shown while the key is down, hidden when it is let go, even if the button had turned them on.
        /// Read every frame rather than from the released event, which never comes if the state changes under the key.
        /// </summary>
        private static void UpdateHeldKey(bool aiming)
        {
            bool holdMode = TFTVTacticalTempo.TacticalTempoSettings.Current.HitShapesWhileHeld;

            if (holdMode != _hitShapesHoldMode)
            {
                _hitShapesHoldMode = holdMode;
                _hitShapesHeld = false;
                _aimViewStage = 0;
            }

            if (!holdMode)
            {
                return;
            }

            bool held = aiming && IsHitShapesKeyHeld();

            if (held == _hitShapesHeld)
            {
                return;
            }

            _hitShapesHeld = held;

            if (_aimViewStage != (held ? 2 : 0))
            {
                SetAimViewStage(held ? 2 : 0, held ? "key held" : "key let go");
            }
        }

        private static bool IsHitShapesKeyHeld()
        {
            if (_hitShapesInput == null)
            {
                return false;
            }

            if (HitShapesActionReady())
            {
                return _hitShapesInput.IsHeld(HitShapesActionName);
            }

            string key = HitShapesKeyName(HitShapesAction());
            return !string.IsNullOrEmpty(key) && UnityEngine.Input.GetKey(key.ToLowerInvariant());
        }

        private static void EnsureHitShapesInput()
        {
            if (_hitShapesInput != null)
            {
                return;
            }

            _hitShapesInput = GameUtl.GameComponent<InputController>();
            _hitShapesInput?.EventHandlers.AddUnique(HandleHitShapesInput, -110);
        }

        private static bool HandleHitShapesInput(InputEvent ev)
        {
            try
            {
                if (ev.Type != InputEventType.Pressed || ev.Name != HitShapesActionName || _hitShapesView == null
                    || StatesStackOf(_hitShapesView) == null || !(_hitShapesView.CurrentState is UIStateShoot))
                {
                    return false;
                }

                if (!_hitShapesHoldMode)
                {
                    NextAimViewStage("key");
                }

                return true;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return false;
            }
        }

        private static float _bindingTried = -10f;
        private static int _bindingLogs;

        /// <summary>
        /// Makes sure the key works in the shooting states. The game gives a mod-added action its hash the first time its
        /// name is looked up, and finds the action by that hash's place in the action list; if the two differ, the name
        /// leads to another action and the key is dead (playtest 2026-12-22). Applying the binding puts the action, with its
        /// keys' real hashes, where its name points: what the perception circles and aircraft keys do. The player's own
        /// rebind is used when there is one. If the action still isn't in use, the key is read directly.
        /// </summary>
        private static void EnsureHitShapesBinding()
        {
            if (_hitShapesInput == null || HitShapesActionReady())
            {
                return;
            }

            InputAction action = HitShapesAction();

            if (action == null)
            {
                return;
            }

            if (Time.realtimeSinceStartup - _bindingTried > 5f)
            {
                _bindingTried = Time.realtimeSinceStartup;
                InputAction found = _hitShapesInput.GetActiveAction(HitShapesActionName);
                _hitShapesInput.ApplyKeybinding(action);
                _hitShapesKeyShown = null;

                if (_bindingLogs < 5)
                {
                    _bindingLogs++;
                    TFTVLogger.Always($"[HitShapes] key binding applied (the name led to {(found == null ? "no action" : found.Name)}); " +
                        $"hash {action.Hash}, {(HitShapesActionReady() ? "in use" : "still not in use, key read directly")}");
                }

                if (HitShapesActionReady())
                {
                    return;
                }
            }

            string key = HitShapesKeyName(action);

            if (!_hitShapesHoldMode && !string.IsNullOrEmpty(key) && UnityEngine.Input.GetKeyDown(key.ToLowerInvariant()))
            {
                NextAimViewStage("key, read directly");
            }
        }

        /// <summary>True when the active action under our name is ours, with keys the game listens to.</summary>
        private static bool HitShapesActionReady()
        {
            InputAction active = _hitShapesInput.GetActiveAction(HitShapesActionName);

            if (active == null || active.Name != HitShapesActionName || active.Chords == null)
            {
                return false;
            }

            foreach (InputChord chord in active.Chords)
            {
                foreach (InputKey key in chord.Keys)
                {
                    // Never ==: InputKey's operator throws on null.
                    if (key.Hash != _hitShapesInput.GetKeyHash(key.Name))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        /// <summary>The player's rebind of the action if there is one, else the default.</summary>
        private static InputAction HitShapesAction()
        {
            InputRebindingComponent rebinding = GameUtl.GameComponent<PhoenixGame>()?.GetComponent<InputRebindingComponent>();

            if (rebinding?.BindingsOverrides?.Values != null
                && rebinding.BindingsOverrides.Values.TryGetValue(HitShapesActionName, out object own) && own is InputAction rebound)
            {
                return rebound;
            }

            return _hitShapesInput?.DefaultInputMap?.Actions?.FirstOrDefault(a => a != null && a.Name == HitShapesActionName);
        }

        private static string HitShapesKeyName(InputAction action)
        {
            InputKey first = action?.Chords?.FirstOrDefault(c => c?.Keys != null && c.Keys.Length > 0)?.Keys[0];
            return ReferenceEquals(first, null) ? "" : first.Name ?? "";
        }

        // ---------------------------------------------------------------- where a shot can land

        /// <summary>Distance between the lines cast at the target, in metres at its depth; wider on big units (see MaxLines).</summary>
        private const float LineSpacing = 0.03f;
        private const int MaxLines = 6000;

        /// <summary>A lobbed shot is an arc of several casts, so its grid is coarser.</summary>
        private const int MaxArcs = 600;
        private const int ArcSegments = 10;

        /// <summary>Time a frame may spend casting: more until the first silhouette is up, then little.</summary>
        private const double FirstTraceMs = 4, RetraceMs = 2.5;
        private const float RetraceAfter = 0.4f;

        /// <summary>With muzzle and target unmoved, only destroyed cover can change the picture.</summary>
        private const float RetraceUnmovedAfter = 1.5f;

        private static PhysicsCast _reachCast;
        private static TacticalActorBase _reachTarget;
        private static Vector3 _reachOrigin;
        private static Bounds _reachBounds;
        private static Weapon _reachArcWeapon;
        private static float _reachArcHeight;

        private static Vector3 _gridCorner, _gridRight, _gridUp;
        private static float _gridStep;
        private static int _gridWide, _gridHigh;
        private static object[] _gridParts = new object[0];
        private static Vector3[] _gridHits = new Vector3[0];

        /// <summary>
        /// The grid keeps its place on the target while the muzzle moves a little (aiming moves the free-aim camera): laid
        /// afresh each time, its lines met the outline elsewhere and the shape seemed to shift (user, 2026-12-23).
        /// </summary>
        private static Quaternion? _gridFacing;
        private const float KeepFacingDegrees = 4f;

        /// <summary>
        /// Between a line that landed and its neighbour that didn't, the outline is searched for by halving the gap this many
        /// times (2 mm for lines 3 cm apart). Left out for arcs, each several casts.
        /// </summary>
        private const int EdgeHalvings = 4;
        private static readonly List<int> GridEdges = new List<int>();
        private static int _edgeNext;
        private static bool _edgesListed;

        /// <summary>Where the outline crosses the grid, by line index * 2, + 1 for the edge going up.</summary>
        private static readonly Dictionary<int, Vector3> EdgePoints = new Dictionary<int, Vector3>();

        /// <summary>
        /// Which of the target's colliders each line may meet, a bit for each of Candidates, told from where their bounds
        /// lie on the grid. A cast through the whole scene costs some 13 us and only 13% of the lines landed (audit
        /// 2026-12-23), so a line is tried on those colliders first, and through the scene only if it meets one, only that
        /// far. Same picture. Colliders past the 63rd share the last bit: a line near them goes through the scene.
        /// </summary>
        private static ulong[] _gridMasks = new ulong[0];
        private static readonly List<Collider> Candidates = new List<Collider>();

        /// <summary>Round all the target's colliders, for lobbed shots.</summary>
        private static Bounds _allCandidates;
        private const int MaxCandidates = 63;
        private const ulong CastAnyway = 1UL << 63;
        private static int _sceneCasts;

        /// <summary>A new target's first lines wait until the game has put its health bars up.</summary>
        private const int FramesAfterNewTarget = 2;
        private static int _reachNotBefore;

        private static int _reachNext, _reachCount;
        private static float _reachChecked = -10f, _reachTraced = -10f;
        private static double _reachMs;
        private static int _reachFrames;
        private static bool _reachDrawn;
        private static readonly HashSet<object> ReachFound = new HashSet<object>();
        private static readonly HashSet<object> ReachableParts = new HashSet<object>();
        private static System.Reflection.MethodInfo _shootAbilityGetter;
        private static int _reachLogs;

        private static Mesh _reachMesh;
        private static Material _reachMaterial;
        private static object _reachLit;
        private static readonly List<Vector3> ReachVertices = new List<Vector3>();
        private static readonly List<object> ReachVertexParts = new List<object>();
        private static readonly List<Color32> ReachColours = new List<Color32>();
        private static readonly List<int> ReachTriangles = new List<int>();

        private static void ClearReach()
        {
            _reachTarget = null;
            _reachNext = _reachCount = 0;
            _reachChecked = _reachTraced = -10f;
            _reachDrawn = false;
            _gridFacing = null;
            _edgesListed = false;
            ReachableParts.Clear();
        }

        /// <summary>
        /// Where on the target a shot can land: a grid of lines from the muzzle over the target, each cast the way the
        /// free-aim reticle's is (same layers, the shooter and unseen units ignored). Where a line meets one of the target's
        /// shapes first, the silhouette is drawn; where it meets cover or anything else first, it is not. A few lines per
        /// frame; the finished picture replaces the one drawn, then it is checked again.
        /// </summary>
        private static void TraceReachableParts(TacticalView view, UIStateShoot shoot, TacticalActorBase target)
        {
            if (_shootAbilityGetter == null)
            {
                _shootAbilityGetter = AccessTools.PropertyGetter(typeof(UIStateShoot), "_shootAbility");
            }

            ShootAbility ability = _shootAbilityGetter?.Invoke(shoot, null) as ShootAbility;
            TacticalActor shooter = ability?.TacticalActor;

            if (shooter == null)
            {
                return;
            }

            if (target != _reachTarget)
            {
                ClearReach();
                _reachTarget = target;
                _reachNotBefore = Time.frameCount + FramesAfterNewTarget;
            }

            if (Time.frameCount < _reachNotBefore)
            {
                return;
            }

            if (_reachNext >= _reachCount && !_edgesListed && !StartTrace(view, shoot, ability, shooter))
            {
                return;
            }

            PhysicsCast cast = _reachCast ?? (_reachCast = new PhysicsCast());
            Func<CastResult, bool> filter = TacticalMap.IgnoreMeAndNonVisibleActors(shooter, new Base.Entities.ActorComponent[0]);
            double budget = _reachDrawn ? RetraceMs : FirstTraceMs;
            System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();

            while (_reachNext < _reachCount && watch.Elapsed.TotalMilliseconds < budget)
            {
                Vector3 point = _gridCorner + _gridRight * (_reachNext % _gridWide) + _gridUp * (_reachNext / _gridWide);
                object part = _reachArcWeapon != null
                    ? CastArc(cast, filter, point, out Vector3 hit)
                    : CastAtTarget(cast, filter, point, _gridMasks[_reachNext], out hit);
                _gridParts[_reachNext] = part;
                _gridHits[_reachNext] = hit;

                if (part != null)
                {
                    ReachFound.Add(part);
                }

                _reachNext++;
            }

            bool done = false;

            if (_reachNext >= _reachCount)
            {
                if (!_edgesListed)
                {
                    ListEdges();
                }

                while (_edgeNext < GridEdges.Count && watch.Elapsed.TotalMilliseconds < budget)
                {
                    FindEdge(cast, filter, GridEdges[_edgeNext]);
                    _edgeNext++;
                }

                if (_edgeNext >= GridEdges.Count)
                {
                    BuildSilhouette();
                    _reachTraced = _reachChecked = Time.realtimeSinceStartup;
                    _edgesListed = false;
                    done = true;
                }
            }

            _reachMs += watch.Elapsed.TotalMilliseconds;
            _reachFrames++;

            if (!done)
            {
                return;
            }

            if (_reachLogs < 30 && (!_reachDrawn || !ReachableParts.SetEquals(ReachFound)))
            {
                _reachLogs++;
                TFTVLogger.Always($"[HitShapes] {NameOf(target)}: {_gridParts.Take(_reachCount).Count(p => p != null)} of {_reachCount} " +
                    $"{(_reachArcWeapon != null ? "arcs" : "lines")} ({_gridStep:0.00} m apart) from {_reachOrigin} land, on " +
                    $"{(ReachFound.Count == 0 ? "nothing" : string.Join(", ", ReachFound.Select(PartName)))}; {_reachMs:0.0} ms over {_reachFrames} frames, {_sceneCasts} casts through the scene");
            }

            _reachDrawn = true;
            ReachableParts.Clear();
            ReachableParts.UnionWith(ReachFound);
        }

        /// <summary>Lays a new grid over the target when it is time for one. False while the picture drawn is still good.</summary>
        private static bool StartTrace(TacticalView view, UIStateShoot shoot, ShootAbility ability, TacticalActor shooter)
        {
            float now = Time.realtimeSinceStartup;

            if (now - _reachChecked < RetraceAfter || ShapesParts.Count == 0)
            {
                return false;
            }

            // The target's hit colliders may have been posed this frame.
            Physics.SyncTransforms();

            if (!TryGetMuzzle(view, shoot, ability, shooter, out Vector3 origin) || !TryGetShapesBounds(out Bounds bounds))
            {
                return false;
            }

            _reachChecked = now;
            Weapon arcWeapon = ability.Weapon != null && ability.Weapon.GetDamagePayload()?.DamageDeliveryType == DamageDeliveryType.Parabola ? ability.Weapon : null;

            if (_reachDrawn && now - _reachTraced < RetraceUnmovedAfter && arcWeapon == _reachArcWeapon
                && (origin - _reachOrigin).sqrMagnitude < 0.0001f
                && (bounds.center - _reachBounds.center).sqrMagnitude < 0.0001f
                && (bounds.extents - _reachBounds.extents).sqrMagnitude < 0.0001f)
            {
                return false;
            }

            _reachOrigin = origin;
            _reachBounds = bounds;
            _reachArcWeapon = arcWeapon;
            _reachArcHeight = arcWeapon != null ? arcWeapon.GetDamagePayload().ParabolaHeightToLengthRatio : 0f;
            _reachNext = _reachCount = 0;
            _reachMs = 0;
            _reachFrames = 0;
            _sceneCasts = 0;
            ReachFound.Clear();

            Vector3 forward = bounds.center - origin;
            float distance = forward.magnitude;

            if (distance < 0.1f)
            {
                return false;
            }

            if (_gridFacing == null || Vector3.Angle(_gridFacing.Value * Vector3.forward, forward) > KeepFacingDegrees)
            {
                _gridFacing = Quaternion.LookRotation(forward);
            }

            Quaternion facing = _gridFacing.Value;
            Vector3 right = facing * Vector3.right, up = facing * Vector3.up;

            // Lines spread out from the muzzle, so what is nearer than the middle of the target takes up more of the grid.
            float near = 1f / (1f - Mathf.Min(0.6f, HalfAlong(bounds, forward / distance) / distance));
            float wide = HalfAlong(bounds, right) * near + 0.05f;
            float high = HalfAlong(bounds, up) * near + 0.05f;

            // In whole half-centimetres, and counted from where the target stands: bounds a little different leave the lines in place.
            _gridStep = Mathf.Max(LineSpacing, Mathf.Ceil(Mathf.Sqrt(4f * wide * high / (arcWeapon != null ? MaxArcs : MaxLines)) * 200f) / 200f);
            Vector3 middle = bounds.center - _reachTarget.Pos;
            float middleRight = Vector3.Dot(middle, right), middleUp = Vector3.Dot(middle, up);
            int firstRight = Mathf.FloorToInt((middleRight - wide) / _gridStep), firstUp = Mathf.FloorToInt((middleUp - high) / _gridStep);
            _gridWide = Mathf.CeilToInt((middleRight + wide) / _gridStep) - firstRight + 1;
            _gridHigh = Mathf.CeilToInt((middleUp + high) / _gridStep) - firstUp + 1;
            _gridRight = right * _gridStep;
            _gridUp = up * _gridStep;
            _gridCorner = _reachTarget.Pos + facing * Vector3.forward * Vector3.Dot(middle, facing * Vector3.forward) + _gridRight * firstRight + _gridUp * firstUp;
            _reachCount = _gridWide * _gridHigh;

            if (_gridParts.Length < _reachCount)
            {
                _gridParts = new object[_reachCount];
                _gridHits = new Vector3[_reachCount];
                _gridMasks = new ulong[_reachCount];
            }

            MarkCandidates(facing * Vector3.forward, right, up);
            return true;
        }

        private static void MarkCandidates(Vector3 forward, Vector3 right, Vector3 up)
        {
            Array.Clear(_gridMasks, 0, _reachCount);
            Candidates.Clear();
            _allCandidates = new Bounds();
            bool any = false;
            float depth = Vector3.Dot(_gridCorner - _reachOrigin, forward);

            foreach (KeyValuePair<Collider, object> entry in ShapesColliders)
            {
                Collider collider = entry.Key;

                if (collider == null || !collider.enabled || !collider.gameObject.activeInHierarchy)
                {
                    continue;
                }

                Bounds bounds = collider.bounds;

                // The game's own, shrunk to nothing while a mesh hit box stands in for them.
                if (bounds.size.sqrMagnitude < 0.0001f)
                {
                    continue;
                }

                if (any)
                {
                    _allCandidates.Encapsulate(bounds);
                }
                else
                {
                    _allCandidates = bounds;
                    any = true;
                }

                ulong bit = CastAnyway;

                if (Candidates.Count < MaxCandidates)
                {
                    bit = 1UL << Candidates.Count;
                    Candidates.Add(collider);
                }

                float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
                bool everywhere = depth < 0.05f;

                for (int i = 0; i < 8 && !everywhere; i++)
                {
                    Vector3 along = bounds.center + Vector3.Scale(bounds.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1)) - _reachOrigin;
                    float ahead = Vector3.Dot(along, forward);

                    // Beside or behind the muzzle there is no telling from the corners.
                    if (ahead < 0.05f)
                    {
                        everywhere = true;
                        break;
                    }

                    Vector3 onGrid = _reachOrigin + along * (depth / ahead) - _gridCorner;
                    float x = Vector3.Dot(onGrid, right) / _gridStep, y = Vector3.Dot(onGrid, up) / _gridStep;
                    minX = Mathf.Min(minX, x);
                    maxX = Mathf.Max(maxX, x);
                    minY = Mathf.Min(minY, y);
                    maxY = Mathf.Max(maxY, y);
                }

                // A line more on each side: the outline is searched for between lines, and an idle unit sways.
                int fromX = everywhere ? 0 : Mathf.Max(0, Mathf.FloorToInt(minX) - 1), toX = everywhere ? _gridWide - 1 : Mathf.Min(_gridWide - 1, Mathf.CeilToInt(maxX) + 1);
                int fromY = everywhere ? 0 : Mathf.Max(0, Mathf.FloorToInt(minY) - 1), toY = everywhere ? _gridHigh - 1 : Mathf.Min(_gridHigh - 1, Mathf.CeilToInt(maxY) + 1);

                for (int y = fromY; y <= toY; y++)
                {
                    for (int x = fromX; x <= toX; x++)
                    {
                        _gridMasks[y * _gridWide + x] |= bit;
                    }
                }
            }

            _allCandidates.Expand(0.2f);
        }

        /// <summary>The target's part the line through a point of the grid lands on: asked of the target alone, then of what is in the way.</summary>
        private static object CastAtTarget(PhysicsCast cast, Func<CastResult, bool> filter, Vector3 point, ulong mask, out Vector3 hit)
        {
            hit = Vector3.zero;

            if (mask == 0)
            {
                return null;
            }

            Vector3 along = point - _reachOrigin;
            float reach = float.PositiveInfinity;

            if ((mask & CastAnyway) == 0)
            {
                Ray ray = new Ray(_reachOrigin, along);
                float nearest = 1000f;
                bool met = false;

                for (int i = 0; mask != 0; i++, mask >>= 1)
                {
                    if ((mask & 1) != 0 && Candidates[i] != null && Candidates[i].Raycast(ray, out RaycastHit there, nearest))
                    {
                        nearest = there.distance;
                        met = true;
                    }
                }

                if (!met)
                {
                    return null;
                }

                reach = nearest + 0.01f;
            }

            _sceneCasts++;
            return CastLine(cast, filter, _reachOrigin, along, reach, out hit, out _);
        }

        /// <summary>The pairs of neighbouring lines of which one landed and the other didn't: the outline runs between them.</summary>
        private static void ListEdges()
        {
            GridEdges.Clear();
            EdgePoints.Clear();
            _edgeNext = 0;
            _edgesListed = true;

            if (_reachArcWeapon != null)
            {
                return;
            }

            for (int i = 0; i < _reachCount; i++)
            {
                if ((i + 1) % _gridWide != 0 && (_gridParts[i] != null) != (_gridParts[i + 1] != null))
                {
                    GridEdges.Add(i * 2);
                }

                if (i + _gridWide < _reachCount && (_gridParts[i] != null) != (_gridParts[i + _gridWide] != null))
                {
                    GridEdges.Add(i * 2 + 1);
                }
            }
        }

        private static Vector3 GridPoint(int index) => _gridCorner + _gridRight * (index % _gridWide) + _gridUp * (index / _gridWide);

        private static void FindEdge(PhysicsCast cast, Func<CastResult, bool> filter, int edge)
        {
            int first = edge / 2, second = first + (edge % 2 == 0 ? 1 : _gridWide);
            int landed = _gridParts[first] != null ? first : second, missed = landed == first ? second : first;
            Vector3 from = GridPoint(landed), gap = GridPoint(missed) - from;
            Vector3 surface = _gridHits[landed];
            float lands = 0f, misses = 1f;
            ulong mask = _gridMasks[first] | _gridMasks[second];

            for (int i = 0; i < EdgeHalvings; i++)
            {
                float middle = (lands + misses) / 2f;

                if (CastAtTarget(cast, filter, from + gap * middle, mask, out Vector3 hit) != null)
                {
                    lands = middle;

                    // Another surface further back (the body behind an arm) would hang a sheet between the two.
                    if ((hit - _gridHits[landed]).sqrMagnitude < 0.04f)
                    {
                        surface = hit;
                    }
                }
                else
                {
                    misses = middle;
                }
            }

            EdgePoints[edge] = AtDepthOf(surface, from + gap * ((lands + misses) / 2f));
        }

        /// <summary>The point on the line from the muzzle through <paramref name="gridPoint"/>, as far out as <paramref name="surface"/>.</summary>
        private static Vector3 AtDepthOf(Vector3 surface, Vector3 gridPoint)
        {
            Vector3 along = gridPoint - _reachOrigin;
            return _reachOrigin + along * ((surface - _reachOrigin).magnitude / Mathf.Max(0.01f, along.magnitude));
        }

        /// <summary>Where the outline crosses between a corner that landed and its neighbour in the cell: halfway if not searched for.</summary>
        private static Vector3 EdgeBetween(int corner, int next)
        {
            int landed = CellIndex[corner], other = CellIndex[next], first = Math.Min(landed, other);
            int edge = first * 2 + (Math.Abs(landed - other) == 1 ? 0 : 1);

            return CellHit[corner] != CellHit[next] && EdgePoints.TryGetValue(edge, out Vector3 found)
                ? found
                : AtDepthOf(_gridHits[landed], (GridPoint(landed) + GridPoint(other)) / 2f);
        }

        private static Vector3 NoFurtherThanHalf(int corner, int next, Vector3 edge)
        {
            Vector3 at = _gridHits[CellIndex[corner]], half = AtDepthOf(at, (GridPoint(CellIndex[corner]) + GridPoint(CellIndex[next])) / 2f);
            return (edge - at).sqrMagnitude > (half - at).sqrMagnitude ? half : edge;
        }

        private static float HalfAlong(Bounds bounds, Vector3 axis) =>
            Mathf.Abs(axis.x) * bounds.extents.x + Mathf.Abs(axis.y) * bounds.extents.y + Mathf.Abs(axis.z) * bounds.extents.z;

        private static bool TryGetShapesBounds(out Bounds bounds)
        {
            bounds = default;
            bool any = false;

            foreach (KeyValuePair<Collider, object> entry in ShapesColliders)
            {
                Collider collider = entry.Key;

                if (collider == null || !collider.enabled || !collider.gameObject.activeInHierarchy)
                {
                    continue;
                }

                if (any)
                {
                    bounds.Encapsulate(collider.bounds);
                }
                else
                {
                    bounds = collider.bounds;
                    any = true;
                }
            }

            return any;
        }

        /// <summary>The target's part the line meets first; null when it meets something else first, or nothing.</summary>
        private static object CastLine(PhysicsCast cast, Func<CastResult, bool> filter, Vector3 from, Vector3 along, float length, out Vector3 hit, out bool blocked)
        {
            hit = Vector3.zero;
            cast.Reset();
            cast.LayerMask = UnityLayers.Characters.Mask | UnityLayers.BlockingAll.value;
            cast.Ray = new Ray(from, along);

            if (!float.IsInfinity(length))
            {
                cast.MaxDistance = length;
            }

            cast.FilterPredicate = filter;
            cast.SetOrderByDistance();
            blocked = cast.Cast() && cast.Results[0].Collider != null;

            if (!blocked || !ShapesParts.TryGetValue(cast.Results[0].Collider, out object part))
            {
                return null;
            }

            hit = cast.Results[0].Point;
            return part;
        }

        private static readonly Vector3[] ArcPoints = new Vector3[ArcSegments + 1];

        /// <summary>Whether a stretch of an arc passes by the target.</summary>
        private static bool MayMeetTarget(Vector3 from, Vector3 to) =>
            _allCandidates.Contains(from) || (_allCandidates.IntersectRay(new Ray(from, to - from), out float distance) && distance <= (to - from).magnitude);

        /// <summary>The same for a lobbed shot at <paramref name="point"/>: its arc in short lines, and a little past the point.</summary>
        private static object CastArc(PhysicsCast cast, Func<CastResult, bool> filter, Vector3 point, out Vector3 hit)
        {
            // The arc the weapon's own (private) CreateParabolicTrajectory makes.
            Base.Utils.Maths.ParabolicTrajectory arc = new Base.Utils.Maths.ParabolicTrajectory(_reachOrigin, point, _reachArcHeight, 1f);
            Vector3 from = _reachOrigin;
            hit = Vector3.zero;
            bool near = false;
            ArcPoints[0] = from;

            for (int i = 1; i <= ArcSegments; i++)
            {
                arc.Sample(arc.Length * 1.1f * i / ArcSegments, out ArcPoints[i], out _);
                near |= MayMeetTarget(ArcPoints[i - 1], ArcPoints[i]);
            }

            // Never comes near the target: whatever is in its way doesn't matter.
            if (!near)
            {
                return null;
            }

            for (int i = 1; i <= ArcSegments; i++)
            {
                Vector3 to = ArcPoints[i];
                Vector3 along = to - from;
                float length = along.magnitude;

                if (length > 0.001f)
                {
                    _sceneCasts++;
                    object part = CastLine(cast, filter, from, along, length, out hit, out bool blocked);

                    if (blocked)
                    {
                        return part;
                    }
                }

                from = to;
            }

            return null;
        }

        private static string PartName(object part) => part is TacticalItem item ? item.ItemDef?.name ?? "?" : "body";

        /// <summary>Where the shot starts: free aim's camera sits on the shot's line, before it the game's own shot origin.</summary>
        private static bool TryGetMuzzle(TacticalView view, UIStateShoot shoot, ShootAbility ability, TacticalActor shooter, out Vector3 muzzle)
        {
            muzzle = Vector3.zero;

            if (shoot is UIStateFreeCam)
            {
                Camera camera = view.CameraDirector?.Camera;

                // On the way to the soldier's eye the camera is nowhere near the shot's line; the picture so far stays up.
                if (camera == null || view.CameraDirector.Blending)
                {
                    return false;
                }

                muzzle = camera.transform.position;
                return true;
            }

            TacticalAbilityTarget aim = shoot.AbilityTarget;

            if (aim == null || ability.Weapon == null || shooter.TacticalPerception == null)
            {
                return false;
            }

            // The invalid position is not a number.
            Vector3 from = float.IsNaN(aim.ShootFromPos.x) || float.IsInfinity(aim.ShootFromPos.x) ? shooter.Pos : aim.ShootFromPos;
            muzzle = shooter.TacticalPerception.GetShotOrigin(ability.Weapon, from, aim, null, 0);
            return !float.IsNaN(muzzle.x) && !float.IsInfinity(muzzle.x);
        }

        // ---------------------------------------------------------------- the silhouette

        private static readonly Vector2Int[] CellCorners = { new Vector2Int(0, 0), new Vector2Int(1, 0), new Vector2Int(1, 1), new Vector2Int(0, 1) };
        private static readonly bool[] CellHit = new bool[4];
        private static readonly int[] CellIndex = new int[4];

        /// <summary>
        /// The surface the lines met, as a mesh: each cell of the grid filled between the corners that landed, out to where
        /// the outline was found (<see cref="FindEdge"/>). Where neighbouring lines land far apart in depth (an arm in front of the body)
        /// each corner gets its own flat piece, so from the side no sheet hangs between the two.
        /// </summary>
        private static void BuildSilhouette()
        {
            ReachVertices.Clear();
            ReachVertexParts.Clear();
            ReachTriangles.Clear();
            float apart = Mathf.Max(0.2f, _gridStep * 5f);

            for (int y = 0; y < _gridHigh - 1; y++)
            {
                for (int x = 0; x < _gridWide - 1; x++)
                {
                    int hits = 0;

                    for (int k = 0; k < 4; k++)
                    {
                        CellIndex[k] = (y + CellCorners[k].y) * _gridWide + x + CellCorners[k].x;
                        CellHit[k] = _gridParts[CellIndex[k]] != null;
                        hits += CellHit[k] ? 1 : 0;
                    }

                    if (hits == 0)
                    {
                        continue;
                    }

                    bool oneSurface = true;

                    for (int a = 0; a < 3 && oneSurface; a++)
                    {
                        for (int b = a + 1; b < 4 && oneSurface; b++)
                        {
                            oneSurface = !CellHit[a] || !CellHit[b]
                                || (_gridHits[CellIndex[a]] - _gridHits[CellIndex[b]]).sqrMagnitude <= apart * apart;
                        }
                    }

                    if (oneSurface)
                    {
                        int first = ReachVertices.Count;

                        for (int k = 0; k < 4; k++)
                        {
                            int next = (k + 1) % 4;

                            if (CellHit[k])
                            {
                                AddVertex(k, _gridHits[CellIndex[k]]);
                            }

                            if (CellHit[k] != CellHit[next])
                            {
                                int from = CellHit[k] ? k : next;
                                AddVertex(from, EdgeBetween(from, from == k ? next : k));
                            }
                        }

                        AddFan(first);
                        continue;
                    }

                    for (int k = 0; k < 4; k++)
                    {
                        if (CellHit[k])
                        {
                            int first = ReachVertices.Count;
                            Vector3 at = _gridHits[CellIndex[k]], oneSide = EdgeBetween(k, (k + 1) % 4), otherSide = EdgeBetween(k, (k + 3) % 4);
                            AddVertex(k, at);
                            AddVertex(k, oneSide);
                            // Never past the middle of the cell, or it overlaps the opposite corner's piece and shows brighter.
                            AddVertex(k, NoFurtherThanHalf(k, (k + 1) % 4, oneSide) + NoFurtherThanHalf(k, (k + 3) % 4, otherSide) - at);
                            AddVertex(k, otherSide);
                            AddFan(first);
                        }
                    }
                }
            }

            if (_reachMesh == null)
            {
                _reachMesh = new Mesh { hideFlags = HideFlags.HideAndDontSave, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
                _reachMesh.MarkDynamic();
            }

            _reachMesh.Clear();
            _reachMesh.SetVertices(ReachVertices);
            _reachMesh.SetTriangles(ReachTriangles, 0);
            ColourSilhouette(_reachLit);
        }

        /// <summary>A point of the mesh, coloured as the part the corner's line landed on.</summary>
        private static void AddVertex(int corner, Vector3 point)
        {
            ReachVertices.Add(point);
            ReachVertexParts.Add(_gridParts[CellIndex[corner]]);
        }

        private static void AddFan(int first)
        {
            for (int i = first + 1; i < ReachVertices.Count - 1; i++)
            {
                ReachTriangles.Add(first);
                ReachTriangles.Add(i);
                ReachTriangles.Add(i + 1);
            }
        }

        /// <summary>One tone, brighter on the part under the free-aim reticle.</summary>
        private static readonly Color ReachTone = new Color(0.5f, 0.85f, 1f, 0.38f), LitTone = new Color(0.65f, 0.92f, 1f, 0.62f);

        private static void ColourSilhouette(object lit)
        {
            // The renderer converts a material's colour to linear space, but not a vertex's.
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            Color32 plain = linear ? ReachTone.linear : ReachTone, bright = linear ? LitTone.linear : LitTone;
            object lastPart = null;
            bool lastLit = false;
            _reachLit = lit;
            ReachColours.Clear();

            foreach (object part in ReachVertexParts)
            {
                if (!ReferenceEquals(part, lastPart))
                {
                    lastPart = part;
                    lastLit = lit != null && SamePart(part, lit);
                }

                ReachColours.Add(lastLit ? bright : plain);
            }

            _reachMesh.SetColors(ReachColours);
        }

        private static void DrawSilhouette(IDamageReceiver picked)
        {
            if (!_reachDrawn || _reachMesh == null || ReachVertices.Count == 0)
            {
                return;
            }

            if (!ReferenceEquals(picked, _reachLit))
            {
                ColourSilhouette(picked);
            }

            if (_reachMaterial == null)
            {
                Shader shader = Shader.Find("Hidden/Internal-Colored");

                if (shader == null)
                {
                    return;
                }

                _reachMaterial = PropColliderOverlay.MakeMaterial(shader, Color.white, UnityEngine.Rendering.CompareFunction.Always);
            }

            Graphics.DrawMesh(_reachMesh, Matrix4x4.identity, _reachMaterial, 0, null, 0, null, false, false);
        }

        /// <summary>The target's hit colliders, each with the part it damages (a TacticalItem, or the unit itself).</summary>
        private static void CollectHitShapes(TacticalActorBase target)
        {
            bool fresh = target != _shapesTarget;
            _shapesTarget = target;
            _shapesCollected = Time.realtimeSinceStartup;
            ShapesColliders.Clear();

            Dictionary<Collider, TacticalItem> pieceItems = new Dictionary<Collider, TacticalItem>();

            if (target is TacticalActor actor && Hitboxes.TryGetValue(actor, out Hitbox hitbox))
            {
                foreach (Piece piece in hitbox.Pieces.Where(p => p.Collider != null))
                {
                    pieceItems[piece.Collider] = piece.Item;
                }
            }

            int boxes = 0, game = 0;

            foreach (Collider collider in target.GetComponentsInChildren<Collider>(true))
            {
                if (collider == null || collider.isTrigger || ((1 << collider.gameObject.layer) & CharactersLayer) == 0)
                {
                    continue;
                }

                if (collider.GetComponent<Marker>() != null)
                {
                    if (pieceItems.TryGetValue(collider, out TacticalItem item))
                    {
                        ShapesColliders.Add(new KeyValuePair<Collider, object>(collider, (object)item ?? target));
                        boxes++;
                    }

                    continue;
                }

                DamageProxy proxy = collider.GetComponent<DamageProxy>() ?? collider.GetComponentInParent<DamageProxy>();

                if (proxy == null || proxy.Agent == null)
                {
                    continue;
                }

                ShapesColliders.Add(new KeyValuePair<Collider, object>(collider, proxy.Agent is TacticalItem agentItem ? (object)agentItem : target));
                game++;
            }

            ShapesParts.Clear();

            foreach (KeyValuePair<Collider, object> entry in ShapesColliders)
            {
                ShapesParts[entry.Key] = entry.Value;
            }

            if (fresh)
            {
                TFTVLogger.Always($"[HitShapes] {NameOf(target)}: {boxes} mesh hit boxes, {game} game colliders " +
                    $"({ShapesColliders.Count(e => e.Key.enabled && e.Key.gameObject.activeInHierarchy)} in use now)");
            }
        }

        /// <summary>The same body part: the same item, or two non-equipment items (armour and the body part under it) in one slot.</summary>
        private static bool SamePart(object a, object b)
        {
            if (ReferenceEquals(a, b))
            {
                return true;
            }

            if (a is TacticalItem ia && b is TacticalItem ib && !(ia is Equipment) && !(ib is Equipment))
            {
                ItemSlot sa = ia.ParentItemSlot, sb = ib.ParentItemSlot;
                return sa != null && sa == sb;
            }

            return false;
        }

        // ---------------------------------------------------------------- button

        private static void ShowHitShapesButton(TacticalView view, bool show)
        {
            if (!show)
            {
                if (_hitShapesButton != null && _hitShapesButton.activeSelf)
                {
                    _hitShapesButton.SetActive(false);
                }

                return;
            }

            UIModuleAbilities abilities = view?.TacticalModules?.AbilitiesModule;

            if (abilities == null || !abilities.gameObject.activeInHierarchy)
            {
                ShowHitShapesButton(view, false);
                return;
            }

            if (_hitShapesButton == null && !BuildHitShapesButton(view, abilities))
            {
                return;
            }

            RefreshHitShapesButton();

            // The header may still be coming up (or, on a gamepad, not be used at all).
            bool placed = PlaceInAbilityHeader(view);

            if (_hitShapesButton.activeSelf != placed)
            {
                _hitShapesButton.SetActive(placed);
            }
        }

        private static bool BuildHitShapesButton(TacticalView view, UIModuleAbilities abilities)
        {
            Canvas canvas = abilities.GetComponentInParent<Canvas>()?.rootCanvas;

            if (canvas == null)
            {
                return false;
            }

            // A copy of the Free Aim button: the same art, font, hover and press animation (as IncidentCancelButton does).
            UIModuleAbilityConfirmationButton module = view.TacticalModules.AbilityConfirmationButtonModule;
            PhoenixGeneralButton source = module != null ? module.AlternateAbilityButtonPC : null;

            if (source == null)
            {
                return false;
            }

            PhoenixGeneralButton button = UnityEngine.Object.Instantiate(source, canvas.transform, false);
            _hitShapesButton = button.gameObject;
            _hitShapesButton.name = "TFTV_HitShapesButton";
            _hitShapesButton.SetActive(true);
            _hitShapesCanvas = canvas.transform;
            RectTransform rect = (RectTransform)_hitShapesButton.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(1f, 0f);
            rect.localScale = Vector3.one;

            // Sized from here, not by the button's own row layout.
            foreach (LayoutGroup group in _hitShapesButton.GetComponents<LayoutGroup>())
            {
                group.enabled = false;
            }

            foreach (ContentSizeFitter fitter in _hitShapesButton.GetComponentsInChildren<ContentSizeFitter>(true))
            {
                fitter.enabled = false;
            }

            Transform sourceLabel = module.AlternateButtonTextComponentPC != null ? module.AlternateButtonTextComponentPC.transform : null;
            Text[] texts = _hitShapesButton.GetComponentsInChildren<Text>(true);
            _hitShapesLabel = texts.FirstOrDefault(x => sourceLabel != null && x.name == sourceLabel.name) ?? texts.FirstOrDefault();

            if (_hitShapesLabel == null)
            {
                UnityEngine.Object.Destroy(_hitShapesButton);
                _hitShapesButton = null;
                return false;
            }

            RectTransform labelRect = _hitShapesLabel.rectTransform;
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.pivot = new Vector2(0.5f, 0.5f);
            labelRect.offsetMin = labelRect.offsetMax = Vector2.zero;
            _hitShapesLabel.alignment = TextAnchor.MiddleCenter;
            _hitShapesLabel.resizeTextForBestFit = false;
            _hitShapesLabel.horizontalOverflow = HorizontalWrapMode.Overflow;
            _hitShapesLabel.verticalOverflow = VerticalWrapMode.Overflow;

            // Lit while the shapes are shown; the button's own animation only knows hover and press.
            GameObject tint = new GameObject("TFTV_On", typeof(RectTransform));
            tint.transform.SetParent(_hitShapesButton.transform, false);
            tint.transform.SetSiblingIndex(_hitShapesLabel.transform.parent == _hitShapesButton.transform ? _hitShapesLabel.transform.GetSiblingIndex() : 0);
            RectTransform tintRect = (RectTransform)tint.transform;
            tintRect.anchorMin = Vector2.zero;
            tintRect.anchorMax = Vector2.one;
            tintRect.offsetMin = tintRect.offsetMax = Vector2.zero;
            _hitShapesOnTint = tint.AddComponent<Image>();
            _hitShapesOnTint.color = new Color(0.5f, 0.85f, 1f, 0.3f);
            _hitShapesOnTint.raycastTarget = false;

            // Delegates are not copied by Instantiate, so the copy arrives with no listeners.
            button.TabbingControl = null;
            button.enabled = true;

            if (button.BaseButton != null)
            {
                button.BaseButton.onClick = new Button.ButtonClickedEvent();
            }

            button.PointerClicked += () =>
            {
                try
                {
                    NextAimViewStage("button");
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            };
            button.SetEnabled(true);
            button.SetInteractable(true);

            // The Free Aim button may carry a tooltip of its own.
            foreach (UITooltipText old in _hitShapesButton.GetComponentsInChildren<UITooltipText>(true))
            {
                old.enabled = false;
            }

            _hitShapesTip = _hitShapesButton.AddComponent<UITooltipText>();
            _hitShapesTip.Position = UITooltip.Position.Top;
            _hitShapesTip.enabled = true;

            _hitShapesKeyShown = null;
            _aimViewStageShown = -1;
            TFTVLogger.Always($"[HitShapes] button copied from {source.name}, font {_hitShapesLabel.font?.name} {_hitShapesLabel.fontSize}, on canvas {canvas.name} (scale {canvas.transform.lossyScale.x:0.###})");
            return true;
        }

        private static void RefreshHitShapesButton()
        {
            string key = "";

            try
            {
                // GetDisplayStringForAction leaves out hidden-override chords, which the mod's are.
                key = HitShapesKeyName(HitShapesActionReady() ? _hitShapesInput.GetActiveAction(HitShapesActionName) : HitShapesAction()).ToUpperInvariant();
            }
            catch (Exception)
            {
                key = "";
            }

            if (key == _hitShapesKeyShown && _aimViewStageShown == _aimViewStage && _hitShapesHoldShown == _hitShapesHoldMode)
            {
                return;
            }

            _hitShapesKeyShown = key;
            _aimViewStageShown = _aimViewStage;
            _hitShapesHoldShown = _hitShapesHoldMode;

            string label = Localized(HitShapesButtonKey, "HIT SHAPES");
            _hitShapesLabel.text = string.IsNullOrEmpty(key) ? label : $"{label} [{key}]";
            _hitShapesOnTint.enabled = _aimViewStage > 0;
            _hitShapesOnTint.color = _aimViewStage == 1 ? new Color(1f, 0.12f, 0.08f, 0.35f) : new Color(0.5f, 0.85f, 1f, 0.3f);

            string tip = _hitShapesHoldMode
                ? Localized(HitShapesTooltipHoldKey, "<b>HIT SHAPES</b> (key: {0})\nEnemies you have no line of fire to are shown in red, and where a shot can land on the target in blue.")
                : Localized(HitShapesTooltipKey, "<b>HIT SHAPES</b> (key: {0})\n1st press: enemies you have no line of fire to are shown in red.\n" +
                    "2nd press: also shows in blue where a shot can land on the target.\n3rd press: off.");
            string keyText = string.IsNullOrEmpty(key) ? "-" : _hitShapesHoldMode ? Localized(HitShapesHoldKey, "hold {0}").Replace("{0}", key) : key;
            _hitShapesTip.TipText = tip.Replace("{0}", keyText);
            _hitShapesTip.UpdateText(_hitShapesTip.TipText);
        }

        private static string Localized(string key, string fallback)
        {
            string text = new LocalizedTextBind(key).Localize();
            return string.IsNullOrEmpty(text) || text == key ? fallback : text;
        }

        private static RectTransform _abilityPanel;
        private static RectTransform _abilityHeader;
        private static Transform _hitShapesCanvas;

        /// <summary>
        /// At the right end of the header of the ability panel (the "FIRE WEAPON" bar over Shoot / Free aim), as a child of
        /// the panel outside its layout, so it moves and hides with it. False when that panel is not up (free aim).
        /// </summary>
        private static bool PlaceInAbilityHeader(TacticalView view)
        {
            if (_abilityPanel == null || _abilityHeader == null)
            {
                Component module = view.TacticalModules.AbilityConfirmationButtonModule;
                RectTransform[] rects = module != null ? module.GetComponentsInChildren<RectTransform>(true) : new RectTransform[0];
                _abilityPanel = rects.FirstOrDefault(r => r.name == "Description_Panel");
                _abilityHeader = rects.FirstOrDefault(r => r.name == "AbilityHeader");
            }

            RectTransform rect = (RectTransform)_hitShapesButton.transform;

            if (_abilityPanel == null || _abilityHeader == null || !_abilityHeader.gameObject.activeInHierarchy)
            {
                if (rect.parent != _hitShapesCanvas && _hitShapesCanvas != null)
                {
                    rect.SetParent(_hitShapesCanvas, false);
                    rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
                    rect.pivot = new Vector2(1f, 0f);
                }

                return false;
            }

            if (rect.parent != _abilityPanel)
            {
                rect.SetParent(_abilityPanel, false);
                LayoutElement layout = _hitShapesButton.GetComponent<LayoutElement>() ?? _hitShapesButton.AddComponent<LayoutElement>();
                layout.ignoreLayout = true;
                rect.anchorMin = rect.anchorMax = new Vector2(1f, 1f);
                rect.pivot = new Vector2(1f, 0.5f);
            }

            Vector3[] corners = new Vector3[4];
            _abilityHeader.GetWorldCorners(corners);
            Vector3 top = _abilityPanel.InverseTransformPoint(corners[1]);
            Vector3 bottom = _abilityPanel.InverseTransformPoint(corners[0]);
            float headerHeight = Mathf.Abs(top.y - bottom.y);
            float middle = (top.y + bottom.y) / 2f - _abilityPanel.rect.yMax;

            float height = Mathf.Clamp(headerHeight * 0.8f, 30f, 90f);
            _hitShapesLabel.fontSize = Mathf.RoundToInt(height * 0.45f);
            rect.sizeDelta = new Vector2(_hitShapesLabel.preferredWidth + height * 0.8f, height);
            rect.anchoredPosition = new Vector2(-height * 0.2f, middle);

            if (_hitShapesPlaceLogs < 3)
            {
                _hitShapesPlaceLogs++;
                TFTVLogger.Always($"[HitShapes] button in the ability header at {rect.anchoredPosition}, size {rect.sizeDelta} " +
                    $"(panel {_abilityPanel.rect.size}, header {headerHeight:0})");
            }

            return true;
        }
    }
}
