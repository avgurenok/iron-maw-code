using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using Unity.Netcode;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Ghost state of a dead contributor. After the death view the owner asks to come back as a ghost; the server
    /// agrees when the death happened on a leg (not at a station, not with the devoured Carrier) and somebody is still
    /// alive, then raises <see cref="IsGhost"/>. The ghost stays dead for every rule (PlayerHealth.IsDead, so monsters,
    /// cold, the Persecutor's pull and the crew-lost check ignore it) but gets the body back: fast, silent, invisible to
    /// the living, one hand that tires quickly (<see cref="CarryNormalized"/>), the horn and the printer on long
    /// cooldowns, a teleport aboard (T) and handwritten notes for the printer (P). A revive (docking at the next
    /// Repository) ends it.
    /// Server: the flag and the cooldowns of horn, printer and note. Owner: movement, carry grip, teleport, HUD, FX.
    /// Every machine: the collision layer (the living never bump into a ghost) and, via PlayerBodyDamageView, the look.
    /// </summary>
    public partial class PlayerGhost : NetworkBehaviour, IRuntimable
    {
        private const string GhostLayerName = "PlayerGhost";

        [Header("Movement")]
        [Tooltip("Multiplier on every movement speed and on acceleration while a ghost. Running needs no stamina.")]
        [SerializeField, Min(1f)] private float _speedMultiplier = 2.5f;
        [Tooltip("Jump height relative to a living player.")]
        [SerializeField, Min(1f)] private float _jumpHeightMultiplier = 1.8f;
        [Tooltip("Extra multiplier on acceleration and deceleration, on top of the speed one. Air control is always full.")]
        [SerializeField, Min(1f)] private float _accelerationMultiplier = 2f;

        [Header("Carry Grip (owner)")]
        [SerializeField, Min(1f)] private float _gripMax = 10f;
        [Tooltip("Grip spent per second while anything is in the hand (a weightless item).")]
        [SerializeField, Min(0f)] private float _gripDrainPerSecond = 1.6f;
        [Tooltip("Item weight (kg) that doubles the drain: 15 kg coal x1.5, a 45 kg corpse x2.5.")]
        [SerializeField, Min(1f)] private float _kgForDoubleDrain = 30f;
        [Tooltip("Drain multiplier for items a ghost may use (paper), so a note can actually be read.")]
        [SerializeField, Range(0f, 1f)] private float _usableItemDrainScale = 0.25f;
        [Tooltip("Grip regained per second with an empty hand. Slow on purpose; no bonus after running dry.")]
        [SerializeField, Min(0f)] private float _gripRecoveryPerSecond = 0.5f;
        [Tooltip("Grip spent at once by a throw (G).")]
        [SerializeField, Min(0f)] private float _throwCost = 3f;
        [Tooltip("Recovery multiplier while the grip is in debt (below zero after a throw on credit).")]
        [SerializeField, Range(0.05f, 1f)] private float _debtRecoveryScale = 0.5f;
        [Tooltip("Share of the grip needed to lift anything, so an empty grip doesn't pick up and drop every frame.")]
        [SerializeField, Range(0f, 1f)] private float _liftMinFraction = 0.25f;
        [Tooltip("Throw speed relative to a living player's drop.")]
        [SerializeField, Min(0f)] private float _throwImpulseScale = 2.5f;

        [Header("Cooldowns (game seconds)")]
        [SerializeField, Min(0f)] private float _hornCooldown = 50f;
        [SerializeField, Min(0f)] private float _printerCooldown = 50f;
        [SerializeField, Min(0f)] private float _noteCooldown = 40f;
        [SerializeField, Min(0f)] private float _teleportCooldown = 10f;
        [Tooltip("How long a cooldown warning stays on screen (real seconds).")]
        [SerializeField, Min(0.5f)] private float _warningSeconds = 3f;
        [SerializeField] private Color _warningInk = new(0.78f, 0.6f, 0.26f, 1f);

        [Header("Arrival")]
        [Tooltip("Real seconds of black between the end of the death view and the ghost's request to return.")]
        [SerializeField, Min(0f)] private float _returnDelay = 0.6f;

        [Header("HUD (local owner)")]
        [Tooltip("Paper pixel font for the hint block and the note editor.")]
        [SerializeField] private PaperFontSO _font;
        [SerializeField] private Color _hintInk = new(0.72f, 0.74f, 0.77f, 1f);
        [SerializeField] private Color _hintShadow = new(0f, 0f, 0f, 0.85f);
        [SerializeField] private GhostGripHudStyle _gripHud = new();
        [SerializeField] private GhostScreenStyle _screen = new();

        [Header("Spectate (U)")]
        [Tooltip("Dim ink of the top line with the watched name and the A/D keys.")]
        [SerializeField] private Color _spectateInk = new(0.46f, 0.47f, 0.49f, 1f);
        [SerializeField] private Color _spectateShadow = new(0f, 0f, 0f, 0.95f);
        [Tooltip("Catch-up of the watched eye, 1/s. Poses arrive ~20 times a second; higher = closer, jerkier.")]
        [SerializeField, Min(1f)] private float _spectatePoseSharpness = 18f;
        [Tooltip("Catch-up of the watched screen grade, 1/s.")]
        [SerializeField, Min(0.5f)] private float _spectateGradingSharpness = 4f;

        private readonly NetworkVariable<bool> _isGhost = new(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        /// <summary>True while the local player is a ghost (owner machine). The look of every body and the screen FX follow it.</summary>
        [AutoStaticsCleanup]
        public static bool LocalIsGhost { get; private set; }

        /// <summary>The local player became a ghost (true) or stopped being one (false).</summary>
        [AutoStaticsCleanup]
        public static event Action<bool> LocalGhostChanged;

        /// <summary>The living contributor the local ghost watches (spectate mode), or null.</summary>
        [AutoStaticsCleanup]
        public static PlayerComponentsContainer LocalSpectateTarget { get; private set; }

        public static bool LocalIsSpectating => LocalSpectateTarget != null;

        /// <summary>The local ghost started watching someone, switched to another, or stopped (null).</summary>
        [AutoStaticsCleanup]
        public static event Action<PlayerComponentsContainer> LocalSpectateChanged;

        // GameClock.ServerNow at which the run ends because nobody is alive (RunEndCoordinator's last-ghost grace); 0 = none.
        private readonly NetworkVariable<double> _shiftEndsAt = new(
            0d, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        public bool IsGhost => _isGhost.Value;

        /// <summary>Server: shows this ghost the crew-lost countdown to <paramref name="serverTime"/> (0 hides it).</summary>
        public void Server_SetShiftEndsAt(double serverTime)
        {
            if (IsSpawned && _shiftEndsAt.Value != serverTime) _shiftEndsAt.Value = serverTime;
        }

        /// <summary>Whole seconds left before the lost run ends (nobody alive), 0 when no countdown runs.</summary>
        public int ShiftEndsSecondsLeft
        {
            get
            {
                double at = _shiftEndsAt.Value;
                if (at <= 0d) return 0;
                return Mathf.Max(0, Mathf.CeilToInt((float)(at - GameClock.ServerNow(NetworkManager))));
            }
        }

        /// <summary>All machines: this player's ghost flag changed.</summary>
        public event Action<PlayerGhost, bool> OnGhostChanged;

        public float SpeedMultiplier => _speedMultiplier;
        public float JumpHeightMultiplier => _jumpHeightMultiplier;
        public float AccelerationMultiplier => _accelerationMultiplier;
        public float CarryNormalized => _gripMax > 0f ? _grip / _gripMax : 0f;
        public bool Owner_CanLift => _grip >= _gripMax * _liftMinFraction;
        public float LiftThreshold => _liftMinFraction;

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly Lazy<IInputReadService> _input = new(() => ServiceLocator.Resolve<IInputReadService>());

        private PlayerComponentsContainer _player;
        private int _livingLayer = -1;

        // Owner.
        private float _grip;
        private readonly double[] _ownerReadyAt = new double[5];
        private bool _doomFaded;
        private GhostGripIndicator _gripIndicator;
        private GhostHintCaption _hint;
        private GhostScreenFX _screenFx;
        private GhostNoteEditor _editor;
        private GhostSpectator _spectator;
        private readonly System.Collections.Generic.List<PlayerComponentsContainer> _watchable = new();

        // Server.
        private readonly double[] _serverReadyAt = new double[5];

        // A client may run a little ahead of the server's clock: accept within this slack.
        private const double ServerCooldownSlack = 1.0;

        // ─── Lifecycle ────────────────────────────────────────────────────────

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _player = PlayerComponentsContainer.Of(this);
            _registry.Value.Register(this);
            _isGhost.OnValueChanged += HandleGhostChanged;

            if (IsServer) _player.Health.OnRevived += Server_HandleRevived;

            if (IsOwner)
            {
                _player.Health.OnDied += Owner_HandleDied;
                _input.Value.OnPlayerGhostTeleport += Owner_HandleTeleport;
                _input.Value.OnPlayerGhostNote += Owner_HandleNote;
                _input.Value.OnPlayerGhostSpectate += Owner_HandleSpectate;
            }

            // Late join: a ghost that is already one.
            if (_isGhost.Value) HandleGhostChanged(false, true);
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _isGhost.OnValueChanged -= HandleGhostChanged;
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
            if (_player == null) return;

            if (IsServer) _player.Health.OnRevived -= Server_HandleRevived;
            if (!IsOwner) return;

            _player.Health.OnDied -= Owner_HandleDied;
            if (ServiceLocator.TryResolve(out IInputReadService input))
            {
                input.OnPlayerGhostTeleport -= Owner_HandleTeleport;
                input.OnPlayerGhostNote -= Owner_HandleNote;
                input.OnPlayerGhostSpectate -= Owner_HandleSpectate;
            }
            // The run is being torn down: leave input to whoever ends it.
            Owner_Exit(restoreInput: false);
        }

        private void HandleGhostChanged(bool previous, bool current)
        {
            ApplyLayer(current);
            OnGhostChanged?.Invoke(this, current);
            if (!IsOwner) return;
            if (current) Owner_Enter();
            else Owner_Exit(restoreInput: true);
        }

        /// <summary>The ghost's capsule leaves the players' layer: no bumping into the living, no pushing items about.</summary>
        private void ApplyLayer(bool ghost)
        {
            int ghostLayer = LayerMask.NameToLayer(GhostLayerName);
            if (ghostLayer < 0)
            {
                Debug.LogError($"[{nameof(PlayerGhost)}] Layer '{GhostLayerName}' is missing: run IRON MAW/Player/Setup Ghost.", this);
                return;
            }
            GameObject root = _player.Root.gameObject;
            // Captured here, not at spawn: BlockCamera moves the local player's root to its own layer in its spawn.
            if (ghost && root.layer != ghostLayer) _livingLayer = root.layer;
            if (!ghost && _livingLayer < 0) return;
            root.layer = ghost ? ghostLayer : _livingLayer;
        }

        // ─── Server ───────────────────────────────────────────────────────────

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void RequestBecomeGhostRpc()
        {
            if (_isGhost.Value) return;
            if (!Server_CanBecomeGhost(out string reason))
            {
                Debug.Log($"[{nameof(PlayerGhost)}] Player {OwnerClientId} stays dead, no ghost: {reason}.", this);
                return;
            }
            Array.Clear(_serverReadyAt, 0, _serverReadyAt.Length);
            _isGhost.Value = true;
            Debug.Log($"[{nameof(PlayerGhost)}] Player {OwnerClientId} returns as a ghost.", this);
        }

        private bool Server_CanBecomeGhost(out string reason)
        {
            PlayerHealth health = _player.Health;
            if (!health.IsDead) { reason = "not dead"; return false; }
            if (health.DeathCause is PlayerDeathCause.TrainDevoured or PlayerDeathCause.GameOverPull)
            {
                reason = $"died with the Carrier ({health.DeathCause})";
                return false;
            }
            if (StationRespawn.IsSheltered(_registry.Value)) { reason = "died at a station (revived there)"; return false; }
            if (_registry.Value.TryGetFirst(out PersecutorMonster monster) && monster.IsTrainDoomed)
            {
                reason = "the Carrier is being devoured";
                return false;
            }
            if (!_registry.Value.TryGetFirst(out TrainAuthority _)) { reason = "no Carrier"; return false; }
            // The last one dead is a ghost too: RunEndCoordinator gives the crew a short grace (docking, a coffin).

            reason = null;
            return true;
        }

        private void Server_HandleRevived(PlayerHealth _)
        {
            _shiftEndsAt.Value = 0d;
            if (!_isGhost.Value) return;
            _isGhost.Value = false;
            Debug.Log($"[{nameof(PlayerGhost)}] Player {OwnerClientId} is alive again, the ghost is gone.", this);
        }

        /// <summary>
        /// Server: may this client's player use <paramref name="action"/> now? The living use the horn and the printer
        /// freely; a ghost spends its cooldown (consumed on true). Notes are for ghosts only.
        /// </summary>
        public static bool Server_TryConsume(NetworkManager nm, ulong clientId, GhostAction action)
        {
            PlayerGhost ghost = null;
            if (nm != null && nm.ConnectedClients.TryGetValue(clientId, out NetworkClient client) && client.PlayerObject != null)
            {
                PlayerComponentsContainer player = client.PlayerObject.GetComponent<PlayerComponentsContainer>();
                if (player != null) ghost = player.Ghost;
            }
            if (ghost == null || !ghost.IsGhost) return action != GhostAction.Note;
            return ghost.Server_TryConsume(action);
        }

        private bool Server_TryConsume(GhostAction action)
        {
            double now = GameClock.ServerNow(NetworkManager);
            int i = (int)action;
            if (now < _serverReadyAt[i] - ServerCooldownSlack)
            {
                Debug.Log($"[{nameof(PlayerGhost)}] Player {OwnerClientId}: {action} refused, {_serverReadyAt[i] - now:F0} s of cooldown left.", this);
                return false;
            }
            _serverReadyAt[i] = now + CooldownOf(action);
            return true;
        }

        private float CooldownOf(GhostAction action) => action switch
        {
            GhostAction.Horn => _hornCooldown,
            GhostAction.Printer => _printerCooldown,
            GhostAction.Note => _noteCooldown,
            GhostAction.Teleport => _teleportCooldown,
            _ => 0f,
        };

        // ─── Owner: becoming a ghost ──────────────────────────────────────────

        private void Owner_HandleDied(PlayerHealth health)
        {
            float wait = _returnDelay;
            PlayerCameraController view = _player.CameraController;
            if (view != null) wait += view.DeathViewSeconds;
            Owner_RequestReturnAsync(wait).Forget();
        }

        private async UniTaskVoid Owner_RequestReturnAsync(float seconds)
        {
            bool canceled = await UniTask.Delay(TimeSpan.FromSeconds(seconds), DelayType.Realtime, cancellationToken: destroyCancellationToken)
                .SuppressCancellationThrow();
            if (canceled || !IsSpawned || _isGhost.Value || !_player.Health.IsDead) return;
            RequestBecomeGhostRpc();
        }

        private void Owner_Enter()
        {
            _grip = _gripMax;
            _doomFaded = false;
            Array.Clear(_ownerReadyAt, 0, _ownerReadyAt.Length);
            LocalIsGhost = true;
            LocalGhostChanged?.Invoke(true);

            _player.VoidExposure.Owner_EnterGhostBody();

            Camera camera = _player.CameraController != null ? _player.CameraController.Camera : null;
            if (camera != null)
            {
                _gripIndicator = GhostGripIndicator.Create(camera, this, _gripHud);
                if (_font != null)
                {
                    _hint = ContributorNotice.Create<GhostHintCaption>(camera, _font, _hintInk, _hintShadow, 0f, 0.2f, 0.3f, HudOrder.GhostCaption);
                    _hint.Bind(this);
                }
                else Debug.LogError($"[{nameof(PlayerGhost)}] No paper font: ghost hints and notes are off. Run IRON MAW/Player/Setup Ghost.", this);
            }
            _screenFx = GhostScreenFX.Create(_player, _screen);
        }

        private void Owner_Exit(bool restoreInput)
        {
            Owner_StopSpectate();
            if (_editor != null) _editor.Close(restoreInput);
            _editor = null;
            if (_gripIndicator != null) Destroy(_gripIndicator.gameObject);
            if (_hint != null) Destroy(_hint.gameObject);
            if (_screenFx != null) Destroy(_screenFx.gameObject);
            _gripIndicator = null;
            _hint = null;
            _screenFx = null;

            if (!LocalIsGhost) return;
            LocalIsGhost = false;
            LocalGhostChanged?.Invoke(false);
        }

        // ─── Owner: ghost life ────────────────────────────────────────────────

        private void Update()
        {
            if (!IsOwner || !IsSpawned || !_isGhost.Value) return;
            if (TickDoom()) return;
            TickGrip(Time.deltaTime);
        }

        /// <summary>The Carrier is being devoured: the ghost is not pulled in, its screen just goes black.</summary>
        private bool TickDoom()
        {
            if (_doomFaded) return true;
            if (!_registry.Value.TryGetFirst(out PersecutorMonster monster) || !monster.IsTrainDoomed) return false;

            _doomFaded = true;
            Owner_StopSpectate();
            if (_editor != null) _editor.Close(restoreInput: true);
            _editor = null;
            _player.HeldItems.Owner_GhostDropHand(throwIt: false);
            _player.VoidExposure.Owner_GhostFadeOut();
            return true;
        }

        private void TickGrip(float dt)
        {
            HeldItemBase hand = _player.HeldItems.HandItem;
            if (hand == null)
            {
                float rate = _grip < 0f ? _gripRecoveryPerSecond * _debtRecoveryScale : _gripRecoveryPerSecond;
                _grip = Mathf.Min(_gripMax, _grip + rate * dt);
                return;
            }

            float weight = 1f + Mathf.Max(0f, hand.WeightKg) / _kgForDoubleDrain;
            if (hand is IGhostUsableItem) weight *= _usableItemDrainScale;
            _grip = Mathf.Max(0f, _grip - _gripDrainPerSecond * weight * dt);
            if (_grip > 0f) return;
            _player.HeldItems.Owner_GhostDropHand(throwIt: false);
        }

        /// <summary>
        /// Owner, on G: any grip left buys a full-strength throw; a short grip goes into debt (below zero),
        /// which recovers slower and keeps the hand empty longer. False only with no grip at all: the item just falls.
        /// </summary>
        public bool Owner_SpendThrow()
        {
            if (_grip <= 0f) return false;
            _grip -= _throwCost;
            return true;
        }

        public float ThrowImpulseScale => _throwImpulseScale;

        /// <summary>
        /// Owner: starts the cooldown of <paramref name="action"/> if it is ready; otherwise shows how long is left and
        /// returns false.
        /// </summary>
        public bool Owner_TryBeginCooldown(GhostAction action)
        {
            double now = GameClock.ServerNow(NetworkManager);
            int i = (int)action;
            double left = _ownerReadyAt[i] - now;
            if (left > 0.05)
            {
                Owner_Warn(Loc.F("{0}  RECHARGING\nREADY IN {1} S", Loc.T(NameOf(action)), Mathf.CeilToInt((float)left)));
                return false;
            }
            _ownerReadyAt[i] = now + CooldownOf(action);
            return true;
        }

        /// <summary>Owner: whole seconds left on a cooldown, 0 when ready (hint block).</summary>
        public int Owner_SecondsLeft(GhostAction action)
        {
            double left = _ownerReadyAt[(int)action] - GameClock.ServerNow(NetworkManager);
            return left > 0.05 ? Mathf.CeilToInt((float)left) : 0;
        }

        private static string NameOf(GhostAction action) => action switch
        {
            GhostAction.Horn => "HORN",
            GhostAction.Printer => "PRINTER",
            GhostAction.Note => "NOTE",
            GhostAction.Teleport => "RETURN",
            _ => action.ToString().ToUpperInvariant(),
        };

        private void Owner_Warn(string text)
        {
            if (_registry.Value.TryGetFirst(out ContributorNotice notice)) notice.ShowAlarm(text, _warningInk, _warningSeconds);
            else Debug.LogWarning($"[{nameof(PlayerGhost)}] No ContributorNotice for the warning '{text}'.", this);
        }

        private bool CanAct => IsSpawned && IsOwner && _isGhost.Value && !_doomFaded && _editor == null;

        /// <summary>Owner: the note desk is open (the hint block steps aside).</summary>
        public bool IsWritingNote => _editor != null;

        private void Owner_HandleTeleport()
        {
            if (!CanAct || IsSpectating) return;
            if (!Owner_TryBeginCooldown(GhostAction.Teleport)) return;

            _player.HeldItems.Owner_GhostDropHand(throwIt: false);
            if (!_player.VoidExposure.Owner_GhostTeleportAboard())
                Owner_Warn(Loc.T("NO CARRIER TO RETURN TO"));
        }

        private void Owner_HandleNote()
        {
            if (!CanAct) return;
            if (_font == null)
            {
                Debug.LogError($"[{nameof(PlayerGhost)}] No paper font: the note editor can't open.", this);
                return;
            }
            if (!_registry.Value.TryGetFirst(out PaperPrinter printer) || !printer.IsSpawned)
            {
                Owner_Warn(Loc.T("NO PRINTER ON LINE"));
                return;
            }
            if (Owner_SecondsLeft(GhostAction.Note) > 0)
            {
                Owner_TryBeginCooldown(GhostAction.Note); // shows the warning
                return;
            }

            _player.HeldItems.Owner_GhostDropHand(throwIt: false);
            _editor = GhostNoteEditor.Open(_font, text => Owner_SubmitNote(text), () => _editor = null);
        }

        private void Owner_SubmitNote(string text)
        {
            _editor = null;
            if (!_registry.Value.TryGetFirst(out PaperPrinter printer) || !printer.IsSpawned)
            {
                Owner_Warn(Loc.T("NO PRINTER ON LINE"));
                return;
            }
            if (!Owner_TryBeginCooldown(GhostAction.Note)) return;
            printer.RequestGhostNote(text);
            if (_registry.Value.TryGetFirst(out ContributorNotice notice)) notice.Show(Loc.T("NOTE SENT TO THE PRINTER"));
        }

        // ─── Owner: spectate (U) ──────────────────────────────────────────────

        /// <summary>Owner: watching a living contributor through their eyes (the own body waits where it was left).</summary>
        public bool IsSpectating => _spectator != null;

        private void Owner_HandleSpectate()
        {
            if (!CanAct) return;
            if (IsSpectating)
            {
                Owner_StopSpectate();
                return;
            }

            GhostSpectator.CollectLiving(_registry.Value, _player, _watchable);
            if (_watchable.Count == 0)
            {
                Owner_Warn(Loc.T("NOBODY LEFT TO WATCH"));
                return;
            }
            if (_player.CameraController == null)
            {
                Debug.LogError($"[{nameof(PlayerGhost)}] No camera controller: spectate mode can't start.", this);
                return;
            }

            // The grip would drain on an item nobody is looking at.
            _player.HeldItems.Owner_GhostDropHand(throwIt: false);
            _spectator = GhostSpectator.Create(_player, _watchable[0], _font, _spectateInk, _spectateShadow,
                _spectatePoseSharpness, _spectateGradingSharpness, Owner_StopSpectate);
            _spectator.TargetChanged += Owner_HandleSpectateTarget;
            if (_screenFx != null) _screenFx.SetSpectating(true);
            Owner_HandleSpectateTarget(_spectator.Target);
        }

        private void Owner_HandleSpectateTarget(PlayerComponentsContainer target)
        {
            if (LocalSpectateTarget == target) return;
            LocalSpectateTarget = target;
            LocalSpectateChanged?.Invoke(target);
        }

        /// <summary>Owner: back into the own ghost body, exactly where and how it was left. Idempotent.</summary>
        private void Owner_StopSpectate()
        {
            if (_spectator != null)
            {
                _spectator.TargetChanged -= Owner_HandleSpectateTarget;
                _spectator.Stop();
                _spectator = null;
            }
            if (_screenFx != null) _screenFx.SetSpectating(false);
            Owner_HandleSpectateTarget(null);
        }
    }
}
