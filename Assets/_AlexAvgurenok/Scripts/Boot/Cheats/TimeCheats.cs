using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>
    /// Time scale override on top of the DevLaunchSettingsSO slider (GameClock). Local like the slider:
    /// the host speeds up the simulation, clients should set the same scale.
    /// </summary>
    public class TimeCheats : CheatModule
    {
        public override string Title => "Time";

        /// <summary>0 means no override (the asset value is used).</summary>
        public float Scale
        {
            get => GameClock.CheatScaleOverride;
            set
            {
                if (!Gate(nameof(Scale), requireServer: false)) return;
                GameClock.CheatScaleOverride = Mathf.Clamp(value, 0f, 32f);
                Log(value > 0f ? $"time ×{GameClock.CheatScaleOverride:0.##}" : "time scale back to the dev asset");
            }
        }

        public override string Status() => $"scale={GameClock.Scale:0.##} override={(Scale > 0f ? Scale.ToString("0.##") : "none")}";

        public override void RegisterCommands(CheatConsole console)
        {
            // Registered without a prefix: "time 4" is shorter than "time.scale 4".
            console.Add("time", "<scale|reset>", "time scale (0.05..32); reset = back to the dev asset", a =>
            {
                string arg = a.String(0);
                Scale = arg.ToLowerInvariant() == "reset" ? 0f : Mathf.Max(0.05f, a.Float(0));
                return Status();
            });
        }
    }
}
