using System.Runtime.CompilerServices;

namespace Avgurenok.API
{
    public interface ISettingsWriteService : IService
    {
        void UploadSettings(in SettingsData settings);
        void SaveCurrentSettings();
        void ResetToDefaults();
        void LoadSettings();

        // Caller attributes compile to constants at the call site: they work under IL2CPP and show in the log
        // where a settings apply came from.
        void ApplyCurrentSettings(
            IInputWriteService input,
            IAudioWriteService audio,
            [CallerMemberName] string callerMember = "",
            [CallerFilePath] string callerFile = "",
            [CallerLineNumber] int callerLine = 0);
    }
}