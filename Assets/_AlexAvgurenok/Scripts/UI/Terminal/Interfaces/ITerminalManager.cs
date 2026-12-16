using System;
using TMPro;
using UnityEngine;

namespace Avgurenok.API
{
    public interface ITerminalManager
    {
        string WorkingDirectory { get; }
        string Prompt { get; }
        ITerminalUIFeedbacker UIController { get; }
        ITerminalTextPrinter Printer { get; }
        ICommandLibrary CommandLibrary { get; }
        void Print(string text, string name = null, bool isError = false);
        void PrintEcho(string text, string name = null, bool isError = false);
        IProgressBar PrintProgressBar(float? duration = null, ProgressBarConfigSO config = null,
            float targetProgress = 1, bool isError = false, string name = null, Action callback = null);
        Coroutine TypingPrint(string text, Action callback = null, string name = null, bool isError = false);
        TMP_Text InstantiateBlankLine(string name = null);
        TMP_Text InstantiateInvisible(string name = null);
        void RunCommand(CommandSO command, Action<CommandResult> callback = null);
        void StopTyping();
        void StopCommands();
        void Clear();
        void EnableInput();
        void DisableInput();
        void HideInput();
        void ShowInput();
        void HandleOverlayInstruction(OverlayInstruction overlay);

        /// <summary>
        /// A running command is waiting for a raw line instead of a command. While a capture
        /// is armed the input handler stops parsing submissions as commands and hands the
        /// typed text straight to <paramref name="onLine"/> — this is how SIGN reads a name
        /// without every nickname being treated as an unrecognized command. ✍️
        /// Always pair with <see cref="EndLineCapture"/>, including on cancellation.
        /// </summary>
        void BeginLineCapture(Action<string> onLine);
        void EndLineCapture();
        bool IsCapturingLine { get; }

    }
}