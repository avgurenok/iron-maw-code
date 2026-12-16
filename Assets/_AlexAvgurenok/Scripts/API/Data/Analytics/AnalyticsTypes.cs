namespace Avgurenok.API
{
    /// <summary>The player's answer to the reports notice. Stored as int: append only, never renumber.</summary>
    public enum AnalyticsConsent
    {
        Unknown = 0,
        Granted = 1,
        Denied = 2,
    }

    public enum AnalyticsProgressionStatus
    {
        Start = 0,
        Complete = 1,
        Fail = 2,
    }

    public enum AnalyticsResourceFlow
    {
        /// <summary>The player gained the resource.</summary>
        Source = 0,
        /// <summary>The player spent or lost the resource.</summary>
        Sink = 1,
    }
}
