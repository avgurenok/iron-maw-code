using System;

namespace Avgurenok.API
{
    public interface ISettingsUIElement
    {
        bool IsInitialized { get; }
        void Initialize();
        void SetValueFromSettings(SettingsData settings);
        void WriteValueToSettings(ref SettingsData settings);
    }

    // An element the player can change. The host listens to rebuild the draft.
    public interface ISettingsUIInteractive
    {
        event Action OnUserChanged;
    }

    // An element whose availability depends on OTHER settings (VSync -> MaxFPS, Borderless -> Resolution).
    public interface ISettingsUIDependent
    {
        void ApplyDependencies(in SettingsData draft);
    }
}