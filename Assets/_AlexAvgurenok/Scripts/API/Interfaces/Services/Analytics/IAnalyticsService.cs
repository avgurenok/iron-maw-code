namespace Avgurenok.API
{
    /// <summary>
    /// Game events for play statistics. Backend-agnostic: gameplay never talks to a vendor SDK directly.
    /// Calls are safe at any time; they are dropped while the player has reports turned off.
    /// Event ids: colon-separated parts ("Station:Arrive"), letters/digits/underscores only.
    /// </summary>
    public interface IAnalyticsService : IService
    {
        /// <summary>Events are actually sent (consent given and a backend is up).</summary>
        bool IsTracking { get; }

        /// <summary>Tags every following event with the crew size (a GameAnalytics custom dimension, filterable).</summary>
        void SetCrewSize(int players);

        void TrackDesign(string eventId);
        void TrackDesign(string eventId, float value);
        void TrackProgression(AnalyticsProgressionStatus status, string stage, string subStage = null, string detail = null);
        void TrackProgression(AnalyticsProgressionStatus status, int score, string stage, string subStage = null, string detail = null);
        /// <param name="currency">Must be registered in the GameAnalytics settings (letters only).</param>
        void TrackResource(AnalyticsResourceFlow flow, string currency, float amount, string itemType, string itemId);
    }

    /// <summary>Allowed custom dimension values; GameAnalytics drops any value not registered in its settings.</summary>
    public static class AnalyticsDimensions
    {
        [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
        public static readonly string[] CrewSizes = { "Solo", "Duo", "Trio", "Quad" };

        public static string CrewSize(int players) => CrewSizes[System.Math.Clamp(players, 1, CrewSizes.Length) - 1];
    }
}
