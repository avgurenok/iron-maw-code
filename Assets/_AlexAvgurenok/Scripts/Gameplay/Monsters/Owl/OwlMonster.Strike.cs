using Unity.Netcode;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Avgurenok.Gameplay
{
    /// <summary>Commit, strike plan, the victim's hit judgment, kills, knife wounds and death.</summary>
    public partial class OwlMonster
    {
        // --- Server: commit and strike ---

        /// <summary>Server-only. Feints by cause, for cheats status and tests.</summary>
        public int Server_RolledFeints { get; private set; }
        public int Server_CoverFeints { get; private set; }

        private void Commit(Vector3 _)
        {
            float window = Server_Window;
            Vector3 now3 = _target.Root.position;
            Vector3 feet = PredictFeet(window);
            Vector3 dir = PlanarDirection(transform.position, feet, transform.forward);
            float ground = GroundAt(feet);
            bool dive = _attack.Value == OwlAttack.Dive;
            Vector3 grab = dive ? _diveGrabOffset : _skimGrabOffset;
            Quaternion yaw = Quaternion.LookRotation(dir, Vector3.up);

            Vector3 impactRoot = new Vector3(feet.x, ground + (dive ? 0f : _skimImpactLift), feet.z) - dir * grab.z;
            Vector3 aim = impactRoot + yaw * grab;
            Vector3 commitGrab = transform.position + (aim - impactRoot);

            // A target already behind cover: flare open and climb away, attack not spent.
            if (Physics.Linecast(commitGrab, now3 + Vector3.up * 1.3f, _coverMask, QueryTriggerInteraction.Ignore))
            {
                Server_CoverFeints++;
                BeginFeint(_pauseAfterFeint);
                return;
            }
            // A fake commit (rolled at the dive start, so no cue was sounded): at most once per attack.
            if (_feintRolled)
            {
                _feintUsed = true;
                Server_RolledFeints++;
                BeginFeint(_pauseAfterFeint);
                return;
            }

            double now = Now;
            var plan = new OwlStrikePlan
            {
                Id = _nextPlanId,
                Attack = _attack.Value,
                CommitRoot = transform.position,
                ImpactRoot = impactRoot,
                LandRoot = new Vector3(impactRoot.x, ground, impactRoot.z),
                Aim = aim,
                Direction = dir,
                Ground = ground,
                CommitTime = now,
                ImpactTime = now + window,
            };
            _nextPlanId = (ushort)(_nextPlanId == ushort.MaxValue ? 1 : _nextPlanId + 1);

            _attacksLeft.Value = (byte)Mathf.Max(0, _attacksLeft.Value - 1);
            _feintUsed = false; // the next attack may feint again
            _killedThisStrike = false;
            _hitThisStrike = false;
            _plan.Value = plan;
            Enter(OwlState.Strike);
        }

        private void TickStrike()
        {
            OwlStrikePlan plan = _plan.Value;
            double now = Now;
            PlanPose(plan, now, out Vector3 position, out Quaternion rotation);
            _velocity = (position - transform.position) / Mathf.Max(Time.deltaTime, 0.0001f);
            transform.SetPositionAndRotation(position, rotation);
            if (now < plan.ImpactTime) return;

            _velocity = Vector3.zero;
            _recoverEndsAt = Time.time + (_killedThisStrike ? _recoverKillSeconds : _recoverMissSeconds);
            Enter(OwlState.Recover);
        }

        private void TickRecover(float dt)
        {
            HoldLanded();
            if (Time.time < _recoverEndsAt) return;

            // A hit gives the crew a breather; a miss only makes the owl angrier.
            if (_hitThisStrike) _pauseBonus = _pauseAfterHit;
            else
            {
                _dodges++;
                _anger = Mathf.Min(1f, _anger + _angerPerMiss);
            }
            ClearTarget();
            _velocity = Vector3.zero;
            _stateEndsAt = Time.time + _pullUpSeconds;
            Enter(OwlState.PullUp);
        }

        private void TickFlinch(float dt)
        {
            HoldLanded();
            if (Time.time < _flinchEndsAt) return;
            Enter(OwlState.Recover);
        }

        private void HoldLanded()
        {
            PlanPose(_plan.Value, Now, out Vector3 position, out Quaternion rotation);
            transform.SetPositionAndRotation(position, rotation);
        }

        // --- All machines: the victim judges the hit against its own position ---

        private void ScheduleJudgment(in OwlStrikePlan plan)
        {
            PlayerComponentsContainer me = LocalPlayer();
            if (!IsAlivePlayer(me)) return;
            _pendingJudgment = plan;
            // Never judge before the impact, and give a late client most of the window after it heard the commit.
            _judgeAt = System.Math.Max(plan.ImpactTime, Now + plan.Window * _pingAllowance);
        }

        private void TickJudgment()
        {
            if (_judgeAt == double.MaxValue || Now < _judgeAt) return;
            _judgeAt = double.MaxValue;

            PlayerComponentsContainer me = LocalPlayer();
            if (!IsAlivePlayer(me) || !_pendingJudgment.Equals(_plan.Value)) return;
            if (_state.Value == OwlState.Dead) return;
            if (IsHit(_pendingJudgment, me)) ClaimHitRpc(_pendingJudgment.Id);
        }

        private bool IsHit(in OwlStrikePlan plan, PlayerComponentsContainer me)
        {
            Vector3 feet = me.Root.position;
            if (IsSheltered(_registry.Value, feet)) return false;

            float height = me.CharacterController != null ? me.CharacterController.height : 1.8f;
            Vector3 start = plan.CommitGrab;

            if (plan.Attack == OwlAttack.Dive)
            {
                Vector3 end = plan.Aim + plan.Direction;
                float distance = SegmentDistance(feet + Vector3.up * 0.2f, feet + Vector3.up * (height - 0.1f), start, end);
                if (distance > _diveHitRadius) return false;
            }
            else
            {
                Vector3 a = plan.Aim - plan.Direction * 3f, b = plan.Aim + plan.Direction * 1.5f;
                a.y = b.y = feet.y;
                Vector3 ab = b - a;
                float t = Mathf.Clamp01(Vector3.Dot(feet - a, ab) / Mathf.Max(ab.sqrMagnitude, 0.0001f));
                if (Vector3.Distance(feet, a + ab * t) > _skimHitHalfWidth) return false;
                if (feet.y + height < plan.Ground + _skimCrouchClearance) return false; // crouched under it
            }

            Vector3 chest = feet + Vector3.up * (height * 0.7f);
            return !Physics.Linecast(start, chest, _coverMask, QueryTriggerInteraction.Ignore);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void ClaimHitRpc(ushort planId, RpcParams rpcParams = default)
        {
            OwlStrikePlan plan = _plan.Value;
            if (_state.Value == OwlState.Dead || !plan.IsValid || plan.Id != planId) return;
            double now = Now;
            if (now < plan.ImpactTime - 0.25 || now > plan.ImpactTime + 1.5) return;

            ulong sender = rpcParams.Receive.SenderClientId;
            foreach (PlayerComponentsContainer player in _registry.Value.GetAll<PlayerComponentsContainer>())
            {
                if (!IsAlivePlayer(player) || player.OwnerClientId != sender) continue;
                Vector3 feet = player.Root.position;
                if (PlanarDistance(feet, plan.Aim) > _claimSlack || IsSheltered(_registry.Value, feet)) return;
                Server_OnPlayerStruck?.Invoke(player, plan);
                Server_KillPlayer(player, plan);
                return;
            }
        }

        private void Server_KillPlayer(PlayerComponentsContainer victim, in OwlStrikePlan plan)
        {
            if (PlayerHealth.Server_CheatInvulnerable || victim.Health.IsShielded) return;

            _hitThisStrike = true;
            Vector3 striker = plan.Aim - plan.Direction * 3f;
            int health = victim.Health.Health;
            // Outfit scaling (RoyalPurple) first, so the wound-or-death call below judges the damage actually dealt.
            int damage = victim.Health.Server_DamageAfterPerks(
                UnityEngine.Random.Range(_strikeDamage.x, _strikeDamage.y + 1), PlayerDeathCause.Owl);
            // A near-whole body (unhurt or one knife cut) never dies; a hat perk can also save a hurt one.
            bool spared = health >= victim.Health.MaxHealth - _sparedHealthMargin || Server_SurvivedByHat(victim);
            if (spared) damage = Mathf.Min(damage, health - 1);
            if (damage < health)
            {
                // A wound, not a death: the body is torn, a long heavy stun, everything held flies off.
                victim.Health.Server_ApplyFinalDamage(damage, PlayerDeathCause.Owl);
                if (victim.Warmth != null) victim.Warmth.Server_ApplyStun(striker, _survivedStunSeconds, _scatterImpulse);
                KillRpc(victim.Root.position + Vector3.up * 1.2f, plan.Direction);
                return;
            }
            ScatterRpc(striker, _scatterImpulse, RpcTarget.Single(victim.OwnerClientId, RpcTargetUse.Temp));
            victim.Health.Server_Kill(PlayerDeathCause.Owl, plan.Direction * _corpseSpeed + Vector3.up * _corpseLift);
            KillRpc(victim.Root.position + Vector3.up * 1.2f, plan.Direction);

            if (!_killedThisStrike && _state.Value is OwlState.Recover or OwlState.Flinch)
                _recoverEndsAt += _recoverKillSeconds - _recoverMissSeconds;
            _killedThisStrike = true;
        }

        /// <summary>Server: the victim's hat perk (helmet) rolls to survive a lethal strike with 1 HP.</summary>
        private static bool Server_SurvivedByHat(PlayerComponentsContainer victim)
        {
            float chance = victim.HatWearer != null ? victim.HatWearer.Perks.OwlSurviveChance : 0f;
            if (chance <= 0f) return false;
            return UnityEngine.Random.value < chance;
        }

        [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
        private void ScatterRpc(Vector3 strikerPosition, float impulse, RpcParams rpcParams = default)
        {
            PlayerComponentsContainer me = LocalPlayer();
            if (me != null) me.HeldItems.Owner_ScatterEverything(strikerPosition, impulse);
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void KillRpc(Vector3 at, Vector3 direction)
        {
            BloodDecals.TryEmitSplatter(at, _woundSplatterAmount);
            BloodDecals.TryEmitSplatter(at + direction * 0.8f, _woundSplatterAmount);
            BloodDecals.TrySpawnPoolsAround(at, _woundPools, _woundPoolRadius, _woundPoolScale);
            PlaySfx(AudioTuningSO.Instance.Owl.kill, at);
        }

        // --- Knife ---

        KnifeHitKind IKnifeTarget.KnifeHitKind => IsVulnerable ? KnifeHitKind.Flesh : KnifeHitKind.None;

        void IKnifeTarget.Server_TakeKnifeHit(in KnifeStrike strike)
        {
            Vector3 from = strike.Attacker != null ? strike.Attacker.Root.position : transform.position - transform.forward;
            Server_Wound(from);
        }

        /// <summary>
        /// Server-only. A knife wound from <paramref name="from"/>: gore for everyone, a flinch that keeps the owl down
        /// a little longer, or death on the last hit. Ignored unless the owl is vulnerable.
        /// </summary>
        public void Server_Wound(Vector3 from)
        {
            if (!IsServer || !IsVulnerable) return;
            Vector3 away = transform.position - from;
            away.y = 0f;
            if (Server_SpendHp(away.sqrMagnitude > 0.0001f ? away.normalized : -transform.forward, out _)) return;

            // Mid-strike the blow lands but doesn't stop the strike; on the ground it buys time for the next one.
            if (_state.Value == OwlState.Strike) return;
            _flinchEndsAt = Time.time + _flinchSeconds;
            _recoverEndsAt = Mathf.Max(_recoverEndsAt, _flinchEndsAt + _flinchExtend);
            Enter(OwlState.Flinch);
        }

        /// <summary>
        /// Server-only. Takes 1 HP (gore for everyone). The last HP kills, the corpse sliding <paramref name="knock"/>
        /// away; <paramref name="corpse"/> is the body that replaced the owl.
        /// </summary>
        private bool Server_SpendHp(Vector3 knock, out OwlCorpse corpse)
        {
            corpse = null;
            _wounds.Value = (byte)Mathf.Min(_wounds.Value + 1, byte.MaxValue);
            bool lethal = _wounds.Value >= _hitsToKill;
            WoundRpc(_visual != null ? _visual.BodyCenter : transform.position + Vector3.up * 2f, lethal);
            if (!lethal) return false;

            corpse = Server_Die(knock);
            return true;
        }

        // --- Harpoon ---

        /// <summary>
        /// Server: the shooter's harpoon went in at <paramref name="at"/>, any time the owl is alive. Refused (harpoon
        /// reels back, no HP lost) if the point is not on the owl's body. A killing hit moves the harpoon onto the corpse
        /// without knockback; any other hit startles a hunting owl, and the launcher reels the harpoon back at once.
        /// </summary>
        HarpoonHitResult IHarpoonLethal.Server_TakeHarpoonHit(Vector3 at)
        {
            if (!IsServer || _state.Value == OwlState.Dead) return HarpoonHitResult.Recall;
            if (_visual != null && _visual.DistanceToBody(at) > _harpoonHitSlack)
            {
                Debug.LogWarning($"[{nameof(OwlMonster)}] Harpoon hit refused: {_visual.DistanceToBody(at):F1} m from the body.", this);
                return HarpoonHitResult.Recall;
            }

            if (Server_SpendHp(Vector3.zero, out OwlCorpse corpse))
                return corpse != null ? HarpoonHitResult.OnBody(corpse.NetworkObject) : HarpoonHitResult.Recall;

            // A committed strike or a downed owl carries on; a hunting one flares open and climbs away.
            if (_state.Value is OwlState.Approach or OwlState.Lock or OwlState.Dive or OwlState.Skim)
                BeginFeint(_pauseAfterStartle);
            return HarpoonHitResult.Recall;
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void WoundRpc(Vector3 at, bool lethal)
        {
            for (int i = 0; i < _woundSplatterBursts; i++)
                BloodDecals.TryEmitSplatter(at + Random.insideUnitSphere * 0.9f, _woundSplatterAmount);
            BloodDecals.TrySpawnPoolsAround(at, _woundPools, _woundPoolRadius, _woundPoolScale);
            PlaySfx(lethal ? AudioTuningSO.Instance.Owl.death : AudioTuningSO.Instance.Owl.wound, at);
        }

        /// <summary>Server-only. The corpse takes the owl's place and pose; the visit ends. Returns the corpse.</summary>
        public OwlCorpse Server_Die(Vector3 knockDirection)
        {
            if (!IsServer || _state.Value == OwlState.Dead) return null;
            ClearTarget();
            Enter(OwlState.Dead);
            OwlCorpse corpse = OwlCorpse.Server_Spawn(_corpsePrefab, this, GroundAt(transform.position), knockDirection);
            NetworkObject.Despawn(destroy: true);
            return corpse;
        }

        /// <summary>Shortest distance between segments p1-q1 and p2-q2.</summary>
        private static float SegmentDistance(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2)
        {
            Vector3 d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2;
            float a = Vector3.Dot(d1, d1), e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r);
            float s, t;
            if (a <= 1e-6f && e <= 1e-6f) return r.magnitude;
            if (a <= 1e-6f)
            {
                s = 0f;
                t = Mathf.Clamp01(f / e);
            }
            else
            {
                float c = Vector3.Dot(d1, r);
                if (e <= 1e-6f)
                {
                    t = 0f;
                    s = Mathf.Clamp01(-c / a);
                }
                else
                {
                    float b = Vector3.Dot(d1, d2), denom = a * e - b * b;
                    s = denom > 1e-6f ? Mathf.Clamp01((b * f - c * e) / denom) : 0f;
                    t = (b * s + f) / e;
                    if (t < 0f) { t = 0f; s = Mathf.Clamp01(-c / a); }
                    else if (t > 1f) { t = 1f; s = Mathf.Clamp01((b - c) / a); }
                }
            }
            return Vector3.Distance(p1 + d1 * s, p2 + d2 * t);
        }
    }
}
