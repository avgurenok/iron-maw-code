using System;

namespace Avgurenok.API
{
    public interface ITerminalMainInputHandler : IUIInputHandler
    {
        event Action BeforeInputFieldHandled;
        void HandleInputField();

        /// <summary>
        /// Modal line read for a running command — see ITerminalManager.BeginLineCapture.
        /// While armed, submitted text is echoed as usual but never parsed as a command. ✍️
        /// </summary>
        void BeginLineCapture(Action<string> onLine);
        void EndLineCapture();
        bool IsCapturingLine { get; }
    }
}
