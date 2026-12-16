using System;
using System.Collections.Generic;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Avgurenok.Gameplay
{
    public enum MeatDogHerdMood : byte
    {
        /// <summary>Grazing near the pasture, avoiding frost anomalies.</summary>
        Calm,
        /// <summary>A player is running nearby: the herd trots away and watches.</summary>
        Alert,
        /// <summary>A member was hit (or a hunter is near): flee regardless of terrain.</summary>
        Panic,
        Attack, // the pack mobs one player; any herdmate death breaks it into panic
    }

    /// <summary>Something scaring the herd this tick. Collected by MeatDogDirector on the server.</summary>
    public struct MeatDogThreat
    {
        public Vector3 Position;
        public float PlanarSpeed;
        /// <summary>Hunter: causes panic at range without any hit.</summary>
        public bool IsMonster;
        /// <summary>Players only: the attack target handle; null for monsters.</summary>
        public PlayerComponentsContainer Player;
        /// <summary>Players only: sheltered from an attacking pack (train boarding zone, or the station safe zone).</summary>
        public bool OnTrain;
        /// <summary>Players only: ThreatAttention factor (Executive boots); 0 / 1 = none. Ranges toward this player x it.</summary>
        public float Attention;

        /// <summary>Distance as the herd weighs it: planar distance / attention (a louder player counts as closer).</summary>
        public float Weighed(float planarDistance) => Attention > 1f ? planarDistance / Attention : planarDistance;
    }

    /// <summary>
    /// Server-only meat dog herd brain, a plain C# object (clients only need dog positions and poses).
    /// Calm: dogs graze around the anchor, which roams occasionally; frost anomalies are avoided with a margin.
    /// Alert: a running player within AlertRadius makes the herd trot away and watch. Walking players go unnoticed,
    /// so you can sneak up and strike first.
    /// Panic: after any hit (or a nearby hunter) all flee the nearest player, ignoring anomalies, until no one
    /// is within PanicCalmRadius for PanicCalmSeconds.
    /// Chase balance (player sprint 6.5 m/s for 14 s of stamina): run 5.2 m/s, a 6.2 m/s bolt after a hit, wounds slow
    /// the dog, close pursuit makes it jink (cuttable), and after PanicStaminaSeconds it tires to a trot.
    /// Directions are validated on the graph (IsClear) with a fan of turns; A* paths are only for long calm walks.
    /// </summary>
    public sealed class MeatDogHerd
    {
        [Serializable]
        public struct Tuning
        {
            [Header("Speeds (m/s)")]
            [Tooltip("Calm grazing/roaming speed.")] public float WalkSpeed;
            [Tooltip("Alert retreat speed (trot away from a running player).")] public float TrotSpeed;
            [Tooltip("Panic flee speed.")] public float RunSpeed;
            [Tooltip("Burst speed right after a hit (see BoltSeconds).")] public float BoltSpeed;
            [Tooltip("Bolt duration after a hit (s).")] public float BoltSeconds;
            [Tooltip("Speed cap once panic stamina runs out.")] public float TiredSpeed;
            [Tooltip("Seconds of panic running before tiring (speed capped at TiredSpeed until calm).")] public float PanicStaminaSeconds;
            [Tooltip("Speed multiplier by wound count; [0] is unwounded.")] public float[] WoundSpeedFactors;

            [Header("Turning (°/s)")]
            [Tooltip("Max turn speed while calm.")] public float CalmTurnRate;
            [Tooltip("Max turn speed while panicking (higher = sharper escapes).")] public float PanicTurnRate;

            [Header("Calm")]
            [Tooltip("Dogs graze within this radius of the herd center (m).")] public float GrazeRadius;
            [Tooltip("Graze/stand duration (s).")] public Vector2 GrazeSeconds;
            [Tooltip("The herd center roams once per this many seconds.")] public Vector2 RoamIntervalSeconds;
            [Tooltip("How far the center roams (m).")] public Vector2 RoamDistance;
            [Tooltip("The center never goes farther than this from home (spawn point).")] public float HomeLeash;
            [Tooltip("Calm dogs keep this margin from anomalies (m).")] public float FrostAvoidMargin;

            [Header("Alert")]
            [Tooltip("A running player closer than this puts the herd on alert (m).")] public float AlertRadius;
            [Tooltip("Player speed (m/s) that counts as running. Walk is 3.5, sprint 6.5.")] public float AlertSpeed;
            [Tooltip("Alert dogs trot away until this far from the player (m).")] public float AlertKeepDistance;
            [Tooltip("Alert lingers this long after the trigger is gone (s).")] public float AlertSeconds;

            [Header("Panic")]
            [Tooltip("Flee from players closer than this (m).")] public float PanicThreatRadius;
            [Tooltip("Panic can end only when every threat is farther than this (m).")] public float PanicCalmRadius;
            [Tooltip("...and stays that way for this long (s).")] public float PanicCalmSeconds;
            [Tooltip("A monster (hunter) closer than this causes panic without a hit.")] public float MonsterScareRadius;
            [Tooltip("A moving train closer than this to any dog panics the herd (m, from the train body).")] public float TrainScareRadius;
            [Tooltip("The train scares only above this speed (m/s); a parked train is scenery.")] public float TrainScareMinSpeed;
            [Tooltip("Pull toward the herd center while panicking (0..1).")] public float PanicCohesion;
            [Tooltip("A pursuer closer than this makes the dog jink.")] public float JinkRadius;
            [Tooltip("Time between jinks (s, random in range).")] public Vector2 JinkInterval;
            [Tooltip("Sidestep angle of a jink (°, random in range).")] public Vector2 JinkAngle;
            [Tooltip("How long one jink lasts (s).")] public float JinkSeconds;

            [Header("Steering")]
            [Tooltip("Dogs push apart when closer than this (m).")] public float SeparationRadius;
            [Tooltip("How far ahead the graph validates a direction (m).")] public float ProbeDistance;
            [Tooltip("Hard minimum gap between dog centers (m); closer pairs are pushed apart directly.")] public float MinGap;

            [Header("Attack (aggressive / retaliating herds)")]
            [Tooltip("An aggressive herd charges a player on foot within this (m).")] public float AggroRadius;
            [Tooltip("The pack gives up a target farther than this (m).")] public float AttackLeash;
            [Tooltip("Charge speed (m/s).")] public float AttackSpeed;
            [Tooltip("Turn rate while attacking (deg/s).")] public float AttackTurnRate;
            [Tooltip("Ring radius the pack spreads around its target (m).")] public float RingRadius;
            [Tooltip("A bite lands from this planar distance to the target (m).")] public float BiteReach;
            [Tooltip("Damage per bite (HP of 100).")] public int BiteDamage;
            [Tooltip("Per-dog seconds between bites (random range).")] public Vector2 BiteInterval;
            [Tooltip("After breaking (sheltered target, lost target) the herd won't re-aggro for this long (s).")] public float AggroCooldown;

            public static Tuning Default => new()
            {
                WalkSpeed = 1.2f,
                TrotSpeed = 2.8f,
                RunSpeed = 5.2f,
                BoltSpeed = 6.2f,
                BoltSeconds = 0.8f,
                TiredSpeed = 3.2f,
                PanicStaminaSeconds = 12f,
                WoundSpeedFactors = new[] { 1f, 0.92f, 0.82f },
                CalmTurnRate = 200f,
                PanicTurnRate = 320f,
                GrazeRadius = 6f,
                GrazeSeconds = new Vector2(2f, 6f),
                RoamIntervalSeconds = new Vector2(25f, 45f),
                RoamDistance = new Vector2(10f, 22f),
                HomeLeash = 40f,
                FrostAvoidMargin = 3f,
                AlertRadius = 13f,
                AlertSpeed = 4.8f,
                AlertKeepDistance = 18f,
                AlertSeconds = 4f,
                PanicThreatRadius = 35f,
                PanicCalmRadius = 28f,
                PanicCalmSeconds = 6f,
                MonsterScareRadius = 25f,
                TrainScareRadius = 12f,
                TrainScareMinSpeed = 1f,
                PanicCohesion = 0.25f,
                JinkRadius = 4.5f,
                JinkInterval = new Vector2(0.9f, 1.6f),
                JinkAngle = new Vector2(35f, 55f),
                JinkSeconds = 0.35f,
                SeparationRadius = 1.3f,
                ProbeDistance = 3f,
                MinGap = 0.85f,
                AggroRadius = 16f,
                AttackLeash = 40f,
                AttackSpeed = 5.6f,
                AttackTurnRate = 420f,
                RingRadius = 1.05f,
                BiteReach = 1.45f,
                BiteDamage = 12,
                BiteInterval = new Vector2(1.1f, 1.6f),
                AggroCooldown = 25f,
            };

            /// <summary>Tunings serialized before the attack block have zeros there; fill them from Default.</summary>
            public Tuning WithAttackDefaults()
            {
                if (AttackSpeed > 0f && MinGap > 0f) return this;
                Tuning d = Default;
                Tuning t = this;
                t.MinGap = d.MinGap;
                t.AggroRadius = d.AggroRadius;
                t.AttackLeash = d.AttackLeash;
                t.AttackSpeed = d.AttackSpeed;
                t.AttackTurnRate = d.AttackTurnRate;
                t.RingRadius = d.RingRadius;
                t.BiteReach = d.BiteReach;
                t.BiteDamage = d.BiteDamage;
                t.BiteInterval = d.BiteInterval;
                t.AggroCooldown = d.AggroCooldown;
                return t;
            }
        }

        private enum CalmActivity : byte { Graze, Stand, Walk }

        private sealed class Member
        {
            public MeatDog Dog;
            public CalmActivity Activity;
            public float ActivityUntil;
            public Vector3 Spot;
            public List<Vector3> Path;
            public int PathIndex;
            public bool PathPending;
            public float BoltUntil;
            public float ScatterUntil;
            public float ScatterYaw;
            public float PanicRunSeconds;
            public bool Tired;
            public float NextJinkAt;
            public float JinkUntil;
            public float JinkSign;
            public float JinkDegrees;
            public Vector3 CachedDirection;
            public Vector3 CachedFor;
            public float CachedUntil;
            public float NextBiteAt;
        }

        // Harpoon-kill scatter: how long the herd bolts apart, and the fan of headings off "away from the carcass" (°).
        private const float ScatterSeconds = 8f;
        private const float ScatterAngleMin = 25f;
        private const float ScatterAngleMax = 85f;

        private static readonly float[] FanAngles = { 0f, 25f, -25f, 50f, -50f, 80f, -80f, 115f, -115f, 150f, -150f };

        private readonly List<Member> _members = new();
        private readonly Tuning _tuning;
        private readonly CreatureNavGrid _nav;

        private Vector3 _anchor;
        private float _nextRoamAt;
        private float _moodSince;
        private float _lastThreatSeenAt;
        private float _alertUntil;
        private float _scatterUntil;
        private Vector3 _lastThreat;
        private float _trainThreatUntil;
        private Vector3 _trainLateral;
        private PlayerComponentsContainer _target;
        private float _aggroBlockedUntil;
        private float _nextGrowlAt;
        private const float GrowlMinSeconds = 7f, GrowlMaxSeconds = 14f; // per herd: one dog growls, then a long pause
        private bool _broken;

        /// <summary>Server: mating season. Charges a nearby player on foot unprovoked.</summary>
        public bool Aggressive { get; set; }
        /// <summary>Server: strikes back at whoever wounds a member (instead of panicking).</summary>
        public bool Retaliates { get; set; }
        /// <summary>Server: a member died; the pack never attacks again and behaves like a plain herd.</summary>
        public bool IsBroken => _broken;
        public PlayerComponentsContainer Server_Target => Mood == MeatDogHerdMood.Attack ? _target : null;

        // The train is not in the threat list (it is a body, not a point): this long after the last sighting the
        // panic flees the train point instead of the nearest player (often a passenger on that same train).
        private const float TrainThreatHoldSeconds = 1.5f;

        // How far a dog stranded off the walkable grid looks for land (m).
        private const float StrandedSearchRadius = 60f;

        /// <summary>Herd spawn point.</summary>
        public Vector3 Home { get; private set; }

        /// <summary>Route offset where the herd spawned; the director culls herds left behind by it.</summary>
        public float RouteOffset { get; }


        public MeatDogHerdMood Mood { get; private set; } = MeatDogHerdMood.Calm;
        public int AliveCount => _members.Count;
        /// <summary>Server-only. Dogs queued by MeatDogDirector that have not spawned yet.</summary>
        public int Server_PendingDogs { get; set; }
        public bool IsEmpty => _members.Count == 0;
        public Vector3 Anchor => _anchor;

        public Vector3 Centroid
        {
            get
            {
                if (_members.Count == 0) return _anchor;
                Vector3 sum = Vector3.zero;
                foreach (Member m in _members) sum += m.Dog.transform.position;
                return sum / _members.Count;
            }
        }

        public IEnumerable<MeatDog> Dogs
        {
            get { foreach (Member m in _members) yield return m.Dog; }
        }

        public MeatDogHerd(Vector3 home, float routeOffset, Tuning tuning, CreatureNavGrid nav)
        {
            Home = home;
            RouteOffset = routeOffset;
            _anchor = home;
            _tuning = tuning.WithAttackDefaults();
            _nav = nav;
            _nextRoamAt = Time.time + Random.Range(tuning.RoamIntervalSeconds.x, tuning.RoamIntervalSeconds.y);
        }

        public void Server_Add(MeatDog dog)
        {
            dog.Server_Herd = this;
            _members.Add(new Member
            {
                Dog = dog,
                Activity = CalmActivity.Stand,
                ActivityUntil = Time.time + Random.Range(0.2f, 2f),
                Spot = dog.transform.position,
            });
        }

        /// <summary>World rebase: move every cached world point by <paramref name="delta"/> (dogs moved with the scene).</summary>
        public void Server_Shift(Vector3 delta)
        {
            Home += delta;
            _anchor += delta;
            _lastThreat += delta;
            foreach (Member m in _members)
            {
                m.Spot += delta; // a pending A* result for the old spot is then dropped by BeginWalk's callback
                if (m.Path != null)
                    for (int i = 0; i < m.Path.Count; i++) m.Path[i] += delta;
                m.CachedUntil = 0f;
            }
        }

        /// <summary>The dog left the network (death, despawn); forget it.</summary>
        public void Server_Forget(MeatDog dog) => _members.RemoveAll(m => m.Dog == dog);

        private bool CanAttack => (Aggressive || Retaliates) && !_broken && Time.time >= _aggroBlockedUntil;

        private void BeginAttack(PlayerComponentsContainer target)
        {
            _target = target;
            if (Mood == MeatDogHerdMood.Attack) return;
            Mood = MeatDogHerdMood.Attack;
            _moodSince = Time.time;
            float now = Time.time;
            _nextGrowlAt = now; // the charge opens with a growl
            foreach (Member m in _members)
            {
                m.Path = null;
                m.CachedUntil = 0f;
                m.NextBiteAt = now + Random.Range(0.2f, _tuning.BiteInterval.y);
            }
        }

        /// <summary>The target got away (sheltered on the train, out of the leash, dead): run off, no re-aggro for a while.</summary>
        private void BreakOff(Vector3 from)
        {
            _target = null;
            _aggroBlockedUntil = Time.time + _tuning.AggroCooldown;
            Mood = MeatDogHerdMood.Calm;
            Panic(from);
        }

        /// <summary>Server-only (cheats). Start an attack on <paramref name="target"/> regardless of flags.</summary>
        public void Server_Attack(PlayerComponentsContainer target)
        {
            if (target == null || _broken) return;
            _aggroBlockedUntil = 0f;
            BeginAttack(target);
        }

        public void Server_OnMemberWounded(MeatDog dog, Vector3 from, PlayerComponentsContainer attacker)
        {
            if (CanAttack && attacker != null && !attacker.Health.IsDead)
            {
                BeginAttack(attacker);
                return;
            }
            Member m = Find(dog);
            if (m != null) m.BoltUntil = Time.time + _tuning.BoltSeconds;
            Panic(from);
        }

        public void Server_OnMemberDied(MeatDog dog, MeatDogDeath cause)
        {
            // A frozen herdmate is not a trigger, so herding into the ice keeps working.
            if (cause == MeatDogDeath.Frost) return;
            // A dead herdmate breaks the pack for good: everyone runs, nobody comes back for more.
            _broken = true;
            _target = null;
            if (Mood == MeatDogHerdMood.Attack) Mood = MeatDogHerdMood.Calm; // so Panic() below resets members
            Panic(dog.transform.position);
            if (cause == MeatDogDeath.Harpoon) Scatter(dog);
        }

        /// <summary>A silent kill from afar: no pursuer to flee, so the herd bolts apart in a fan for a fixed time.</summary>
        private void Scatter(MeatDog victim)
        {
            float now = Time.time;
            _scatterUntil = now + ScatterSeconds;
            foreach (Member m in _members)
            {
                if (m.Dog == victim) continue;
                m.BoltUntil = now + _tuning.BoltSeconds;
                m.ScatterUntil = _scatterUntil;
                m.ScatterYaw = (Random.value < 0.5f ? -1f : 1f) * Random.Range(ScatterAngleMin, ScatterAngleMax);
                m.Tired = false;
                m.PanicRunSeconds = 0f;
                m.CachedUntil = 0f;
            }
        }

        /// <summary>Server-only. Panic as if struck from <paramref name="from"/> (cheats, hunter).</summary>
        public void Server_Panic(Vector3 from) => Panic(from);

        private void Panic(Vector3 from)
        {
            _lastThreat = from;
            _lastThreatSeenAt = Time.time;
            if (Mood == MeatDogHerdMood.Panic) return;
            Mood = MeatDogHerdMood.Panic;
            _moodSince = Time.time;
            foreach (Member m in _members)
            {
                m.Path = null;
                m.PanicRunSeconds = 0f;
                m.Tired = false;
                m.CachedUntil = 0f;
            }
        }

        /// <summary>
        /// Server-only. Brain tick for a moving train: the dog nearest to its body decides; inside TrainScareRadius
        /// the herd panics away from the closest train point.
        /// </summary>
        public void Server_ThinkTrain(ReadOnlySpan<Collider> trainBody, Vector3 trainForward)
        {
            float best = _tuning.TrainScareRadius;
            Vector3 bestPoint = default;
            bool found = false;
            foreach (Member m in _members)
            {
                if (m.Dog == null) continue;
                Vector3 pos = m.Dog.transform.position;
                foreach (Collider c in trainBody)
                {
                    if (c == null || !c.enabled) continue;
                    Vector3 p = c is MeshCollider { convex: false } ? c.bounds.ClosestPoint(pos) : c.ClosestPoint(pos);
                    float d = PlanarDistance(p, pos);
                    if (d > best) continue;
                    best = d;
                    bestPoint = p;
                    found = true;
                }
            }
            if (!found) return;

            float now = Time.time;
            trainForward.y = 0f;
            _trainLateral = Vector3.Cross(Vector3.up, trainForward).normalized;
            _trainThreatUntil = now + TrainThreatHoldSeconds;
            _lastThreatSeenAt = now;
            Panic(bestPoint); // also refreshes _lastThreat during an ongoing panic
        }

        /// <summary>Server-only. Brain tick: evaluates threats and updates the mood.</summary>
        public void Server_Think(List<MeatDogThreat> threats)
        {
            if (_members.Count == 0) return;
            Vector3 center = Centroid;
            float now = Time.time;

            bool threatInPanicRange = false;
            bool sprinterNear = false;
            float nearest = float.MaxValue;
            foreach (MeatDogThreat t in threats)
            {
                float d = PlanarDistance(t.Position, center);
                if (t.IsMonster && d <= _tuning.MonsterScareRadius) Panic(t.Position);
                if (d <= _tuning.PanicCalmRadius) threatInPanicRange = true;
                if (!t.IsMonster && t.Weighed(d) <= _tuning.AlertRadius && t.PlanarSpeed >= _tuning.AlertSpeed) sprinterNear = true;
                if (!t.IsMonster && d < nearest)
                {
                    nearest = d;
                    if (Mood != MeatDogHerdMood.Calm) _lastThreat = t.Position;
                }
            }

            if (Mood == MeatDogHerdMood.Attack)
            {
                ThinkAttack(threats, center);
                return;
            }

            // Mating season: a player on foot close by gets charged, even while the herd is wary or mid-panic.
            if (Aggressive && CanAttack && Mood != MeatDogHerdMood.Panic)
            {
                PlayerComponentsContainer prey = NearestPrey(threats, center, _tuning.AggroRadius);
                if (prey != null)
                {
                    BeginAttack(prey);
                    return;
                }
            }

            switch (Mood)
            {
                case MeatDogHerdMood.Panic:
                    if (threatInPanicRange) _lastThreatSeenAt = now;
                    else if (now >= _scatterUntil && now - _lastThreatSeenAt >= _tuning.PanicCalmSeconds) Calm(center);
                    break;

                case MeatDogHerdMood.Alert:
                    if (sprinterNear) _alertUntil = now + _tuning.AlertSeconds;
                    else if (now >= _alertUntil) Calm(center);
                    break;

                default:
                    if (sprinterNear)
                    {
                        Mood = MeatDogHerdMood.Alert;
                        _moodSince = now;
                        _alertUntil = now + _tuning.AlertSeconds;
                        foreach (MeatDogThreat t in threats)
                            if (!t.IsMonster && t.Weighed(PlanarDistance(t.Position, center)) <= _tuning.AlertRadius) { _lastThreat = t.Position; break; }
                    }
                    else if (now >= _nextRoamAt) Roam(center);
                    break;
            }
        }

        private void ThinkAttack(List<MeatDogThreat> threats, Vector3 center)
        {
            bool found = false;
            MeatDogThreat current = default;
            foreach (MeatDogThreat t in threats)
                if (t.Player != null && t.Player == _target) { current = t; found = true; break; }

            // Target dead or gone: pick the next player on foot near the pack, else disperse.
            if (!found)
            {
                PlayerComponentsContainer next = NearestPrey(threats, center, _tuning.AggroRadius);
                if (next != null) { _target = next; return; }
                BreakOff(center);
                return;
            }

            _lastThreat = current.Position;
            float now = Time.time;
            if (now >= _nextGrowlAt && _members.Count > 0)
            {
                _nextGrowlAt = now + Random.Range(GrowlMinSeconds, GrowlMaxSeconds);
                _members[Random.Range(0, _members.Count)].Dog?.Server_Growl();
            }
            if (current.OnTrain) { BreakOff(current.Position); return; } // sheltered aboard: the crowd scatters
            if (current.Weighed(PlanarDistance(current.Position, center)) > _tuning.AttackLeash) BreakOff(current.Position);
        }

        private static PlayerComponentsContainer NearestPrey(List<MeatDogThreat> threats, Vector3 center, float radius)
        {
            PlayerComponentsContainer best = null;
            float bestD = radius;
            foreach (MeatDogThreat t in threats)
            {
                if (t.Player == null || t.OnTrain) continue;
                float d = t.Weighed(PlanarDistance(t.Position, center)); // Executive boots: noticed farther, picked first
                if (d > bestD) continue;
                bestD = d;
                best = t.Player;
            }
            return best;
        }

        private void Calm(Vector3 center)
        {
            Mood = MeatDogHerdMood.Calm;
            _moodSince = Time.time;
            // New pasture is where the herd stopped, if suitable; otherwise keep the old one.
            if (IsGoodPasture(center)) _anchor = center;
            _nextRoamAt = Time.time + Random.Range(_tuning.RoamIntervalSeconds.x, _tuning.RoamIntervalSeconds.y);
            foreach (Member m in _members)
            {
                m.Activity = CalmActivity.Stand;
                m.ActivityUntil = Time.time + Random.Range(0.5f, 2.5f);
                m.Path = null;
                m.Tired = false;
                m.PanicRunSeconds = 0f;
            }
        }

        private void Roam(Vector3 center)
        {
            _nextRoamAt = Time.time + Random.Range(_tuning.RoamIntervalSeconds.x, _tuning.RoamIntervalSeconds.y);
            for (int attempt = 0; attempt < 8; attempt++)
            {
                Vector2 dir = Random.insideUnitCircle.normalized;
                Vector3 candidate = center + new Vector3(dir.x, 0f, dir.y) * Random.Range(_tuning.RoamDistance.x, _tuning.RoamDistance.y);
                if (PlanarDistance(candidate, Home) > _tuning.HomeLeash) continue;
                if (!_nav.TryGetWalkable(candidate, 2f, out Vector3 walkable) || !IsGoodPasture(walkable)) continue;
                _anchor = walkable;
                return;
            }
        }

        private bool IsGoodPasture(Vector3 point) => !InAnyFrost(point, _tuning.FrostAvoidMargin + _tuning.GrazeRadius);

        /// <summary>Server-only. Per frame: gives each dog a direction, speed, and pose.</summary>
        public void Server_Steer(List<MeatDogThreat> threats, float dt)
        {
            for (int i = _members.Count - 1; i >= 0; i--)
            {
                Member m = _members[i];
                if (m.Dog == null || !m.Dog.IsAlive) { _members.RemoveAt(i); continue; }

                switch (Mood)
                {
                    case MeatDogHerdMood.Attack: SteerAttack(m, i, dt); break;
                    case MeatDogHerdMood.Panic: SteerPanic(m, threats, dt); break;
                    case MeatDogHerdMood.Alert: SteerAlert(m, dt); break;
                    default: SteerCalm(m, dt); break;
                }
            }
            ResolveOverlaps();
        }

        /// <summary>
        /// Steering separation is soft and loses to a strong goal (a pack converging on one player), so bodies
        /// still sank into each other. Push any pair closer than MinGap apart directly, half each.
        /// </summary>
        private void ResolveOverlaps()
        {
            float gap = _tuning.MinGap;
            for (int a = 0; a < _members.Count; a++)
            {
                MeatDog da = _members[a].Dog;
                if (da == null || !da.IsAlive) continue;
                for (int b = a + 1; b < _members.Count; b++)
                {
                    MeatDog db = _members[b].Dog;
                    if (db == null || !db.IsAlive) continue;
                    Vector3 d = da.transform.position - db.transform.position;
                    d.y = 0f;
                    float dist = d.magnitude;
                    if (dist >= gap) continue;
                    Vector3 n = dist > 0.0001f ? d / dist : Quaternion.Euler(0f, a * 97f, 0f) * Vector3.forward;
                    Vector3 push = n * ((gap - dist) * 0.5f);
                    da.Server_Nudge(push);
                    db.Server_Nudge(-push);
                }
            }
        }

        private void SteerAttack(Member m, int index, float dt)
        {
            MeatDog dog = m.Dog;
            if (_target == null || _target.Root == null)
            {
                dog.Server_Step(Vector3.zero, 0f, _tuning.AttackTurnRate, MeatDogPose.Idle, dt);
                return;
            }

            Vector3 pos = dog.transform.position;
            Vector3 prey = _target.Root.position;
            Vector3 toPrey = prey - pos;
            toPrey.y = 0f;
            float distance = toPrey.magnitude;

            // Each dog owns a slot on a ring around the prey, fanned from the pack's approach side,
            // so they surround the player instead of queueing into one point.
            Vector3 fromPrey = Centroid - prey;
            fromPrey.y = 0f;
            float baseYaw = fromPrey.sqrMagnitude > 0.01f ? Mathf.Atan2(fromPrey.x, fromPrey.z) * Mathf.Rad2Deg : 0f;
            int n = Mathf.Max(1, _members.Count);
            float slotYaw = baseYaw + (index - (n - 1) * 0.5f) * Mathf.Min(70f, 360f / n);
            Vector3 slot = prey + Quaternion.Euler(0f, slotYaw, 0f) * Vector3.forward * _tuning.RingRadius;

            float now = Time.time;
            if (distance <= _tuning.BiteReach)
            {
                // In reach: hold the slot facing the prey, bite on the per-dog timer.
                Vector3 toSlot = slot - pos;
                toSlot.y = 0f;
                bool facing = Vector3.Dot(dog.Forward, toPrey / Mathf.Max(distance, 0.0001f)) > 0.6f;
                if (now >= m.NextBiteAt && facing)
                {
                    m.NextBiteAt = now + ThreatAttention.Delay(_target, Random.Range(_tuning.BiteInterval.x, _tuning.BiteInterval.y));
                    dog.Server_Bite(_target, _tuning.BiteDamage);
                }
                // Turn to the prey; shuffle toward the slot only when clearly off it.
                Vector3 face = toSlot.magnitude > 0.35f ? toSlot.normalized * 0.5f + toPrey.normalized : toPrey;
                // Scale with the gap so a walking player cannot outpace a dog holding its slot.
                float shuffle = toSlot.magnitude > 0.35f ? Mathf.Min(_tuning.AttackSpeed, _tuning.WalkSpeed + toSlot.magnitude * 4f) * WoundFactor(dog.Wounds) : 0f;
                dog.Server_Step(face, shuffle, _tuning.AttackTurnRate, shuffle > 0f ? MeatDogPose.Walk : MeatDogPose.Idle, dt);
                return;
            }

            // Far: charge straight in; close: curl onto the slot.
            Vector3 goal = distance > 2.2f ? prey : slot;
            Vector3 to = goal - pos;
            to.y = 0f;
            Vector3 desired = to.normalized + Separation(m) * 1.2f;
            Vector3 dir = PickDirection(m, pos, desired, avoidFrost: false);
            // Full charge speed until in bite reach: the old trot inside 3 m (2.8 m/s) let a walking player outrun the pack.
            float speed = _tuning.AttackSpeed * WoundFactor(dog.Wounds);
            dog.Server_Step(dir, dir == Vector3.zero ? 0f : speed, _tuning.AttackTurnRate,
                speed > _tuning.TrotSpeed + 0.1f ? MeatDogPose.Run : MeatDogPose.Trot, dt);
        }

        private void SteerCalm(Member m, float dt)
        {
            MeatDog dog = m.Dog;
            Vector3 pos = dog.transform.position;
            float now = Time.time;

            if (m.Activity != CalmActivity.Walk && now >= m.ActivityUntil)
            {
                // Never graze twice in a row: the Graze clip doesn't loop and wouldn't replay.
                float roll = Random.value;
                if (m.Activity == CalmActivity.Graze && roll >= 0.4f && roll < 0.85f) roll = 0.9f;
                bool farFromHerd = PlanarDistance(pos, _anchor) > _tuning.GrazeRadius * 1.3f;
                if (farFromHerd || roll < 0.4f) BeginWalk(m, PickGrazeSpot());
                else if (roll < 0.85f) Begin(m, CalmActivity.Graze, Mathf.Max(4f, Random.Range(_tuning.GrazeSeconds.x, _tuning.GrazeSeconds.y)));
                else Begin(m, CalmActivity.Stand, Random.Range(_tuning.GrazeSeconds.x, _tuning.GrazeSeconds.y));
            }

            if (m.Activity != CalmActivity.Walk)
            {
                dog.Server_Step(Vector3.zero, 0f, _tuning.CalmTurnRate,
                    m.Activity == CalmActivity.Graze ? MeatDogPose.Graze : MeatDogPose.Idle, dt);
                return;
            }

            Vector3 target = NextWaypoint(m, pos);
            Vector3 to = target - pos;
            to.y = 0f;
            if (to.magnitude < 0.6f && (m.Path == null || m.PathIndex >= m.Path.Count))
            {
                Begin(m, CalmActivity.Graze, Mathf.Max(4f, Random.Range(_tuning.GrazeSeconds.x, _tuning.GrazeSeconds.y)));
                dog.Server_Step(Vector3.zero, 0f, _tuning.CalmTurnRate, MeatDogPose.Graze, dt);
                return;
            }

            Vector3 desired = to.normalized + Separation(m) * 0.6f;
            Vector3 dir = PickDirection(m, pos, desired, avoidFrost: true);
            if (dir == Vector3.zero)
            {
                // Stuck: stand, then pick another spot.
                Begin(m, CalmActivity.Stand, 1f);
                dog.Server_Step(Vector3.zero, 0f, _tuning.CalmTurnRate, MeatDogPose.Idle, dt);
                return;
            }
            dog.Server_Step(dir, _tuning.WalkSpeed, _tuning.CalmTurnRate, MeatDogPose.Walk, dt);
        }

        private void SteerAlert(Member m, float dt)
        {
            MeatDog dog = m.Dog;
            Vector3 pos = dog.transform.position;
            Vector3 away = pos - _lastThreat;
            away.y = 0f;
            float distance = away.magnitude;

            if (distance >= _tuning.AlertKeepDistance)
            {
                // Far enough: stand facing the threat.
                dog.Server_Step(-away.normalized, 0f, _tuning.CalmTurnRate, MeatDogPose.Idle, dt);
                return;
            }

            Vector3 desired = away.normalized + Cohesion(pos) * 0.3f + Separation(m) * 0.8f;
            Vector3 dir = PickDirection(m, pos, desired, avoidFrost: true);
            dog.Server_Step(dir, dir == Vector3.zero ? 0f : _tuning.TrotSpeed, _tuning.CalmTurnRate, MeatDogPose.Trot, dt);
        }

        private void SteerPanic(Member m, List<MeatDogThreat> threats, float dt)
        {
            MeatDog dog = m.Dog;
            Vector3 pos = dog.transform.position;
            float now = Time.time;

            // Flee the nearest player in range, or else the last threat.
            Vector3 threat = _lastThreat;
            float threatDistance = PlanarDistance(threat, pos);
            bool fleeingTrain = now < _trainThreatUntil;
            foreach (MeatDogThreat t in threats)
            {
                if (fleeingTrain) break;
                float d = PlanarDistance(t.Position, pos);
                if (d < threatDistance && d <= _tuning.PanicThreatRadius) { threat = t.Position; threatDistance = d; }
            }

            Vector3 away = pos - threat;
            away.y = 0f;
            // Away from the closest train point would send a dog ahead of the locomotive running down the track
            // with the train catching up: flee sideways off the rails instead.
            if (fleeingTrain && _trainLateral != Vector3.zero)
                away = _trainLateral * (Vector3.Dot(pos - threat, _trainLateral) >= 0f ? 1f : -1f);
            if (away.sqrMagnitude < 0.0001f) away = dog.Forward;
            bool scattering = now < m.ScatterUntil;
            Vector3 desired = away.normalized + (scattering ? Vector3.zero : Cohesion(pos) * _tuning.PanicCohesion) + Separation(m);
            if (scattering) desired = Quaternion.Euler(0f, m.ScatterYaw, 0f) * desired;

            // Jinking near a pursuer costs the dog ground, letting the chaser cut corners.
            if (threatDistance <= _tuning.JinkRadius)
            {
                if (now >= m.NextJinkAt)
                {
                    m.JinkSign = Random.value < 0.5f ? -1f : 1f;
                    m.JinkDegrees = Random.Range(_tuning.JinkAngle.x, _tuning.JinkAngle.y);
                    m.JinkUntil = now + _tuning.JinkSeconds;
                    m.NextJinkAt = now + Random.Range(_tuning.JinkInterval.x, _tuning.JinkInterval.y);
                    m.CachedUntil = 0f;
                }
                if (now < m.JinkUntil)
                    desired = Quaternion.Euler(0f, m.JinkSign * m.JinkDegrees, 0f) * desired;
            }

            float speed = _tuning.RunSpeed;
            bool calming = threatDistance > _tuning.PanicCalmRadius && !scattering;
            if (calming) speed = _tuning.TrotSpeed;
            if (m.Tired) speed = Mathf.Min(speed, _tuning.TiredSpeed);
            if (now < m.BoltUntil) speed = _tuning.BoltSpeed;
            speed *= WoundFactor(dog.Wounds);

            if (dog.Server_Speed > _tuning.TrotSpeed + 0.1f)
            {
                m.PanicRunSeconds += dt;
                if (m.PanicRunSeconds >= _tuning.PanicStaminaSeconds) m.Tired = true;
            }

            Vector3 dir = PickDirection(m, pos, desired, avoidFrost: false);
            dog.Server_Step(dir, dir == Vector3.zero ? 0f : speed, _tuning.PanicTurnRate,
                speed > _tuning.TrotSpeed + 0.1f ? MeatDogPose.Run : MeatDogPose.Trot, dt);
        }

        private static void Begin(Member m, CalmActivity activity, float seconds)
        {
            m.Activity = activity;
            m.ActivityUntil = Time.time + seconds;
            m.Path = null;
        }

        private void BeginWalk(Member m, Vector3 spot)
        {
            m.Activity = CalmActivity.Walk;
            m.Spot = spot;
            m.Path = null;
            m.PathIndex = 0;
            m.CachedUntil = 0f;

            // Direct route blocked (house, station, anomaly): ask A* for a path.
            Vector3 pos = m.Dog.transform.position;
            if (_nav.IsClear(pos, spot) && !SegmentCrossesFrost(pos, spot)) return;
            m.PathPending = true;
            Member captured = m;
            _nav.RequestPath(pos, spot, points =>
            {
                captured.PathPending = false;
                if (captured.Activity != CalmActivity.Walk || captured.Spot != spot) return;
                captured.Path = points;
                captured.PathIndex = 0;
            });
        }

        private Vector3 NextWaypoint(Member m, Vector3 pos)
        {
            if (m.Path == null) return m.Spot;
            while (m.PathIndex < m.Path.Count && PlanarDistance(m.Path[m.PathIndex], pos) < 1f) m.PathIndex++;
            // Cut the corner if the next point is directly reachable (one check per frame).
            if (m.PathIndex + 1 < m.Path.Count && _nav.IsClear(pos, m.Path[m.PathIndex + 1])) m.PathIndex++;
            return m.PathIndex < m.Path.Count ? m.Path[m.PathIndex] : m.Spot;
        }

        private Vector3 PickGrazeSpot()
        {
            for (int attempt = 0; attempt < 6; attempt++)
            {
                Vector2 r = Random.insideUnitCircle * _tuning.GrazeRadius;
                Vector3 candidate = _anchor + new Vector3(r.x, 0f, r.y);
                if (InAnyFrost(candidate, _tuning.FrostAvoidMargin)) continue;
                if (_nav.TryGetWalkable(candidate, 1.5f, out Vector3 walkable)) return walkable;
            }
            return _anchor;
        }

        /// <summary>
        /// Turns the desired direction into a walkable one: the first fan angle the graph clears for ProbeDistance
        /// (optionally avoiding anomalies). Cached for 0.25 s to avoid a linecast per dog per frame. Zero means stuck.
        /// </summary>
        private Vector3 PickDirection(Member m, Vector3 pos, Vector3 desired, bool avoidFrost)
        {
            desired.y = 0f;
            if (desired.sqrMagnitude < 0.0001f) return Vector3.zero;
            desired.Normalize();

            float now = Time.time;
            if (now < m.CachedUntil && Vector3.Dot(m.CachedFor, desired) > 0.95f) return m.CachedDirection;

            Vector3 result = Vector3.zero;
            foreach (float angle in FanAngles)
            {
                Vector3 dir = Quaternion.Euler(0f, angle, 0f) * desired;
                Vector3 probe = pos + dir * _tuning.ProbeDistance;
                if (avoidFrost && InAnyFrost(probe, _tuning.FrostAvoidMargin * 0.5f) && !InAnyFrost(pos, 0f)) continue;
                if (!_nav.IsClear(pos, probe)) continue;
                result = dir;
                break;
            }

            // Every probe blocked means the dog stands on an unwalkable node (the bank slope, or the lake ice, which
            // the grid treats as unwalkable): a graph linecast from there always fails, so it froze forever.
            // Head for the nearest walkable node instead, however far (the ice can be tens of meters wide).
            if (result == Vector3.zero && _nav.TryGetWalkable(pos, StrandedSearchRadius, out Vector3 walkable))
            {
                Vector3 back = walkable - pos;
                back.y = 0f;
                if (back.sqrMagnitude > 0.04f) result = back.normalized;
            }

            m.CachedDirection = result;
            m.CachedFor = desired;
            m.CachedUntil = now + 0.25f;
            return result;
        }

        private Vector3 Separation(Member self)
        {
            Vector3 push = Vector3.zero;
            Vector3 pos = self.Dog.transform.position;
            float r = _tuning.SeparationRadius;
            foreach (Member other in _members)
            {
                if (other == self || other.Dog == null) continue;
                Vector3 d = pos - other.Dog.transform.position;
                d.y = 0f;
                float dist = d.magnitude;
                if (dist >= r || dist < 0.0001f) continue;
                push += d / dist * (1f - dist / r);
            }
            return push;
        }

        private Vector3 Cohesion(Vector3 pos)
        {
            Vector3 to = Centroid - pos;
            to.y = 0f;
            return to.sqrMagnitude > 1f ? to.normalized : to;
        }

        private float WoundFactor(int wounds)
        {
            float[] f = _tuning.WoundSpeedFactors;
            if (f == null || f.Length == 0) return 1f;
            return f[Mathf.Clamp(wounds, 0, f.Length - 1)];
        }

        private Member Find(MeatDog dog)
        {
            foreach (Member m in _members)
                if (m.Dog == dog) return m;
            return null;
        }

        private static bool InAnyFrost(Vector3 point, float margin)
        {
            foreach (FrostAnomalyZone zone in FrostAnomalyZone.All)
                if (zone != null && zone.ContainsPlanar(point, margin)) return true;
            return false;
        }

        private bool SegmentCrossesFrost(Vector3 from, Vector3 to)
        {
            const int samples = 6;
            for (int i = 1; i <= samples; i++)
                if (InAnyFrost(Vector3.Lerp(from, to, i / (float)samples), _tuning.FrostAvoidMargin * 0.5f)) return true;
            return false;
        }

        private static float PlanarDistance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x, dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }
    }
}
