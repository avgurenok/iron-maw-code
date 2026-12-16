using Avgurenok.API;
using System;
using TMPro;
using UnityEngine;

namespace Avgurenok.UI
{
    public class TerminalManager : ITerminalManager, IInitializable, IDisposable
    {
        public string WorkingDirectory => Prompt;

        bool IInitializable.IsInitialized => _isInitialized;
        public string Prompt
        {
            get => _UIController.PromptText;
            set => _UIController.PromptText = Guard.NotNullAssign(value);
        }

        public ICommandLibrary CommandLibrary
        {
            get => _commandLibrary;
            set => Guard.SafeFieldAssigning(ref _commandLibrary, value);
        }
        public ITerminalTextPrinter Printer
        {
            get => _printer;
            set => Guard.SafeFieldAssigning(ref _printer, value);
        }
        public ITerminalUIFeedbacker UIController
        {
            get => _UIController;
            set => Guard.SafeFieldAssigning(ref _UIController, value);
        }
        public ITerminalHistory History
        {
            get => _history;
            set => Guard.SafeFieldAssigning(ref _history, value);
        }
        public ICommandRunner CommandRunner
        {
            get => _commandRunner;
            set => Guard.SafeFieldAssigning(ref _commandRunner, value);
        }
        public ITerminalMainInputHandler InputHandler
        {
            get => _inputHandler;
            // DO NOT FORGET TO DISPOSE PREVIOUS HANDLER AND INITIALIZE NEW ONE
            set
            {
                ((IDisposable)this).Dispose();
                Guard.SafeFieldAssigning(ref _inputHandler, value);
                ((IInitializable)this).Initialize();
            }
        }
        /// <summary>Optional: whoever opens panels for OverlayInstruction results. Null = overlays are ignored.</summary>
        public ITerminalUIHost UIHost
        {
            get => _uiHost;
            set => _uiHost = value;
        }

        private ICommandLibrary _commandLibrary;
        private ITerminalTextPrinter _printer;
        private ITerminalUIFeedbacker _UIController;
        private ITerminalHistory _history;
        private ICommandRunner _commandRunner;
        private ITerminalMainInputHandler _inputHandler;
        private ITerminalUIHost _uiHost;

        private bool _isInitialized = false;

        public TerminalManager(ICommandLibrary commandLibrary,
                               ITerminalUIFeedbacker terminalUI,
                               ITerminalHistory history,
                               ITerminalTextPrinter printingAnimator,
                               ICommandRunner commandRunner,
                               ITerminalMainInputHandler inputHandler,
                               ITerminalUIHost uiHost)
        {
            CommandLibrary = commandLibrary;
            UIController = terminalUI;
            History = history;
            Printer = printingAnimator;
            CommandRunner = commandRunner;
            InputHandler = inputHandler;
            UIHost = uiHost;
        }

        void IInitializable.Initialize()
        {
            if (_isInitialized)
            {
                Debug.LogWarning("TerminalManager is already initialized.");
                return;
            }

            _inputHandler.BeforeInputFieldHandled += () =>
            {
                if (_history.History.childCount > 0)
                    _UIController.InstantiateInvisible(Text.Indent.ToString());
            };
            _isInitialized = true;
        }

        void IDisposable.Dispose()
        {
            if (_inputHandler != null)
                _inputHandler.BeforeInputFieldHandled -= () => _UIController.InstantiateInvisible();
            _isInitialized = false;
        }

        public TMP_Text InstantiateInvisible(string name = null) => _UIController.InstantiateInvisible(name);

        public TMP_Text InstantiateBlankLine(string name = null) => _UIController.InstantiateBlankLine(name);

        public void Print(string text, string name = null, bool isError = false)
        {
            var target = InstantiateBlankLine(name);
            _printer.Print(target, text, isError);
        }

        public Coroutine TypingPrint(string text, Action callback = null, string name = null, bool isError = false)
        {
            var target = InstantiateBlankLine(name);
            return _printer.PrintTyped(target, text, isError, callback);
        }

        public IProgressBar PrintProgressBar(float? duration = null, ProgressBarConfigSO config = null,
            float targetProgress = 1, bool isError = false, string name = null, Action callback = null)
        {
            var target = InstantiateBlankLine(name);
            return _printer.PrintProgressBar(target, duration, config, targetProgress, isError, callback);
        }

        public void PrintEcho(string text, string name = null, bool isError = false)
        {
            var target = InstantiateBlankLine(name);
            _printer.PrintEcho(target, text, isError);
        }

        public void RunCommand(CommandSO command, Action<CommandResult> callback = null) => _commandRunner.Run(command, callback);

        public void Clear() => _history.Clear();

        public void EnableInput() => _UIController.EnableInput();

        public void DisableInput() => _UIController.DisableInput();

        public void HideInput() => _UIController.HideInput();

        public void ShowInput() => _UIController.ShowInput();

        public void HandleOverlayInstruction(OverlayInstruction overlay)
        {
            _uiHost?.HandleOverlayInstruction(overlay);
        }

        public void StopTyping() => _printer.StopTyping();

        public void StopCommands() => _commandRunner.StopCommands();

        public bool IsCapturingLine => _inputHandler != null && _inputHandler.IsCapturingLine;

        public void BeginLineCapture(Action<string> onLine) => _inputHandler?.BeginLineCapture(onLine);

        public void EndLineCapture() => _inputHandler?.EndLineCapture();
    }
}