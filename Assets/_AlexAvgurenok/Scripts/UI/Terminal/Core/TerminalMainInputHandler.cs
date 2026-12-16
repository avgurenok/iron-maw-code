using Avgurenok.API;
using System;
using TMPro;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    public class TerminalMainInputHandler : ITerminalMainInputHandler, IInitializableByObject<ITerminalManager>
    {
        public event Action BeforeInputFieldHandled;

        bool IInitializableByObject<ITerminalManager>.IsInitialized => _managerIsInitialized;
        public bool IsInitialized { get; private set; } = false;

        public ITerminalManager TerminalManager
        {
            get => _terminalManager;
            set => Guard.SafeFieldAssigning(ref _terminalManager, value);
        }
        public TMP_InputField InputField
        {
            get => _inputField;
            set => Guard.SafeFieldAssigning(ref _inputField, value);
        }
        public PassiveScrollRect ScrollRect
        {
            get => _scrollRect;
            set => Guard.SafeFieldAssigning(ref _scrollRect, value);
        }
        public GraphicRaycaster Raycaster
        {
            get => _raycaster;
            set => Guard.SafeFieldAssigning(ref _raycaster, value);
        }
        public IInputReadService InputQuery
        {
            get => _inputQuery;
            set => Guard.SafeFieldAssigning(ref _inputQuery, value);
        }
        public IInputWriteService InputCommand
        {
            get => _inputCommand;
            set => Guard.SafeFieldAssigning(ref _inputCommand, value);
        }

        private readonly Lazy<IAudioWriteService> _audioWriteService =
            new Lazy<IAudioWriteService>(() => ServiceLocator.Resolve<IAudioWriteService>());

        private ITerminalManager _terminalManager;
        private TMP_InputField _inputField;
        private PassiveScrollRect _scrollRect;
        private GraphicRaycaster _raycaster;
        private IInputReadService _inputQuery;
        private IInputWriteService _inputCommand;

        private Action<string> _lineCapture;

        private bool _managerIsInitialized = false;

        public TerminalMainInputHandler(
            TMP_InputField inputField,
            PassiveScrollRect scrollRect,
            GraphicRaycaster raycaster,
            IInputReadService inputQuery,
            IInputWriteService inputCommand)
        {
            InputField = inputField;
            ScrollRect = scrollRect;
            Raycaster = raycaster;
            InputQuery = inputQuery;
            InputCommand = inputCommand;
        }

        public bool IsCapturingLine => _lineCapture != null;

        public void BeginLineCapture(Action<string> onLine)
        {
            _lineCapture = onLine;
        }

        public void EndLineCapture()
        {
            _lineCapture = null;
        }

        public void HandleInputField()
        {
            _audioWriteService.Value.PlayUISound(UISoundType.Beep2, 0.65f);
            if (_inputField == null || !_inputField.gameObject.activeSelf) return;

            string inputText = _inputField.text;

            if (string.IsNullOrWhiteSpace(inputText))
            {
                _terminalManager.EnableInput();
                return;
            }

            BeforeInputFieldHandled?.Invoke();

            _terminalManager.PrintEcho(inputText);

            _inputField.text = string.Empty;
            _terminalManager.EnableInput();

            // ✍️ A command is waiting for a raw line (SIGN reading a name). The text goes to it
            // verbatim and is NOT parsed — otherwise every nickname would come back as
            // "Unrecognized command", and RunCommand would cancel the command doing the asking.
            // Snapshot first: the callback is allowed to end or re-arm the capture from inside.
            if (_lineCapture != null)
            {
                var capture = _lineCapture;
                capture.Invoke(inputText.Trim());
                return;
            }

            string[] parts = inputText.Trim().Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string commandId = parts.Length > 0 ? parts[0] : string.Empty;

            if (!_terminalManager.CommandLibrary.TryGet(commandId, out CommandSO processedCommand))
            {
                _terminalManager.Print($"Unrecognized command: \"{commandId}\". \nType HELP for a list of commands.", null, true);
                return;
            }

            _terminalManager.RunCommand(processedCommand);
        }

        public void HandleNavigate()
        {

        }

        public void HandleSubmit() => HandleInputField();

        public void HandleCancel()
        {
            // ✍️ A modal read owns the line. Dropping focus here would leave the command that
            // asked for it waiting on input the player can no longer type — the register does
            // not take no for an answer, so cancel only puts the caret back.
            if (_lineCapture != null)
            {
                _terminalManager.EnableInput();
                return;
            }

            _terminalManager.DisableInput();
        }

        public void HandleChat()
        {

        }

        public void HandleClick()
        {
            if (OtherUtils.IsPointerOverMyUIObject(_scrollRect, _raycaster, _inputQuery))
                _terminalManager.EnableInput();
            else _terminalManager.DisableInput();
        }

        public void SubscribeToInputSystem() => InputCommand.PushUIHandler(this);
        public void UnsubscribeFromInputSystem() => InputCommand.PopUIHandler(this);

        public void Initialize()
        {
            if (IsInitialized)
            {
                UnityEngine.Debug.Log("TerminalInputHandler is already initialized.");
                return;
            }
            SubscribeToInputSystem();
            IsInitialized = true;
        }

        public void Dispose()
        {
            EndLineCapture();
            UnsubscribeFromInputSystem();
        }

        void IInitializableByObject<ITerminalManager>.Initialize(ITerminalManager manager)
        {
            Guard.SafeFieldAssigning(ref _terminalManager, manager);
            _managerIsInitialized = true;
        }
    }
}
