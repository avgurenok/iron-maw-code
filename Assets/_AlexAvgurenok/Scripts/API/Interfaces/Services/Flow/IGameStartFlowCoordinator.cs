namespace Avgurenok.API
{
    /// <summary>
    /// Public surface of GameStartFlowCoordinator. Deliberately hides spawn details (PlayerSpawnManager,
    /// LoadingScreen, etc.) and only exposes the transient-state reset between Game entries.
    /// </summary>
    public interface IGameStartFlowCoordinator
    {
        /// <summary>
        /// Resets the cached Game-entry race-condition state. Call explicitly when returning to MainMenu, next to
        /// INetworkSceneTransitioner.ResetTransitionState (see PauseMenuFlowCoordinator).
        /// </summary>
        void ResetForNewSession();
    }
}