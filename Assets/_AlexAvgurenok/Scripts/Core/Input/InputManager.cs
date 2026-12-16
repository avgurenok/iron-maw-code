using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace Avgurenok.Core
{
    /// <summary>
    /// Global manager of all player input.
    /// The only class that creates and stores private PlayerInputActions.
    /// Creates public input events from the Player Action Map.
    /// Input response for the UI Map is handled through the Input Stack pattern.
    /// </summary>
    [DefaultExecutionOrder(-500)]
    internal class InputManager : MonoBehaviour, IInputReadService, IInputWriteService, IInputSimulationService
    {
        [NoAutoStaticsCleanup]
        private static WaitForSeconds _waitForSeconds10 = new WaitForSeconds(10);

        public float MinMouseSensitivity => _minMouseSensitivity;
        public float MaxMouseSensitivity => _maxMouseSensitivity;
        public float MouseSensitivity => _mouseSensitivity;
        // PLAYER VALUES
        public Vector2 PlayerMoveValue => _simMove ?? _deviceMove;
        public Vector2 PlayerLookValue => _simLookFrame == Time.frameCount ? _simLook : _rawLookInput * _mouseSensitivity;
        public bool IsPlayerRunning => _simRunning ?? _deviceRunning;

        // SIMULATION (IInputSimulationService)
        public bool IsSimulating => _simMove.HasValue || _simRunning.HasValue || _simLookFrame == Time.frameCount;

        // UI VALUES
        public Vector2 UINavigateValue { get; private set; }
        public PointerEventData PointerEventData => GetPointerEventData();

        // PLAYER EVENTS
        public event Action OnPlayerJump;
        public event Action OnPlayerCrouch;
        public event Action OnPlayerInteract;
        public event Action OnPlayerInteractReleased;
        public event Action OnPlayerUseItem;
        public event Action OnPlayerUseItemReleased;
        public event Action OnPlayerAltUseItem;
        public event Action OnPlayerAltUseItemReleased;
        public event Action OnPlayerDropItem;
        public event Action OnPlayerCancel;
        public event Action OnPlayerToggleVoiceMute;
        public event Action OnPlayerSwitchItemForward;
        public event Action OnPlayerSwitchItemBack;
        public event Action OnPlayerToggleWearHat;
        public event Action OnPlayerGhostTeleport;
        public event Action OnPlayerGhostNote;
        public event Action OnPlayerGhostSpectate;

        // UI EVENTS
        private event Action OnUICancel;
        private event Action OnUINavigate;
        private event Action OnUISubmit;
        private event Action OnUIClick;
        public event Action OnUIAnyKey;
        public event Action OnUIToggleVoiceMute;

        private readonly Stack<IUIInputHandler> _uiInputStack = new();

        private Vector2 _rawLookInput;
        private Vector2 _deviceMove;
        private bool _deviceRunning;
        private Vector2? _simMove;
        private bool? _simRunning;
        private Vector2 _simLook;
        private int _simLookFrame = -1;
        private float _mouseSensitivity = 1f;

        [SerializeField] private float _minMouseSensitivity = 0.001f;
        [SerializeField] private float _maxMouseSensitivity = 20f;
        [SerializeField, RequiredValue] private EventSystem _eventSystem;

        private PlayerInputActions _actions;
        [SerializeField, ReadOnly] private bool _UIMapEnabled;
        [SerializeField, ReadOnly] private bool _playerMapEnabled;
        [SerializeField, ReadOnly] private bool _isBlocked;

        private InputAction PlayerJump => _actions.Player.Jump;
        private InputAction PlayerCrouch => _actions.Player.Crouch;
        private InputAction PlayerInteract => _actions.Player.Interact;
        private InputAction PlayerUseItem => _actions.Player.UseItem;
        private InputAction PlayerAltUseItem => _actions.Player.AltUseItem;
        private InputAction PlayerDropItem => _actions.Player.DropItem;
        private InputAction PlayerCancel => _actions.Player.Cancel;
        private InputAction PlayerLook => _actions.Player.Look;
        private InputAction PlayerMove => _actions.Player.Move;
        private InputAction PlayerRun => _actions.Player.Run;
        private InputAction PlayerToggleVoiceMute => _actions.Player.ToggleVoiceMute;
        private InputAction PlayerSwitchItemForward => _actions.Player.SwitchItemForward;
        private InputAction PlayerSwitchItemBack => _actions.Player.SwitchItemBack;
        private InputAction PlayerToggleWearHat => _actions.Player.ToggleWearHat;
        private InputAction PlayerGhostTeleport => _actions.Player.GhostTeleport;
        private InputAction PlayerGhostNote => _actions.Player.GhostNote;
        private InputAction PlayerGhostSpectate => _actions.Player.GhostSpectate;


        private InputAction UICancel => _actions.UI.Cancel;
        private InputAction UISubmit => _actions.UI.Submit;
        private InputAction UINavigate => _actions.UI.Navigate;
        private InputAction UIClick => _actions.UI.Click;
        private InputAction UIToggleVoiceMute => _actions.UI.ToggleVoiceMute;
        private InputAction UIAnyKey => _actions.UI.AnyKey;

        // SERVICE LOCATOR
        private IGameStateReadService GameStateQuery => _lazyGameStateQuery.Value;
        private readonly Lazy<IGameStateReadService> _lazyGameStateQuery = new(() => ServiceLocator.Resolve<IGameStateReadService>());

        private ICustomCursorService CustomCursor => _lazyCustomCursor.Value;
        private readonly Lazy<ICustomCursorService> _lazyCustomCursor = new(() => ServiceLocator.Resolve<ICustomCursorService>());

        private void Awake()
        {
            _actions = new PlayerInputActions();
            _actions.Enable();

            BindInputEventsAndValues();
            SetupUIInputStack();

            _actions.UI.Disable();
            _actions.Player.Disable();
        }

        private void FixedUpdate() => FillActionMapFields();

        // Scroll switches items with a lockout: a trackpad streams many tiny deltas plus momentum per swipe,
        // which as button bindings either cycled the whole belt or never crossed the press point.
        private const float ScrollQuietToRearm = 0.15f;
        private const float ScrollRepeatWhileHeld = 0.45f;
        private float _scrollLastDeltaTime = -1f;
        private float _scrollLastFireTime = -1f;

        private void Update()
        {
            if (!_actions.Player.enabled) return;
            var mouse = Mouse.current;
            if (mouse == null) return;
            float y = mouse.scroll.ReadValue().y;
            if (Mathf.Approximately(y, 0f)) return;

            float now = Time.unscaledTime;
            bool rearmed = now - _scrollLastDeltaTime >= ScrollQuietToRearm;
            bool repeat = now - _scrollLastFireTime >= ScrollRepeatWhileHeld;
            _scrollLastDeltaTime = now;
            if (!rearmed && !repeat) return;

            _scrollLastFireTime = now;
            if (y < 0f) OnPlayerSwitchItemForward?.Invoke();
            else OnPlayerSwitchItemBack?.Invoke();
        }

        private void OnEnable() => GameStateQuery.OnGameStateChanged += HandleGameStateChanged;

        private void OnDisable() => GameStateQuery.OnGameStateChanged -= HandleGameStateChanged;

        public void SetActionMapToPlayer()
        {
            _isBlocked = false;

            _actions.UI.Disable();
            _actions.Player.Enable();

            Cursor.visible = false;
            Cursor.lockState = CursorLockMode.Locked;
            CustomCursor.Hide();
        }

        public void SetActionMapToUI()
        {
            _isBlocked = false;

            _actions.Player.Disable();
            _actions.UI.Enable();

            // 🖱️ Hardware cursor stays hidden (CustomCursorManager owns that invariant) —
            // "cursor visible" in UI mode means the CUSTOM cursor image, not Cursor.visible.
            Cursor.visible = false;
            Cursor.lockState = CursorLockMode.None;
            CustomCursor.Show();
        }

        /// <summary>
        /// A third state not covered by HandleGameStateChanged: the window between the Game scene starting to load and
        /// GameState actually becoming Playing (it stays MainMenu during the intro fade). Neither map may be active then:
        /// no UI is ready for UI events, and Player Cancel would make EnterPauseMenu() fail and desync UI/Input from GameState.
        /// Unlike SetActionMapToUI(), the cursor stays hidden and locked. While _isBlocked, game state changes don't override
        /// this; only an explicit SetActionMapToPlayer()/SetActionMapToUI() from GameStartFlowCoordinator ends it.
        /// </summary>
        public void SetActionMapToBlocked()
        {
            _isBlocked = true;

            _actions.Player.Disable();
            _actions.UI.Disable();

            Cursor.visible = false;
            Cursor.lockState = CursorLockMode.Locked;
            CustomCursor.Hide();
        }

        public void SetMouseSensitivity(float value) => _mouseSensitivity = Mathf.Clamp(value, _minMouseSensitivity, _maxMouseSensitivity);

        private void HandleGameStateChanged(GameState state)
        {
            if (_isBlocked) return;

            if (state == GameState.Playing) SetActionMapToPlayer();
            else SetActionMapToUI();
        }

        private PointerEventData GetPointerEventData()
        {
            PointerEventData pointerData = new(_eventSystem)
            {
                position = Mouse.current.position.ReadValue()
            };
            return pointerData;
        }

        #region === UI INPUT HANDLER STACK ===
        public void PushUIHandler(IUIInputHandler handler)
        {
            if (!_uiInputStack.Contains(handler)) _uiInputStack.Push(handler);
        }

        public void PopUIHandler(IUIInputHandler handler)
        {
            if (_uiInputStack.Count > 0 && _uiInputStack.Peek() == handler) _uiInputStack.Pop();
        }

        private void SetupUIInputStack()
        {
            OnUICancel += () => InvokeTopUIHandler(h => h.HandleCancel());
            OnUINavigate += () => InvokeTopUIHandler(h => h.HandleNavigate());
            OnUISubmit += () => InvokeTopUIHandler(h => h.HandleSubmit());
            OnUIClick += () => InvokeTopUIHandler(h => h.HandleClick());
        }

        private void InvokeTopUIHandler(Action<IUIInputHandler> handlerAction)
        {
            if (_uiInputStack.Count == 0) return;
            handlerAction?.Invoke(_uiInputStack.Peek());
        }
        #endregion

        #region === BINDINGS ===
        private void BindInputEventsAndValues()
        {
            BindUIValues();
            BindPlayerValues();

            BindUIEvents();
            BindPlayerEvents();
        }

        private void BindPlayerValues()
        {
            PlayerMove.performed += ctx => _deviceMove = ctx.ReadValue<Vector2>();
            PlayerMove.canceled += _ => _deviceMove = Vector2.zero;

            PlayerLook.performed += ctx => _rawLookInput = ctx.ReadValue<Vector2>();
            PlayerLook.canceled += _ => _rawLookInput = Vector2.zero;

            PlayerRun.performed += ctx => _deviceRunning = ctx.ReadValueAsButton();
            PlayerRun.canceled += _ => _deviceRunning = false;
        }

        private void BindUIValues()
        {
            UINavigate.performed += ctx => UINavigateValue = ctx.ReadValue<Vector2>();
            UINavigate.canceled += _ => UINavigateValue = Vector2.zero;
        }

        private void BindPlayerEvents()
        {
            PlayerJump.performed += ctx => OnPlayerJump?.Invoke();
            PlayerCrouch.performed += ctx => OnPlayerCrouch?.Invoke();
            PlayerInteract.performed += ctx => OnPlayerInteract?.Invoke();
            PlayerInteract.canceled += ctx => OnPlayerInteractReleased?.Invoke();
            PlayerUseItem.performed += ctx => OnPlayerUseItem?.Invoke();
            PlayerUseItem.canceled += ctx => OnPlayerUseItemReleased?.Invoke();
            PlayerAltUseItem.performed += ctx => OnPlayerAltUseItem?.Invoke();
            PlayerAltUseItem.canceled += ctx => OnPlayerAltUseItemReleased?.Invoke();
            PlayerDropItem.performed += ctx => OnPlayerDropItem?.Invoke();
            PlayerCancel.performed += ctx => OnPlayerCancel?.Invoke();
            PlayerToggleVoiceMute.performed += ctx => OnPlayerToggleVoiceMute?.Invoke();
            PlayerSwitchItemForward.performed += ctx => OnPlayerSwitchItemForward?.Invoke();
            PlayerSwitchItemBack.performed += ctx => OnPlayerSwitchItemBack?.Invoke();
            PlayerToggleWearHat.performed += ctx => OnPlayerToggleWearHat?.Invoke();
            PlayerGhostTeleport.performed += ctx => OnPlayerGhostTeleport?.Invoke();
            PlayerGhostNote.performed += ctx => OnPlayerGhostNote?.Invoke();
            PlayerGhostSpectate.performed += ctx => OnPlayerGhostSpectate?.Invoke();
        }

        private void BindUIEvents()
        {
            UISubmit.performed += ctx => OnUISubmit?.Invoke();
            UIAnyKey.performed += ctx => OnUIAnyKey?.Invoke();
            UICancel.performed += ctx => OnUICancel?.Invoke();
            UINavigate.performed += ctx => OnUINavigate?.Invoke();
            UIClick.performed += ctx => OnUIClick?.Invoke();
            UIToggleVoiceMute.performed += ctx => OnUIToggleVoiceMute?.Invoke();
        }
        #endregion

        #region === SIMULATION ===
        public void SetMove(Vector2? move) => _simMove = move.HasValue ? Vector2.ClampMagnitude(move.Value, 1f) : null;

        public void SetRunning(bool? running) => _simRunning = running;

        public void SetFrameLook(Vector2 degrees)
        {
            _simLook = degrees;
            _simLookFrame = Time.frameCount;
        }

        public void Press(SimulatedButton button)
        {
            if (!_actions.Player.enabled) return;
            switch (button)
            {
                case SimulatedButton.Jump: OnPlayerJump?.Invoke(); break;
                case SimulatedButton.Crouch: OnPlayerCrouch?.Invoke(); break;
                case SimulatedButton.Interact: OnPlayerInteract?.Invoke(); break;
                case SimulatedButton.UseItem: OnPlayerUseItem?.Invoke(); break;
                case SimulatedButton.AltUseItem: OnPlayerAltUseItem?.Invoke(); break;
                case SimulatedButton.DropItem: OnPlayerDropItem?.Invoke(); break;
                case SimulatedButton.SwitchItemForward: OnPlayerSwitchItemForward?.Invoke(); break;
                case SimulatedButton.SwitchItemBack: OnPlayerSwitchItemBack?.Invoke(); break;
                case SimulatedButton.ToggleWearHat: OnPlayerToggleWearHat?.Invoke(); break;
                case SimulatedButton.Cancel: OnPlayerCancel?.Invoke(); break;
                case SimulatedButton.GhostTeleport: OnPlayerGhostTeleport?.Invoke(); break;
                case SimulatedButton.GhostNote: OnPlayerGhostNote?.Invoke(); break;
                case SimulatedButton.GhostSpectate: OnPlayerGhostSpectate?.Invoke(); break;
            }
        }

        public void Release(SimulatedButton button)
        {
            if (!_actions.Player.enabled) return;
            if (button == SimulatedButton.Interact) OnPlayerInteractReleased?.Invoke();
            else if (button == SimulatedButton.UseItem) OnPlayerUseItemReleased?.Invoke();
            else if (button == SimulatedButton.AltUseItem) OnPlayerAltUseItemReleased?.Invoke();
        }

        public void ResetSimulation()
        {
            _simMove = null;
            _simRunning = null;
            _simLookFrame = -1;
        }
        #endregion

        #region === DEBUGGING ===
        private void FillActionMapFields()
        {
            _UIMapEnabled = _actions.UI.enabled;
            _playerMapEnabled = _actions.Player.enabled;
        }

        private IEnumerator InputDebugging()
        {
            while (true)
            {
                InputDebug.DumpAsset(_actions.asset);
                yield return _waitForSeconds10;
            }
        }
        #endregion
    }
}