using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Server: the Route Advisory board's static sheet (light blue) of the leg out of a station. The real per-leg levers
    /// of RouteDifficultySO (plus the condition's stop time), monsters only as one vague threat word. Moved here from
    /// the cab fax's conditions sheet.
    /// </summary>
    public static class LegAdvisorySheet
    {
        public static PaperContent Build(StationDirector stations, LegConditionSettingsSO settings, int station, float meters, float routeSeconds)
        {
            RouteDifficultySO d = stations != null ? stations.Difficulty : null;
            bool hunted = stations != null && stations.Server_LegHasPersecutor(station);
            float heatLoss = d != null ? d.HeatLoss(station) : 1f;
            int baseF = settings != null ? settings.BaseTemperatureF : -14;
            float perHeatLoss = settings != null ? settings.DegreesFPerHeatLoss : 60f;
            int jitter = settings != null ? settings.TemperatureJitterF : 2;
            int coldest = settings != null ? settings.ColdestF : -58;
            // Stable per station: a reroll recomputes the sheet, the thermometer must not jump with it.
            var rng = new System.Random(station * 7919 + 17);
            int temperature = Mathf.RoundToInt(baseF - (heatLoss - 1f) * perHeatLoss) + rng.Next(-jitter, jitter + 1);

            var content = new PaperContent
            {
                Kind = PaperKind.Advisory,
                Station = (short)station,
                Meters = Mathf.RoundToInt(meters),
                Seconds = Mathf.RoundToInt(routeSeconds),
                TemperatureF = (short)Mathf.Max(coldest, temperature),
                Rear = hunted ? (byte)(1 + rng.Next(0, PaperSheetArt.RearSignalCount - 1)) : (byte)0,
                Seed = station * 104729 + 3,
            };
            if (d == null) return content;

            content.ChillPct = OverBase(heatLoss);
            content.DrainPct = OverBase(d.BoilerDrain(station));
            content.YieldPct = OverBase(d.RiskyLoot(station));
            content.StopSeconds = (short)Mathf.Clamp(Mathf.RoundToInt(stations.StopBudgetFor(station)), 0, short.MaxValue);
            content.SiteExtraMeters = (short)Mathf.Clamp(Mathf.RoundToInt(d.LandmarkExtraDistance(station)), 0, short.MaxValue);

            // Owls strike sooner as the threshold drops, the hunter closes in faster as its ramp grows.
            Vector3 thresholds = settings != null ? settings.ThreatThresholds : new Vector3(1.15f, 1.6f, 2.2f);
            float rampBase = Mathf.Max(0.01f, d.HunterRampStepSpeed(1));
            float pressure = (1f / Mathf.Max(0.1f, d.OwlThreshold(station)))
                             * (d.HunterRampStepSpeed(station) / rampBase)
                             * (1f + 0.15f * d.OwlExtraAttacks(station));
            content.Threat = (byte)(pressure >= thresholds.z ? 3 : pressure >= thresholds.y ? 2 : pressure >= thresholds.x ? 1 : 0);
            return content;
        }

        private static short OverBase(float multiplier) =>
            (short)Mathf.Clamp(Mathf.RoundToInt((multiplier - 1f) * 100f), short.MinValue, short.MaxValue);
    }
}
