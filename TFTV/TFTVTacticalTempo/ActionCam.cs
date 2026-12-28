using Base.Core;
using Base.Cameras;
using Base.Utils.Maths;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.Weapons;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.View;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace TFTV.TFTVTacticalTempo
{
    /// <summary>
    /// The action camera:
    ///  - Move: a third-person shot behind a moving soldier.
    ///  - Bullet: rides one bullet of a shot to the target in slow motion.
    ///  - Cinematic: swings round the shooter in slow motion, rides the first bullet at speed, then circles the
    ///    target in slow motion as the shot hits or misses.
    ///
    /// It never takes the game camera over. The main camera's pose is replaced in Camera.onPreCull, after every
    /// LateUpdate (Cinemachine included) and right before the frame is culled and drawn, and put back in
    /// Camera.onPostRender. Everything the game computes from its camera (cursor picking, damping, the planar
    /// camera's own state) keeps seeing the normal tactical view, and the frame keeps the game's post-processing,
    /// fog and lighting. The moment the shot ends the next frame simply draws the normal view again.
    ///
    /// Slow motion uses Time.timeScale: Base.Core.Timing's root delta is the scaled Time.deltaTime, and the game
    /// itself never sets timeScale, so projectiles, animations and particles all slow together. Projectiles step
    /// once per fixed update (ProjectileLogic.ProjectileFlight yields NextFixed, advancing Speed x FixedDelta, and
    /// the root FixedDelta is Time.fixedDeltaTime), so Time.fixedDeltaTime is scaled with timeScale: otherwise the
    /// fixed steps, and the bullet, would only move every few tenths of a second in slow motion.
    /// </summary>
    internal static class ActionCam
    {
        private enum Shot { None, Move, Bullet, Cinematic }

        private enum Phase { Shooter, Flight, Impact }

        private const float MoveShotTimeoutSeconds = 25f;
        private const float MoveShotTailSeconds = 0.4f;
        private const float BulletShotTimeoutSeconds = 8f;
        private const float MinTimeScale = 0.03f;
        private const float ShotRecordLifetimeSeconds = 20f;

        // Cinematic timing, in real seconds.
        private const float CinePanSeconds = 1.8f;
        private const float CineShooterTimeScale = 0.2f;
        private const float CineShooterSpeedUpSeconds = 0.6f;
        private const float CineShooterTimeoutSeconds = 8f;
        private const float CineFlightSeconds = 0.6f;
        private const float CineImpactSeconds = 2.6f;
        private const float CineImpactTimeScale = 0.12f;
        private const float CineImpactRampSeconds = 0.8f;
        private const float CineOrbitDegrees = 80f;
        private const float CineTimeoutSeconds = 18f;

        /// <summary>
        /// The cinematic shot is switched off after the first playtests (the swing round the shooter felt off);
        /// its code stays for a later pass. The bullet camera is the focus for now.
        /// </summary>
        private const bool CinematicEnabled = false;
        private const float CinematicChancePercent = 12f;

        // Bullet shot: the camera cuts in once the bullet is clear of the shooter, and the impact plays at a
        // readable slow motion before time speeds back up.
        private const float BulletCutInDistance = 1.6f;
        private const float BulletImpactTimeScale = 0.15f;
        private const float BulletImpactHoldSeconds = 0.35f;
        private const float BulletImpactRampSeconds = 0.6f;

        // Bullet shot, reworked 2026-11-28 after research on kill cams and cinematic cameras (Sniper Elite's build-up
        // to the impact, film framing rules, slow-motion and impact-punch practice):
        //  - lead-in: a moment over the shooter's shoulder as the shot leaves, instead of a hard cut to the bullet's tail;
        //  - launch: the camera glides from the shoulder to behind the bullet;
        //  - chase: further back and above, aimed between the bullet and the target so both are on screen, the target
        //    gaining weight as the bullet closes in;
        //  - speed: quicker through the middle of the flight, slowing over the last part to a near-freeze at contact;
        //  - impact: a short hold, then time eases back; a small camera punch on a hit, a stronger one on a kill.
        private const float BulletLeadInSeconds = 0.45f;
        private const float BulletLeadInMaxTimeScale = 0.12f;

        /// <summary>The bullet should travel at most this far while the camera is still on the shooter.</summary>
        private const float BulletLeadInTravel = 1.5f;
        private const float BulletLaunchSeconds = 0.3f;

        /// <summary>Cruise is this much faster than a constant speed spreading the flight over BulletCamFlightSeconds.</summary>
        private const float BulletCruiseFactor = 1.6f;

        /// <summary>Fraction of the followed flight where the slow-down to the impact begins.</summary>
        private const float BulletApproachStart = 0.6f;
        private const float BulletContactTimeScale = 0.06f;
        private const float BulletChaseBack = 2.4f;
        private const float BulletChaseUp = 0.55f;
        private const float BulletChaseSide = 0.55f;
        private const float PunchDegrees = 1.6f;
        private const float PunchDecaySeconds = 0.35f;

        private static Shot _shot;

        /// <summary>A move or bullet shot is on screen.</summary>
        internal static bool Busy => _shot != Shot.None;
        private static Camera _camera;
        private static bool _hooked;

        private static bool _overrideApplied;
        private static Vector3 _gamePos;
        private static Quaternion _gameRot;
        private static float _gameFov;

        private static bool _poseReady;
        private static Vector3 _camPos;
        private static Quaternion _camRot;
        private static Vector3 _camVelocity;
        private static float _lastPoseTime;
        private static float _startedAt;
        private static float _endAt = -1f;

        // Move shot
        private static TacticalActor _mover;
        private static TacticalAbility _moveAbility;
        private static float _moverScale = 1f;
        private static Vector3 _moveDestination;
        private static Vector3 _lastMoverPos;
        private static Vector3 _travelDir;
        private static bool _moveYawReady;
        private static float _moveYaw;
        private static float _moveYawVelocity;
        private static float _moveYawOffset;

        /// <summary>
        /// Move shot: the camera turns at most this fast. Steering by the body's facing swung it a quarter turn at every
        /// corner of the path, and round from the tactical view to behind the soldier at the start (playtest 2026-11-25).
        /// </summary>
        private const float MoveCamMaxYawSpeed = 55f;
        private const float MoveCamYawSmoothSeconds = 0.7f;

        /// <summary>Seconds over which the direction of travel is averaged; a path's zig-zags don't turn the camera.</summary>
        private const float MoveCamTravelSmoothSeconds = 0.6f;

        /// <summary>
        /// When travel runs more than this far from where the player was looking, the shot is taken from a three-quarter
        /// side angle (<see cref="MoveCamSideAngle"/>) on the near side instead of from straight behind.
        /// </summary>
        private const float MoveCamBehindLimit = 100f;
        private const float MoveCamSideAngle = 65f;

        /// <summary>
        /// Bullet shot: shorter flights aren't followed. Point-blank shots (2-5 m) were a cut in and straight back out at
        /// the slowest time scale (playtest 2026-11-25).
        /// </summary>
        private const float BulletMinDistance = 8f;

        /// <summary>Which side of the bullet the camera rides: the side the game camera was on, so the cut keeps screen direction.</summary>
        private static float _bulletSide = 1f;

        // A followed bullet (bullet shot and the cinematic's flight)
        private static Projectile _bullet;
        private static ProjectileLogic _logic;
        private static Trajectory _trajectory;
        private static float _trackedDistance;
        private static float _renderDistance;
        private static float _interestDistance;
        private static Vector3 _bulletDir;
        private static Vector3 _focusPoint;
        private static bool _landed;
        private static float _landedAt;
        private static float _slowScale = 1f;

        // Bullet shot (reworked)
        private static TacticalActor _bulletShooter;
        private static TacticalActorBase _bulletTarget;
        private static bool _bulletHitsTarget;
        private static float _cruiseScale = 1f;
        private static float _leadInScale = BulletLeadInMaxTimeScale;
        private static bool _leadInReady;
        private static Vector3 _leadInPos;
        private static Quaternion _leadInRot = Quaternion.identity;
        private static float _launchedAt = -1f;
        private static float _trauma;
        private static bool _killPunched;
        private static Quaternion _shake = Quaternion.identity;

        // Clear views (step 3 of the 2026-11-28 rework): each camera spot is tested against level geometry before use;
        // blocked spots give way to alternatives, and a shot with no clear spot at its start isn't played.
        /// <summary>A spot the camera has to be pulled in to less than this share of its wanted distance counts as blocked.</summary>
        private const float MinClearShare = 0.7f;
        private const float CameraRadius = 0.2f;
        /// <summary>A move shot hands back once its view has been blocked this long.</summary>
        private const float MoveBlockedSeconds = 0.4f;
        /// <summary>Chase side: 1 = the planned side, 0 = straight behind the bullet, -1 = the other side.</summary>
        private static float _chaseSideFactor = 1f;
        private static Vector3 _impactOffset;
        private static bool _impactOffsetReady;
        private static int _moveLevel;
        private static float _moveBlockedSince = -1f;

        // Cinematic
        private static Phase _phase;
        private static float _phaseStartedAt;
        private static TacticalActor _shooter;
        private static TacticalActorBase _target;
        private static TacticalAbility _cineAbility;
        private static Vector3 _shooterChest;
        private static Vector3 _aimDir;
        private static float _shooterScale = 1f;
        private static Vector3 _targetCentre;
        private static float _targetScale = 1f;
        private static Vector3 _orbitCentre;
        private static Vector3 _orbitLook;
        private static float _orbitAngle;
        private static float _orbitRadius;
        private static float _orbitHeight;
        private static float _orbitDirection = 1f;

        // Time
        private static float _savedTimeScale = 1f;
        private static float _savedFixedDeltaTime = 0.02f;
        private static bool _timeScaleChanged;

        private static readonly List<Canvas> HiddenCanvases = new List<Canvas>();

        private sealed class ShotRecord
        {
            internal TacticalActorBase Target;
            internal bool Eligible;
            internal float Roll;
            internal float Expires;
        }

        // When shots play (step 2 of the 2026-11-28 rework): key moments first, ordinary ones by chance, and never more
        // than ActionCamPerTurn per side's turn or sooner than ActionCamCooldownSeconds after the last one. Players of
        // XCOM 2 and Fallout found frequent, random action cams repetitive; a cinematic is worth more when it's rare
        // and lands on something that matters.
        private const float KeyShotRange = 20f;
        private const float KeyShotHealthFraction = 0.35f;
        private const float KeyMoveDistance = 12f;

        /// <summary>The move shot shows the start of the move, then hands back to the tactical view.</summary>
        private const float MoveShotMaxSeconds = 2.5f;
        private const float MoveCamThreeQuarterAngle = 35f;

        private static string _budgetKey = "";
        private static int _shotsThisTurn;
        private static float _lastEndedAt = -999f;

        private static readonly Dictionary<TacticalAbility, ShotRecord> Shots = new Dictionary<TacticalAbility, ShotRecord>();

        internal static bool Playing => _shot != Shot.None;

        internal static void Hook()
        {
            if (_hooked)
            {
                return;
            }

            Camera.onPreCull += OnPreCull;
            Camera.onPostRender += OnPostRender;
            _hooked = true;
        }

        internal static void Unhook()
        {
            Stop("unhook");
            if (!_hooked)
            {
                return;
            }

            Camera.onPreCull -= OnPreCull;
            Camera.onPostRender -= OnPostRender;
            _hooked = false;
        }

        // ------------------------------------------------------------------ move shot

        /// <summary>
        /// Rolls for the follow camera on a plain player move. When it starts, the caller lets vanilla handle the
        /// order, so the view waits for this move like an unmodded one and no clicks land behind the shot.
        /// </summary>
        internal static bool TryStartMoveShot(TacticalView view, TacticalActor actor, TacticalAbility ability, TacticalAbilityTarget target)
        {
            TacticalTempoSettings settings = TacticalTempoMain.Settings;
            if (settings == null || !settings.MoveCam || _shot != Shot.None || actor == null || target == null)
            {
                return false;
            }

            Vector3 from = actor.Pos;
            Vector3 to = target.PositionToApply;
            from.y = 0f;
            to.y = 0f;
            float distance = Vector3.Distance(from, to);
            if (distance < settings.MoveCamMinDistance)
            {
                return false;
            }

            // Key moves (a dash, or a long move) qualify; others only on the chance roll.
            string abilityName = ability?.TacticalAbilityDef?.name ?? "";
            string keyReason = abilityName.IndexOf("Dash", StringComparison.OrdinalIgnoreCase) >= 0 ? "dash"
                : distance >= KeyMoveDistance ? "long move (" + distance.ToString("0") + " m)" : null;
            if (keyReason == null && Roll() >= settings.MoveCamChancePercent)
            {
                return false;
            }

            if (!BudgetAllows(view != null ? view.TacticalLevel : null, out string budget))
            {
                Log.Debug("move shot skipped: " + budget);
                return false;
            }

            if (!MoveStartClear(actor, to - from))
            {
                Log.Debug("move shot skipped: no clear camera spot behind " + ConcurrentMoves.Name(actor));
                return false;
            }

            if (!AcquireCamera(view))
            {
                return false;
            }

            Log.Debug("move shot chosen: " + (keyReason ?? "ordinary move, chance roll"));

            _mover = actor;
            _moveAbility = ability;
            _moverScale = HeightScale(actor);
            _moveDestination = target.PositionToApply;
            _lastMoverPos = actor.Pos;
            _travelDir = to - from;
            _travelDir = _travelDir.sqrMagnitude > 1e-4f ? _travelDir.normalized : FlatForward(actor.transform);
            _moveYawReady = false;
            _moveYawVelocity = 0f;
            _moveYawOffset = 0f;
            _moveLevel = 0;
            _moveBlockedSince = -1f;
            Begin(Shot.Move);
            Log.Debug("move shot: " + ConcurrentMoves.Name(actor) + ", " + distance.ToString("0.0") + " m");
            return true;
        }

        private static bool MovePose(float dt)
        {
            if (_mover == null)
            {
                return false;
            }

            Vector3 feet = _mover.transform.position;

            // Direction of travel, averaged: the body's facing turns sharply at every corner and during the start and
            // stop animations, and a camera hung off it orbited the soldier.
            Vector3 step = feet - _lastMoverPos;
            step.y = 0f;
            _lastMoverPos = feet;
            if (step.sqrMagnitude > 1e-6f && dt > 0f)
            {
                _travelDir = Vector3.Lerp(_travelDir, step.normalized, 1f - Mathf.Exp(-dt / MoveCamTravelSmoothSeconds));
            }

            // Lean toward the destination too, so a path that weaves round obstacles doesn't weave the camera.
            Vector3 toDestination = _moveDestination - feet;
            toDestination.y = 0f;
            Vector3 heading = _travelDir;
            if (toDestination.sqrMagnitude > 2.25f)
            {
                heading += toDestination.normalized * 0.6f;
            }

            heading.y = 0f;
            if (heading.sqrMagnitude < 1e-4f)
            {
                heading = FlatForward(_mover.transform);
            }

            heading.Normalize();
            float travelYaw = Mathf.Atan2(heading.x, heading.z) * Mathf.Rad2Deg;

            if (!_moveYawReady)
            {
                // Start from where the player was looking and turn from there, never more than a three-quarter turn.
                Vector3 look = _camRot * Vector3.forward;
                _moveYaw = Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg;
                float off = Mathf.DeltaAngle(_moveYaw, travelYaw);
                // A three-quarter view on the player's side of the path, as close to their view as it allows; a side
                // view when the move heads back toward the camera.
                _moveYawOffset = Mathf.Abs(off) > MoveCamBehindLimit
                    ? (off > 0f ? -MoveCamSideAngle : MoveCamSideAngle)
                    : Mathf.Clamp(-off, -MoveCamThreeQuarterAngle, MoveCamThreeQuarterAngle);
                _moveYawReady = true;
            }

            _moveYaw = Mathf.SmoothDampAngle(_moveYaw, travelYaw + _moveYawOffset, ref _moveYawVelocity, MoveCamYawSmoothSeconds, MoveCamMaxYawSpeed, dt);

            Vector3 forward = Quaternion.Euler(0f, _moveYaw, 0f) * Vector3.forward;
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            float s = _moverScale;

            Vector3 pivot = feet + Vector3.up * (1.5f * s);
            Vector3 desired = Vector3.zero;
            bool clear = false;

            // Behind and above the soldier; when walls or a ceiling crowd that spot, climb to a higher, closer one. The
            // level only goes up during a shot, so the camera doesn't bob between them.
            for (int level = _moveLevel; level < MoveSpotLevels; level++)
            {
                if (ClearSpot(pivot, MoveSpot(feet, forward, right, s, level), out Vector3 spot))
                {
                    if (level != _moveLevel)
                    {
                        Log.Debug("move shot: view blocked, camera raised to level " + level);
                        _moveLevel = level;
                    }

                    desired = spot;
                    clear = true;
                    break;
                }
            }

            float realNow = Time.realtimeSinceStartup;
            if (clear)
            {
                _moveBlockedSince = -1f;
            }
            else
            {
                desired = PullInFrontOfWalls(pivot, MoveSpot(feet, forward, right, s, _moveLevel));
                if (_moveBlockedSince < 0f)
                {
                    _moveBlockedSince = realNow;
                }
                else if (realNow - _moveBlockedSince > MoveBlockedSeconds && _endAt < 0f)
                {
                    Log.Debug("move shot: no clear camera spot, handing back");
                    _endAt = realNow + MoveShotTailSeconds;
                }
            }
            Vector3 lookAt = feet + heading * (3f * s) + Vector3.up * (1.0f * s);

            _camPos = Vector3.SmoothDamp(_camPos, desired, ref _camVelocity, 0.35f, Mathf.Infinity, dt);
            _camRot = Quaternion.Slerp(_camRot, LookFrom(_camPos, lookAt), 1f - Mathf.Exp(-4f * dt));
            return true;
        }

        // ------------------------------------------------------------------ shots

        /// <summary>
        /// ShootAbility.Activate prefix: rolls the cinematic (which starts right away, on the shooter) or, failing
        /// that, the bullet camera for this shot.
        /// </summary>
        internal static void RecordShot(ShootAbility ability, object parameter)
        {
            TacticalTempoSettings settings = TacticalTempoMain.Settings;
            if (settings == null || ability == null || (!settings.BulletCam && !CinematicEnabled))
            {
                return;
            }

            TacticalAbilityTarget target = parameter as TacticalAbilityTarget;
            TacticalActor shooter = ability.TacticalActor;
            if (target?.Actor == null || shooter == null || target.Actor == shooter)
            {
                return;
            }

            if (target.AttackType == AttackType.Overwatch || target.AttackType == AttackType.ReturnFire)
            {
                return;
            }

            // Only shots taken on the shooter's own turn: return fire and other reactions are left alone.
            TacticalFaction faction = shooter.TacticalFaction;
            if (faction == null || !faction.IsPlayingTurn)
            {
                return;
            }

            if (!faction.IsControlledByPlayer && !settings.BulletCamEnemyShots)
            {
                return;
            }

            if (CinematicEnabled && _shot == Shot.None && Roll() < CinematicChancePercent
                && StartCinematic(shooter, target.Actor, ability))
            {
                return;
            }

            if (!settings.BulletCam)
            {
                return;
            }

            PruneShots();
            Shots[ability] = new ShotRecord
            {
                Target = target.Actor,
                Eligible = true,
                Roll = Roll(),
                Expires = Time.realtimeSinceStartup + ShotRecordLifetimeSeconds
            };
        }

        /// <summary>
        /// Projectile.Activate postfix: the trajectory (spread included) is fixed here, so the bullet's flight can be
        /// checked before it leaves the muzzle.
        /// </summary>
        internal static void ConsiderBullet(Projectile projectile, TacticalActor shooter, Trajectory trajectory, TacticalAbility ability, ProjectileLogic logic)
        {
            if (projectile == null || ability == null || trajectory == null)
            {
                return;
            }

            if (_shot == Shot.Cinematic)
            {
                if (_phase == Phase.Shooter && ability == _cineAbility)
                {
                    StartCineFlight(projectile, shooter, trajectory, logic);
                }

                return;
            }

            if (_shot != Shot.None)
            {
                return;
            }

            if (!Shots.TryGetValue(ability, out ShotRecord record) || !record.Eligible || Time.realtimeSinceStartup > record.Expires)
            {
                return;
            }

            if (!Followable(logic))
            {
                record.Eligible = false;
                return;
            }

            if (record.Target == null || record.Target.IsDead)
            {
                record.Eligible = false;
                return;
            }

            Vector3 focus = BodyCentre(record.Target);
            if (!WorthFollowing(trajectory, shooter, record.Target, focus, out float interestDistance, out Vector3 focusPoint, out bool hitsTarget))
            {
                return;
            }

            if (interestDistance < BulletMinDistance)
            {
                record.Eligible = false;
                Log.Debug("bullet shot skipped: " + interestDistance.ToString("0.0") + " m is too short to follow");
                return;
            }

            // A key shot always qualifies; an ordinary one only on the shot's roll. Later bullets of a burst are still
            // considered, since one may hit where the first missed.
            string keyReason = KeyShotReason(record.Target, interestDistance, hitsTarget);
            if (keyReason == null && record.Roll >= TacticalTempoMain.Settings.BulletCamChancePercent)
            {
                return;
            }

            TacticalLevelController shotLevel = shooter != null ? shooter.TacticalLevel : null;
            if (!BudgetAllows(shotLevel, out string budget))
            {
                record.Eligible = false;
                Log.Debug("bullet shot skipped: " + budget);
                return;
            }

            TacticalView view = shotLevel != null ? shotLevel.View : null;
            if (!AcquireCamera(view))
            {
                return;
            }

            record.Eligible = false;
            FollowBullet(projectile, trajectory, logic, interestDistance, focusPoint);
            _slowScale = SlowScaleFor(interestDistance, logic.Speed, TacticalTempoMain.Settings.BulletCamFlightSeconds);
            _cruiseScale = Mathf.Clamp(_slowScale * BulletCruiseFactor, MinTimeScale, 1f);
            _leadInScale = Mathf.Clamp(BulletLeadInTravel / Mathf.Max(1f, logic.Speed * BulletLeadInSeconds), MinTimeScale,
                Mathf.Min(BulletLeadInMaxTimeScale, _cruiseScale));
            _bulletShooter = shooter;
            _bulletTarget = record.Target;
            _bulletHitsTarget = hitsTarget;
            _leadInReady = false;
            _launchedAt = -1f;
            _trauma = 0f;
            _killPunched = false;

            if (!PlanBulletCamera(out string blocked))
            {
                Log.Debug("bullet shot skipped: " + blocked);
                _bullet = null;
                _trajectory = null;
                _bulletShooter = null;
                _bulletTarget = null;
                return;
            }

            Log.Debug("bullet shot chosen: " + (keyReason ?? "ordinary shot, chance roll"));
            Begin(Shot.Bullet);
            SetSlowMotion(_leadInScale);
            Log.Debug("bullet shot: " + ConcurrentMoves.Name(shooter) + " -> " + ConcurrentMoves.Name(record.Target)
                + ", " + interestDistance.ToString("0.0") + " m at " + logic.Speed.ToString("0") + " m/s, " + (hitsTarget ? "hits" : "misses")
                + "; time scale lead-in " + _leadInScale.ToString("0.000") + ", cruise " + _cruiseScale.ToString("0.000")
                + ", contact " + BulletContactTimeScale.ToString("0.00"));
        }

        /// <summary>Projectile.Done prefix: the followed bullet hit something or reached the end of its flight.</summary>
        internal static void OnBulletDone(Projectile projectile)
        {
            if (projectile == null || projectile != _bullet || _landed)
            {
                return;
            }

            if (_shot == Shot.Bullet || (_shot == Shot.Cinematic && _phase == Phase.Flight))
            {
                Land(projectile.transform.position);
            }
        }

        /// <summary>Why this bullet is a key shot, or null for an ordinary one. Only bullets that hit the target count.</summary>
        private static string KeyShotReason(TacticalActorBase target, float distance, bool hitsTarget)
        {
            if (!hitsTarget || target == null)
            {
                return null;
            }

            try
            {
                if (target is TacticalActor unit && unit.CharacterStats?.Health != null)
                {
                    float max = unit.CharacterStats.Health.Max;
                    float hp = unit.CharacterStats.Health.Value;
                    if (max > 0f && hp / max <= KeyShotHealthFraction)
                    {
                        return "target badly hurt (" + hp.ToString("0") + "/" + max.ToString("0") + ")";
                    }
                }

                TacticalFaction side = target.TacticalFaction;
                if (side != null)
                {
                    int alive = 0;
                    foreach (TacticalActor actor in side.TacticalActors)
                    {
                        if (actor != null && actor.IsAlive)
                        {
                            alive++;
                        }
                    }

                    if (alive == 1)
                    {
                        return "last of its side";
                    }
                }

                if (HeightScale(target) >= 1.5f)
                {
                    return "big target";
                }
            }
            catch (Exception e)
            {
                Log.Error("key shot check failed", e);
            }

            return distance >= KeyShotRange ? "long shot (" + distance.ToString("0") + " m)" : null;
        }

        /// <summary>Per-turn limit and cooldown, shared by move and bullet shots.</summary>
        private static bool BudgetAllows(TacticalLevelController level, out string why)
        {
            why = null;
            TacticalTempoSettings settings = TacticalTempoMain.Settings;
            TacticalFaction current = level != null ? level.CurrentFaction : null;
            string key = (current?.Faction?.FactionDef?.name ?? "?") + ":" + (current != null ? current.TurnNumber : -1);
            if (key != _budgetKey)
            {
                _budgetKey = key;
                _shotsThisTurn = 0;
            }

            if (settings.ActionCamPerTurn > 0 && _shotsThisTurn >= settings.ActionCamPerTurn)
            {
                why = _shotsThisTurn + " action cam shot(s) already this turn";
                return false;
            }

            float since = Time.realtimeSinceStartup - _lastEndedAt;
            if (since < settings.ActionCamCooldownSeconds)
            {
                why = "cooldown (" + since.ToString("0") + " of " + settings.ActionCamCooldownSeconds.ToString("0") + " s)";
                return false;
            }

            return true;
        }

        private static bool Followable(ProjectileLogic logic)
        {
            return logic != null && !logic.IsInstant && logic.Speed > 0f;
        }

        private static float SlowScaleFor(float distance, float speed, float wantedSeconds)
        {
            float flightSeconds = distance / Mathf.Max(1f, speed);
            return Mathf.Clamp(flightSeconds / Mathf.Max(0.2f, wantedSeconds), MinTimeScale, 1f);
        }

        // ------------------------------------------------------------------ cinematic

        private static bool StartCinematic(TacticalActor shooter, TacticalActorBase target, TacticalAbility ability)
        {
            TacticalView view = shooter.TacticalLevel != null ? shooter.TacticalLevel.View : null;
            if (!AcquireCamera(view))
            {
                return false;
            }

            _shooter = shooter;
            _target = target;
            _cineAbility = ability;
            _shooterScale = HeightScale(shooter);
            _targetScale = HeightScale(target);
            _shooterChest = BodyCentre(shooter) + Vector3.up * (0.3f * _shooterScale);
            _targetCentre = BodyCentre(target);

            Vector3 aim = _targetCentre - _shooterChest;
            aim.y = 0f;
            _aimDir = aim.sqrMagnitude > 1e-4f ? aim.normalized : FlatForward(shooter.transform);

            Begin(Shot.Cinematic);
            EnterPhase(Phase.Shooter);
            SetSlowMotion(CineShooterTimeScale);
            Log.Debug("cinematic: " + ConcurrentMoves.Name(shooter) + " -> " + ConcurrentMoves.Name(target));
            return true;
        }

        private static void StartCineFlight(Projectile projectile, TacticalActor shooter, Trajectory trajectory, ProjectileLogic logic)
        {
            if (_target != null && !_target.IsDead)
            {
                _targetCentre = BodyCentre(_target);
            }

            Trace(trajectory, shooter, _targetCentre, 6f, out float closest, out float closestAt, out bool hit, out float hitDistance, out Vector3 hitPoint);
            float length = trajectory.Length;
            float interest = hit ? hitDistance : Mathf.Min(length, closestAt + 2f);
            trajectory.Sample(interest, out Vector3 end, out Vector3 endDir);
            Vector3 impact = hit ? hitPoint : end;

            if (!Followable(logic) || interest < 3f)
            {
                // Nothing worth riding (an instant weapon, or cover right at the muzzle): go straight to the target.
                _bulletDir = endDir.sqrMagnitude > 1e-6f ? endDir.normalized : _aimDir;
                StartCineImpact(impact);
                Log.Debug("cinematic: no flight (" + (Followable(logic) ? "blocked at " + interest.ToString("0.0") + " m by " + _lastTraceHit : "instant") + ")");
                return;
            }

            FollowBullet(projectile, trajectory, logic, interest, impact);
            _slowScale = SlowScaleFor(interest, logic.Speed, CineFlightSeconds);
            EnterPhase(Phase.Flight);
            SetSlowMotion(_slowScale);
            Log.Debug("cinematic flight: " + interest.ToString("0.0") + " m at " + logic.Speed.ToString("0") + " m/s, "
                + (hit ? "hits " + _lastTraceHit + " " + Vector3.Distance(hitPoint, _targetCentre).ToString("0.0") + " m from the target" : "passes " + closest.ToString("0.0") + " m from the target")
                + ", time scale " + _slowScale.ToString("0.000"));
        }

        private static void StartCineImpact(Vector3 impact)
        {
            bool targetStanding = _target != null && !_target.IsDead;
            _orbitCentre = targetStanding ? BodyCentre(_target) : _targetCentre;
            if (Vector3.Distance(impact, _orbitCentre) > 8f)
            {
                // A wild miss: circle the target anyway, that's where the story is.
                impact = _orbitCentre;
            }

            _orbitLook = Vector3.Lerp(_orbitCentre, impact, 0.35f);

            Vector3 flat = _bulletDir;
            flat.y = 0f;
            flat = flat.sqrMagnitude > 1e-4f ? flat.normalized : _aimDir;

            // Continue from wherever the camera is (behind the bullet, or still on the shooter).
            Vector3 rel = _camPos - _orbitCentre;
            float height = rel.y;
            rel.y = 0f;
            if (rel.magnitude < 0.5f || rel.magnitude > 12f)
            {
                rel = -flat * 2f;
                height = 0.4f;
            }

            _orbitAngle = Mathf.Atan2(rel.z, rel.x) * Mathf.Rad2Deg;
            _orbitRadius = rel.magnitude;
            _orbitHeight = height;

            // Swing from behind the bullet round to its side: pick the way that moves the camera off the bullet's line.
            _orbitDirection = Vector3.Dot(OrbitOffset(_orbitAngle + 5f), flat) >= Vector3.Dot(OrbitOffset(_orbitAngle - 5f), flat) ? 1f : -1f;

            EnterPhase(Phase.Impact);
            _endAt = Time.realtimeSinceStartup + CineImpactSeconds;
            SetSlowMotion(CineImpactTimeScale);
        }

        private static bool CinematicPose(float dt, float now)
        {
            float t = now - _phaseStartedAt;
            switch (_phase)
            {
                case Phase.Shooter:
                    return ShooterPose(dt, t);
                case Phase.Flight:
                    if (FlightPose(out _))
                    {
                        return true;
                    }

                    return ImpactPose(dt, now - _phaseStartedAt);
                default:
                    return ImpactPose(dt, t);
            }
        }

        /// <summary>Glides down to the shooter's front three-quarter, then swings round behind the shoulder.</summary>
        private static bool ShooterPose(float dt, float t)
        {
            float p = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / CinePanSeconds));
            float s = _shooterScale;
            Vector3 right = Vector3.Cross(Vector3.up, _aimDir);

            float angle = Mathf.Lerp(55f, 155f, p) * Mathf.Deg2Rad;
            float radius = Mathf.Lerp(2.6f, 1.7f, p) * s;
            float height = Mathf.Lerp(0.1f, 0.35f, p) * s;
            Vector3 desired = _shooterChest + (_aimDir * Mathf.Cos(angle) + right * Mathf.Sin(angle)) * radius + Vector3.up * height;
            desired = PullInFrontOfWalls(_shooterChest, desired);

            Vector3 toTarget = _targetCentre - _shooterChest;
            Vector3 lookEnd = _shooterChest + toTarget.normalized * Mathf.Min(8f * s, toTarget.magnitude * 0.5f);
            Vector3 look = Vector3.Lerp(_shooterChest, lookEnd, p);

            _camPos = Vector3.SmoothDamp(_camPos, desired, ref _camVelocity, 0.25f, Mathf.Infinity, dt);
            _camRot = Quaternion.Slerp(_camRot, LookFrom(_camPos, look), 1f - Mathf.Exp(-7f * dt));

            // Hold the slow motion through the pan, then let the shot come.
            if (t > CinePanSeconds)
            {
                float u = Mathf.Clamp01((t - CinePanSeconds) / CineShooterSpeedUpSeconds);
                SetSlowMotion(Mathf.Lerp(CineShooterTimeScale, 1f, u * u));
            }

            return true;
        }

        private static bool ImpactPose(float dt, float t)
        {
            _orbitAngle += _orbitDirection * (CineOrbitDegrees / CineImpactSeconds) * dt;
            float k = 1f - Mathf.Exp(-3f * dt);
            _orbitRadius = Mathf.Lerp(_orbitRadius, 3.4f * _targetScale, k);
            _orbitHeight = Mathf.Lerp(_orbitHeight, 0.8f * _targetScale, k);

            Vector3 desired = _orbitCentre + OrbitOffset(_orbitAngle) * _orbitRadius + Vector3.up * _orbitHeight;
            _camPos = PullInFrontOfWalls(_orbitCentre, desired);
            _camRot = Quaternion.Slerp(_camRot, LookFrom(_camPos, _orbitLook), 1f - Mathf.Exp(-10f * dt));

            float rampFrom = CineImpactSeconds - CineImpactRampSeconds;
            if (t > rampFrom)
            {
                float u = Mathf.Clamp01((t - rampFrom) / CineImpactRampSeconds);
                SetSlowMotion(Mathf.Lerp(CineImpactTimeScale, 1f, u * u));
            }

            return true;
        }

        private static Vector3 OrbitOffset(float degrees)
        {
            float r = degrees * Mathf.Deg2Rad;
            return new Vector3(Mathf.Cos(r), 0f, Mathf.Sin(r));
        }

        private static void EnterPhase(Phase phase)
        {
            _phase = phase;
            _phaseStartedAt = Time.realtimeSinceStartup;
            _camVelocity = Vector3.zero;
        }

        // ------------------------------------------------------------------ following a bullet

        private static void FollowBullet(Projectile projectile, Trajectory trajectory, ProjectileLogic logic, float interestDistance, Vector3 focusPoint)
        {
            _bullet = projectile;
            _logic = logic;
            _trajectory = trajectory;
            _trackedDistance = 0f;
            _renderDistance = 0f;
            _interestDistance = interestDistance;
            _focusPoint = focusPoint;
            _landed = false;
            trajectory.Sample(0f, out _, out _bulletDir);
            if (_bulletDir.sqrMagnitude < 1e-6f)
            {
                _bulletDir = Vector3.forward;
            }

            _bulletDir.Normalize();

            // Ride on the side of the flight the game camera is on, so the cut in (and back out) doesn't flip the
            // screen direction of the shot.
            _bulletSide = 1f;
            if (_camera != null)
            {
                trajectory.Sample(0f, out Vector3 muzzle, out _);
                Vector3 side = Vector3.Cross(Vector3.up, _bulletDir);
                _bulletSide = Vector3.Dot(side, _camera.transform.position - muzzle) >= 0f ? 1f : -1f;
            }
        }

        /// <summary>
        /// Puts the camera just behind the followed bullet. The bullet only moves on fixed updates, so the camera
        /// runs on the trajectory itself: the bullet's last fixed-step distance plus the part of the next step
        /// already elapsed. Returns false once the bullet has landed (or flown past the point of interest).
        /// <paramref name="show"/> is false while the bullet is still within BulletCutInDistance of the muzzle,
        /// where a camera behind it would sit inside the shooter.
        /// </summary>
        private static bool FlightPose(out bool show)
        {
            show = false;
            if (_landed)
            {
                return false;
            }

            bool alive = _bullet != null && _bullet.isActiveAndEnabled && _bullet.IsActive;
            if (!alive)
            {
                Land(SampleAt(_renderDistance));
                return false;
            }

            float step = StepDistance();
            _trackedDistance = DistanceAlong(_bullet.transform.position, _trackedDistance, step);

            float fraction = Time.fixedDeltaTime > 0f ? Mathf.Clamp01((Time.time - Time.fixedTime) / Time.fixedDeltaTime) : 0f;
            float wanted = Mathf.Min(_trackedDistance + step * fraction, _trajectory.Length);
            _renderDistance = Mathf.Max(_renderDistance, wanted);

            if (_renderDistance >= _interestDistance + 0.5f)
            {
                // Past the point of interest (a fly-by): stop following and look at the target.
                Land(SampleAt(_renderDistance));
                return false;
            }

            _trajectory.Sample(_renderDistance, out Vector3 position, out Vector3 direction);
            if (direction.sqrMagnitude > 1e-6f)
            {
                _bulletDir = direction.normalized;
            }

            if (_renderDistance < Mathf.Min(BulletCutInDistance, _interestDistance * 0.5f))
            {
                return true;
            }

            show = true;

            Vector3 side = Vector3.Cross(Vector3.up, _bulletDir);
            side = side.sqrMagnitude < 1e-4f ? Vector3.right : side.normalized;

            _camPos = position - _bulletDir * 1.1f + Vector3.up * 0.22f + side * (0.3f * _bulletSide);
            _camRot = LookFrom(_camPos, position + _bulletDir * 4f);
            return true;
        }

        /// <summary>How far the bullet moves per fixed step: Speed x the shooter's fixed delta.</summary>
        private static float StepDistance()
        {
            float fixedDelta = Time.fixedDeltaTime;
            try
            {
                if (_logic?.Timing != null)
                {
                    fixedDelta = _logic.Timing.FixedDelta;
                }
            }
            catch
            {
            }

            return Mathf.Max(0f, (_logic != null ? _logic.Speed : 0f) * fixedDelta);
        }

        /// <summary>The trajectory distance closest to the bullet's position, searched forward from the last one.</summary>
        private static float DistanceAlong(Vector3 position, float from, float step)
        {
            float length = _trajectory.Length;
            float window = Mathf.Max(1f, step * 6f);
            int samples = Mathf.Clamp(Mathf.CeilToInt(window / 0.03f), 8, 300);
            float best = from;
            float bestSq = float.MaxValue;
            for (int i = 0; i <= samples; i++)
            {
                float s = Mathf.Min(length, from + window * i / samples);
                _trajectory.Sample(s, out Vector3 point, out _);
                float d = (point - position).sqrMagnitude;
                if (d < bestSq)
                {
                    bestSq = d;
                    best = s;
                }
            }

            return best;
        }

        private static Vector3 SampleAt(float distance)
        {
            if (_trajectory == null)
            {
                return _focusPoint;
            }

            _trajectory.Sample(Mathf.Clamp(distance, 0f, _trajectory.Length), out Vector3 point, out _);
            return point;
        }

        private static void Land(Vector3 impact)
        {
            _landed = true;
            _landedAt = Time.realtimeSinceStartup;
            _camVelocity = Vector3.zero;

            if (_shot == Shot.Cinematic)
            {
                StartCineImpact(impact);
                return;
            }

            _endAt = _landedAt + BulletImpactHoldSeconds + BulletImpactRampSeconds;
            SetSlowMotion(BulletImpactTimeScale);
            _trauma = _bulletHitsTarget ? 0.55f : 0f;
            if (Vector3.Distance(impact, _focusPoint) > 3f)
            {
                // Stopped somewhere unexpected (a moved obstacle, a destroyed wall): look where it ended instead.
                _focusPoint = impact;
            }

            PlanImpactView();
        }

        private static bool BulletPose(float dt, float now)
        {
            if (BulletFlightPose(now))
            {
                return true;
            }

            // Landed: back off along the line of flight and look at the impact in slow motion, then let time speed back
            // up. Staying on the flight's side and line keeps the camera from swinging round after the hit.
            Vector3 back = Vector3.Cross(Vector3.up, _bulletDir);
            if (back.sqrMagnitude < 1e-4f)
            {
                back = Vector3.right;
            }

            Vector3 desired = _impactOffsetReady
                ? _focusPoint + _impactOffset
                : _focusPoint - _bulletDir * 2.8f + Vector3.up * 0.7f + back.normalized * (0.45f * _bulletSide);
            _camPos = Vector3.SmoothDamp(_camPos, desired, ref _camVelocity, 0.35f, Mathf.Infinity, dt);
            _camRot = Quaternion.Slerp(_camRot, LookFrom(_camPos, _focusPoint), 1f - Mathf.Exp(-8f * dt));

            float sinceImpact = now - _landedAt;
            float t = Mathf.Clamp01((sinceImpact - BulletImpactHoldSeconds) / BulletImpactRampSeconds);
            SetSlowMotion(Mathf.Lerp(BulletImpactTimeScale, 1f, t * t));

            // Impact punch: a hit shakes the view a little, a kill (seen within half a second of the impact) harder.
            if (!_killPunched && _bulletTarget != null && _bulletTarget.IsDead && sinceImpact < 0.5f)
            {
                _trauma = 1f;
                _killPunched = true;
            }

            UpdateShake(dt, now);
            return true;
        }

        /// <summary>
        /// The bullet shot while the bullet flies: over the shooter's shoulder for a moment, then a glide to behind the
        /// bullet, which is followed on its trajectory (between fixed steps, like FlightPose). False once it has landed
        /// or flown past the point of interest.
        /// </summary>
        private static bool BulletFlightPose(float now)
        {
            if (_landed)
            {
                return false;
            }

            bool alive = _bullet != null && _bullet.isActiveAndEnabled && _bullet.IsActive;
            if (!alive)
            {
                Land(SampleAt(_renderDistance));
                return false;
            }

            float step = StepDistance();
            _trackedDistance = DistanceAlong(_bullet.transform.position, _trackedDistance, step);
            float fraction = Time.fixedDeltaTime > 0f ? Mathf.Clamp01((Time.time - Time.fixedTime) / Time.fixedDeltaTime) : 0f;
            float wanted = Mathf.Min(_trackedDistance + step * fraction, _trajectory.Length);
            _renderDistance = Mathf.Max(_renderDistance, wanted);

            if (_renderDistance >= _interestDistance + 0.5f)
            {
                Land(SampleAt(_renderDistance));
                return false;
            }

            _trajectory.Sample(_renderDistance, out Vector3 position, out Vector3 direction);
            if (direction.sqrMagnitude > 1e-6f)
            {
                _bulletDir = direction.normalized;
            }

            float progress = _interestDistance > 0.01f ? Mathf.Clamp01(_renderDistance / _interestDistance) : 1f;

            Vector3 side = Vector3.Cross(Vector3.up, _bulletDir);
            side = side.sqrMagnitude < 1e-4f ? Vector3.right : side.normalized;
            Vector3 chasePos = position - _bulletDir * BulletChaseBack + Vector3.up * BulletChaseUp + side * (BulletChaseSide * _bulletSide * _chaseSideFactor);
            chasePos = PullInFrontOfWalls(position, chasePos);

            // Aim between the bullet and the target: the bullet sits off centre, the target is on screen from the start
            // and takes more of the frame as the bullet closes in.
            Vector3 look = Vector3.Lerp(position + _bulletDir * 3f, _focusPoint, Mathf.Lerp(0.3f, 0.75f, progress));
            Quaternion chaseRot = LookFrom(chasePos, look);

            if (now - _startedAt < BulletLeadInSeconds && _bulletShooter != null)
            {
                EnsureLeadIn();
                _camPos = _leadInPos;
                _camRot = _leadInRot;
                SetSlowMotion(_leadInScale);
                return true;
            }

            if (_launchedAt < 0f)
            {
                _launchedAt = now;
            }

            float launch = Smooth01((now - _launchedAt) / BulletLaunchSeconds);
            if (_leadInReady && launch < 1f)
            {
                _camPos = Vector3.Lerp(_leadInPos, chasePos, launch);
                _camRot = Quaternion.Slerp(_leadInRot, chaseRot, launch);
            }
            else
            {
                _camPos = chasePos;
                _camRot = chaseRot;
            }

            // Speed: up from the lead-in to cruise during the launch, then down to a near-freeze at contact.
            float scale = Mathf.Lerp(_leadInScale, _cruiseScale, launch);
            float approach = Smooth01((progress - BulletApproachStart) / (1f - BulletApproachStart));
            scale = Mathf.Lerp(scale, Mathf.Min(BulletContactTimeScale, scale), approach);
            SetSlowMotion(scale);
            _shake = Quaternion.identity;
            return true;
        }

        /// <summary>Over the shooter's shoulder, on the side the game camera was on, looking toward the target.</summary>
        private static void EnsureLeadIn()
        {
            if (_leadInReady)
            {
                return;
            }

            float s = HeightScale(_bulletShooter);
            Vector3 chest = BodyCentre(_bulletShooter) + Vector3.up * (0.25f * s);
            Vector3 aim = _focusPoint - chest;
            aim.y = 0f;
            aim = aim.sqrMagnitude > 1e-4f ? aim.normalized : _bulletDir;
            Vector3 side = Vector3.Cross(Vector3.up, aim).normalized * _bulletSide;

            Vector3 wanted = chest - aim * (1.7f * s) + Vector3.up * (0.35f * s) + side * (0.6f * s);
            _leadInPos = PullInFrontOfWalls(chest, wanted);
            _leadInRot = LookFrom(_leadInPos, Vector3.Lerp(chest + aim * 2f, _focusPoint, 0.5f));
            _leadInReady = true;
        }

        // ------------------------------------------------------------------ clear views

        /// <summary>Spots for the move shot, from the usual one (level 0) to higher and closer ones for cramped places.</summary>
        private const int MoveSpotLevels = 3;

        private static Vector3 MoveSpot(Vector3 feet, Vector3 forward, Vector3 right, float s, int level)
        {
            switch (level)
            {
                case 0:
                    return feet - forward * (3.6f * s) + Vector3.up * (2.3f * s) + right * (0.8f * s);
                case 1:
                    return feet - forward * (2.6f * s) + Vector3.up * (3.6f * s) + right * (0.5f * s);
                default:
                    return feet - forward * (1.4f * s) + Vector3.up * (5.2f * s) + right * (0.3f * s);
            }
        }

        /// <summary>Is there a usable move-shot spot behind the soldier as the move starts (any level, behind or three-quarter).</summary>
        private static bool MoveStartClear(TacticalActor actor, Vector3 travel)
        {
            travel.y = 0f;
            Vector3 heading = travel.sqrMagnitude > 1e-4f ? travel.normalized : FlatForward(actor.transform);
            float s = HeightScale(actor);
            Vector3 feet = actor.transform.position;
            Vector3 pivot = feet + Vector3.up * (1.5f * s);

            foreach (float yaw in new[] { 0f, MoveCamThreeQuarterAngle, -MoveCamThreeQuarterAngle })
            {
                Vector3 forward = Quaternion.Euler(0f, yaw, 0f) * heading;
                Vector3 right = Vector3.Cross(Vector3.up, forward);
                for (int level = 0; level < MoveSpotLevels; level++)
                {
                    if (ClearSpot(pivot, MoveSpot(feet, forward, right, s, level), out _))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Before a bullet shot starts: a clear spot over the shooter's shoulder (the preferred side, the other side,
        /// higher, or high behind), and the chase side that stays clear along the flight. False when the shooter has
        /// no clear spot at all, so the shot is skipped instead of starting inside a wall.
        /// </summary>
        private static bool PlanBulletCamera(out string why)
        {
            why = null;
            _chaseSideFactor = 1f;
            _impactOffsetReady = false;
            _leadInReady = false;

            if (_bulletShooter != null && !PlanLeadIn())
            {
                why = "no clear camera spot behind " + ConcurrentMoves.Name(_bulletShooter);
                return false;
            }

            PlanChase();
            return true;
        }

        private static bool PlanLeadIn()
        {
            float s = HeightScale(_bulletShooter);
            Vector3 chest = BodyCentre(_bulletShooter) + Vector3.up * (0.25f * s);
            Vector3 aim = _focusPoint - chest;
            aim.y = 0f;
            aim = aim.sqrMagnitude > 1e-4f ? aim.normalized : _bulletDir;
            Vector3 right = Vector3.Cross(Vector3.up, aim).normalized;
            Vector3 downRange = chest + aim * 3f;
            Vector3 look = Vector3.Lerp(chest + aim * 2f, _focusPoint, 0.5f);

            // back, up, side (signed: + is the preferred side)
            float[][] options =
            {
                new[] { 1.7f, 0.35f, 0.6f },
                new[] { 1.7f, 0.35f, -0.6f },
                new[] { 1.2f, 1.1f, 0.35f },
                new[] { 1.2f, 1.1f, -0.35f },
                new[] { 2.6f, 1.9f, 0f },
            };

            // First pass: the target is in view too. Second pass: down range is enough (a target behind low cover).
            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = 0; i < options.Length; i++)
                {
                    float[] o = options[i];
                    Vector3 wanted = chest - aim * (o[0] * s) + Vector3.up * (o[1] * s) + right * (o[2] * _bulletSide * s);
                    if (!ClearSpot(chest, wanted, out Vector3 spot) || !Sees(spot, downRange)
                        || (pass == 0 && !Sees(spot, _focusPoint)))
                    {
                        continue;
                    }

                    if (o[2] < 0f)
                    {
                        // Over the other shoulder: the whole shot moves to that side, so the chase doesn't cross the line.
                        _bulletSide = -_bulletSide;
                    }

                    if (i > 0 || pass > 0)
                    {
                        Log.Debug("bullet shot: shoulder view blocked, using option " + i + (pass > 0 ? " (target not in view)" : ""));
                    }

                    _leadInPos = spot;
                    _leadInRot = LookFrom(spot, look);
                    _leadInReady = true;
                    return true;
                }
            }

            return false;
        }

        /// <summary>The chase side with the most clear spots along the flight: the lead-in's side, straight behind, or the other side.</summary>
        private static void PlanChase()
        {
            if (_trajectory == null || _interestDistance < BulletChaseBack + 1f)
            {
                return;
            }

            float[] factors = { 1f, 0f, -1f };
            float[] fractions = { 0.3f, 0.55f, 0.8f, 0.97f };
            int best = -1;
            float bestFactor = 1f;

            foreach (float factor in factors)
            {
                int clear = 0;
                foreach (float fraction in fractions)
                {
                    float distance = _interestDistance * fraction;
                    if (distance < BulletChaseBack + 0.5f)
                    {
                        clear++;
                        continue;
                    }

                    _trajectory.Sample(distance, out Vector3 position, out Vector3 direction);
                    direction = direction.sqrMagnitude > 1e-6f ? direction.normalized : _bulletDir;
                    Vector3 side = Vector3.Cross(Vector3.up, direction);
                    side = side.sqrMagnitude < 1e-4f ? Vector3.right : side.normalized;
                    Vector3 wanted = position - direction * BulletChaseBack + Vector3.up * BulletChaseUp + side * (BulletChaseSide * _bulletSide * factor);
                    if (ClearSpot(position, wanted, out _))
                    {
                        clear++;
                    }
                }

                if (clear > best)
                {
                    best = clear;
                    bestFactor = factor;
                }

                if (clear == fractions.Length)
                {
                    break;
                }
            }

            _chaseSideFactor = bestFactor;
            if (bestFactor != 1f)
            {
                Log.Debug("bullet shot: chase " + (bestFactor == 0f ? "straight behind" : "on the other side") + ", " + best + "/" + fractions.Length + " spots clear");
            }
        }

        /// <summary>After the hit: back along the flight, on the shot's side; higher or centred when that's blocked.</summary>
        private static void PlanImpactView()
        {
            _impactOffsetReady = false;
            if (_shot != Shot.Bullet)
            {
                return;
            }

            Vector3 side = Vector3.Cross(Vector3.up, _bulletDir);
            side = side.sqrMagnitude < 1e-4f ? Vector3.right : side.normalized;

            // back, up, side (signed: + is the shot's side)
            float[][] options =
            {
                new[] { 2.8f, 0.7f, 0.45f },
                new[] { 2.4f, 1.6f, 0.3f },
                new[] { 2.8f, 0.7f, 0f },
                new[] { 2.0f, 2.4f, 0f },
            };

            foreach (float[] o in options)
            {
                Vector3 wanted = _focusPoint - _bulletDir * o[0] + Vector3.up * o[1] + side * (o[2] * _bulletSide);
                if (ClearSpot(_focusPoint, wanted, out Vector3 spot))
                {
                    _impactOffset = spot - _focusPoint;
                    _impactOffsetReady = true;
                    return;
                }
            }
        }

        /// <summary>
        /// The wanted spot, pulled in front of walls as seen from the pivot. False when it had to come in by more than
        /// MinClearShare of the way, or when the camera there would sit inside level geometry.
        /// </summary>
        private static bool ClearSpot(Vector3 pivot, Vector3 wanted, out Vector3 spot)
        {
            spot = PullInFrontOfWalls(pivot, wanted);
            float want = Vector3.Distance(pivot, wanted);
            if (want > 0.01f && Vector3.Distance(pivot, spot) < want * MinClearShare)
            {
                return false;
            }

            return !InsideGeometry(spot);
        }

        private static bool InsideGeometry(Vector3 point)
        {
            foreach (Collider collider in Physics.OverlapSphere(point, CameraRadius, WallMask(), QueryTriggerInteraction.Ignore))
            {
                if (collider != null && collider.GetComponentInParent<TacticalActorBase>() == null)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>No level geometry between the two points (units don't count; the last 0.4 m is ignored).</summary>
        private static bool Sees(Vector3 from, Vector3 to)
        {
            Vector3 delta = to - from;
            float length = delta.magnitude;
            if (length < 0.5f)
            {
                return true;
            }

            foreach (RaycastHit hit in Physics.RaycastAll(from, delta / length, length - 0.4f, WallMask(), QueryTriggerInteraction.Ignore))
            {
                if (hit.collider != null && hit.collider.GetComponentInParent<TacticalActorBase>() == null)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Decaying shake from <see cref="_trauma"/>; squared, so a hit barely nudges and a kill kicks.</summary>
        private static void UpdateShake(float dt, float now)
        {
            if (_trauma <= 0f)
            {
                _shake = Quaternion.identity;
                return;
            }

            float strength = _trauma * _trauma * PunchDegrees;
            float t = now * 28f;
            _shake = Quaternion.Euler(
                (Mathf.PerlinNoise(t, 0.31f) - 0.5f) * 2f * strength,
                (Mathf.PerlinNoise(0.73f, t) - 0.5f) * 2f * strength,
                0f);
            _trauma = Mathf.Max(0f, _trauma - dt / PunchDecaySeconds);
        }

        private static float Smooth01(float x)
        {
            x = Mathf.Clamp01(x);
            return x * x * (3f - 2f * x);
        }

        private static bool WorthFollowing(Trajectory trajectory, TacticalActor shooter, TacticalActorBase target, Vector3 focus, out float interestDistance, out Vector3 focusPoint)
        {
            return WorthFollowing(trajectory, shooter, target, focus, out interestDistance, out focusPoint, out _);
        }

        private static bool WorthFollowing(Trajectory trajectory, TacticalActor shooter, TacticalActorBase target, Vector3 focus, out float interestDistance, out Vector3 focusPoint, out bool hitsTarget)
        {
            interestDistance = 0f;
            focusPoint = focus;
            hitsTarget = false;
            float radius = Mathf.Max(0.3f, TacticalTempoMain.Settings.BulletCamNearMissRadius);

            float length = trajectory.Length;
            if (length < 2f || length > 400f)
            {
                return false;
            }

            Trace(trajectory, shooter, focus, radius + 1f, out float closest, out float closestAt, out bool hit, out float hitDistance, out Vector3 hitPoint, out TacticalActorBase hitActor);
            if (hit)
            {
                bool onTarget = hitActor == target;
                if (onTarget || Vector3.Distance(hitPoint, focus) <= radius)
                {
                    interestDistance = hitDistance;
                    focusPoint = onTarget ? focus : hitPoint;
                    hitsTarget = onTarget;
                    return true;
                }

                return false;
            }

            if (closest <= radius)
            {
                // A fly-by: follow it to just past the target, then hold on the target.
                interestDistance = Mathf.Min(length, closestAt + 1.5f);
                focusPoint = focus;
                return true;
            }

            return false;
        }

        private static void Trace(Trajectory trajectory, TacticalActor shooter, Vector3 focus, float beyondClosest,
            out float closest, out float closestAt, out bool hit, out float hitDistance, out Vector3 hitPoint)
        {
            Trace(trajectory, shooter, focus, beyondClosest, out closest, out closestAt, out hit, out hitDistance, out hitPoint, out _);
        }

        /// <summary>
        /// Closest approach of the flight path to the focus, and what the bullet reaches first up to a little past
        /// that point.
        /// </summary>
        private static void Trace(Trajectory trajectory, TacticalActor shooter, Vector3 focus, float beyondClosest,
            out float closest, out float closestAt, out bool hit, out float hitDistance, out Vector3 hitPoint, out TacticalActorBase hitActor)
        {
            hit = false;
            hitDistance = 0f;
            hitPoint = focus;
            hitActor = null;

            float length = trajectory.Length;
            int steps = Mathf.Clamp(Mathf.CeilToInt(length / 0.5f), 4, 600);
            trajectory.Sample(0f, out Vector3 previous, out _);
            closest = float.MaxValue;
            closestAt = 0f;
            for (int i = 1; i <= steps; i++)
            {
                float s = length * i / steps;
                trajectory.Sample(s, out Vector3 point, out _);
                float d = DistanceToSegment(focus, previous, point, out float along);
                if (d < closest)
                {
                    closest = d;
                    closestAt = length * (i - 1) / steps + along * (length / steps);
                }

                previous = point;
            }

            float checkTo = Mathf.Min(length, closestAt + beyondClosest);
            trajectory.Sample(0f, out previous, out _);
            int checkSteps = Mathf.Clamp(Mathf.CeilToInt(checkTo / 0.5f), 1, 600);
            for (int i = 1; i <= checkSteps; i++)
            {
                float s0 = checkTo * (i - 1) / checkSteps;
                float s1 = checkTo * i / checkSteps;
                trajectory.Sample(s1, out Vector3 point, out _);
                if (FirstHit(previous, point, shooter, out RaycastHit rayHit))
                {
                    hit = true;
                    hitDistance = s0 + rayHit.distance;
                    hitPoint = rayHit.point;
                    hitActor = rayHit.collider.GetComponentInParent<TacticalActorBase>();
                    _lastTraceHit = rayHit.collider.name + " (layer " + LayerMask.LayerToName(rayHit.collider.gameObject.layer) + ")";
                    return;
                }

                previous = point;
            }
        }

        // ------------------------------------------------------------------ shared

        private static bool AcquireCamera(TacticalView view)
        {
            Camera camera = null;
            try
            {
                camera = GameUtl.GameComponent<CameraManager>()?.Camera;
            }
            catch
            {
            }

            if (camera == null && view != null && view.CameraDirector != null)
            {
                camera = view.CameraDirector.Camera;
            }

            if (camera == null)
            {
                camera = Camera.main;
            }

            _camera = camera;
            return camera != null && _hooked;
        }

        private static void Begin(Shot shot)
        {
            _shot = shot;
            _shotsThisTurn++;
            _poseReady = false;
            _camVelocity = Vector3.zero;
            _startedAt = Time.realtimeSinceStartup;
            _lastPoseTime = _startedAt;
            _endAt = -1f;
            HideHud();
        }

        /// <summary>Called every frame from TacticalView.Update.</summary>
        internal static void Tick(TacticalView view)
        {
            if (_shot == Shot.None)
            {
                return;
            }

            float now = Time.realtimeSinceStartup;
            if (SkipPressed())
            {
                Stop("skipped");
                return;
            }

            TacticalLevelController level = view != null ? view.TacticalLevel : null;
            if (level == null || level.IsGameOver)
            {
                Stop("mission over");
                return;
            }

            switch (_shot)
            {
                case Shot.Move:
                    if (_mover == null || _mover.IsDead || now - _startedAt > MoveShotTimeoutSeconds)
                    {
                        Stop("mover gone or timed out");
                        return;
                    }

                    if (level.OverwatchTarget != null)
                    {
                        // Let the game's own overwatch cameras show who is shooting.
                        Stop("overwatch");
                        return;
                    }

                    bool moving = _moveAbility != null && (_moveAbility.IsExecuting || _moveAbility.IsEnqueued);
                    if (!moving && _endAt < 0f && now - _startedAt > 0.5f)
                    {
                        _endAt = now + MoveShotTailSeconds;
                    }

                    // Show the start of the move only: a shot shouldn't run past the point it stops being interesting.
                    if (_endAt < 0f && now - _startedAt > MoveShotMaxSeconds)
                    {
                        _endAt = now + MoveShotTailSeconds;
                    }

                    break;

                case Shot.Bullet:
                    if (now - _startedAt > BulletShotTimeoutSeconds)
                    {
                        Stop("bullet timed out");
                        return;
                    }

                    break;

                case Shot.Cinematic:
                    if (now - _startedAt > CineTimeoutSeconds
                        || (_phase == Phase.Shooter && now - _phaseStartedAt > CineShooterTimeoutSeconds))
                    {
                        Stop("cinematic timed out in phase " + _phase);
                        return;
                    }

                    if (_phase == Phase.Shooter && (_shooter == null || _shooter.IsDead))
                    {
                        Stop("shooter gone");
                        return;
                    }

                    break;
            }

            if (_endAt > 0f && now >= _endAt)
            {
                Stop("done");
            }
        }

        internal static void Stop(string reason)
        {
            if (_shot == Shot.None && !_timeScaleChanged && HiddenCanvases.Count == 0)
            {
                return;
            }

            if (_shot != Shot.None)
            {
                Log.Debug("action cam ended: " + reason);
                _lastEndedAt = Time.realtimeSinceStartup;
            }

            _shot = Shot.None;
            System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
            RestoreTimeScale();
            double timeMs = watch.Elapsed.TotalMilliseconds;
            int canvases = HiddenCanvases.Count;
            ShowHud();
            double hudMs = watch.Elapsed.TotalMilliseconds - timeMs;

            if (timeMs + hudMs > 5.0)
            {
                Log.Debug($"action cam end took {timeMs + hudMs:0.0} ms: time scale and animators {timeMs:0.0}, interface back ({canvases} canvases) {hudMs:0.0}");
            }

            RestoreGamePose();
            _mover = null;
            _moveAbility = null;
            _bullet = null;
            _logic = null;
            _trajectory = null;
            _shooter = null;
            _target = null;
            _cineAbility = null;
            _bulletShooter = null;
            _bulletTarget = null;
            _shake = Quaternion.identity;
            _trauma = 0f;
        }

        private static void OnPreCull(Camera camera)
        {
            if (_shot == Shot.None || camera == null || camera != _camera)
            {
                return;
            }

            try
            {
                float now = Time.realtimeSinceStartup;
                float dt = Mathf.Clamp(now - _lastPoseTime, 0f, 0.1f);
                _lastPoseTime = now;

                Transform t = camera.transform;
                if (!_poseReady)
                {
                    // Start from where the game camera is, so the shot glides in.
                    _camPos = t.position;
                    _camRot = t.rotation;
                    _poseReady = true;
                }

                bool posed;
                float fov;
                switch (_shot)
                {
                    case Shot.Move:
                        posed = MovePose(dt);
                        fov = 58f;
                        break;
                    case Shot.Bullet:
                        posed = BulletPose(dt, now);
                        fov = 50f;
                        break;
                    default:
                        posed = CinematicPose(dt, now);
                        fov = _phase == Phase.Shooter ? 45f : 50f;
                        break;
                }

                if (!posed)
                {
                    return;
                }

                _gamePos = t.position;
                _gameRot = t.rotation;
                _gameFov = camera.fieldOfView;
                _overrideApplied = true;

                t.SetPositionAndRotation(_camPos, _shot == Shot.Bullet ? _camRot * _shake : _camRot);
                camera.fieldOfView = fov;
            }
            catch (Exception e)
            {
                Log.Error("action cam pose failed", e);
                RestoreGamePose();
                _shot = Shot.None;
                RestoreTimeScale();
                ShowHud();
            }
        }

        private static void OnPostRender(Camera camera)
        {
            if (camera == _camera)
            {
                RestoreGamePose();
            }
        }

        private static void RestoreGamePose()
        {
            if (!_overrideApplied || _camera == null)
            {
                _overrideApplied = false;
                return;
            }

            _camera.transform.SetPositionAndRotation(_gamePos, _gameRot);
            _camera.fieldOfView = _gameFov;
            _overrideApplied = false;
        }

        /// <summary>Slows time and the fixed step together, so projectiles keep moving every frame.</summary>
        private static void SetSlowMotion(float scale)
        {
            if (!_timeScaleChanged)
            {
                _savedTimeScale = Time.timeScale > 0f ? Time.timeScale : 1f;
                _savedFixedDeltaTime = Time.fixedDeltaTime > 0f ? Time.fixedDeltaTime : 0.02f;
                _timeScaleChanged = true;
            }

            float clamped = Mathf.Clamp(scale, MinTimeScale, 1f);
            Time.timeScale = _savedTimeScale * clamped;
            Time.fixedDeltaTime = _savedFixedDeltaTime * clamped;
        }

        private static void RestoreTimeScale()
        {
            if (!_timeScaleChanged)
            {
                return;
            }

            Time.timeScale = _savedTimeScale;
            Time.fixedDeltaTime = _savedFixedDeltaTime;
            _timeScaleChanged = false;
            ResyncAnimators();
        }

        /// <summary>True while the action cam has time slowed; the game's Timing scale chain should not see it.</summary>
        internal static bool SlowMotionActive => _timeScaleChanged;

        internal static float TimeScaleBeforeSlowMotion => _savedTimeScale;

        private static readonly System.Reflection.MethodInfo SyncTimeScaleMethod = HarmonyLib.AccessTools.Method(typeof(TacticalActor), "SyncTimeScale");

        /// <summary>
        /// TacticalActor.SyncTimeScale copies Timing.EffectiveScale, whose root factor is Time.timeScale, into the
        /// animator speed, and only runs when the actor's own timing scale changes. A sync during slow motion (the
        /// shot code slows the target on every hit) left the animator at the slow-motion speed for good, so a death
        /// animation never reached its ragdoll event. The root scale patch keeps slow motion out of that value;
        /// this re-sync after slow motion is the safety net.
        /// </summary>
        private static void ResyncAnimators()
        {
            if (SyncTimeScaleMethod == null)
            {
                return;
            }

            try
            {
                // The map's own list: FindObjectsOfType goes through every object of the scene, and this ran at the end of each
                // action camera shot, in a frame of 30-65 ms (logs up to 2026-12-24).
                TacticalLevelController level = GameUtl.CurrentLevel()?.GetComponent<TacticalLevelController>();

                if (level?.Map == null)
                {
                    return;
                }

                foreach (TacticalActor actor in level.Map.GetActors<TacticalActor>(null))
                {
                    try
                    {
                        if (actor != null)
                        {
                            SyncTimeScaleMethod.Invoke(actor, null);
                        }
                    }
                    catch
                    {
                    }
                }
            }
            catch (Exception e)
            {
                Log.Error("could not re-sync animator speeds", e);
            }
        }

        private static void HideHud()
        {
            if (TacticalTempoMain.Settings?.HideHudDuringActionCam != true)
            {
                return;
            }

            try
            {
                foreach (Canvas canvas in UnityEngine.Object.FindObjectsOfType<Canvas>())
                {
                    if (canvas != null && canvas.isRootCanvas && canvas.enabled && canvas.renderMode != RenderMode.WorldSpace)
                    {
                        canvas.enabled = false;
                        HiddenCanvases.Add(canvas);
                    }
                }
            }
            catch (Exception e)
            {
                Log.Error("could not hide the interface", e);
            }
        }

        private static void ShowHud()
        {
            foreach (Canvas canvas in HiddenCanvases)
            {
                if (canvas != null)
                {
                    canvas.enabled = true;
                }
            }

            HiddenCanvases.Clear();
        }

        private static bool SkipPressed()
        {
            return Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.Escape) || Input.GetMouseButtonDown(1);
        }

        private static void PruneShots()
        {
            if (Shots.Count < 32)
            {
                return;
            }

            float now = Time.realtimeSinceStartup;
            List<TacticalAbility> stale = new List<TacticalAbility>();
            foreach (KeyValuePair<TacticalAbility, ShotRecord> pair in Shots)
            {
                if (pair.Key == null || now > pair.Value.Expires)
                {
                    stale.Add(pair.Key);
                }
            }

            foreach (TacticalAbility key in stale)
            {
                Shots.Remove(key);
            }
        }

        /// <summary>
        /// The mod's own dice, 0-100. Unity's shared Random is reseeded by game code (Fracture's Voronoi sites on
        /// every destruction, for one), which made rolls repeat.
        /// </summary>
        private static string _lastTraceHit = "";

        private static readonly System.Random Dice = new System.Random();

        private static float Roll()
        {
            return (float)(Dice.NextDouble() * 100.0);
        }

        /// <summary>
        /// What bullets collide with: ProjectileLogic.ProjectileFlight casts against UnityLayers.Characters |
        /// UnityLayers.BlockingAll. The default layers also hold volumes the bullets fly through, which made the
        /// flight check stop a metre out of the muzzle.
        /// </summary>
        private static int ProjectileMask()
        {
            try
            {
                return PhoenixPoint.Common.Utils.UnityLayers.Characters.Mask | PhoenixPoint.Common.Utils.UnityLayers.BlockingAll.value;
            }
            catch
            {
                return Physics.DefaultRaycastLayers;
            }
        }

        /// <summary>Level geometry that should stop the camera: the same blocking layers bullets use, without units.</summary>
        private static int WallMask()
        {
            try
            {
                return PhoenixPoint.Common.Utils.UnityLayers.BlockingAll.value;
            }
            catch
            {
                return Physics.DefaultRaycastLayers;
            }
        }

        /// <summary>Camera ray from a pivot (a chest, a target) to the wanted spot; stop short of the first wall.</summary>
        private static Vector3 PullInFrontOfWalls(Vector3 from, Vector3 to)
        {
            Vector3 delta = to - from;
            float length = delta.magnitude;
            if (length < 0.01f)
            {
                return to;
            }

            Vector3 direction = delta / length;
            float nearest = length;
            foreach (RaycastHit hit in Physics.RaycastAll(from, direction, length, WallMask(), QueryTriggerInteraction.Ignore))
            {
                if (hit.collider == null || hit.collider.GetComponentInParent<TacticalActorBase>() != null)
                {
                    continue; // units never push the camera in
                }

                if (hit.distance < nearest)
                {
                    nearest = hit.distance;
                }
            }

            return nearest < length ? from + direction * Mathf.Max(0.3f, nearest - 0.3f) : to;
        }

        private static bool FirstHit(Vector3 from, Vector3 to, TacticalActor shooter, out RaycastHit first)
        {
            first = default;
            Vector3 delta = to - from;
            float length = delta.magnitude;
            if (length < 1e-4f)
            {
                return false;
            }

            bool found = false;
            foreach (RaycastHit hit in Physics.RaycastAll(from, delta / length, length, ProjectileMask(), QueryTriggerInteraction.Ignore))
            {
                if (hit.collider == null)
                {
                    continue;
                }

                if (shooter != null && hit.collider.GetComponentInParent<TacticalActorBase>() == shooter)
                {
                    continue;
                }

                if (!found || hit.distance < first.distance)
                {
                    first = hit;
                    found = true;
                }
            }

            return found;
        }

        private static float DistanceToSegment(Vector3 point, Vector3 a, Vector3 b, out float along)
        {
            Vector3 ab = b - a;
            float lengthSq = ab.sqrMagnitude;
            along = lengthSq > 1e-8f ? Mathf.Clamp01(Vector3.Dot(point - a, ab) / lengthSq) : 0f;
            return Vector3.Distance(point, a + ab * along);
        }

        private static Quaternion LookFrom(Vector3 from, Vector3 to)
        {
            Vector3 direction = to - from;
            return direction.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(direction, Vector3.up) : Quaternion.identity;
        }

        private static Vector3 FlatForward(Transform t)
        {
            Vector3 forward = t.forward;
            forward.y = 0f;
            return forward.sqrMagnitude > 1e-4f ? forward.normalized : Vector3.forward;
        }

        private static Vector3 BodyCentre(TacticalActorBase actor)
        {
            Bounds? bounds = RendererBounds(actor);
            return bounds.HasValue ? bounds.Value.center : actor.Pos + Vector3.up;
        }

        /// <summary>1 for a soldier; bigger units (vehicles, Scylla) get the camera pushed out with their height.</summary>
        private static float HeightScale(TacticalActorBase actor)
        {
            Bounds? bounds = RendererBounds(actor);
            return bounds.HasValue ? Mathf.Clamp(bounds.Value.size.y / 1.9f, 1f, 3f) : 1f;
        }

        private static Bounds? RendererBounds(TacticalActorBase actor)
        {
            if (actor == null)
            {
                return null;
            }

            try
            {
                bool any = false;
                Bounds bounds = default;
                foreach (Renderer renderer in actor.GetComponentsInChildren<Renderer>())
                {
                    if (renderer == null || !renderer.enabled || !(renderer is SkinnedMeshRenderer || renderer is MeshRenderer))
                    {
                        continue;
                    }

                    if (any)
                    {
                        bounds.Encapsulate(renderer.bounds);
                    }
                    else
                    {
                        bounds = renderer.bounds;
                        any = true;
                    }
                }

                return any ? bounds : (Bounds?)null;
            }
            catch
            {
                return null;
            }
        }
    }
}
