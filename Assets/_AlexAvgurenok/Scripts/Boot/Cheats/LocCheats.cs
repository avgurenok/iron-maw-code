using System.Linq;
using Avgurenok.Gameplay;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>Language switch and translation table checks. Local only, no host needed.</summary>
    public class LocCheats : CheatModule
    {
        public override string Title => "Loc";

        public override string Status() => $"language={Loc.Current} missing={Loc.Missing.Count}";

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "en", "", "switch to English", _ => { Loc.SetLanguage(GameLanguage.English); return "English"; });
            Command(console, "ru", "", "switch to Russian", _ => { Loc.SetLanguage(GameLanguage.Russian); return "Russian"; });
            Command(console, "detect", "", "what first-run detection would pick, and why", _ =>
            {
                GameLanguage guess = LanguageDetector.Detect(out string source);
                return $"{guess} ({source})";
            });
            Command(console, "reload", "", "re-read the translation tables", _ => { Loc.Reload(); return "reloaded"; });
            Command(console, "missing", "", "keys shown untranslated since start or reload", _ =>
                Loc.Missing.Count == 0 ? "none" : $"{Loc.Missing.Count}:\n" + string.Join("\n", Loc.Missing.OrderBy(k => k)));
        }
    }
}
