namespace Avgurenok.API
{
    /// <summary>
    /// Voice chat health, determined ONCE at startup by actually bringing up the voice engine.
    /// Exists so voice failures are surfaced to the player instead of the mic silently not working.
    /// </summary>
    public enum VoiceChatAvailability
    {
        /// <summary>Not checked yet.</summary>
        Unknown = 0,

        /// <summary>Voice engine is connected to the session room and the mic is recording.</summary>
        Available = 1,

        /// <summary>
        /// opus.dll (or another native plugin) failed to load. On Windows this almost always means the
        /// Visual C++ Runtime is missing; see BuildResources/VCRuntime/README.md.
        /// </summary>
        NativeLibraryUnavailable = 2,

        /// <summary>
        /// Voice engine is not configured: Photon has no Voice AppId. Only a developer can fix this.
        /// </summary>
        NotConfigured = 3,

        /// <summary>
        /// Microphone unavailable: access denied, no device, or (web) the page is not HTTPS or is an
        /// iframe without allow="microphone". Other players can still be heard.
        /// </summary>
        MicrophoneUnavailable = 4,

        /// <summary>
        /// Voice server (Photon Cloud) is not responding: network, firewall/VPN or region. The service
        /// retries on its own; the game keeps running without voice.
        /// </summary>
        ServiceUnreachable = 5,
    }
}
