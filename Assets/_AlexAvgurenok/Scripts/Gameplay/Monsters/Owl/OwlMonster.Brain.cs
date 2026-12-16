using Unity.Scripting.LifecycleManagement;
using System.Collections.Generic;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Avgurenok.Gameplay
{
    /// <summary>Server brain: visit timeline, flight, target lottery and the attack sequence up to the commit.</summary>
    public partial class OwlMonster
    {
        /// <summary>Cheats: every attack is this kind (null = random). Survives restarts.</summary>
        [NoAutoStaticsCleanup]
        public static OwlAttack? Server_CheatForcedAttack { get; set; }

        /// <summary>Cheats: fixed commit window in seconds (0 = normal shrinking window).</summary>
        [NoAutoStaticsCleanup]
        public static float Server_CheatWindow { get; set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Server_CheatForcedAttack = null;
            Server_CheatWindow = 0f;
        }

        private readonly List<PlayerComponentsContainer> _candidates = new();
        private readonly List<float> _weights = new();

        private TrainAuthority _train;
        private StationDirector _stations;
        private TrainVoiceAudio _horn;

        private Vector3 _velocity;
        private Vector3 _huntCenter;
        private PlayerComponentsContainer _target;
        private ulong _lastTargetId = NoTarget;
        private int _attacksTotal;
        private int _callsDone;
        private float _nextCallAt;
        private float _graceOverride = -1f;
        private float _graceEndsAt = float.MaxValue;
        private float _visitEndsAt = float.MaxValue;
        private float _pauseUntil;
        private float _stateEndsAt;
        private float _approachDeadline;
        private float _homingStartedAt;
        private float _recoverEndsAt;
        private float _flinchEndsAt;
        private float _orbitSign = 1f;
        private bool _feintUsed;
        private bool _feintRolled;
        private bool _killedThisStrike;
        private bool _hitThisStrike;
        private float _pauseBonus;
        private Vector3 _targetVelocity;
        private float _targetTurnRate;
        private Vector3 _lastTargetFeet;
        private bool _trackingTarget;
        private int _dodges;
        private float _anger;
        private bool _anyExposed;
        private bool _anyAlive = true;
        private ushort _nextPlanId = 1;

        /// <summary>Server-only. Seconds of head start left (0 once the hunt is on or before the count ends).</summary>
        public float Server_GraceLeft => _graceEndsAt == float.MaxValue ? 0f : Mathf.Max(0f, _graceEndsAt - Time.time);

        /// <summary>Server-only. 0 calm .. 1 furious; grows while the crew stays outside after the grace.</summary>
        public float Server_Anger => _anger;

        /// <summary>Server-only. Commit window for the next strike.</summary>
        public float Server_Window => Server_CheatWindow > 0f
            ? Server_CheatWindow
            : Mathf.Max(_windowMin, _windowStart - _windowStep * _dodges);

        /// <summary>
        /// Server-only, right after Spawn. Starts the visit: <paramref name="attacks"/> &lt;= 0 rolls the count,
        /// <paramref name="graceSeconds"/> &lt; 0 rolls the head start.
        /// </summary>
        public void Server_BeginVisit(int attacks, float graceSeconds)
        {
            if (!IsServer) return;
            _attacksTotal = attacks > 0 ? Mathf.Min(attacks, byte.MaxValue) : RollAttackCount();
            _attacksLeft.Value = (byte)_attacksTotal;
            _graceOverride = graceSeconds;
            _callsDone = 0;
            _nextCallAt = Time.time + _firstCallDelay;
            _orbitSign = Random.value < 0.5f ? -1f : 1f;
            UpdateHuntCenter();
            Vector3 toCenter = _huntCenter - transform.position;
            toCenter.y = 0f;
            _velocity = toCenter.sqrMagnitude > 0.01f ? toCenter.normalized * _cruiseSpeed : transform.forward * _cruiseSpeed;
            Enter(OwlState.Arrive);
        }

        /// <summary>Server-only. Skips the remaining head start: the hunt starts now.</summary>
        public void Server_SkipGrace()
        {
            if (!IsServer) return;
            _callsDone = _attacksTotal;
            _graceEndsAt = Time.time;
            if (_visitEndsAt == float.MaxValue) _visitEndsAt = Time.time + _visitSeconds;
            _pauseUntil = 0f;
            if (_state.Value == OwlState.Arrive) Enter(OwlState.Circle);
        }

        /// <summary>Server-only. Ends the visit: the owl flies away and despawns.</summary>
        public void Server_Leave()
        {
            if (!IsServer || _state.Value is OwlState.Leave or OwlState.Dead) return;
            ClearTarget();
            Enter(OwlState.Leave);
        }

        private void Server_OnSpawned()
        {
            _registry.Value.TryGetFirst(out _train);
            _registry.Value.TryGetFirst(out _stations);
            if (_registry.Value.TryGetFirst(out _horn) && _horn != null) _horn.OnHornFired += HandleHorn;
        }

        private void Server_OnDespawned()
        {
            if (_horn != null) _horn.OnHornFired -= HandleHorn;
            _horn = null;
        }

        /// <summary>Server-only. A fresh roll from the attack count weights (the director may add to it).</summary>
        public int Server_RollAttackCount() => RollAttackCount();

        private int RollAttackCount()
        {
            int total = 0;
            foreach (int w in _attackCountWeights) total += Mathf.Max(0, w);
            if (total <= 0) return 3;
            int roll = Random.Range(0, total);
            for (int i = 0; i < _attackCountWeights.Length; i++)
            {
                roll -= Mathf.Max(0, _attackCountWeights[i]);
                if (roll < 0) return i + 1;
            }
            return _attackCountWeights.Length;
        }

        private void Enter(OwlState state)
        {
            _state.Value = state;
            _stateSince.Value = Now;
        }

        private void Server_Tick(float dt)
        {
            if (dt <= 0f || _state.Value == OwlState.Dead) return;
            if (_train == null) _registry.Value.TryGetFirst(out _train);
            if (_stations == null) _registry.Value.TryGetFirst(out _stations);

            if (_state.Value != OwlState.Leave && _stations != null && _stations.Phase != StationPhase.Cruising)
                Server_Leave();
            RefreshExposure();
            if (_state.Value != OwlState.Leave && !_anyAlive && Time.time >= _graceEndsAt) Server_Leave();
            TrackTarget(dt);
            TickAnger(dt);

            switch (_state.Value)
            {
                case OwlState.Arrive: TickArrive(dt); break;
                case OwlState.Circle: TickCircle(dt); break;
                case OwlState.Approach: TickApproach(dt); break;
                case OwlState.Lock: TickLock(dt); break;
                case OwlState.Dive: TickDive(dt); break;
                case OwlState.Skim: TickSkim(dt); break;
                case OwlState.Strike: TickStrike(); break;
                case OwlState.Recover: TickRecover(dt); break;
                case OwlState.Flinch: TickFlinch(dt); break;
                case OwlState.Feint: TickClimb(dt, OwlState.Feint); break;
                case OwlState.PullUp: TickClimb(dt, OwlState.PullUp); break;
                case OwlState.Leave: TickLeave(dt); break;
            }
        }

        // --- Visit timeline ---

        private void TickArrive(float dt)
        {
            UpdateHuntCenter();
            Orbit(dt);

            float now = Time.time;
            if (_callsDone < _attacksTotal)
            {
                if (now < _nextCallAt) return;
                CallRpc((byte)_callsDone, (byte)_attacksTotal);
                _callsDone++;
                _nextCallAt = now + _callInterval;
                return;
            }
            if (now < _nextCallAt) return;

            float grace = _graceOverride >= 0f ? _graceOverride : Random.Range(_graceSeconds.x, _graceSeconds.y);
            _graceEndsAt = now + grace;
            _visitEndsAt = _graceEndsAt + _visitSeconds;
            _pauseUntil = _graceEndsAt;
            Enter(OwlState.Circle);
        }

        private void TickCircle(float dt)
        {
            UpdateHuntCenter();
            Orbit(dt);

            float now = Time.time;
            if (now < _pauseUntil) return;
            if (_attacksLeft.Value == 0 || now >= _visitEndsAt)
            {
                Server_Leave();
                return;
            }
            if (TryPickTarget(out PlayerComponentsContainer target)) BeginAttack(target);
        }

        private void TickLeave(float dt)
        {
            Vector3 away = transform.position - _huntCenter;
            away.y = 0f;
            if (away.sqrMagnitude < 1f) away = transform.forward;
            Vector3 goal = transform.position + away.normalized * 60f;
            goal.y = GroundAt(transform.position) + _leaveAltitude;
            Fly(goal, _approachSpeed, dt);

            Vector3 planar = transform.position - _huntCenter;
            planar.y = 0f;
            if (planar.magnitude > _leaveDistance || StateAge > 20f) NetworkObject.Despawn(destroy: true);
        }

        /// <summary>Anger ramps while anyone is outside after the grace; slowly cools while the whole crew hides.</summary>
        private void TickAnger(float dt)
        {
            if (Time.time < _graceEndsAt) return;
            // A Lure Remnant's mark sends the owl straight to full anger.
            if (AnomalyEffects.Server_AnyOwlMark(_registry.Value))
            {
                _anger = 1f;
                return;
            }
            _anger = _anyExposed
                ? Mathf.Min(1f, _anger + dt / _angerRampSeconds)
                : Mathf.Max(0f, _anger - _angerDecayPerSecond * dt);
            // Whole crew hidden: the owl loses interest, the visit clock runs faster.
            if (!_anyExposed && _visitEndsAt != float.MaxValue)
                _visitEndsAt -= dt * (_hiddenVisitBurn - 1f);
        }

        /// <summary>Every tick, in every state: who is alive and who is outside the shelters.</summary>
        private void RefreshExposure()
        {
            bool alive = false, exposed = false;
            foreach (PlayerComponentsContainer player in _registry.Value.GetAll<PlayerComponentsContainer>())
            {
                if (!IsAlivePlayer(player)) continue;
                alive = true;
                if (IsSheltered(_registry.Value, player.Root.position)) continue;
                exposed = true;
                break;
            }
            _anyAlive = alive;
            _anyExposed = exposed;
        }

        private void UpdateHuntCenter()
        {
            Vector3 sum = Vector3.zero;
            int count = 0;
            foreach (PlayerComponentsContainer player in _registry.Value.GetAll<PlayerComponentsContainer>())
            {
                if (!IsAlivePlayer(player) || IsSheltered(_registry.Value, player.Root.position)) continue;
                sum += player.Root.position;
                count++;
            }
            if (count > 0) _huntCenter = sum / count;
            else if (_train != null) _huntCenter = _train.transform.position;
        }

        // --- Targeting ---

        private bool TryPickTarget(out PlayerComponentsContainer picked)
        {
            picked = null;
            _candidates.Clear();
            _weights.Clear();
            float total = 0f;
            // A Lure Remnant's mark makes its (recent) carrier the only prey.
            bool marked = AnomalyEffects.Server_AnyOwlMark(_registry.Value);

            foreach (PlayerComponentsContainer player in _registry.Value.GetAll<PlayerComponentsContainer>())
            {
                if (!IsAlivePlayer(player) || player.Health.IsShielded) continue;
                if (marked && !AnomalyEffects.Server_IsOwlMarked(_registry.Value, player.NetworkObjectId)) continue;
                Vector3 feet = player.Root.position;
                if (IsSheltered(_registry.Value, feet)) continue;
                if (PlanarDistance(feet, transform.position) > ThreatAttention.Range(player, _huntRadius)) continue;

                float w = 1f;
                OwlExposure.Factors(player, _train, _farFromTrain, out bool far, out bool big, out bool lit);
                if (far) w *= _farWeight;
                if (big) w *= _bigItemWeight;
                if (lit) w *= _lightWeight;
                if (IsAlone(player)) w *= _aloneWeight;
                if (player.NetworkObjectId == _lastTargetId) w *= _repeatTargetWeight;
                w = ThreatAttention.Weight(player, w);

                _candidates.Add(player);
                _weights.Add(w);
                total += w;
            }
            if (_candidates.Count == 0) return false;

            float roll = Random.value * total;
            for (int i = 0; i < _candidates.Count; i++)
            {
                roll -= _weights[i];
                if (roll > 0f) continue;
                picked = _candidates[i];
                return true;
            }
            picked = _candidates[_candidates.Count - 1];
            return true;
        }

        private bool IsAlone(PlayerComponentsContainer player)
        {
            foreach (PlayerComponentsContainer other in _registry.Value.GetAll<PlayerComponentsContainer>())
            {
                if (other == player || !IsAlivePlayer(other)) continue;
                if (PlanarDistance(other.Root.position, player.Root.position) <= _aloneRadius) return false;
            }
            return true;
        }

        private bool TargetValid() =>
            IsAlivePlayer(_target) && !_target.Health.IsShielded && !IsSheltered(_registry.Value, _target.Root.position);

        /// <summary>Planar velocity of the target, smoothed from its server positions (remote players arrive interpolated).</summary>
        private void TrackTarget(float dt)
        {
            if (_target == null)
            {
                _trackingTarget = false;
                _targetVelocity = Vector3.zero;
                return;
            }
            Vector3 feet = _target.Root.position;
            if (_trackingTarget)
            {
                Vector3 v = (feet - _lastTargetFeet) / dt;
                v.y = 0f;
                if (v.sqrMagnitude > 400f) v = _targetVelocity; // a teleport, not a run
                Vector3 previous = _targetVelocity;
                float k = 1f - Mathf.Exp(-dt / _velocitySmoothing);
                _targetVelocity = Vector3.Lerp(_targetVelocity, v, k);
                float turn = previous.sqrMagnitude > 1f && _targetVelocity.sqrMagnitude > 1f
                    ? Vector3.SignedAngle(previous, _targetVelocity, Vector3.up) / dt
                    : 0f;
                _targetTurnRate = Mathf.Lerp(_targetTurnRate, Mathf.Clamp(turn, -_maxPredictedTurn, _maxPredictedTurn), k);
            }
            _lastTargetFeet = feet;
            _trackingTarget = true;
        }

        /// <summary>
        /// Where the target's feet will be in <paramref name="seconds"/> if it keeps moving the same way, curve included:
        /// running straight or in circles must not dodge; only a change after the commit does.
        /// </summary>
        private Vector3 PredictFeet(float seconds)
        {
            float t = seconds * _leadFactor;
            Vector3 chord = Quaternion.Euler(0f, _targetTurnRate * t * 0.5f, 0f) * _targetVelocity * t;
            return _target.Root.position + Vector3.ClampMagnitude(chord, _maxLead);
        }

        private void SetTarget(PlayerComponentsContainer target)
        {
            if (target != _target) _trackingTarget = false;
            _target = target;
            _targetId.Value = target != null ? target.NetworkObjectId : NoTarget;
            if (target != null) _lastTargetId = target.NetworkObjectId;
        }

        private void ClearTarget() => SetTarget(null);

        // --- Attack up to the commit ---

        private void BeginAttack(PlayerComponentsContainer target)
        {
            SetTarget(target);
            _attack.Value = Server_CheatForcedAttack ?? (Random.value < _skimShare ? OwlAttack.Skim : OwlAttack.Dive);
            if (!TryChooseBearing(out _bearing) && _attack.Value == OwlAttack.Skim && Server_CheatForcedAttack == null)
            {
                _attack.Value = OwlAttack.Dive; // no clear skim lane anywhere: come from above
                TryChooseBearing(out _bearing);
            }
            _nextBearingCheck = Time.time + 0.5f;
            _approachDeadline = Time.time + 8f;
            Enter(OwlState.Approach);
        }

        private Vector3 _bearing = Vector3.forward;
        private float _nextBearingCheck;

        /// <summary>
        /// Picks the side to attack from: the bearing closest to the current one whose lock spot sees the target. Cover
        /// is directional — a wall only protects from its side; the owl flanks it. False when every side is blocked.
        /// </summary>
        private bool TryChooseBearing(out Vector3 bearing)
        {
            Vector3 feet = _target.Root.position;
            Vector3 current = transform.position - feet;
            current.y = 0f;
            if (current.sqrMagnitude < 0.01f) current = -_target.Root.forward;
            current.Normalize();

            for (int i = 0; i < 12; i++)
            {
                float angle = (i + 1) / 2 * 30f * (i % 2 == 0 ? 1f : -1f);
                Vector3 candidate = Quaternion.Euler(0f, angle, 0f) * current;
                if (!LaneBlocked(feet, candidate))
                {
                    bearing = candidate;
                    return true;
                }
            }
            bearing = current;
            return false;
        }

        private bool LaneBlocked(Vector3 feet, Vector3 bearing)
        {
            bool dive = _attack.Value == OwlAttack.Dive;
            Vector3 spot = SpotFor(feet, bearing) + Vector3.up * (dive ? 1.5f : 1f);
            return Physics.Linecast(spot, feet + Vector3.up * 1.3f, _coverMask, QueryTriggerInteraction.Ignore);
        }

        /// <summary>Drops the current attack without spending it; the owl circles and picks again.</summary>
        private void CancelAttack(Vector2 pause)
        {
            ClearTarget();
            _pauseUntil = Time.time + Random.Range(pause.x, pause.y) + _pauseBonus;
            _pauseBonus = 0f;
            Enter(OwlState.Circle);
        }

        private void TickApproach(float dt)
        {
            if (!TargetValid())
            {
                CancelAttack(_pauseAfterFeint);
                return;
            }
            Vector3 spot = LockSpot();
            Fly(spot, _approachSpeed, dt, arrive: true);
            FaceTowards(_target.Root.position, dt);

            if ((spot - transform.position).sqrMagnitude < 9f || Time.time > _approachDeadline)
            {
                _stateEndsAt = Time.time + ThreatAttention.Delay(_target,
                    Random.Range(_lockSeconds.x, _lockSeconds.y) * Mathf.Lerp(1f, _angryLockScale, _anger));
                Enter(OwlState.Lock);
            }
        }

        private void TickLock(float dt)
        {
            if (!TargetValid())
            {
                CancelAttack(_pauseAfterFeint);
                return;
            }
            Vector3 spot = LockSpot();
            Vector3 next = Vector3.MoveTowards(transform.position, spot, 10f * dt);
            _velocity = (next - transform.position) / dt;
            transform.position = next;
            FaceTowards(_target.Root.position, dt);

            if (Time.time < _stateEndsAt) return;
            _homingStartedAt = Time.time;
            _velocity = Vector3.zero;
            // Feint is decided now so a real attack can sound its cue at the start of the dive, not at the commit.
            _feintRolled = !_feintUsed && Random.value < _feintChance;
            if (!_feintRolled) CommitCueRpc();
            Enter(_attack.Value == OwlAttack.Dive ? OwlState.Dive : OwlState.Skim);
        }

        private Vector3 LockSpot()
        {
            Vector3 feet = _target.Root.position;
            if (Time.time >= _nextBearingCheck)
            {
                _nextBearingCheck = Time.time + 0.5f;
                if (LaneBlocked(feet, _bearing)) TryChooseBearing(out _bearing);
            }
            return SpotFor(feet, _bearing);
        }

        private Vector3 SpotFor(Vector3 feet, Vector3 bearing)
        {
            bool dive = _attack.Value == OwlAttack.Dive;
            Vector3 spot = feet + bearing * (dive ? _diveHoverDistance : _skimHoverDistance);
            spot.y = GroundAt(feet) + (dive ? _diveHoverHeight : _skimHoverAltitude);
            return spot;
        }

        /// <summary>Server-only. Attacks aborted because the target died or took shelter mid-dive (tests, cheats status).</summary>
        public int Server_AbortFeints { get; private set; }
        public int Server_StartleFeints { get; private set; }

        private void TickDive(float dt)
        {
            if (!TargetValid())
            {
                Server_AbortFeints++;
                BeginFeint(_pauseAfterFeint);
                return;
            }
            Vector3 feet = PredictFeet(Mathf.Min(Server_Window, Vector3.Distance(transform.position, _target.Root.position) / _diveSpeed));
            Vector3 dir = PlanarDirection(transform.position, feet, transform.forward);
            Vector3 impact = new Vector3(feet.x, GroundAt(feet), feet.z) - dir * _diveGrabOffset.z;

            bool entering = Time.time - _homingStartedAt < _enterSeconds;
            float speed = entering ? _enterSpeed : _diveSpeed;
            Vector3 next = Vector3.MoveTowards(transform.position, impact, speed * dt);
            _velocity = (next - transform.position) / dt;
            transform.position = next;
            if (_velocity.sqrMagnitude > 0.01f)
                transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(_velocity, Vector3.up), 1f - Mathf.Exp(-8f * dt));

            float eta = Vector3.Distance(transform.position, impact) / _diveSpeed;
            if (!entering && (eta <= Server_Window || Time.time - _homingStartedAt > _maxHomingSeconds)) Commit(dir);
        }

        private void TickSkim(float dt)
        {
            if (!TargetValid())
            {
                Server_AbortFeints++;
                BeginFeint(_pauseAfterFeint);
                return;
            }
            Vector3 feet = PredictFeet(Mathf.Min(Server_Window, PlanarDistance(transform.position, _target.Root.position) / _skimSpeed));
            float ground = GroundAt(feet);
            Vector3 dir = PlanarDirection(transform.position, feet, transform.forward);
            Vector3 impact = new Vector3(feet.x, ground + _skimImpactLift, feet.z) - dir * _skimGrabOffset.z;

            bool entering = Time.time - _homingStartedAt < _enterSeconds;
            float speed = entering ? _enterSpeed : _skimSpeed;
            Vector3 planar = PlanarDirection(transform.position, impact, dir) * speed;
            float altitude = GroundAt(transform.position) + _skimRootAltitude;
            float vy = (altitude - transform.position.y) / Mathf.Max(0.15f, entering ? _enterSeconds : 0.25f);
            _velocity = new Vector3(planar.x, Mathf.Clamp(vy, -12f, 6f), planar.z);
            transform.position += _velocity * dt;
            transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(dir, Vector3.up), 1f - Mathf.Exp(-10f * dt));

            float eta = PlanarDistance(transform.position, impact) / _skimSpeed;
            if (!entering && (eta <= Server_Window || Time.time - _homingStartedAt > _maxHomingSeconds)) Commit(dir);
        }

        private void BeginFeint(Vector2 pause)
        {
            ClearTarget();
            _pauseUntil = float.MaxValue;
            _feintPause = pause;
            _stateEndsAt = Time.time + _feintSeconds;
            Enter(OwlState.Feint);
        }

        private Vector2 _feintPause;

        private void TickClimb(float dt, OwlState state)
        {
            Vector3 forward = transform.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.01f) forward = Vector3.forward;
            Vector3 desired = forward.normalized * 6f + Vector3.up * 9f;
            _velocity = Vector3.MoveTowards(_velocity, desired, _acceleration * 1.5f * dt);
            transform.position += _velocity * dt;
            transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(forward, Vector3.up), 1f - Mathf.Exp(-6f * dt));

            if (Time.time < _stateEndsAt) return;
            Vector2 pause = state == OwlState.Feint ? _feintPause : Vector2.Lerp(_calmPauseBetweenAttacks, _pauseBetweenAttacks, _anger);
            // Executive boots: the owl comes back a bit sooner after attacking a wearer (soft: it paces the whole crew).
            _pauseUntil = Time.time + ThreatAttention.SoftDelay(_target, Random.Range(pause.x, pause.y)) + _pauseBonus;
            _pauseBonus = 0f;
            Enter(OwlState.Circle);
        }

        private void HandleHorn(float health)
        {
            if (health <= 0f) return; // a starved wheeze scares nobody
            if (_state.Value is not (OwlState.Approach or OwlState.Lock or OwlState.Dive or OwlState.Skim)) return;
            Server_StartleFeints++;
            BeginFeint(_pauseAfterStartle);
        }

        // --- Flight ---

        private void Orbit(float dt)
        {
            Vector3 center = _huntCenter;
            Vector3 radial = transform.position - center;
            radial.y = 0f;
            if (radial.sqrMagnitude < 1f) radial = Vector3.forward * _circleRadius;
            float angle = Mathf.Atan2(radial.z, radial.x) + _orbitSign * 25f * Mathf.Deg2Rad;
            Vector3 carrot = center + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * _circleRadius;
            carrot.y = GroundAt(center) + _circleAltitude;
            Fly(carrot, _cruiseSpeed, dt);
        }

        private void Fly(Vector3 goal, float speed, float dt, bool arrive = false)
        {
            Vector3 to = goal - transform.position;
            float distance = to.magnitude;
            float wanted = arrive ? Mathf.Min(speed, distance * 1.5f) : speed;
            Vector3 desired = distance > 0.01f ? to / distance * wanted : Vector3.zero;
            _velocity = Vector3.MoveTowards(_velocity, desired, _acceleration * dt);
            transform.position += _velocity * dt;

            Vector3 planar = new(_velocity.x, 0f, _velocity.z);
            if (planar.sqrMagnitude < 0.25f) return;
            float pitch = -Mathf.Atan2(_velocity.y, planar.magnitude) * Mathf.Rad2Deg;
            pitch = Mathf.Clamp(pitch, -_maxGlidePitch, _maxGlidePitch);
            Quaternion wanted3 = Quaternion.LookRotation(planar, Vector3.up) * Quaternion.Euler(pitch, 0f, 0f);
            transform.rotation = Quaternion.Slerp(transform.rotation, wanted3, 1f - Mathf.Exp(-4f * dt));
        }

        private void FaceTowards(Vector3 point, float dt)
        {
            Vector3 dir = PlanarDirection(transform.position, point, transform.forward);
            transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(dir, Vector3.up), 1f - Mathf.Exp(-6f * dt));
        }

        private float GroundAt(Vector3 point)
        {
            Vector3 origin = new(point.x, point.y + 60f, point.z);
            if (Physics.Raycast(origin, Vector3.down, out RaycastHit hit, 200f, _groundMask, QueryTriggerInteraction.Ignore))
                return hit.point.y;
            return _train != null ? _train.transform.position.y : point.y;
        }

        private static Vector3 PlanarDirection(Vector3 from, Vector3 to, Vector3 fallback)
        {
            Vector3 d = to - from;
            d.y = 0f;
            if (d.sqrMagnitude > 0.0001f) return d.normalized;
            fallback.y = 0f;
            return fallback.sqrMagnitude > 0.0001f ? fallback.normalized : Vector3.forward;
        }

        private static float PlanarDistance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x, dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }
    }
}
