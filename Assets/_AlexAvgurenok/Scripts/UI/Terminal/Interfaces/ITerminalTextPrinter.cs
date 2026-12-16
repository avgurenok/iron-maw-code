using System;
using TMPro;
using UnityEngine;

namespace Avgurenok.API
{
    public interface ITerminalTextPrinter : ITextPrinter
    {
        void Print(TMP_Text target, string text, bool isError, bool corruptingEnabled = false);
        Coroutine PrintTyped(TMP_Text target, string text, bool isError, Action callback = null);
        IProgressBar PrintProgressBar(
            TMP_Text target,
            float? duration = null,
            ProgressBarConfigSO config = null,
            float targetProgress = 1,
            bool isError = false,
            Action callback = null);
        void PrintEcho(TMP_Text target, string text, bool isError);
    }
}