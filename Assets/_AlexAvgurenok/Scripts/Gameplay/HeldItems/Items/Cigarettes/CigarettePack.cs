using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Pack of cigarettes. LMB opens/closes the lid (owner-written _isOpen, so everyone sees it; it shuts by itself once
    /// the pack leaves the hand). Open, hold RMB / Q (short ring) to take one; closed, RMB only twitches it with the
    /// refusal sound. The server alone counts what is left
    /// (_count), spawns a Cigarette and gives it to the hand (the pack goes to a free pocket; with no room the
    /// cigarette falls in front). The filter tips inside show the count on every machine. The last draw drops the empty
    /// pack (lid open) like an empty syringe; it lies around as trash and burns in the furnace.
    /// </summary>
    public class CigarettePack : HeldItemBase
    {
        [Header("Pack")]
        [SerializeField, Range(1, 20)] private int _capacity = 3;
        [SerializeField, RequiredValue] private Cigarette _cigarettePrefab;
        [SerializeField, Min(0.05f)] private float _drawHoldSeconds = 0.6f;
        [Tooltip("Server: two draws closer than this are one too many (input spam over the network).")]
        [SerializeField, Min(0f)] private float _serverDrawCooldown = 0.3f;
        [Tooltip("The new cigarette spawns this far in front of the holder's eyes before it flies to the hand.")]
        [SerializeField, Min(0f)] private float _spawnForward = 0.4f;
        [SerializeField] private float _spawnBelowEyes = 0.15f;

        [Header("Visual")]
        [SerializeField, RequiredValue] private Transform _lid;
        [Tooltip("Lid rotation about its hinge (local X) when fully open.")]
        [SerializeField] private float _lidOpenAngle = 115f;
        [SerializeField, Min(0.01f)] private float _lidSpeed = 6f;
        [Tooltip("Filter tips inside, in the order they are taken (last one first).")]
        [SerializeField] private GameObject[] _filters = Array.Empty<GameObject>();

        [Header("Audio")]
        [SerializeField] private SFXType _openSfx = SFXType.None;
        [SerializeField] private SFXType _closeSfx = SFXType.None;
        [Tooltip("Plays when the ring fills: the cigarette comes out and is lit.")]
        [SerializeField] private SFXType _drawSfx = SFXType.None;
        // Volume/reach: AudioTuning -> HeldItems.packLid / packDraw.

        private readonly NetworkVariable<byte> _count = new(0,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        /// <summary>Lid opened by the holder. Owner-written like CurrentSlot: pure presentation, the server never gates on it.</summary>
        private readonly NetworkVariable<bool> _isOpen = new(false,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

        private readonly Lazy<IAudioWriteService> _audio = new(() => ServiceLocator.Resolve<IAudioWriteService>());
        private readonly Lazy<IGameStateReadService> _gameState = new(() => ServiceLocator.Resolve<IGameStateReadService>());
        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private Quaternion _lidClosed;
        private bool _lidCaptured;
        private float _lid01;

        // Owner: the hold.
        private bool _drawing;
        private bool _altHeld;
        private float _drawElapsed;
        private bool _pendingForceDrop;

        private float _serverNextDrawAt;
        private const float MaxDrawDistance = 4f;

        public int Count => _count.Value;
        public bool IsEmpty => _count.Value == 0;
        public bool IsOpen => _isOpen.Value;

        private bool IsGamePlaying => _gameState.Value == null || _gameState.Value.CurrentState == GameState.Playing;

        protected override string UseHint => IsEmpty ? null : IsOpen ? "LMB  CLOSE" : "LMB  OPEN";

        protected override string AltUseHint => IsEmpty || !IsOpen ? null : "HOLD RMB / Q  TAKE A CIGARETTE";

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            if (IsServer) _count.Value = (byte)_capacity;
            _count.OnValueChanged += OnCountChanged;
            _isOpen.OnValueChanged += OnOpenChanged;
            ApplyCount();
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _count.OnValueChanged -= OnCountChanged;
            _isOpen.OnValueChanged -= OnOpenChanged;
            CancelDraw();
        }

        protected override void OnUnequip()
        {
            CancelDraw();
            CloseIfOwned();
        }

        // ─── Owner: LMB lid, RMB hold to draw ───────────────────────────────────

        protected override void OnUseInternal()
        {
            SuppressUseSoundOnce(); // the lid has its own sounds
            if (!IsOwner || !IsUsableNow || IsEmpty || _drawing || !IsGamePlaying) return;
            _isOpen.Value = !_isOpen.Value;
        }

        public override void OnAltUse()
        {
            if (!IsOwner || !IsUsableNow || IsEmpty || _drawing || !IsGamePlaying) return;
            if (!IsOpen)
            {
                NudgeRefused();
                PlayRefusedSound();
                return;
            }
            _altHeld = true;
            _drawing = true;
            _drawElapsed = 0f;
            SetLockedForUse(true);
            ShowRing(0f);
        }

        public override void OnAltUseReleased() => _altHeld = false;

        /// <summary>Owner: shut the lid when the pack leaves the hand (pocket, drop). An empty pack stays open.</summary>
        private void CloseIfOwned()
        {
            if (IsOwner && IsSpawned && _isOpen.Value && !IsEmpty) _isOpen.Value = false;
        }

        private void OnOpenChanged(bool previous, bool current)
        {
            SFXType clip = current ? _openSfx : _closeSfx;
            if (clip == SFXType.None || IsEmpty) return;
            SfxTune tune = Tune(AudioTuningSO.Instance.HeldItems.packLid);
            _audio.Value.PlaySFX(clip, SFXBus.Body, transform.position, tune.volume, tune.Rolloff());
        }

        private void CancelDraw()
        {
            if (!_drawing) return;
            _drawing = false;
            _altHeld = false;
            ShowRing(-1f);
            SetLockedForUse(false);
        }

        private void Update()
        {
            if (IsOwner)
            {
                // TransitionTo (hand -> pocket on a switch) has no OnUnequip: watch the slot instead.
                if (!IsUsableNow) CloseIfOwned();
                TickDraw();
            }
            TickLid();
        }

        private void TickDraw()
        {
            if (_drawing)
            {
                PlayerComponentsContainer me = Holder;
                bool keep = _altHeld && IsOpen && IsUsableNow && !IsEmpty && IsGamePlaying && me != null && me.Health != null && !me.Health.IsDead;
                if (!keep)
                {
                    CancelDraw();
                }
                else
                {
                    _drawElapsed += Time.deltaTime;
                    ShowRing(Mathf.Clamp01(_drawElapsed / _drawHoldSeconds));
                    if (_drawElapsed >= _drawHoldSeconds)
                    {
                        bool last = Count == 1;
                        CancelDraw();
                        PlayDraw();
                        DrawFeedbackRpc();
                        DrawServerRpc();
                        // The last one: the empty pack drops now, so the cigarette lands in a free hand, not on a pocketed empty pack.
                        if (last) RaiseRequestForceDrop();
                    }
                }
            }

            if (_pendingForceDrop && !IsLockedForUse && IsUsableNow)
            {
                _pendingForceDrop = false;
                RaiseRequestForceDrop();
            }
        }

        /// <summary>Owner, and others via DrawFeedbackRpc: the draw sound.</summary>
        private void PlayDraw()
        {
            if (_drawSfx == SFXType.None) return;
            SfxTune tune = Tune(AudioTuningSO.Instance.HeldItems.packDraw);
            _audio.Value.PlaySFX(_drawSfx, SFXBus.Body, transform.position, tune.volume, tune.Rolloff());
        }

        private void TickLid()
        {
            if (_lid == null) return;
            if (!_lidCaptured)
            {
                // HeldItemBase owns Awake (private); the prefab's lid pose is the closed one.
                _lidClosed = _lid.localRotation;
                _lidCaptured = true;
            }
            bool open = IsEmpty || IsOpen;
            _lid01 = Mathf.MoveTowards(_lid01, open ? 1f : 0f, _lidSpeed * Time.deltaTime);
            float eased = _lid01 * _lid01 * (3f - 2f * _lid01);
            _lid.localRotation = _lidClosed * Quaternion.Euler(_lidOpenAngle * eased, 0f, 0f);
        }

        private void ShowRing(float progress01)
        {
            if (!IsOwner) return;
            PlayerComponentsContainer me = Holder;
            if (me != null && me.Interactor != null) me.Interactor.ShowExternalHoldProgress(progress01);
        }

        /// <summary>The item's owner player: its parent chain in hand, else looked up by owner id (server, observers).</summary>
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

        // ─── Count ──────────────────────────────────────────────────────────────

        private void OnCountChanged(byte previous, byte current)
        {
            ApplyCount();
            if (IsOwner && current == 0) _pendingForceDrop = true;
        }

        private void ApplyCount()
        {
            int count = _count.Value;
            for (int i = 0; i < _filters.Length; i++)
                if (_filters[i] != null) _filters[i].SetActive(i < count);
        }

        // ─── Network ────────────────────────────────────────────────────────────

        [Rpc(SendTo.NotMe, InvokePermission = RpcInvokePermission.Owner)]
        private void DrawFeedbackRpc() => PlayDraw();

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void DrawServerRpc(RpcParams rpcParams = default)
        {
            if (_count.Value == 0 || Time.time < _serverNextDrawAt) return;
            // No IsUsableNow check: the owner drops the pack right after the last draw, and that slot change may land first.
            PlayerComponentsContainer holder = Holder;
            if (holder == null || holder.OwnerClientId != rpcParams.Receive.SenderClientId
                || holder.Health == null || holder.Health.IsDead || holder.HeldItems == null
                || (holder.Root.position - transform.position).sqrMagnitude > MaxDrawDistance * MaxDrawDistance)
            {
                Debug.LogWarning($"[CigarettePack] {name}: draw from client {rpcParams.Receive.SenderClientId} refused (no living holder).", this);
                return;
            }
            if (_cigarettePrefab == null)
            {
                Debug.LogError($"[CigarettePack] {name}: no cigarette prefab.", this);
                return;
            }

            _serverNextDrawAt = Time.time + _serverDrawCooldown;
            _count.Value--;

            Transform eye = holder.CameraController != null ? holder.CameraController.transform : holder.Root;
            Vector3 forward = Vector3.ProjectOnPlane(eye.forward, Vector3.up);
            if (forward.sqrMagnitude < 1e-4f) forward = holder.Root.forward;
            forward.Normalize();
            Vector3 at = eye.position + forward * _spawnForward + Vector3.down * _spawnBelowEyes;

            Cigarette cigarette = Instantiate(_cigarettePrefab, at, Quaternion.LookRotation(forward, Vector3.up));
            cigarette.NetworkObject.Spawn(destroyWithScene: true);
            cigarette.Server_ReleaseAsFreshSpawn(Vector3.zero, Vector3.zero);
            // Hand first (the pack is stowed); no room anywhere: it falls in front of the holder.
            holder.HeldItems.Server_GiveToHand(cigarette, wakeIfRefused: true);
        }
    }
}
