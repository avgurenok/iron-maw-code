using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Why the player died. Serialized as a number: append new values only.</summary>
    public enum PlayerDeathCause : byte
    {
        None,
        VoidHorizon,   // touched the event horizon
        TrainDevoured, // was aboard when the persecutor devoured the train
        GameOverPull,  // pulled into the Void after the train was lost
        Damage,        // damage brought HP to zero (any future source)
        Debug,
        HeatLoss,      // warmth hit zero (PlayerWarmth); the corpse freezes into a statue
        Knife,         // knife: another player's strike or a self-cut
        Owl,           // the owl's strike; the corpse is flung along the attack
        MeatDogs       // mauled by an attacking MeatDog pack
    }

    /// <summary>
    /// Player health and death. The single source of truth lives on the server.
    /// Only the server writes HP, body state and death (Server_ApplyDamage / Server_Kill / Server_Revive);
    /// clients may only request (e.g. VoidExposureState's horizon claim, which the server re-validates).
    /// Health is visible to server and owner only; BodyState and DeathCause replicate to everyone.
    /// Registered in IRuntimeRegistry on every machine for every player; events fire on all machines from
    /// network variables, so subscribers needn't know whether they're server or client.
    /// Any damage splashes blood on all machines. Each non-lethal knife hit removes one of 4 meat pieces;
    /// the rest stays in the corpse (MeatPiecesFor).
    /// </summary>
    public class PlayerHealth : NetworkBehaviour, IRuntimable, IKnifeTarget
    {
        [Header("Health")]
        [SerializeField, Min(1)] private int _maxHealth = 100;

        [Header("Body state thresholds (health strictly below → state)")]
        [SerializeField, Min(1)] private int _bloodiedBelow = 75;
        [SerializeField, Min(1)] private int _tornBelow = 50;
        [SerializeField, Min(1)] private int _noArmBelow = 25;

        [Header("Corpse")]
        [Tooltip("PlayerCorpse prefab spawned by the server at the death spot. Empty = no corpse.")]
        [SerializeField] private NetworkObject _corpsePrefab;

        [Header("Blood & meat")]
        [Tooltip("Height above the feet where blood splashes from and meat appears (m).")]
        [SerializeField, Min(0f)] private float _bodyCenterHeight = 1.0f;
        [Tooltip("Self-cut: meat appears just in front of the player (m from center).")]
        [SerializeField, Min(0f)] private float _selfCutMeatDistance = 0.55f;
        [Tooltip("Strike by another player: meat right next to the victim, toward the attacker (m from victim center).")]
        [SerializeField, Min(0f)] private float _strikeMeatDistance = 0.45f;

        [Header("Knife stun (victim)")]
        [Tooltip("Screen, breath and shake of a knife cut/strike: a short gasp, lighter than a Hunter strike.")]
        [SerializeField] private StunProfile _knifeStun = new()
        {
            Darkness = 0.75f, HoldSeconds = 0.1f, FadeSeconds = 0.9f, BreathSeconds = 0.9f, ShakeAmplitude = 0.14f, ShakeSeconds = 0.7f,
        };

        [Tooltip("Warmth the victim gains from any knife hit by a player (self-cut or teammate): fresh blood warms.")]
        [SerializeField, Min(0f)] private float _knifeHitWarmth = 60f;

        [Header("HUD (local owner)")]
        [SerializeField] private HealthHudStyle _hudStyle = new();

        private HealthIndicator _hud;
        private ThreatArcIndicator _threatArcHud;
        private Camera _hudCamera;

        /// <summary>Local owner only.</summary>
        public void CreateHud(Camera camera)
        {
            if (_hud != null || camera == null) return;
            _hud = HealthIndicator.Create(camera, this, _hudStyle);
            _threatArcHud = ThreatArcIndicator.Create(camera);
            _hudCamera = camera;
        }

        public void DestroyHud()
        {
            if (_hud != null) Destroy(_hud.gameObject);
            _hud = null;
            if (_threatArcHud != null) Destroy(_threatArcHud.gameObject);
            _threatArcHud = null;
            _hudCamera = null;
        }

        private readonly NetworkVariable<byte> _health = new(
            100, NetworkVariableReadPermission.Owner, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<ForgottenDamageState> _bodyState = new(
            ForgottenDamageState.Clean, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<PlayerDeathCause> _deathCause = new(
            PlayerDeathCause.None, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        /// <summary>Base max + the worn outfit's bonus (OutfitPerks), from the synced outfit: same on server and owner HUD.</summary>
        public int MaxHealth => Mathf.Clamp(_maxHealth + OutfitHealthBonus, 1, byte.MaxValue);

        private PlayerOutfitSync _outfit;
        private PlayerOutfitSync Outfit
        {
            get
            {
                if (_outfit != null) return _outfit;
                PlayerComponentsContainer player = PlayerComponentsContainer.Of(this);
                return _outfit = player != null ? player.Outfit : null;
            }
        }
        private int OutfitHealthBonus => Outfit != null ? Outfit.Perks.MaxHealthBonus : 0;

        // Server: the outfit bonus already added to HP. A client's outfit arrives after this object spawned at base max,
        // so a change adds only the difference (once), never a second full bonus.
        private int _appliedOutfitBonus;

        /// <summary>Valid only on the server and owner; HP is not replicated to others.</summary>
        public int Health => _health.Value;

        public ForgottenDamageState BodyState => _bodyState.Value;
        public bool IsDead => _bodyState.Value == ForgottenDamageState.Dead;
        public PlayerDeathCause DeathCause => _deathCause.Value;

        /// <summary>(old, new). Server and owner only.</summary>
        public event Action<int, int> OnHealthChanged;

        /// <summary>(old, new). All machines; drives the body look.</summary>
        public event Action<ForgottenDamageState, ForgottenDamageState> OnBodyStateChanged;

        /// <summary>All machines, exactly once per death. DeathCause is already set.</summary>
        public event Action<PlayerHealth> OnDied;

        /// <summary>Server-only: the corpse of the death just raised by OnDied (CrewLossLedger ties the two).</summary>
        public event Action<PlayerHealth, PlayerCorpse> OnCorpseSpawned;

        /// <summary>All machines, when the server revives a dead player (Server_Revive).</summary>
        public event Action<PlayerHealth> OnRevived;

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            if (IsServer)
            {
                _appliedOutfitBonus = OutfitHealthBonus;
                _damageRemainder = 0f;
                if (Outfit != null) Outfit.OnOutfitChanged += Server_HandleOutfitChanged;
                _health.Value = (byte)MaxHealth;
                _bodyState.Value = ForgottenDamageState.Clean;
                _deathCause.Value = PlayerDeathCause.None;
            }

            _health.OnValueChanged += HandleHealthChanged;
            _bodyState.OnValueChanged += HandleBodyStateChanged;
            _registry.Value.Register(this);
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _health.OnValueChanged -= HandleHealthChanged;
            _bodyState.OnValueChanged -= HandleBodyStateChanged;
            if (_outfit != null) _outfit.OnOutfitChanged -= Server_HandleOutfitChanged;
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
        }

        /// <summary>
        /// Server: the worn outfit changed (a client's first value after spawn, or a cheat mid-run). Moves HP by the
        /// change of the max health bonus, kept inside 1..max; a dead player only records it (revive uses MaxHealth).
        /// </summary>
        private void Server_HandleOutfitChanged(PlayerOutfit _, PlayerOutfit __)
        {
            if (!IsServer || !IsSpawned) return;
            _damageRemainder = 0f;
            int bonus = OutfitHealthBonus;
            int delta = bonus - _appliedOutfitBonus;
            _appliedOutfitBonus = bonus;
            if (delta == 0 || IsDead) return;
            int next = Mathf.Clamp(_health.Value + delta, 1, MaxHealth);
            _health.Value = (byte)next;
            _bodyState.Value = StateFor(next);
            Debug.Log($"[{nameof(PlayerHealth)}] Player {OwnerClientId}: outfit max health bonus {bonus - delta:+0;-0;0} -> {bonus:+0;-0;0}, HP {next}/{MaxHealth}.", this);
        }

        // ── Shield: short grace state (Persecutor sighting scene + a few seconds after) ───────────
        // Owl ignores the player and deals 0 damage, warmth does not drop, no Hunter hunt starts or continues.
        // Owner-requested (the scene is local); server keeps the timer.

        private readonly NetworkVariable<bool> _shielded = new(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private float _shieldUntil = float.PositiveInfinity;

        public bool IsShielded => _shielded.Value;

        /// <summary>Owner-only. Shield on until <see cref="ReleaseShield"/>.</summary>
        public void HoldShield()
        {
            if (IsOwner && IsSpawned) SetShieldRpc(true, 0f);
        }

        /// <summary>Owner-only. Shield stays for <paramref name="graceSeconds"/> more, then drops.</summary>
        public void ReleaseShield(float graceSeconds)
        {
            if (IsOwner && IsSpawned) SetShieldRpc(false, graceSeconds);
        }

        [Rpc(SendTo.Server)]
        private void SetShieldRpc(bool hold, float graceSeconds, RpcParams rpcParams = default)
        {
            if (rpcParams.Receive.SenderClientId != OwnerClientId) return;
            _shieldUntil = hold ? float.PositiveInfinity : Time.time + Mathf.Clamp(graceSeconds, 0f, 10f);
            _shielded.Value = true;
        }

        private void Update()
        {
            if (IsServer && IsSpawned && _shielded.Value && Time.time >= _shieldUntil) _shielded.Value = false;
            if (_hudCamera != null)
            {
                Vector3 listener = _hudCamera.transform.position;
                OwlThreat.Tick(listener, Time.deltaTime);
                HunterThreat.Tick(listener, Time.deltaTime);
            }
        }

        /// <summary>
        /// Cheat (PlayerCheats.God): blocks all damage except debug (DamageLocal).
        /// Deaths via Server_Kill (cold, void, monsters) are gated by other cheats such as EternalWarmth.
        /// </summary>
        [NoAutoStaticsCleanup]
        public static bool Server_CheatInvulnerable { get; set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Server_CheatInvulnerable = false;

        /// <summary>Server-only. Applies damage scaled by the worn outfit (Server_DamageAfterPerks); at zero, dies with this cause.</summary>
        public void Server_ApplyDamage(int amount, PlayerDeathCause cause = PlayerDeathCause.Damage)
        {
            if (!Server_CanTakeDamage(amount, cause)) return;
            Server_ApplyFinalDamage(Server_DamageAfterPerks(amount, cause), cause);
        }

        private bool Server_CanTakeDamage(int amount, PlayerDeathCause cause)
        {
            if (!IsServer || !IsSpawned || IsDead || amount <= 0) return false;
            if (Server_CheatInvulnerable && cause != PlayerDeathCause.Debug) return false;
            return !Server_IsSheltered(cause);
        }

        // Server: fraction of scaled damage not dealt yet, so small ticks (frost 3..6) average the exact multiplier.
        // Reset on spawn, revive and outfit change.
        private float _damageRemainder;

        /// <summary>
        /// Server: <paramref name="amount"/> x the worn outfit's DamageTakenMultiplier (RoyalPurple x1.25) for real hits:
        /// Damage, HeatLoss, Knife, Owl, MeatDogs. Debug damage stays exact; instant kills (VoidHorizon, TrainDevoured,
        /// GameOverPull) go through Server_Kill and are never scaled. Callers that judge lethality themselves (Owl)
        /// scale first, then apply with Server_ApplyFinalDamage.
        /// </summary>
        public int Server_DamageAfterPerks(int amount, PlayerDeathCause cause)
        {
            float multiplier = Outfit != null ? Outfit.Perks.DamageTakenMultiplier : 1f;
            if (amount <= 0 || Mathf.Approximately(multiplier, 1f) || !IsScaledByOutfit(cause)) return amount;
            float exact = amount * multiplier + _damageRemainder;
            int dealt = Mathf.Max(0, Mathf.FloorToInt(exact));
            _damageRemainder = exact - dealt;
            if (DevBuild.IsEnabled)
                Debug.Log($"[{nameof(PlayerHealth)}] Player {OwnerClientId}: {cause} damage {amount} x{multiplier:0.00} -> {dealt} (carry {_damageRemainder:0.00}).", this);
            return dealt;
        }

        private static bool IsScaledByOutfit(PlayerDeathCause cause) => cause is PlayerDeathCause.Damage or PlayerDeathCause.HeatLoss
            or PlayerDeathCause.Knife or PlayerDeathCause.Owl or PlayerDeathCause.MeatDogs;

        /// <summary>Server-only. Applies damage already scaled by Server_DamageAfterPerks; at zero, dies with this cause.</summary>
        public void Server_ApplyFinalDamage(int amount, PlayerDeathCause cause)
        {
            if (!Server_CanTakeDamage(amount, cause)) return;
            if (cause != PlayerDeathCause.HeatLoss)
            {
                BloodRpc(BodyCenter); // freezing doesn't bleed
                PainRpc((byte)Mathf.Clamp(amount, 0, byte.MaxValue)); // nor flashes the pain overlay
            }
            int next = Mathf.Max(0, _health.Value - amount);
            if (next == 0)
            {
                Server_Kill(cause);
                return;
            }

            _health.Value = (byte)next;
            _bodyState.Value = StateFor(next);
        }

        /// <summary>
        /// Server-only. Restores HP up to max, and the body with it: wounds close, a lost arm grows back (a game
        /// convention, on purpose), so the healed body yields meat to the knife again.
        /// </summary>
        public void Server_Heal(int amount)
        {
            if (!IsServer || !IsSpawned || IsDead || amount <= 0) return;
            int next = Mathf.Clamp(_health.Value + amount, 0, MaxHealth);
            _health.Value = (byte)next;
            _bodyState.Value = StateFor(next);
        }

        /// <summary>
        /// Meat left in the corpse for the body state at death: each state passed is one piece already removed.
        /// Clean 4, Bloodied 3, Torn 2, NoArm 1.
        /// </summary>
        public static int MeatPiecesFor(ForgottenDamageState lookAtDeath) => lookAtDeath switch
        {
            ForgottenDamageState.Clean => 4,
            ForgottenDamageState.Bloodied => 3,
            ForgottenDamageState.Torn => 2,
            _ => 1,
        };

        /// <summary>Server-only. Instant death: HP to zero, body becomes a corpse.</summary>
        public void Server_Kill(PlayerDeathCause cause) => Server_Kill(cause, Vector3.zero);

        /// <summary>Server-only. Instant death; <paramref name="corpseVelocity"/> flings the corpse (a monster's blow).</summary>
        public void Server_Kill(PlayerDeathCause cause, Vector3 corpseVelocity)
        {
            if (!IsServer || !IsSpawned || IsDead) return;
            if (Server_IsSheltered(cause))
            {
                // Heat loss retries every tick at zero warmth: say it once in a while, not per frame.
                if (Time.time >= _nextShelterLogAt)
                {
                    _nextShelterLogAt = Time.time + 5f;
                    Debug.Log($"[{nameof(PlayerHealth)}] Player {OwnerClientId}: {cause} death refused, the station is a safe zone.", this);
                }
                return;
            }

            // Cause is written BEFORE BodyState so OnDied subscribers already see the right DeathCause.
            // Capture the look before Dead: a heat-loss statue freezes with its current wounds, not NoArm.
            ForgottenDamageState lookAtDeath = _bodyState.Value;

            _deathCause.Value = cause;
            _health.Value = 0;
            _bodyState.Value = ForgottenDamageState.Dead;
            Debug.Log($"[{nameof(PlayerHealth)}] Player {OwnerClientId} died ({cause}).", this);

            bool frozenSolid = cause == PlayerDeathCause.HeatLoss;
            PlayerWarmth warmth = PlayerComponentsContainer.Of(this).Warmth;
            float warmthAtDeath = frozenSolid ? 0f : warmth != null ? warmth.Value : PlayerWarmth.Max;
            Server_SpawnCorpse(warmthAtDeath, frozenSolid ? lookAtDeath : ForgottenDamageState.Dead, MeatPiecesFor(lookAtDeath),
                corpseVelocity);
        }

        /// <summary>
        /// Stations are a safe zone (StationDirector.IsSafeZone, from the start of the arrival until the exit seals behind
        /// the departing train): nothing hurts the crew there, so dying at a station can't be farmed against the payout
        /// rate. Only the end of the run (Void, the devoured train) and the debug cheat still kill.
        /// </summary>
        private bool Server_IsSheltered(PlayerDeathCause cause)
        {
            if (cause is PlayerDeathCause.Debug or PlayerDeathCause.VoidHorizon or PlayerDeathCause.TrainDevoured
                or PlayerDeathCause.GameOverPull) return false;
            return _registry.Value.TryGetFirst(out StationDirector stations) && stations != null && stations.IsSafeZone;
        }

        /// <summary>Server-only. Revives with full HP (an existing corpse stays).</summary>
        public void Server_Revive()
        {
            if (!IsServer || !IsSpawned) return;
            _damageRemainder = 0f;
            _deathCause.Value = PlayerDeathCause.None;
            _health.Value = (byte)MaxHealth;
            _bodyState.Value = ForgottenDamageState.Clean;
        }

        /// <summary>
        /// Server-only. Revives with random HP inside the band of <paramref name="look"/> (Bloodied: 50..74 by default),
        /// so the body shows that damage. The corpse stays, like Server_Revive.
        /// </summary>
        public void Server_ReviveWounded(ForgottenDamageState look)
        {
            if (!IsServer || !IsSpawned) return;
            int max = MaxHealth;
            (int min, int top) = look switch
            {
                ForgottenDamageState.Bloodied => (_tornBelow, _bloodiedBelow - 1),
                ForgottenDamageState.Torn => (_noArmBelow, _tornBelow - 1),
                ForgottenDamageState.NoArm => (1, _noArmBelow - 1),
                _ => (max, max),
            };
            top = Mathf.Clamp(top, 1, max);
            min = Mathf.Clamp(min, 1, top);
            int health = UnityEngine.Random.Range(min, top + 1);
            _damageRemainder = 0f;
            _deathCause.Value = PlayerDeathCause.None;
            _health.Value = (byte)health;
            _bodyState.Value = StateFor(health);
        }

        public ForgottenDamageState StateFor(int health)
        {
            if (health <= 0) return ForgottenDamageState.Dead;
            if (health < _noArmBelow) return ForgottenDamageState.NoArm;
            if (health < _tornBelow) return ForgottenDamageState.Torn;
            if (health < _bloodiedBelow) return ForgottenDamageState.Bloodied;
            return ForgottenDamageState.Clean;
        }

        private PlayerCorpse _serverLastCorpse;
        private float _nextShelterLogAt;

        /// <summary>Server-only. The corpse of the latest death (spawned at the root, same yaw); null if none or gone.</summary>
        public PlayerCorpse Server_LastCorpse => _serverLastCorpse != null && _serverLastCorpse.IsSpawned ? _serverLastCorpse : null;

        private void Server_SpawnCorpse(float warmth, ForgottenDamageState look, int meatPieces, Vector3 velocity)
        {
            if (_corpsePrefab == null) return;
            PlayerComponentsContainer player = PlayerComponentsContainer.Of(this);
            Transform root = player.Root;
            _serverLastCorpse = null;
            PlayerOutfit outfit = player.Outfit != null ? player.Outfit.Current : default;
            PlayerCorpse corpse = PlayerCorpse.Server_Spawn(_corpsePrefab, root.position, Quaternion.Euler(0f, root.eulerAngles.y, 0f),
                OwnerClientId, warmth, look, meatPieces, velocity, outfit);
            _serverLastCorpse = corpse;
            if (corpse != null) OnCorpseSpawned?.Invoke(this, corpse);
        }

        private Vector3 BodyCenter => PlayerComponentsContainer.Of(this).Root.position + Vector3.up * _bodyCenterHeight;

        KnifeHitKind IKnifeTarget.KnifeHitKind => IsDead ? KnifeHitKind.None : KnifeHitKind.Flesh;

        /// <summary>
        /// Server-only. Knife damage; if the victim survives, spawns a meat piece (in front on a self-cut,
        /// toward the attacker otherwise). A lethal hit gives no meat.
        /// </summary>
        void IKnifeTarget.Server_TakeKnifeHit(in KnifeStrike strike)
        {
            if (!IsServer || !IsSpawned || IsDead) return;

            Server_ApplyDamage(strike.Damage, PlayerDeathCause.Knife);
            if (IsDead)
            {
                // Death handles the screen itself. The body may not be carried off whole: see PlayerCorpse.Server_ArmKnifeBurst.
                if (_serverLastCorpse != null) _serverLastCorpse.Server_ArmKnifeBurst(strike.MeatPrefab);
                return;
            }
            KnifeStunRpc();

            PlayerComponentsContainer self = PlayerComponentsContainer.Of(this);
            if (self.Warmth != null) self.Warmth.Server_AddWarmth(_knifeHitWarmth);
            else Debug.LogError($"[PlayerHealth] No PlayerWarmth on {name}: knife hit warmth skipped.");
            Transform root = self.Root;
            bool selfCut = strike.Attacker == null || strike.Attacker == self;
            Vector3 toward = selfCut ? root.forward : Vector3.ProjectOnPlane(strike.Attacker.Root.position - root.position, Vector3.up);
            if (toward.sqrMagnitude < 0.0001f) toward = root.forward;
            toward.Normalize();

            Vector3 position = BodyCenter + toward * (selfCut ? _selfCutMeatDistance : _strikeMeatDistance);
            Meat.Server_Spawn(strike.MeatPrefab, position, toward, ItemOrigin.CrewBody);
        }

        /// <summary>Victim only: brief screen darkening from a knife hit.</summary>
        [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
        private void KnifeStunRpc()
        {
            PlayerStunFeedback feedback = PlayerComponentsContainer.Of(this).StunFeedback;
            if (feedback != null) feedback.Play(_knifeStun);
            else Debug.LogError($"[{nameof(PlayerHealth)}] No PlayerStunFeedback on {name}: knife stun feedback skipped.", this);
        }

        /// <summary>All machines: blood pools around the body at the server position; each machine places its own.</summary>
        /// <summary>Owner only: any non-heat-loss hit, with its raw damage (drives HeatLossScreenFX pain layer).</summary>
        public event Action<int> OnPain;

        /// <summary>Owner only: (peak alpha, seconds) short pain flash with no damage (knife self-cut strokes).</summary>
        public event Action<float, float> OnPainFlash;

        /// <summary>Owner-side local pain flash; no network, no damage.</summary>
        public void Owner_PainFlash(float peak, float seconds)
        {
            if (IsOwner) OnPainFlash?.Invoke(peak, seconds);
        }

        [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
        private void PainRpc(byte amount) => OnPain?.Invoke(amount);

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void BloodRpc(Vector3 bodyCenter) => BloodDecals.TrySpawnPoolsAround(bodyCenter);

        private void HandleHealthChanged(byte previous, byte current) => OnHealthChanged?.Invoke(previous, current);

        private void HandleBodyStateChanged(ForgottenDamageState previous, ForgottenDamageState current)
        {
            OnBodyStateChanged?.Invoke(previous, current);
            if (current == ForgottenDamageState.Dead && previous != ForgottenDamageState.Dead) OnDied?.Invoke(this);
            else if (previous == ForgottenDamageState.Dead && current != ForgottenDamageState.Dead) OnRevived?.Invoke(this);
        }
    }
}
