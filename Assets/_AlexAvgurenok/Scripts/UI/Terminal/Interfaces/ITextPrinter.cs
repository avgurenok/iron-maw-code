using System;
using TMPro;
using UnityEngine;

namespace Avgurenok.API
{
    public interface ITextPrinter
    {
        void Print(TMP_Text target, string text);
        Coroutine PrintTyped(TMP_Text target, string text, Action callback = null);
        void StopTyping();
    }
}