using System;

namespace Avgurenok.API
{
    public interface IUIInputHandler : IDisposable, IInitializable
    {
        void SubscribeToInputSystem();
        void UnsubscribeFromInputSystem();
        void HandleNavigate();
        void HandleSubmit();
        void HandleCancel();
        void HandleClick();
    }
}