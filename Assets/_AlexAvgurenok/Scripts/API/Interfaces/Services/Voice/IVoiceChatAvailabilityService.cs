namespace Avgurenok.API
{
    /// <summary>
    /// Answers one question: does voice chat work on this machine at all.
    ///
    /// A separate service because voice engines fail quietly (a missing native lib, a browser mic denial): they log
    /// an error and keep running, so the game looks fine with a dead mic. For a co-op game the verdict must be data,
    /// not a console line.
    ///
    /// Deliberately free of voice-engine types: the API assembly is the bottom layer. The implementation lives in Core/Netcode.
    /// </summary>
    public interface IVoiceChatAvailabilityService : IService
    {
        /// <summary>
        /// Status is live: voice connects/drops with the session and the browser may deny the mic.
        /// Fires only on an actual Status change.
        /// </summary>
        event System.Action<VoiceChatAvailability> OnStatusChanged;

        VoiceChatAvailability Status { get; }

        bool IsAvailable { get; }

        /// <summary>Short player-facing sentence, no technical detail; empty when everything works. Fits the voice mixer UI.</summary>
        string PlayerFacingMessage { get; }

        /// <summary>Details for the log and support: what exactly failed to load and why. Empty when everything works.</summary>
        string Diagnosis { get; }

        /// <summary>Human-readable report, logged on every status change.</summary>
        string BuildReport();
    }
}
