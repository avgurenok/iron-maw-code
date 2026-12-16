using System;

namespace Avgurenok.API
{
    public sealed class DisposableAction : IDisposable
    {
        private Action _dispose;
        private bool _disposed;

        public DisposableAction(Action dispose)
        {
            _dispose = dispose ?? throw new ArgumentNullException(nameof(dispose));
        }

        public void Dispose()   
        {
            if (_disposed) return;
            _disposed = true;

            _dispose.Invoke();
            _dispose = null;
        }
    }
}