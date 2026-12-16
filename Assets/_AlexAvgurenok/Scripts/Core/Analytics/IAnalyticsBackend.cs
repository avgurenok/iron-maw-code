using Avgurenok.API;

namespace Avgurenok.Core
{
    /// <summary>A service that sends data off the device; the consent switch turns each one fully on or off.</summary>
    internal interface IAnalyticsBackend
    {
        string Name { get; }
        bool IsRunning { get; }
        /// <param name="enabled">False must stop all traffic; true must restore it without a restart.</param>
        void SetEnabled(bool enabled);
    }

    /// <summary>A backend that takes game events (IAnalyticsService fans out to every sink).</summary>
    internal interface IAnalyticsEventSink : IAnalyticsBackend
    {
        void SetCrewDimension(string value);
        void Design(string eventId, float? value);
        void Progression(AnalyticsProgressionStatus status, int? score, string stage, string subStage, string detail);
        void Resource(AnalyticsResourceFlow flow, string currency, float amount, string itemType, string itemId);
    }
}
