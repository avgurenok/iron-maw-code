using Avgurenok.API;
using System;
using System.Text;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// "Does voice work" as data rather than a console line. PhotonVoiceBackend sets the status
    /// over the session: AppId configured, Photon Cloud reachable, mic granted by browser/OS.
    /// Each status change logs one report: our defects as LogError, player/network causes as LogWarning, the rest as Log.
    /// </summary>
    public sealed class VoiceChatAvailabilityService : IVoiceChatAvailabilityService, IInitializable, IDisposable
    {
        public event Action<VoiceChatAvailability> OnStatusChanged;

        public bool IsInitialized { get; private set; }

        public VoiceChatAvailability Status { get; private set; } = VoiceChatAvailability.Unknown;

        public bool IsAvailable => Status == VoiceChatAvailability.Available;

        public string PlayerFacingMessage { get; private set; } = string.Empty;

        public string Diagnosis { get; private set; } = string.Empty;

        public void Initialize()
        {
            if (IsInitialized) return;
            IsInitialized = true;
        }

        /// <summary>Called by the backend; repeating the same status is ignored.</summary>
        public void Report(VoiceChatAvailability status, string playerFacingMessage = "", string diagnosis = "")
        {
            if (Status == status && Diagnosis == (diagnosis ?? string.Empty)) return;

            Status = status;
            PlayerFacingMessage = playerFacingMessage ?? string.Empty;
            Diagnosis = diagnosis ?? string.Empty;

            if (IsOurFault(status)) Debug.LogError(BuildReport());
            else if (IsEnvironmentFailure(status)) Debug.LogWarning(BuildReport());
            else Debug.Log(BuildReport());

            OnStatusChanged?.Invoke(status);
        }

        // Build/config defects: errors (Sentry issues).
        private static bool IsOurFault(VoiceChatAvailability status) =>
            status is VoiceChatAvailability.NotConfigured
                or VoiceChatAvailability.NativeLibraryUnavailable;

        // Player denied the mic (browser or macOS privacy) or no network: nothing to fix in code, warnings only.
        private static bool IsEnvironmentFailure(VoiceChatAvailability status) =>
            status is VoiceChatAvailability.MicrophoneUnavailable
                or VoiceChatAvailability.ServiceUnreachable;

        public string BuildReport()
        {
            var builder = new StringBuilder();

            builder.AppendLine(); // Log prefix (time, tag) stays on its own line, the block starts clean.
            builder.AppendLine("┌── VOICE CHAT ────────────────────────────────────────────────");
            builder.AppendLine($"│ status     : {Status}");
            if (!string.IsNullOrEmpty(PlayerFacingMessage))
                builder.AppendLine($"│ player     : {PlayerFacingMessage}");
            if (!string.IsNullOrEmpty(Diagnosis))
                builder.AppendLine($"│ cause      : {Diagnosis}");
            builder.Append("└──────────────────────────────────────────────────────────────");

            return builder.ToString();
        }

        public void Dispose() => OnStatusChanged = null;
    }
}
