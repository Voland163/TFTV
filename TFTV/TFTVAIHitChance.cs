using Base.Core;
using HarmonyLib;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.AI.Considerations;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.DamageKeywords;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Entities.Weapons;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace TFTV
{
    /// <summary>
    /// What share of a gun's rounds should hit, from the cone they really scatter in and the body parts the AI can see.
    ///
    /// Vanilla rates a shot by an angle of its own: it ignores the shooter's accuracy and wounds and never looks at what the
    /// target stands behind. It expected 95 % of the rounds to hit where 35 % did, and our planner 60 % (458 shots by the AI
    /// at people, playtests up to 2026-12-25). The AI also aimed at whichever part has the least armour, however small:
    /// 227 of 246 shots at Synedrion snipers and assaults went for the helmet, for two points of armour.
    ///
    /// A round leaves at a random angle between nothing and the edge of the cone, every angle as likely as another
    /// (SharedData.ShootingSpreadTransform is a straight line), to a random side of the point aimed at.
    /// </summary>
    internal static class TFTVAIHitChance
    {
        private const int Rings = 6;
        private const int Spokes = 8;
        private const float FallbackRadius = 0.15f;

        /// <summary>
        /// A part counts as seen when its aim point is, though half of it may be behind the cover: helmet shots hit 27 % at
        /// 10-20 m and 22 % beyond, against 35 % and 26 % worked out for the whole head.
        /// </summary>
        private const float PartlyHidden = 0.8f;

        /// <summary>Somebody whose cover isn't known yet: 35 % of all rounds hit, against 61 % had every target stood in the open.</summary>
        private const float UnknownCover = 0.55f;

        /// <summary>And there may be no shot at all from where the unit gets to.</summary>
        private const float ShotAfterWalk = 0.8f;

        /// <summary>When it can't be worked out: about what the AI's rounds do. Never 0, or the plan expects nothing of any gun.</summary>
        private const float WhenUnknown = 0.6f;

        /// <summary>Hits count for something even where nothing gets through the armour: they suppress.</summary>
        private const float HitWorth = 1f;

        private const float BreakTorsoGain = 1.25f;

        internal struct Estimate
        {
            /// <summary>The parts in view.</summary>
            internal List<TacticalItem> Seen;

            /// <summary>Share of the rounds that hit the target somewhere.</summary>
            internal float Chance;
            internal TacticalAbilityTarget Aim;
            internal int PartsSeen;
            internal int PartsInAll;
        }

        /// <summary>A hit box as the ellipsoid it holds: three half axes in the world.</summary>
        private struct Shape
        {
            internal Vector3 Centre;
            internal Vector3 X;
            internal Vector3 Y;
            internal Vector3 Z;
        }

        /// <summary>The same seen from the shooter: a point is inside when A*x*x + 2*B*x*y + C*y*y is 1 at most.</summary>
        private struct Outline
        {
            internal float CentreX;
            internal float CentreY;
            internal float A;
            internal float B;
            internal float C;
            internal int Part;
        }

        #region use

        /// <summary>
        /// Guns whose rounds fly straight. Not by the blast radius: it is infinite on every weapon that doesn't set one, so that
        /// asking for none left out every gun, and the plan expected 0 damage of all of them (playtest 2026-12-25).
        /// </summary>
        internal static bool Covers(Weapon weapon)
        {
            DamagePayload payload = weapon?.WeaponDef?.DamagePayload;

            return payload != null && payload.DamageDeliveryType == DamageDeliveryType.DirectLine && weapon.TacticalActor != null;
        }

        private static readonly HashSet<string> Unknown = new HashSet<string>();

        private static void LogUnknown(Weapon weapon, string why)
        {
            if (Unknown.Add(weapon?.WeaponDef?.name + why))
            {
                TFTVLogger.Always($"[HitChance] not worked out for {weapon?.WeaponDef?.name}: {why}");
            }
        }

        /// <summary>From a spot, at what the AI can see from there. False when it has no shot.</summary>
        internal static bool TryFrom(Weapon weapon, TacticalActorBase target, Vector3 from, AttackType attack, out Estimate estimate)
        {
            // The score of a spot asks twice in a row.
            if (_lastFrame != Time.frameCount || _lastWeapon != weapon || _lastTarget != target || _lastFrom != from || _lastAttack != attack)
            {
                _lastFrame = -1;
                Asked key = new Asked { Weapon = weapon, Target = target, From = from, Attack = attack };

                // The same spot comes up for walking, for dashing and for shooting twice.
                if (TFTVAIShotMemo.Deciding && ThisDecision.TryGetValue(key, out KeyValuePair<bool, Estimate> known))
                {
                    _lastFound = known.Key;
                    _last = known.Value;
                }
                else
                {
                    _lastFound = WorkOutFrom(weapon, target, from, attack, out _last);

                    if (TFTVAIShotMemo.Deciding)
                    {
                        ThisDecision[key] = new KeyValuePair<bool, Estimate>(_lastFound, _last);
                    }
                }

                _lastWeapon = weapon;
                _lastTarget = target;
                _lastFrom = from;
                _lastAttack = attack;
                _lastFrame = Time.frameCount;
            }

            estimate = _last;
            return _lastFound;
        }

        private struct Asked : IEquatable<Asked>
        {
            internal Weapon Weapon;
            internal TacticalActorBase Target;
            internal Vector3 From;
            internal AttackType Attack;

            public bool Equals(Asked o) => ReferenceEquals(Weapon, o.Weapon) && ReferenceEquals(Target, o.Target) && Attack == o.Attack && From == o.From;

            public override bool Equals(object obj) => obj is Asked o && Equals(o);

            // From is compared loosely by Unity: only what can't tell two equal ones apart goes in.
            public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Weapon) * 397
                ^ System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Target) ^ Mathf.FloorToInt(From.x) * 7919 ^ Mathf.FloorToInt(From.z) * 104729;
        }

        private static readonly Dictionary<Asked, KeyValuePair<bool, Estimate>> ThisDecision = new Dictionary<Asked, KeyValuePair<bool, Estimate>>();

        internal static void DecisionStarts() => ThisDecision.Clear();

        private static int _lastFrame = -1;
        private static Weapon _lastWeapon;
        private static TacticalActorBase _lastTarget;
        private static Vector3 _lastFrom;
        private static AttackType _lastAttack;
        private static bool _lastFound;
        private static Estimate _last;

        private static bool WorkOutFrom(Weapon weapon, TacticalActorBase target, Vector3 from, AttackType attack, out Estimate estimate)
        {
            estimate = default;

            if (!Covers(weapon) || !(target is TacticalActor enemy))
            {
                return false;
            }

            List<KeyValuePair<TacticalAbilityTarget, float>> shots = weapon.TacticalActor.TacticalFaction?.AIBlackboard?.GetShootTargetsWithScores(weapon,
                new TacticalAbilityTarget { Actor = target, ActorGridPosition = target.Pos }, from);

            return shots != null && TryAt(weapon, enemy, from, attack, shots, out estimate);
        }

        /// <summary>Share of the rounds worked out for the parts in view, or for the whole body, that is left for the cover.</summary>
        internal static float CoverFactor(Estimate? seen, bool walks)
        {
            return seen.HasValue ? (seen.Value.PartsSeen < seen.Value.PartsInAll ? PartlyHidden : 1f) : walks ? UnknownCover * ShotAfterWalk : UnknownCover;
        }

        /// <summary>
        /// For the plan: the share of the rounds that hit, before cover, and the health each of those takes, aimed where that is
        /// most. By the torso alone a rifle was expected to do nothing to somebody it then took 46 HP off through the legs
        /// (playtest 2026-12-25). <paramref name="seen"/> is null when the whole body counts.
        /// </summary>
        internal static bool TryHarm(Weapon weapon, TacticalActor target, List<TacticalItem> seen, float distance, out float chance, out float perHit)
        {
            chance = perHit = 0f;

            if (!Covers(weapon) || target == null)
            {
                return false;
            }

            List<TacticalItem> parts = (seen ?? PartsOf(target)).Where(p => p != null && p.TacticalActorBase != null).ToList();

            if (parts.Count == 0)
            {
                return false;
            }

            DamagePayload payload = weapon.GetDamagePayload();
            List<float> harm = new List<float>();

            foreach (TacticalItem part in parts)
            {
                DamageResult result = default;
                payload.CalculateDamageResultForAiTarget(target, part, ref result);
                harm.Add(Mathf.Max(0f, result.HealthDamage) + HitWorth);
            }

            Vector3 towards = target.Pos - weapon.TacticalActor.Pos;
            towards.y = 0f;
            towards = towards.sqrMagnitude > 0.01f ? towards.normalized : Vector3.forward;
            float cone = ConeOf(weapon, AttackType.Regular);
            float best = -1f;

            for (int i = 0; i < parts.Count; i++)
            {
                Lay(parts, AimPointOf(parts[i]), towards);
                float hits = Sample(Mathf.Max(1f, distance), cone, harm, out float perRound);

                if (perRound > best * 1.001f)
                {
                    best = perRound;
                    chance = hits;
                    perHit = hits > 0f ? Mathf.Max(0f, perRound / hits - HitWorth) : 0f;
                }
            }

            return true;
        }

        /// <summary>Somebody the unit would have to walk to a shot at.</summary>
        internal static float AfterWalk(Weapon weapon, TacticalActor target, float distance) => InTheOpen(weapon, target, distance, AttackType.Regular) * UnknownCover * ShotAfterWalk;

        /// <summary>Somebody whose cover hasn't been looked at.</summary>
        internal static float Roughly(Weapon weapon, TacticalActor target, float distance) => InTheOpen(weapon, target, distance, AttackType.Regular) * UnknownCover;

        /// <summary>The whole body in view, aimed at the middle of it.</summary>
        internal static float InTheOpen(Weapon weapon, TacticalActor target, float distance, AttackType attack)
        {
            if (!Covers(weapon) || target == null)
            {
                LogUnknown(weapon, "not a gun that fires straight");
                return WhenUnknown;
            }

            Parts.Clear();
            Parts.AddRange(PartsOf(target));

            if (Parts.Count == 0)
            {
                LogUnknown(weapon, $"no body parts found on {target.DisplayName}");
                return WhenUnknown;
            }

            int aim = Parts.FindIndex(IsTorso);
            Vector3 towards = target.Pos - weapon.TacticalActor.Pos;
            towards.y = 0f;

            Lay(Parts, AimPointOf(Parts[Mathf.Max(aim, 0)]), towards.sqrMagnitude > 0.01f ? towards.normalized : Vector3.forward);

            return Sample(Mathf.Max(1f, distance), ConeOf(weapon, attack), null, out _);
        }

        #endregion

        #region estimate

        private static readonly List<TacticalItem> Parts = new List<TacticalItem>();
        private static readonly List<Outline> Outlines = new List<Outline>();
        private static readonly List<float> Harm = new List<float>();

        private static bool TryAt(Weapon weapon, TacticalActor target, Vector3 from, AttackType attack, List<KeyValuePair<TacticalAbilityTarget, float>> shots, out Estimate estimate)
        {
            estimate = default;
            Parts.Clear();
            Harm.Clear();

            TacticalAbilityTarget first = null;

            foreach (KeyValuePair<TacticalAbilityTarget, float> shot in shots)
            {
                if (shot.Key?.TacticalItem != null && shot.Key.TacticalItem.IsVisible)
                {
                    first = first ?? shot.Key;
                    Parts.Add(shot.Key.TacticalItem);
                    Harm.Add(Mathf.Max(0f, shot.Value) + HitWorth);
                }
            }

            if (Parts.Count == 0)
            {
                if (shots.Count > 0)
                {
                    LogUnknown(weapon, $"none of the {shots.Count} things to aim at on {target.DisplayName} is a visible body part");
                }

                return false;
            }

            Vector3 shootFrom = Usable(first.ShootFromPos) ? first.ShootFromPos : from;
            Vector3 muzzle = weapon.TacticalActor.TacticalPerceptionBase.GetVisionPointAt(shootFrom);
            float cone = ConeOf(weapon, attack);
            float best = -1f;
            int aim = 0;

            // Armour Break where the others can use it: on the torso, unless elsewhere is much better.
            if (TFTVAICombatAbilities.ClassSkillsAI.HasArmourBreakOn(weapon.TacticalActor))
            {
                for (int i = 0; i < Parts.Count; i++)
                {
                    Harm[i] *= IsTorso(Parts[i]) ? BreakTorsoGain : 1f;
                }
            }

            for (int i = 0; i < Parts.Count; i++)
            {
                Vector3 aimPoint = AimPointOf(Parts[i]);
                Vector3 line = aimPoint - muzzle;
                float distance = line.magnitude;

                Lay(Parts, aimPoint, distance > 0.01f ? line / distance : Vector3.forward);

                float chance = Sample(Mathf.Max(0.5f, distance), cone, Harm, out float harm);

                // The game's own order, torso first, decides between equals.
                if (harm > best * 1.001f)
                {
                    best = harm;
                    aim = i;
                    estimate.Chance = chance;
                }
            }

            TacticalItem aimed = Parts[aim];
            estimate.Aim = shots.First(s => s.Key?.TacticalItem == aimed).Key;
            estimate.Seen = Parts.ToList();
            estimate.PartsSeen = Parts.Count;
            estimate.PartsInAll = Mathf.Max(Parts.Count, PartsOf(target).Count);

            if (estimate.PartsSeen < estimate.PartsInAll)
            {
                estimate.Chance *= PartlyHidden;
            }

            return true;
        }

        private static bool Usable(Vector3 position)
        {
            return !float.IsNaN(position.x) && !float.IsInfinity(position.x) && position != Vector3.zero && position != TacticalAbilityTarget.InvalidPosition;
        }

        /// <summary>The parts as they look along a line of fire, round the point aimed at.</summary>
        private static void Lay(List<TacticalItem> parts, Vector3 aimPoint, Vector3 forward)
        {
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            right = right.sqrMagnitude > 0.0001f ? right.normalized : Vector3.right;
            Vector3 up = Vector3.Cross(forward, right);

            Outlines.Clear();

            for (int i = 0; i < parts.Count; i++)
            {
                foreach (Shape shape in ShapesOf(parts[i]))
                {
                    float xx = Vector3.Dot(shape.X, right), xy = Vector3.Dot(shape.X, up);
                    float yx = Vector3.Dot(shape.Y, right), yy = Vector3.Dot(shape.Y, up);
                    float zx = Vector3.Dot(shape.Z, right), zy = Vector3.Dot(shape.Z, up);

                    float p = xx * xx + yx * yx + zx * zx;
                    float q = xx * xy + yx * yy + zx * zy;
                    float r = xy * xy + yy * yy + zy * zy;
                    float det = p * r - q * q;

                    if (det < 1e-9f)
                    {
                        continue;
                    }

                    Vector3 offset = shape.Centre - aimPoint;
                    Outlines.Add(new Outline
                    {
                        CentreX = Vector3.Dot(offset, right),
                        CentreY = Vector3.Dot(offset, up),
                        A = r / det,
                        B = -q / det,
                        C = p / det,
                        Part = i
                    });
                }
            }
        }

        private static readonly Vector2[] Directions = Enumerable.Range(0, Rings * Spokes)
            .Select(i => (i % Spokes + (i / Spokes % 2) * 0.5f) * 2f * Mathf.PI / Spokes)
            .Select(a => new Vector2(Mathf.Cos(a), Mathf.Sin(a))).ToArray();

        /// <summary>Rounds spread evenly over the cone: the share that hits, and what they do between them, per round.</summary>
        private static float Sample(float distance, float coneDegrees, List<float> harm, out float harmPerRound)
        {
            int hits = 0;
            harmPerRound = 0f;

            for (int ring = 0; ring < Rings; ring++)
            {
                float radius = Mathf.Tan(Mathf.Min(80f, (ring + 0.5f) / Rings * coneDegrees) * Mathf.Deg2Rad) * distance;

                for (int spoke = 0; spoke < Spokes; spoke++)
                {
                    Vector2 direction = Directions[ring * Spokes + spoke];
                    float x = direction.x * radius, y = direction.y * radius;
                    float deepest = 1f;
                    int part = -1;

                    for (int i = 0; i < Outlines.Count; i++)
                    {
                        Outline outline = Outlines[i];
                        float dx = x - outline.CentreX, dy = y - outline.CentreY;
                        float inside = outline.A * dx * dx + 2f * outline.B * dx * dy + outline.C * dy * dy;

                        if (inside <= deepest)
                        {
                            deepest = inside;
                            part = outline.Part;
                        }
                    }

                    if (part >= 0)
                    {
                        hits++;
                        harmPerRound += harm != null ? harm[part] : 0f;
                    }
                }
            }

            harmPerRound /= Rings * Spokes;
            return (float)hits / (Rings * Spokes);
        }

        #endregion

        #region cone and hit boxes

        private static int _frame = -1;
        private static readonly Dictionary<KeyValuePair<Weapon, AttackType>, float> Cones = new Dictionary<KeyValuePair<Weapon, AttackType>, float>();
        private static readonly Dictionary<TacticalItem, List<Shape>> Shapes = new Dictionary<TacticalItem, List<Shape>>();
        private static readonly Dictionary<TacticalActor, List<TacticalItem>> BodyParts = new Dictionary<TacticalActor, List<TacticalItem>>();

        /// <summary>Kept for longer, as finding them means walking the whole unit.</summary>
        private static readonly Dictionary<TacticalItem, List<Collider>> Boxes = new Dictionary<TacticalItem, List<Collider>>();
        private static readonly HashSet<string> WithoutBox = new HashSet<string>();
        private const int MostBoxes = 600;
        private const string HitColliderName = "EXT_TargetCollider";

        private static void NewFrame()
        {
            if (_frame == Time.frameCount)
            {
                return;
            }

            _frame = Time.frameCount;
            Cones.Clear();
            Shapes.Clear();
            BodyParts.Clear();

            if (Boxes.Count > MostBoxes)
            {
                Boxes.Clear();
            }
        }

        /// <summary>Degrees from the middle to the edge, with accuracy, wounds and the kind of attack.</summary>
        private static float ConeOf(Weapon weapon, AttackType attack)
        {
            NewFrame();
            KeyValuePair<Weapon, AttackType> key = new KeyValuePair<Weapon, AttackType>(weapon, attack);

            if (!Cones.TryGetValue(key, out float cone))
            {
                TacticalActor shooter = weapon.TacticalActor;
                Cones[key] = cone = Mathf.Max(0f, weapon.GetWeaponSpread(attack, weapon.GetAllSpreadMultipliers(shooter), shooter.CharacterStats.GetAccuracy(), -1f));
            }

            return cone;
        }

        private static List<TacticalItem> PartsOf(TacticalActor actor)
        {
            NewFrame();

            if (!BodyParts.TryGetValue(actor, out List<TacticalItem> parts))
            {
                BodyParts[actor] = parts = actor.BodyState?.GetHealthSlots().Select(s => s?.GetAimPointItem()).Where(i => i != null && i.IsVisible).Distinct().ToList()
                    ?? new List<TacticalItem>();
            }

            return parts;
        }

        private static bool IsTorso(TacticalItem item) => item.ParentItemSlot?.ItemSlotDef?.SlotName == "Torso";

        private static Vector3 AimPointOf(TacticalItem item)
        {
            Transform point = item.GetAimPoint() ?? item.VisualRoot;
            return point != null ? point.position : item.TacticalActorBase.Pos + Vector3.up;
        }

        private static List<Shape> ShapesOf(TacticalItem item)
        {
            NewFrame();

            if (Shapes.TryGetValue(item, out List<Shape> shapes))
            {
                return shapes;
            }

            shapes = new List<Shape>();

            foreach (Collider box in BoxesOf(item))
            {
                if (TryShape(box, out Shape shape))
                {
                    shapes.Add(shape);
                }
            }

            if (shapes.Count == 0)
            {
                shapes.Add(new Shape
                {
                    Centre = AimPointOf(item),
                    X = Vector3.right * FallbackRadius,
                    Y = Vector3.up * FallbackRadius,
                    Z = Vector3.forward * FallbackRadius
                });

                if (WithoutBox.Add(item.ItemDef?.name ?? "?"))
                {
                    TFTVLogger.Always($"[HitChance] no hit box found for {item.ItemDef?.name}: taken as {FallbackRadius * 2f:0.0} m across");
                }
            }

            return Shapes[item] = shapes;
        }

        /// <summary>
        /// The part's own hit boxes as the game made them, whether they are on or not: ours take over from them on some units.
        /// They sit on objects named "#bone_Addon => def" under the unit's bones, or on the part itself.
        /// </summary>
        private static List<Collider> BoxesOf(TacticalItem item)
        {
            if (Boxes.TryGetValue(item, out List<Collider> boxes) && boxes.All(b => b != null))
            {
                return boxes;
            }

            string suffix = "=> " + item.ItemDef?.name;
            TacticalActorBase actor = item.TacticalActorBase;

            boxes = actor == null ? new List<Collider>()
                : actor.GetComponentsInChildren<Collider>(true).Where(c => IsHitBox(c) && c.transform.parent != null && c.transform.parent.name.EndsWith(suffix, StringComparison.Ordinal)).ToList();

            if (boxes.Count == 0)
            {
                boxes = (item.OwnedTransforms ?? Enumerable.Empty<Transform>()).Where(t => t != null).SelectMany(t => t.GetComponents<Collider>()).Where(IsHitBox).Distinct().ToList();
            }

            return Boxes[item] = boxes;
        }

        private static bool IsHitBox(Collider collider) => collider != null && collider.name.StartsWith(HitColliderName, StringComparison.Ordinal);

        /// <summary>Worked out from the shape itself: a collider that is off has no bounds.</summary>
        private static bool TryShape(Collider box, out Shape shape)
        {
            shape = default;
            Vector3 centre, half;

            if (TFTVVanillaFixes.Tactical.MeshHitboxesTacticalVanillaFixes.TryGameShape(box, out Bounds before))
            {
                return Place(box, before.center, before.extents, out shape);
            }

            switch (box)
            {
                case CapsuleCollider capsule:
                    centre = capsule.center;
                    half = Vector3.one * capsule.radius;
                    half[capsule.direction] = Mathf.Max(capsule.radius, capsule.height * 0.5f);
                    break;
                case SphereCollider sphere:
                    centre = sphere.center;
                    half = Vector3.one * sphere.radius;
                    break;
                case BoxCollider cube:
                    centre = cube.center;
                    half = cube.size * 0.5f;
                    break;
                case MeshCollider mesh when mesh.sharedMesh != null:
                    centre = mesh.sharedMesh.bounds.center;
                    half = mesh.sharedMesh.bounds.extents;
                    break;
                default:
                    return false;
            }

            return Place(box, centre, half, out shape);
        }

        private static bool Place(Collider box, Vector3 centre, Vector3 half, out Shape shape)
        {
            shape = default;
            Transform at = box.transform;
            shape.Centre = at.TransformPoint(centre);
            shape.X = at.TransformVector(new Vector3(half.x, 0f, 0f));
            shape.Y = at.TransformVector(new Vector3(0f, half.y, 0f));
            shape.Z = at.TransformVector(new Vector3(0f, 0f, half.z));

            return true;
        }

        #endregion

        #region where to fire from

        /// <summary>A spot this much further from the target than the unit is now is no longer the same distance.</summary>
        private const float SameDistance = 1.5f;
        private const float FurtherWorst = 6f;
        private const float FurtherBest = 0.35f;
        private const float FurtherLeast = 0.05f;
        private const float SniperGoesUp = 0.4f;

        /// <summary>From somewhere further off the shot has to be this much better.</summary>
        private const float BetterShot = 1.3f;
        private const float RightInFront = 3.5f;

        private struct ShotHere
        {
            internal Vector3 Pos;
            internal float AP, Made, Chance;
            internal bool FreeToStepBack;
        }

        private static readonly Dictionary<KeyValuePair<Weapon, TacticalActorBase>, ShotHere> ShotsHere = new Dictionary<KeyValuePair<Weapon, TacticalActorBase>, ShotHere>();

        /// <summary>
        /// What a shot from a spot counts for when the unit has one at the same target from where it is and would walk away from
        /// it first: cover counts for more than distance and hit chance in the game's score, so units ran off to some cover and
        /// fired from there (user, 2026-12-25). It can still go to cover once it has fired. A sniper with enemies too close, and
        /// anybody in reach of flames or of a vehicle's arms, may step back.
        /// </summary>
        internal static float StepsBack(TacticalActor actor, Weapon weapon, TacticalActorBase target, Vector3 spot, out float chanceHere, out float chanceThere)
        {
            chanceHere = chanceThere = 0f;

            if (actor == null || target == null || !Covers(weapon) || weapon.TacticalActor != actor)
            {
                return 1f;
            }

            float further = Vector3.Distance(spot, target.Pos) - Vector3.Distance(actor.Pos, target.Pos);

            // A sniper fires from where it is: Astoria, 7 m from Ruth with a sure shot, went up to 5 m for it and had no AP
            // left to back off (playtest 2026-12-26).
            bool sniperGoesUp = further < -1f && TFTVAICombatAbilities.NestAndAmbush.IsSniperRifle(weapon);

            if (further <= SameDistance && !sniperGoesUp)
            {
                return 1f;
            }

            KeyValuePair<Weapon, TacticalActorBase> key = new KeyValuePair<Weapon, TacticalActorBase>(weapon, target);
            float now = Time.realtimeSinceStartup;
            float ap = actor.CharacterStats.ActionPoints;

            if (!ShotsHere.TryGetValue(key, out ShotHere here) || here.Pos != actor.Pos || here.AP != ap || now - here.Made > 2f)
            {
                if (ShotsHere.Count > MostBoxes)
                {
                    ShotsHere.Clear();
                }

                here = new ShotHere
                {
                    Pos = actor.Pos,
                    AP = ap,
                    Made = now,
                    Chance = TryFrom(weapon, target, actor.Pos, AttackType.Regular, out Estimate from) ? from.Chance : 0f,
                    FreeToStepBack = Vector3.Distance(actor.Pos, target.Pos) <= RightInFront
                        || (target is TacticalActor enemy && (TFTVAISquadPlanner.FlamesReach(enemy, actor) || TFTVAISquadPlanner.StrikesUs(enemy)))
                        || (TFTVAICombatAbilities.NestAndAmbush.IsSniper(actor) && TFTVAICombatAbilities.NestAndAmbush.BacksOff(actor))
                };
                ShotsHere[key] = here;
            }

            chanceHere = here.Chance;

            if ((here.FreeToStepBack && !sniperGoesUp) || here.Chance <= 0f)
            {
                return 1f;
            }

            chanceThere = TryFrom(weapon, target, spot, AttackType.Regular, out Estimate there) ? there.Chance : 0f;

            if (sniperGoesUp)
            {
                return chanceThere >= chanceHere * BetterShot ? 1f : SniperGoesUp;
            }

            return chanceThere >= chanceHere * BetterShot ? 1f
                : Mathf.Lerp(FurtherBest, FurtherLeast, (further - SameDistance) / (FurtherWorst - SameDistance));
        }

        /// <summary>For the log: a unit about to walk away from its target to fire at it.</summary>
        internal static void LogStepsBack(TacticalActor actor, TacAITarget target)
        {
            if (actor == null || target?.Actor == null || !(target.Equipment is Weapon weapon) || !target.IsPosValid)
            {
                return;
            }

            float here = Vector3.Distance(actor.Pos, target.Actor.Pos);
            float there = Vector3.Distance(target.Pos, target.Actor.Pos);

            if (there - here > SameDistance && Covers(weapon))
            {
                float factor = StepsBack(actor, weapon, target.Actor, target.Pos, out float chanceHere, out float chanceThere);
                TFTVLogger.Always($"[AI spot] {actor.DisplayName} walks away from {target.Actor.DisplayName} to fire at it, {here:0} m -> {there:0} m: " +
                    $"hit chance {chanceHere:P0} where it is{(chanceThere > 0f ? $", {chanceThere:P0} there" : "")}, scored x{factor:0.00}");
            }
        }

        [HarmonyPatch(typeof(AIAttackPositionConsideration), "EvaluateWithShootAbility")]
        internal static class AIAttackPositionConsideration_EvaluateWithShootAbility_StepsBack_Patch
        {
            public static void Postfix(AIAttackPositionConsideration __instance, Base.AI.IAIActor actor, Base.AI.IAITarget target, ref float __result)
            {
                try
                {
                    if (__result > 0f && !__instance.Def.IsOverwatch && target is TacAITarget aiTarget && aiTarget.Equipment is Weapon weapon)
                    {
                        __result *= StepsBack(actor as TacticalActor, weapon, aiTarget.Actor, aiTarget.Pos, out _, out _);
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        #endregion

        #region the armour a shot meets

        /// <summary>
        /// Shots take armour off the body part's slot, and the item in it keeps what it came with. The game asks the item when it
        /// works out what a shot at a part would do, so nobody ever saw armour that had been shot off: after Astoria's Armour
        /// Break on a leg Cytherea put twelve rounds into the torso for 0 HP (playtest 2026-12-25).
        /// </summary>
        internal static Base.Entities.Statuses.StatusStat ArmourMet(IDamageReceiver receiver)
        {
            return receiver is TacticalItem item && item.ParentItemSlot != null && item.ParentItemSlot.DamageHandler == DamageHandler.Slot
                ? item.ParentItemSlot.GetArmor() : receiver.GetArmor();
        }

        /// <summary>
        /// The game's sum with that armour. A prefix that goes first rather than a change inside the game's method: the Renderforge
        /// mod puts a faster copy of the method in its place, and the change was never reached (2026-12-28).
        /// </summary>
        [HarmonyPatch(typeof(DamagePayload), nameof(DamagePayload.CalculateDamageResultForAiTarget))]
        internal static class DamagePayload_CalculateDamageResultForAiTarget_ArmourMet_Patch
        {
            [HarmonyPriority(Priority.First)]
            public static bool Prefix(DamagePayload __instance, TacticalActorBase __0, IDamageReceiver __1, ref DamageResult __2)
            {
                if (!(__1 is TacticalItem item) || item.ParentItemSlot == null || item.ParentItemSlot.DamageHandler != DamageHandler.Slot)
                {
                    return true;
                }

                float armour = (float)ArmourMet(item) - __instance.GenerateArmourPiercingAmount();

                foreach (DamageKeywordPair pair in __instance.DamageKeywords)
                {
                    if (pair.DamageKeywordDef.UseForAiVulnerabilityCheck)
                    {
                        pair.DamageKeywordDef.ApplyAiEvaluationEffect(__0, pair.Value * __1.GetDamageMultiplierFor(pair.DamageKeywordDef.DamageTypeDef, __instance), armour, ref __2);
                    }
                }

                return false;
            }
        }

        #endregion

        #region the game's scoring

        /// <summary>The rating being made has the parts in view in its hit chance already.</summary>
        private static bool _partsCounted;

        [HarmonyPatch(typeof(AIAttackPositionConsideration), "GetPayloadMaxDamage")]
        internal static class AIAttackPositionConsideration_GetPayloadMaxDamage_HitChance_Patch
        {
            public static bool Prefix(AIAttackPositionConsideration __instance, Vector3 sourceActorPos, DamagePayload payload, IEnumerable<TacticalActorBase> targetActors,
                Weapon sourceWeapon, ref float __result)
            {
                _partsCounted = false;

                try
                {
                    if (!Covers(sourceWeapon) || !(targetActors.FirstOrDefault() is TacticalActor target))
                    {
                        return true;
                    }

                    bool overwatch = __instance.Def.IsOverwatch;
                    float chance;
                    TacticalItem aimed = null;

                    if (overwatch)
                    {
                        // It fires at somebody on the move, out of the cover they are behind now.
                        chance = InTheOpen(sourceWeapon, target, Vector3.Distance(sourceActorPos, target.Pos), AttackType.Overwatch);
                    }
                    else if (TryFrom(sourceWeapon, target, sourceActorPos, AttackType.Regular, out Estimate estimate))
                    {
                        chance = estimate.Chance;
                        aimed = estimate.Aim.TacticalItem;
                    }
                    else
                    {
                        return true;
                    }

                    __result = Worth(payload, target, aimed, chance);
                    _partsCounted = true;
                    return false;
                }
                catch (Exception e)
                {
                    _partsCounted = false;
                    TFTVLogger.Error(e);
                    return true;
                }
            }
        }

        /// <summary>
        /// The game's damage score for a volley, by the rounds that should hit. It counts one that could kill, were every round
        /// to hit, as the target's whole health: that is now weighed by the odds of enough of them hitting.
        /// </summary>
        private static float Worth(DamagePayload payload, TacticalActor target, TacticalItem aimed, float chance)
        {
            float allHit = payload.GetPayloadAiDamageScore(target);
            float most = target.Health.Max;

            if (allHit < most - 0.01f)
            {
                return allHit * chance;
            }

            DamageResult perRound = default;
            payload.CalculateDamageResultForAiTarget(target, (IDamageReceiver)aimed ?? target, ref perRound);

            int rounds = Mathf.Max(1, payload.AutoFireShotCount) * Mathf.Max(1, payload.ProjectilesPerShot);

            if (perRound.HealthDamage <= 0f)
            {
                return allHit * chance;
            }

            int needed = Mathf.CeilToInt((float)target.Health / perRound.HealthDamage - 0.001f);
            float kills = AtLeast(needed, rounds, chance);

            return Mathf.Min(most, kills * most + (1f - kills) * Mathf.Min(target.Health, rounds * chance * perRound.HealthDamage));
        }

        /// <summary>What one attack with this gun from that spot should take off the target; 0 without a shot, or for a gun not worked out here.</summary>
        internal static float ExpectedFrom(Weapon weapon, TacticalActor target, Vector3 from)
        {
            return Covers(weapon) && target != null && TryFrom(weapon, target, from, AttackType.Regular, out Estimate estimate)
                ? Worth(weapon.GetDamagePayload(), target, estimate.Aim?.TacticalItem, estimate.Chance)
                : 0f;
        }

        /// <summary>Odds of that many hits or more.</summary>
        internal static float AtLeast(int needed, int rounds, float chance)
        {
            if (needed <= 0)
            {
                return 1f;
            }

            if (needed > rounds)
            {
                return 0f;
            }

            chance = Mathf.Clamp01(chance);

            if (chance >= 0.9999f)
            {
                return 1f;
            }

            float exactly = Mathf.Pow(1f - chance, rounds);
            float fewer = 0f;

            for (int hits = 0; hits < needed; hits++)
            {
                fewer += exactly;
                exactly *= (rounds - hits) / (hits + 1f) * chance / (1f - chance);
            }

            return Mathf.Clamp01(1f - fewer);
        }

        /// <summary>The score then went down by the share of the body in view, which would count the cover twice.</summary>
        [HarmonyPatch(typeof(AIAttackPositionConsideration), "EvaluateWithShootAbility")]
        internal static class AIAttackPositionConsideration_EvaluateWithShootAbility_HitChance_Patch
        {
            public static float PartsShare(float seen, float inAll) => _partsCounted ? 1f : seen / inAll;

            public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                List<CodeInstruction> code = instructions.ToList();
                MethodInfo share = AccessTools.Method(typeof(AIAttackPositionConsideration_EvaluateWithShootAbility_HitChance_Patch), nameof(PartsShare));
                List<int> found = new List<int>();

                // count of parts, as a float, over the count of health slots, as a float
                for (int i = 4; i < code.Count; i++)
                {
                    if (code[i].opcode == OpCodes.Div && code[i - 1].opcode == OpCodes.Conv_R4 && code[i - 3].opcode == OpCodes.Conv_R4
                        && (code[i - 4].operand as MethodBase)?.Name == "get_Count")
                    {
                        found.Add(i);
                    }
                }

                if (found.Count != 1)
                {
                    TFTVLogger.Always($"[HitChance] the share of the body in view was found {found.Count} times in the game's shot scoring: left alone");
                    return code;
                }

                code[found[0]].opcode = OpCodes.Call;
                code[found[0]].operand = share;

                return code;
            }
        }

        /// <summary>
        /// The part an AI unit aims at, when it fires and when it asks whether it can: where its rounds should do the most
        /// between them, those that stray to the parts next to it included.
        /// </summary>
        [HarmonyPatch(typeof(AIUtil), nameof(AIUtil.GetShootTarget))]
        internal static class AIUtil_GetShootTarget_HitChance_Patch
        {
            public static bool Prefix(Weapon __0, TacticalAbilityTarget __1, Vector3? __2, TacticalTargetData __3, ref TacticalAbilityTarget __result)
            {
                try
                {
                    if (!Covers(__0) || !(__1?.Actor is TacticalActor enemy))
                    {
                        return true;
                    }

                    List<KeyValuePair<TacticalAbilityTarget, float>> shots = new List<KeyValuePair<TacticalAbilityTarget, float>>();
                    DamagePayload payload = __0.GetDamagePayload();

                    foreach (TacticalAbilityTarget shot in __0.GetShootTargets(__1, __2, __3))
                    {
                        DamageResult result = default;
                        payload.CalculateDamageResultForAiTarget(shot.Actor, (IDamageReceiver)shot.TacticalItem ?? shot.Actor, ref result);
                        shots.Add(new KeyValuePair<TacticalAbilityTarget, float>(shot, result.HealthDamage + result.ArmorDamage));
                    }

                    if (shots.Count == 0)
                    {
                        __result = null;
                        return false;
                    }

                    if (!TryAt(__0, enemy, __2 ?? __0.TacticalActor.Pos, __1.AttackType, shots, out Estimate estimate))
                    {
                        return true;
                    }

                    __result = estimate.Aim;
                    return false;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    return true;
                }
            }
        }

        #endregion

        /// <summary>For the log of each burst, to set beside what lands.</summary>
        internal static string Describe(ShootAbility ability, TacticalActor target, TacticalAbilityTarget aimed)
        {
            string part = aimed?.TacticalItem?.ParentItemSlot?.ItemSlotDef?.SlotName ?? "?";

            return TryFrom(ability.Weapon, target, ability.TacticalActor.Pos, AttackType.Regular, out Estimate estimate)
                ? $"aims at the {part}, sees {estimate.PartsSeen} of {estimate.PartsInAll} parts, hit chance {estimate.Chance:P0} a round"
                : $"aims at the {part}, no hit chance worked out";
        }
    }
}
