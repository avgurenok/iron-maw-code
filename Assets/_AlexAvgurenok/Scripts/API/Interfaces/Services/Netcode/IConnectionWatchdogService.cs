using System;

namespace Avgurenok.API
{
    public interface IConnectionWatchdogService : IService
    {
        SessionEndReason? PendingSessionEndReason { get; }
        bool TryConsumePendingSessionEnd(out SessionEndReason reason);
        event Action<SessionEndReason> OnForcedSessionEnd;

        /// <summary>A forced end that took us out of the Game; MainMenu shows its reason once.</summary>
        void RememberMenuNotice(SessionEndReason reason);
        bool TryTakeMenuNotice(out SessionEndReason reason, out bool wasHost);

        /// <summary>
        /// The Lobby dropped us (kick or deletion) during a run while Netcode stayed up: the run went on, but the
        /// crew listing is gone. Consumed when MainMenu comes back.
        /// </summary>
        bool TryTakeLobbyLostDuringRun(out SessionEndReason reason);
    }
}