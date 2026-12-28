using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Weapons;
using System.Collections.Generic;
using UnityEngine;

namespace TFTV
{
    /// <summary>
    /// Remembers an answer about a unit and one of its weapons for as long as the unit is deciding and nothing it depends
    /// on has changed: where the unit stands, its action points, what the weapon's next shot costs, and which enemies its
    /// side knows of and where. The cost counts because Quick Aim lowers it and a free first shot raises it afterwards, both
    /// with the unit's AP unchanged (Codex review of PR #128, 2026-12-28).
    ///
    /// These answers used to be kept for one frame. The AI thinks for 10-25 ms a frame, so an answer that took longer was
    /// worked out again for every spot: 156 spots of one advance took 10.3 s, 66 ms each, for a unit holding a spider drone
    /// launcher (playtest 2026-12-24).
    /// </summary>
    internal sealed class TFTVAIDecisionMemo<TValue>
    {
        /// <summary>Not asked for this long: the decision is over, and others may have shot the scenery since.</summary>
        private const float MaxPause = 1f;

        /// <summary>Worked out again after this long in any case.</summary>
        private const float MaxAge = 10f;

        private sealed class Entry
        {
            public int Frame;
            public float Asked, Made;
            public Vector3 Pos;
            public float ActionPoints;
            public float ShotCost;
            public int Enemies;
            public TValue Value;
        }

        private readonly Dictionary<KeyValuePair<TacticalActor, Weapon>, Entry> _entries = new Dictionary<KeyValuePair<TacticalActor, Weapon>, Entry>();

        internal bool TryGet(TacticalActor actor, Weapon weapon, out TValue value)
        {
            value = default(TValue);

            if (!_entries.TryGetValue(new KeyValuePair<TacticalActor, Weapon>(actor, weapon), out Entry entry))
            {
                return false;
            }

            if (entry.Frame != Time.frameCount)
            {
                float now = Time.realtimeSinceStartup;

                if (now - entry.Asked > MaxPause || now - entry.Made > MaxAge || entry.Pos != actor.Pos
                    || entry.ActionPoints != (float)actor.CharacterStats.ActionPoints
                    || entry.ShotCost != TFTVAICombatAbilities.Stances.ShotCostNow(actor, weapon) || entry.Enemies != EnemiesKey(actor))
                {
                    return false;
                }

                entry.Frame = Time.frameCount;
                entry.Asked = now;
            }

            value = entry.Value;
            return true;
        }

        internal void Set(TacticalActor actor, Weapon weapon, TValue value)
        {
            float now = Time.realtimeSinceStartup;

            _entries[new KeyValuePair<TacticalActor, Weapon>(actor, weapon)] = new Entry
            {
                Frame = Time.frameCount,
                Asked = now,
                Made = now,
                Pos = actor.Pos,
                ActionPoints = actor.CharacterStats.ActionPoints,
                ShotCost = TFTVAICombatAbilities.Stances.ShotCostNow(actor, weapon),
                Enemies = EnemiesKey(actor),
                Value = value,
            };
        }

        internal void Clear()
        {
            _entries.Clear();
        }

        private static int EnemiesKey(TacticalActor actor)
        {
            int key = 17;

            unchecked
            {
                foreach (TacticalActorBase enemy in TFTVAICombatAbilities.Stances.KnownEnemies(actor))
                {
                    key = (key * 31 + enemy.GetInstanceID()) * 31 + enemy.Pos.GetHashCode();
                }
            }

            return key;
        }
    }
}
