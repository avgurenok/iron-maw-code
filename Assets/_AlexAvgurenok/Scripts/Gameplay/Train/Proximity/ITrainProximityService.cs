using Avgurenok.API;
using System;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Server-authoritative source of truth for how far each player is from the train. Gameplay systems
    /// (hunter spawn, analytics, distance debuffs) subscribe here instead of reading PlayerTrainProximity's
    /// NetworkVariables, so they don't depend on replication.
    ///
    /// IRuntimable rather than a persistent IService: it only exists during a game session, so resolve it
    /// through IRuntimeRegistry.TryGetFirst/Subscribe like TrainAuthority.
    /// </summary>
    public interface ITrainProximityService : IRuntimable
    {
        /// <summary>
        /// Server: a player has stayed in tierIndex or worse for at least the threshold. Main hook for the
        /// monster spawn. Args: lobbyPlayerId, tierIndex, secondsInCurrentTierOrWorse.
        /// </summary>
        event Action<string, int, float> OnPlayerSustainedTier;

        /// <summary>Server: any tier change in either direction. Args: lobbyPlayerId, previousTier, newTier.</summary>
        event Action<string, int, int> OnPlayerTierChanged;

        /// <summary>Player's current distance from the train in meters; 0 if not found.</summary>
        float GetDistance(string lobbyPlayerId);

        /// <summary>Player's current tier (0 = Safe); 0 if not found.</summary>
        int GetTier(string lobbyPlayerId);

        /// <summary>Active tier config, for UI/debug that needs thresholds or names.</summary>
        TrainProximityConfig Config { get; }
    }
}