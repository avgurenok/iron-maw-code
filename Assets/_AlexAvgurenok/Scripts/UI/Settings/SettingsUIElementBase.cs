using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.UI
{
    public abstract class SettingsUIElementBase : MonoBehaviour, ISettingsUIElement, ISettingsUIInteractive
    {
        public bool IsInitialized { get; private set; }
        public event Action OnUserChanged;

        // Suppresses OnUserChanged while values are set by code rather than the player.
        private bool _isWriting;

        public void Initialize()
        {
            if (IsInitialized) return;
            IsInitialized = true;
            OnInitialize();
        }

        public void SetValueFromSettings(SettingsData settings)
        {
            Initialize();
            _isWriting = true;
            OnSetValue(settings);
            _isWriting = false;
        }

        public void WriteValueToSettings(ref SettingsData settings)
        {
            Initialize();
            OnWriteValue(ref settings);
        }

        protected void RaiseUserChanged()
        {
            if (_isWriting) return;
            OnUserChanged?.Invoke();
        }

        protected abstract void OnInitialize();
        protected abstract void OnSetValue(SettingsData settings);
        protected abstract void OnWriteValue(ref SettingsData settings);
    }
}