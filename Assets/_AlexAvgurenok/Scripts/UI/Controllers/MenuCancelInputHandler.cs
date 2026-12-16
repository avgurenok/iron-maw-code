using Avgurenok.API;
using System;

namespace Avgurenok.UI
{
    /// <summary>Esc (UI action map Cancel) for a PaperMenu; the menu decides what back means.</summary>
    public sealed class MenuCancelInputHandler : IUIInputHandler
    {
        public event Action OnCancel;
        public bool IsInitialized { get; private set; }

        public void Initialize() => IsInitialized = true;
        public void SubscribeToInputSystem() { }
        public void UnsubscribeFromInputSystem() { }
        public void HandleNavigate() { }
        public void HandleSubmit() { }
        public void HandleCancel() => OnCancel?.Invoke();
        public void HandleClick() { }
        public void Dispose() => OnCancel = null;
    }
}
