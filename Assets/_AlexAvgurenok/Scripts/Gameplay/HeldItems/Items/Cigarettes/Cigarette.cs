using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// A lit cigarette from a CigarettePack. Hold LMB to smoke: the _smokeClip held action (puffs of raise, draw, lower,
    /// rest; beats "draw" and "exhale"), a linear ring, smoke from the tip and an exhale from the mouth on every lower.
    /// Releasing LMB, sprinting, taking damage, switching or dropping aborts it (walking, jumping, crouching do not). A full smoke heals the holder
    /// once on the server and turns the item into a butt (same NetworkObject, _isButt), which the owner throws out of
    /// the hand like an empty syringe.
    /// Sync: the timeline start/abort goes to everyone else by RPC; every machine runs the same HeldActionRunner, so the
    /// pose (viewmodel and observed body), smoke and exhales land on the same beats.
    /// The server times the smoke from the start RPC and refuses a finish that comes too early.
    /// </summary>
    public class Cigarette : HeldItemBase
    {
        public const string BeatDraw = "draw";
        public const string BeatExhale = "exhale";

        [Header("Cigarette")]
        [SerializeField, Min(1)] private int _healAmount = 30;
        [Tooltip("Smoking animation: keys with beats \"draw\" (inhale starts) and \"exhale\" (the cigarette leaves the lips).")]
        [SerializeField, RequiredValue] private HeldActionClipSO _smokeClip;
        [SerializeField, RequiredValue] private CigaretteSmokeFx _smoke;
        [Tooltip("Server: a finish this much earlier than the timeline (network jitter) still counts.")]
        [SerializeField, Min(0f)] private float _finishTolerance = 0.75f;

        [Header("Visual states")]
        [SerializeField, RequiredValue] private GameObject _cigaretteVisual;
        [SerializeField, RequiredValue] private GameObject _buttVisual;
        [SerializeField, RequiredValue] private Renderer _ember;
        [Tooltip("Ember tint at the peak of a draw (LDR: the hot core clips toward yellow).")]
        [SerializeField] private Color _emberDrawTint = new(1.6f, 1.25f, 0.9f, 1f);
        [Tooltip("Inner glowing band behind the ash (unlit), always on while lit.")]
        [SerializeField, RequiredValue] private Renderer _burnRing;
        [Tooltip("Outer band, burning variant (unlit): replaces _burnPaper while smoking, so the glow widens. Same place as " +
                 "_burnPaper, never both on (a shell over the paper z-fights under PSX vertex snapping).")]
        [SerializeField, RequiredValue] private Renderer _burnWide;
        [SerializeField, RequiredValue] private Renderer _burnPaper;
        [Tooltip("Heat (0 idle, 1 smoking, 2 draw peak) above which the outer band burns.")]
        [SerializeField, Range(0f, 2f)] private float _wideAboveHeat = 0.5f;
        [SerializeField] private Color _burnTintIdle = new(0.75f, 0.6f, 0.55f, 1f);
        [SerializeField] private Color _burnTintSmoking = new(1.25f, 1.1f, 1f, 1f);
        [SerializeField] private Color _burnTintDraw = new(1.9f, 1.55f, 1.2f, 1f);
        [Tooltip("How fast the ring follows (per second): it eases in and cools off, never snaps.")]
        [SerializeField, Min(0.1f)] private float _burnResponse = 6f;

        [Header("Ring")]
        [SerializeField] private Color _ringColor = new(0.78f, 0.76f, 0.72f, 1f);

        [Header("Audio")]
        [SerializeField] private SFXType _inhaleSfx = SFXType.None;
        [SerializeField] private SFXType _exhaleSfx = SFXType.None;
        // Volume/reach: AudioTuning -> HeldItems.cigaretteInhale / cigaretteExhale.

        private readonly NetworkVariable<bool> _isButt = new(false,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly Lazy<IAudioWriteService> _audio = new(() => ServiceLocator.Resolve<IAudioWriteService>());
        private readonly Lazy<IGameStateReadService> _gameState = new(() => ServiceLocator.Resolve<IGameStateReadService>());
        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private MaterialPropertyBlock _emberBlock;
        private float _burnHeat; // 0 idle, 1 smoking, 2 peak of a draw

        // Every machine: the running timeline (HeldAction) and its puff windows (draw beat .. exhale beat), cached.
        private Action<string, int> _onBeat;
        private Vector2[] _drawWindows = Array.Empty<Vector2>();
        private bool Smoking => HeldAction != null && HeldAction.IsPlaying;

        // Owner: input and abort sources.
        private bool _useHeld;
        private bool _awaitingButt;
        private float _awaitingButtUntil;
        private bool _pendingForceDrop;
        private PlayerComponentsContainer _subscribedHolder;

        // Server.
        private float _serverStartedAt = -1f;

        private const float AwaitButtSeconds = 2f;
        private const float SpaceRefreshSeconds = 0.5f;
        private float _nextSpaceRefresh;

        public bool IsButt => _isButt.Value;

        public float SmokeDuration => _smokeClip != null ? _smokeClip.Duration : 0f;

        private bool IsGamePlaying => _gameState.Value == null || _gameState.Value.CurrentState == GameState.Playing;

        protected override string UseHint => IsButt ? null : "HOLD LMB  SMOKE";

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            HeldAction = new HeldActionRunner(_smokeClip);
            _onBeat ??= OnBeat;
            CacheDrawWindows();
            _isButt.OnValueChanged += OnButtChanged;
            ApplyVisualState();
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _isButt.OnValueChanged -= OnButtChanged;
            UnsubscribeHolder();
            StopTimeline(instant: true);
        }

        protected override void OnUnequip()
        {
            if (Smoking && IsOwner) Abort();
            UnsubscribeHolder();
        }

        // ─── Owner input ────────────────────────────────────────────────────────

        protected override void OnUseInternal()
        {
            // The item's use clip (activation) plays everywhere when the smoke starts; a refused press stays silent.
            if (!CanStartSmoking(out PlayerComponentsContainer me))
            {
                SuppressUseSoundOnce();
                return;
            }

            _useHeld = true;
            SubscribeHolder(me);
            SetLockedForUse(true);
            StartTimeline();
            if (IsServer) _serverStartedAt = Time.time;
            SmokeStartRpc();
        }

        public override void OnUseReleased() => _useHeld = false;

        private bool CanStartSmoking(out PlayerComponentsContainer me)
        {
            me = null;
            if (!IsOwner || !IsSpawned || !IsUsableNow || IsButt || Smoking || _awaitingButt || !IsGamePlaying) return false;
            me = Holder;
            return me != null && me.Health != null && !me.Health.IsDead
                   && (me.PlayerController == null || me.PlayerController.MoveState != PlayerMoveState.Running);
        }

        private bool KeepSmoking(PlayerComponentsContainer me) =>
            _useHeld && IsGamePlaying && IsUsableNow && me != null && me.Health != null && !me.Health.IsDead
            && (me.PlayerController == null || me.PlayerController.MoveState != PlayerMoveState.Running);

        /// <summary>Owner: drop the smoke here and on every other machine.</summary>
        private void Abort()
        {
            if (!Smoking) return;
            StopTimeline(instant: false);
            ShowRing(-1f);
            SetLockedForUse(false);
            UnsubscribeHolder();
            if (IsServer) _serverStartedAt = -1f;
            if (IsSpawned) SmokeAbortRpc();
        }

        // Jumping and crouching keep the smoke going; only sprinting (KeepSmoking) and damage abort it.
        private void SubscribeHolder(PlayerComponentsContainer me)
        {
            UnsubscribeHolder();
            _subscribedHolder = me;
            if (me.Health != null) me.Health.OnHealthChanged += OnHolderHealthChanged;
        }

        private void UnsubscribeHolder()
        {
            if (_subscribedHolder == null) return;
            if (_subscribedHolder.Health != null) _subscribedHolder.Health.OnHealthChanged -= OnHolderHealthChanged;
            _subscribedHolder = null;
        }

        private void OnHolderHealthChanged(int previous, int current)
        {
            if (current < previous) Abort();
        }

        // ─── Timeline (every machine) ───────────────────────────────────────────

        private void StartTimeline()
        {
            if (HeldAction == null || _smokeClip == null) return;
            HeldAction.Play(_smokeClip);
            RefreshSpace();
        }

        private void StopTimeline(bool instant)
        {
            HeldAction?.Stop(instant);
            if (_smoke != null) _smoke.SetStream(CigaretteSmokeFx.StreamMode.Off);
        }

        private void Update()
        {
            if (HeldAction == null || _smoke == null) return;

            if (Smoking && IsOwner && !KeepSmoking(Holder)) Abort();
            bool completed = HeldAction.Tick(Time.deltaTime, _onBeat);
            if (Smoking && IsOwner) ShowRing(HeldAction.Progress01);
            if (completed) CompleteTimeline();

            TickOwnerAwaitingButt();
            TickStream();
            TickEmber();
        }

        private void CompleteTimeline()
        {
            if (!IsOwner) return;

            // The ring stays full until the server answers with the butt.
            ShowRing(1f);
            _awaitingButt = true;
            _awaitingButtUntil = Time.time + AwaitButtSeconds;
            UnsubscribeHolder();
            SmokeFinishServerRpc();
        }

        private void TickOwnerAwaitingButt()
        {
            if (!IsOwner) return;
            if (_awaitingButt && (IsButt || Time.time > _awaitingButtUntil))
            {
                if (!IsButt) Debug.LogWarning($"[Cigarette] {name}: no butt from the server within {AwaitButtSeconds}s, smoke not counted.", this);
                _awaitingButt = false;
                ShowRing(-1f);
                SetLockedForUse(false);
            }
            if (_pendingForceDrop && !IsLockedForUse && IsUsableNow)
            {
                _pendingForceDrop = false;
                RaiseRequestForceDrop();
            }
        }

        /// <summary>Inhale at each draw start, exhale as the cigarette leaves the lips.</summary>
        private void OnBeat(string beat, int puff)
        {
            if (beat == BeatDraw) PlaySfx(_inhaleSfx, AudioTuningSO.Instance.HeldItems.cigaretteInhale, transform.position);
            else if (beat == BeatExhale) Exhale();
        }

        /// <summary>Each puff's draw window (draw beat .. exhale beat) from the clip.</summary>
        private void CacheDrawWindows()
        {
            if (_smokeClip == null) return;
            int puffs = _smokeClip.CountBeats(BeatDraw);
            _drawWindows = new Vector2[puffs];
            for (int i = 0; i < puffs; i++)
            {
                float draw = _smokeClip.BeatTime(BeatDraw, i), exhale = _smokeClip.BeatTime(BeatExhale, i);
                if (exhale <= draw) Debug.LogError($"[Cigarette] {name}: clip {_smokeClip.name} puff {i} has no '{BeatExhale}' after '{BeatDraw}'.", this);
                _drawWindows[i] = new Vector2(draw, Mathf.Max(draw, exhale));
            }
        }

        /// <summary>0..1 inside a draw (ember glow, smoke stream), else 0.</summary>
        private float DrawPhase()
        {
            if (!Smoking) return 0f;
            float t = HeldAction.Time;
            foreach (Vector2 w in _drawWindows)
                if (t >= w.x && t < w.y) return (t - w.x) / (w.y - w.x);
            return 0f;
        }

        private void Exhale()
        {
            PlayerComponentsContainer holder = Holder;
            if (holder == null || !holder.TryGetMouth(out Vector3 mouth, out Vector3 forward)) return;
            RefreshSpace();
            // Out and a little down, the way a long exhale leaves the lips; carried along with a walking smoker (the
            // tip's horizontal motion: valid on every machine, unlike the CharacterController's velocity).
            Vector3 carried = _smoke.TipVelocity;
            carried.y = 0f;
            _smoke.Exhale(mouth, (forward + Vector3.down * 0.25f).normalized, carried);
            PlaySfx(_exhaleSfx, AudioTuningSO.Instance.HeldItems.cigaretteExhale, mouth);
        }

        private void TickStream()
        {
            CigaretteSmokeFx.StreamMode mode = IsButt || !IsUsableNow ? CigaretteSmokeFx.StreamMode.Off
                : Smoking ? CigaretteSmokeFx.StreamMode.Smoking
                : CigaretteSmokeFx.StreamMode.Idle;
            if (mode != CigaretteSmokeFx.StreamMode.Off && Time.time >= _nextSpaceRefresh) RefreshSpace();
            _smoke.SetStream(mode, DrawPhase());
        }

        private void TickEmber()
        {
            if (_ember == null || !_ember.enabled) return;
            float draw = Mathf.Sin(DrawPhase() * Mathf.PI);
            _emberBlock ??= new MaterialPropertyBlock();
            _ember.GetPropertyBlock(_emberBlock);
            _emberBlock.SetColor(BaseColorId, Color.Lerp(Color.white, _emberDrawTint, draw));
            _ember.SetPropertyBlock(_emberBlock);

            if (_burnRing == null) return;
            float target = Smoking ? 1f + draw : 0f;
            _burnHeat = Mathf.MoveTowards(_burnHeat, target, _burnResponse * Time.deltaTime);
            bool wide = _burnHeat > _wideAboveHeat;
            if (_burnWide != null) _burnWide.enabled = wide;
            if (_burnPaper != null) _burnPaper.enabled = !wide;
            Color tint = _burnHeat <= 1f
                ? Color.Lerp(_burnTintIdle, _burnTintSmoking, _burnHeat)
                : Color.Lerp(_burnTintSmoking, _burnTintDraw, _burnHeat - 1f);
            _burnRing.GetPropertyBlock(_emberBlock);
            _emberBlock.SetColor(BaseColorId, tint);
            _burnRing.SetPropertyBlock(_emberBlock);
            if (wide && _burnWide != null) _burnWide.SetPropertyBlock(_emberBlock);
        }

        private void RefreshSpace()
        {
            _nextSpaceRefresh = Time.time + SpaceRefreshSeconds;
            if (_smoke != null) _smoke.SetSpace(HeldItemTrainSpace.ResolveRiddenAnchor(Holder));
        }

        // ─── Butt ───────────────────────────────────────────────────────────────

        private void OnButtChanged(bool previous, bool current)
        {
            ApplyVisualState();
            if (!current) return;
            StopTimeline(instant: true);
            // Owner throws it once the ring/lock clears (TickOwnerAwaitingButt).
            if (IsOwner) _pendingForceDrop = true;
        }

        private void ApplyVisualState()
        {
            bool butt = _isButt.Value;
            if (_cigaretteVisual != null) _cigaretteVisual.SetActive(!butt);
            if (_buttVisual != null) _buttVisual.SetActive(butt);
            if (_ember != null) _ember.enabled = !butt;
            if (_burnRing != null) _burnRing.enabled = !butt;
            if (butt && _burnWide != null) _burnWide.enabled = false;
            if (butt && _burnPaper != null) _burnPaper.enabled = false;
        }

        // ─── Network ────────────────────────────────────────────────────────────

        [Rpc(SendTo.NotMe, InvokePermission = RpcInvokePermission.Owner)]
        private void SmokeStartRpc()
        {
            if (IsServer) _serverStartedAt = Time.time;
            if (!IsButt) StartTimeline();
        }

        [Rpc(SendTo.NotMe, InvokePermission = RpcInvokePermission.Owner)]
        private void SmokeAbortRpc()
        {
            if (IsServer) _serverStartedAt = -1f;
            StopTimeline(instant: false);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void SmokeFinishServerRpc(RpcParams rpcParams = default)
        {
            if (_isButt.Value) return;
            float started = _serverStartedAt;
            _serverStartedAt = -1f;
            if (started < 0f)
            {
                Debug.LogWarning($"[Cigarette] {name}: finish from client {rpcParams.Receive.SenderClientId} without a start, ignored.", this);
                return;
            }
            float elapsed = Time.time - started;
            if (elapsed < SmokeDuration - _finishTolerance)
            {
                Debug.LogWarning($"[Cigarette] {name}: finish after {elapsed:F2}s of {SmokeDuration:F2}s, ignored.", this);
                return;
            }
            if (!Server_TryGetHolder(out PlayerComponentsContainer holder)) return;

            float outfitHeal = holder.Outfit != null ? holder.Outfit.Perks.CigaretteHealMultiplier : 1f;
            int heal = Mathf.RoundToInt(_healAmount * outfitHeal);
            holder.Health.Server_Heal(heal);
            Debug.Log($"[Cigarette] {name}: player {holder.Health.OwnerClientId} healed +{heal} (base {_healAmount} x outfit {outfitHeal:0.00}).", this);
            _isButt.Value = true;
        }

        /// <summary>Living owner holding it in hand.</summary>
        private bool Server_TryGetHolder(out PlayerComponentsContainer holder)
        {
            holder = Holder;
            return IsServer && IsUsableNow && holder != null && holder.Health != null && !holder.Health.IsDead;
        }

        /// <summary>The item's owner player: its parent chain in hand, else looked up by owner id (observers).</summary>
        private PlayerComponentsContainer Holder
        {
            get
            {
                PlayerComponentsContainer byParent = PlayerComponentsContainer.Of(this);
                if (byParent != null) return byParent;
                foreach (PlayerComponentsContainer player in _registry.Value.GetAll<PlayerComponentsContainer>())
                    if (player != null && player.IsSpawned && player.OwnerClientId == OwnerClientId) return player;
                return null;
            }
        }

        private void ShowRing(float progress01)
        {
            if (!IsOwner) return;
            PlayerComponentsContainer me = Holder;
            if (me != null && me.Interactor != null) me.Interactor.ShowExternalHoldProgress(progress01, _ringColor);
        }

        private void PlaySfx(SFXType clip, in SfxTune baseline, Vector3 position)
        {
            if (clip == SFXType.None) return;
            SfxTune tune = Tune(baseline);
            _audio.Value.PlaySFX(clip, SFXBus.Body, position, tune.volume, tune.Rolloff());
        }
    }
}
