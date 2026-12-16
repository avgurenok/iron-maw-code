using Avgurenok.Gameplay;
using UnityEngine;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>Weather (PSXWeather.Storm via VoidWeatherDirector). Local and visual, works on clients too.</summary>
    public class WeatherCheats : CheatModule
    {
        public override string Title => "Weather";

        /// <summary>Forces the storm to a fixed 0..1 value; the director still smooths toward it.</summary>
        public void ForceStorm(float storm)
        {
            if (!Gate(nameof(ForceStorm), requireServer: false)) return;
            VoidWeatherDirector.StormOverride = Mathf.Clamp01(storm);
            Log($"Storm forced to {VoidWeatherDirector.StormOverride:F2}");
        }

        /// <summary>Storm follows the persecutor's gap to the train again.</summary>
        public void Auto()
        {
            if (!Gate(nameof(Auto), requireServer: false)) return;
            VoidWeatherDirector.StormOverride = float.NaN;
            Log("Storm follows the persecutor");
        }

        public override string Status()
        {
            VoidWeatherDirector director = Object.FindAnyObjectByType<VoidWeatherDirector>();
            if (director == null) return string.Empty;
            float storm = director.GetComponent<PSXWeather>().Storm;
            string mode = float.IsNaN(VoidWeatherDirector.StormOverride) ? "auto" : $"forced {VoidWeatherDirector.StormOverride:F2}";
            string gap = float.IsInfinity(director.Gap) ? "none" : $"{director.Gap:F0}m";
            return $"storm={storm:F2} ({mode}) gap={gap}";
        }

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "storm", "<0..1>", "force the storm intensity", a => { ForceStorm(a.Float(0, 1f)); return null; });
            Command(console, "auto", "storm follows the persecutor's gap to the train", Auto);
        }
    }
}
