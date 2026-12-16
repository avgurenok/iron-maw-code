using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    [DefaultExecutionOrder(-50)]
    [RequireComponent(typeof(InteractionPredictor))]
    [RequireComponent(typeof(DraggableController))]
    /// <summary>
    /// Universal interaction dispatcher for the local player.
    ///
    /// The ONLY class that listens to IInputReadService.OnPlayerInteract.
    /// Reads InteractionPredictor.Current (shared SphereCast, resolved once per frame)
    /// instead of casting itself — guarantees the E-press always acts on exactly what
    /// the outline highlight is currently showing.
    /// To debug interactions not firing, enable _debugLog in the inspector.
    /// </summary>
    public class PlayerInteractor : NetworkBehaviour
    {
        [Header("Debug")]
        [Tooltip("Log every resolved interaction target to Console. Disable in production.")]
        [SerializeField] private bool _debugLog = false;

        [Header("Hold Indicator")]
        [Tooltip("Radial hold progress ring color (IHoldInteractable).")]
        [SerializeField] private Color _holdRingColor = new(0.78f, 0.76f, 0.7f, 1f);
        [SerializeField] private Color _holdTrackColor = new(0.78f, 0.76f, 0.7f, 0.15f);
        [Tooltip("Ring diameter in 270p pixels.")]
        [SerializeField, Min(4f)] private float _holdRingSize = 20f;
        [Tooltip("Ring thickness as a fraction of its radius.")]
        [SerializeField, Range(0.05f, 1f)] private float _holdRingThickness = 0.3f;

        [Header("Contributor Notice")]
        [Tooltip("Paper pixel font for the short machine notices under the crosshair (ContributorNotice). Empty = no notices.")]
        [SerializeField] private PaperFontSO _noticeFont;
        [SerializeField] private Color _noticeInk = new(0.78f, 0.76f, 0.7f, 1f);
        [SerializeField] private Color _noticeShadow = new(0f, 0f, 0f, 0.85f);
        [Tooltip("Vertical offset from the screen centre in 270p pixels (negative = below the crosshair).")]
        [SerializeField] private float _noticeOffsetY = -46f;
        [SerializeField, Min(0.1f)] private float _noticeHoldSeconds = 2.2f;
        [SerializeField, Min(0.05f)] private float _noticeFadeSeconds = 0.4f;

        [Header("Remnant Price Caption")]
        [Tooltip("Line with the aimed Remnant's money value (RemnantPriceCaption), in 270p pixels from the screen centre.")]
        [SerializeField] private float _priceOffsetY = -21f;
        [SerializeField, Min(0f)] private float _priceHoldSeconds = 0.1f;
        [SerializeField, Min(0.05f)] private float _priceFadeSeconds = 0.2f;

        [Header("Control Prompt")]
        [Tooltip("Controls line of the current mode (ControlPromptCaption), in 270p pixels from the screen centre. Near the bottom edge.")]
        [SerializeField] private float _promptOffsetY = -112f;
        [SerializeField, Min(0f)] private float _promptHoldSeconds = 0.15f;
        [SerializeField, Min(0.05f)] private float _promptFadeSeconds = 0.3f;

        [Header("Tap or Hold")]
        [Tooltip("ITapOrHoldInteractable: E released within this many seconds is a tap; the ring shows only after it.")]
        [SerializeField, Range(0.05f, 0.6f)] private float _tapWindowSeconds = 0.22f;

        /// <summary>
        /// Fired when E is pressed but the predictor currently has no target.
        /// HeldItemController uses this to attempt a proximity pickup.
        /// </summary>
        public event Action OnInteractNoTarget;

        /// <summary>Cancel broadcast — no priority logic needed here.</summary>
        public event Action OnCancelPressed;

        private IInputReadService Input => _input.Value;
        private readonly Lazy<IInputReadService> _input =
            new(() => ServiceLocator.Resolve<IInputReadService>());

        private InteractionPredictor _predictor;
        private DraggableController _draggableController;

        private IInteractable _holdTarget;
        private IHoldInteractable _holdTargetHold;
        private float _holdElapsed;
        private float _holdDuration;
        private InteractionHoldIndicator _holdIndicator;
        private StationOperatorController _stationOperator;
        private bool _externalProgressShown;
        // RMB hold on an IPointerInteractable (board sheet): own timer, the same ring.
        private IPointerInteractable _pointerHold;
        private float _pointerElapsed;
        private float _pointerDuration;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            if (!IsOwner || !IsLocalPlayer) return;

            var player = PlayerComponentsContainer.Of(this);
            _predictor = player.InteractionPredictor;
            _draggableController = player.DraggableController;
            _stationOperator = player.StationOperator;

            Input.OnPlayerInteract += HandleInteractInput;
            Input.OnPlayerInteractReleased += HandleInteractReleased;
            Input.OnPlayerCancel += HandleCancelInput;
            Input.OnPlayerUseItem += HandlePointerPrimary;
            Input.OnPlayerAltUseItem += HandlePointerSecondary;
            Input.OnPlayerAltUseItemReleased += HandlePointerSecondaryReleased;

            if (player.CameraController != null && player.CameraController.Camera != null)
            {
                _holdIndicator = InteractionHoldIndicator.Create(player.CameraController.Camera,
                    _holdRingColor, _holdTrackColor, _holdRingSize, _holdRingThickness);
                if (_noticeFont != null)
                {
                    ContributorNotice.Create<ContributorNotice>(player.CameraController.Camera, _noticeFont, _noticeInk,
                        _noticeShadow, _noticeOffsetY, _noticeHoldSeconds, _noticeFadeSeconds);
                    ContributorNotice.Create<RemnantPriceCaption>(player.CameraController.Camera, _noticeFont, _noticeInk,
                        _noticeShadow, _priceOffsetY, _priceHoldSeconds, _priceFadeSeconds);
                    ContributorNotice.Create<ControlPromptCaption>(player.CameraController.Camera, _noticeFont, _noticeInk,
                        _noticeShadow, _promptOffsetY, _promptHoldSeconds, _promptFadeSeconds);
                    ContributorNotice.Create<HeldItemHintCaption>(player.CameraController.Camera, _noticeFont, _noticeInk,
                        _noticeShadow, 0f, _promptHoldSeconds, _promptFadeSeconds);
                    ContributorNotice.Create<HatHintCaption>(player.CameraController.Camera, _noticeFont, _noticeInk,
                        _noticeShadow, 0f, _promptHoldSeconds, _promptFadeSeconds);
                    ContributorNotice.Create<ScrollHintCaption>(player.CameraController.Camera, _noticeFont, _noticeInk,
                        _noticeShadow, 0f, _promptHoldSeconds, _promptFadeSeconds);
                    ContributorNotice.Create<PrinterHintCaption>(player.CameraController.Camera, _noticeFont, PrinterHintCaption.Ink,
                        _noticeShadow, 0f, PrinterHintCaption.HoldSeconds, _promptFadeSeconds);
                    ContributorNotice.Create<MoneyBalanceCaption>(player.CameraController.Camera, _noticeFont, _noticeInk,
                        _noticeShadow, 0f, _promptHoldSeconds, _promptFadeSeconds);
                    ContributorNotice.Create<MenuKeyHintCaption>(player.CameraController.Camera, _noticeFont, PrinterHintCaption.Ink,
                        _noticeShadow, 0f, MenuKeyHintCaption.HoldSeconds, _promptFadeSeconds);
                    MonsterSightingEvent.Create(player, _noticeFont, _noticeShadow);
                    DayBanner.Create(player.CameraController.Camera, _noticeFont, _noticeShadow);
                    SeedBanner.Create(player.CameraController.Camera, _noticeFont, _noticeShadow);
                    DevourAlert.Create(player.CameraController.Camera, _noticeFont, _noticeShadow);
                }
                else
                    Debug.LogWarning($"[{nameof(PlayerInteractor)}] No notice font: run IRON MAW/Paper/Add Intro Manual To Player.", this);
            }
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            if (!IsOwner || !IsLocalPlayer) return;

            Input.OnPlayerInteract -= HandleInteractInput;
            Input.OnPlayerInteractReleased -= HandleInteractReleased;
            Input.OnPlayerCancel -= HandleCancelInput;
            Input.OnPlayerUseItem -= HandlePointerPrimary;
            Input.OnPlayerAltUseItem -= HandlePointerSecondary;
            Input.OnPlayerAltUseItemReleased -= HandlePointerSecondaryReleased;

            CancelHold();
            CancelPointerHold();
            if (_holdIndicator != null) Destroy(_holdIndicator.gameObject);
        }

        private void Update()
        {
            TickPointerHold();
            if (_holdTarget == null) return;

            PredictedInteraction current = _predictor.Current;
            if (!ReferenceEquals(current.Interactable, _holdTarget) || !_holdTarget.CanInteract)
            {
                CancelHold();
                return;
            }

            // Shared work (blockage): the ring shows the replicated progress; the target ends the hold itself.
            if (_holdTargetHold is ISharedProgressHold shared)
            {
                _holdIndicator?.SetProgress(Mathf.Clamp01(shared.SharedProgress01));
                return;
            }

            _holdElapsed += Time.deltaTime;
            if (_holdElapsed < _holdDuration)
            {
                // A tap-or-hold target shows the ring only once the press can no longer be a tap.
                bool ringVisible = _holdTarget is not ITapOrHoldInteractable || _holdElapsed >= _tapWindowSeconds;
                _holdIndicator?.SetProgress(ringVisible ? _holdElapsed / _holdDuration : -1f);
                return;
            }

            IInteractable target = _holdTarget;
            ClearHold();
            target.Interact();
        }

        // ─── Mouse buttons on a pointer target (Route Advisory board) ─────────────

        private void HandlePointerPrimary()
        {
            if (_predictor == null || PointerCapture.ReadingOpen) return; // the reading view closes itself
            if (_predictor.Current.Interactable is IPointerInteractable { TakesPointer: true } target) target.PointerPrimary();
        }

        private void HandlePointerSecondary()
        {
            if (_predictor == null || PointerCapture.ReadingOpen || _holdTarget != null) return;
            if (_predictor.Current.Interactable is not IPointerInteractable { TakesPointer: true } target) return;
            float seconds = target.PointerSecondaryHoldSeconds;
            if (seconds <= 0f) return;
            _pointerHold = target;
            _pointerElapsed = 0f;
            _pointerDuration = seconds;
            _holdIndicator?.SetColor(null);
            _holdIndicator?.SetProgress(0f);
        }

        private void HandlePointerSecondaryReleased() => CancelPointerHold();

        private void TickPointerHold()
        {
            if (_pointerHold == null) return;
            if (!ReferenceEquals(_predictor.Current.Interactable, _pointerHold) || !_pointerHold.TakesPointer || PointerCapture.ReadingOpen)
            {
                CancelPointerHold();
                return;
            }
            _pointerElapsed += Time.deltaTime;
            if (_pointerElapsed < _pointerDuration)
            {
                _holdIndicator?.SetProgress(_pointerElapsed / _pointerDuration);
                return;
            }
            IPointerInteractable done = _pointerHold;
            CancelPointerHold();
            done.PointerSecondaryCompleted();
        }

        private void CancelPointerHold()
        {
            if (_pointerHold == null) return;
            _pointerHold = null;
            if (_holdTarget == null) _holdIndicator?.SetProgress(-1f);
        }

        private void HandleInteractInput()
        {
            // Operating a device: E only lets go of it.
            if (_stationOperator != null && _stationOperator.IsOperating)
            {
                CancelHold();
                _stationOperator.Owner_Exit();
                return;
            }

            PredictedInteraction target = _predictor.Current;

            if (target.Interactable != null)
            {
                if (!Owner_PassesGhostCooldown(target.Interactable)) return;

                if (target.Interactable is IHoldInteractable hold && hold.HoldSeconds > 0f)
                {
                    CancelHold();
                    _holdTarget = target.Interactable;
                    _holdTargetHold = hold;
                    _holdDuration = hold.HoldSeconds;
                    _holdElapsed = 0f;
                    _holdIndicator?.SetColor(null);
                    _holdIndicator?.SetProgress(hold is ISharedProgressHold shared ? Mathf.Clamp01(shared.SharedProgress01) : 0f);
                    hold.HoldStarted();
                    return;
                }

                if (_debugLog) Debug.Log($"[PlayerInteractor] → Interact() on {(target.Interactable as UnityEngine.Object)?.name ?? target.Interactable.GetType().Name}");
                target.Interactable.Interact();
                return;
            }

            if (target.Draggable != null && _draggableController != null)
            {
                if (_debugLog) Debug.Log($"[PlayerInteractor] → BeginDrag() on {(target.Draggable as UnityEngine.Object)?.name}");
                _draggableController.BeginDragOn(target.Draggable);
                return;
            }

            if (_debugLog) Debug.Log("[PlayerInteractor] → No target — firing OnInteractNoTarget");
            OnInteractNoTarget?.Invoke();
        }

        /// <summary>
        /// A ghost's horn or printer press spends its own long cooldown first (warning shown when it isn't ready). A target
        /// that would refuse the press anyway (busy printer) costs nothing.
        /// </summary>
        private bool Owner_PassesGhostCooldown(IInteractable target)
        {
            PlayerGhost ghost = PlayerComponentsContainer.Of(this).Ghost;
            if (ghost == null || !ghost.IsGhost || target is not IGhostInteractable ghostTarget) return true;
            if (ghostTarget.GhostAction == GhostAction.None) return true;
            if (target is IBlockableInteractable { IsActionBlocked: true }) return false;
            return ghost.Owner_TryBeginCooldown(ghostTarget.GhostAction);
        }

        private void HandleInteractReleased()
        {
            if (_holdTarget is ITapOrHoldInteractable tapTarget && _holdElapsed < _tapWindowSeconds
                && ReferenceEquals(_predictor.Current.Interactable, _holdTarget) && _holdTarget.CanInteract)
            {
                CancelHold();
                if (_debugLog) Debug.Log($"[PlayerInteractor] → Tap() on {(tapTarget as UnityEngine.Object)?.name ?? tapTarget.GetType().Name}");
                tapTarget.Tap();
                return;
            }
            CancelHold();
        }

        /// <summary>
        /// Drives the same crosshair ring for a hold that isn't an E press (an item's hold-to-use action).
        /// progress01 &lt; 0 hides it. Ignored while an E hold owns the ring.
        /// </summary>
        public void ShowExternalHoldProgress(float progress01, Color? color = null)
        {
            if (_holdTarget != null || _holdIndicator == null) return;
            bool show = progress01 >= 0f;
            if (!show && !_externalProgressShown) return;
            _externalProgressShown = show;
            _holdIndicator.SetColor(show ? color : null);
            _holdIndicator.SetProgress(progress01);
        }

        private void CancelHold()
        {
            IHoldInteractable hold = _holdTargetHold;
            ClearHold();
            hold?.HoldCanceled();
        }

        private void ClearHold()
        {
            _holdTarget = null;
            _holdTargetHold = null;
            _holdIndicator?.SetProgress(-1f);
        }

        private void HandleCancelInput()
        {
            CancelHold();
            if (_stationOperator != null && _stationOperator.IsOperating) _stationOperator.Owner_Exit();
            OnCancelPressed?.Invoke();
        }
    }
}