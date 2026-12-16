using Avgurenok.API;

namespace Avgurenok.UI
{
    public record TerminalConfig
    (
        TerminalUIStorage UIStorage,
        TextConfig TextConfig,
        TypingConfig TypingConfig,
        UIConfig UIConfig,
        CorruptionConfig CorruptionConfig,
        ProgressBarConfigSO ProgressBarConfig,
        ICommandLibrary CommandLibrary,
        // Null when the terminal has no panels to open (LOBBY/SETTINGS commands then do nothing).
        ITerminalUIHost UIHost
    );
}
