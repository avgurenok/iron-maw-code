namespace Avgurenok.API
{
    /// <summary>
    /// Scene singleton whose state survives an in-place game restart (Game is not unloaded, see IGameRestartService)
    /// and so must reset its caches, timers, lists and counters itself; train/player objects are recreated from prefabs.
    /// Called on EVERY machine (host and clients) after the world is rebuilt for the new seed and BEFORE the new
    /// train and players spawn. Local reset only, no networking. Found via FindObjectsByType; no registration needed.
    /// </summary>
    public interface IGameSessionResettable
    {
        void ResetForNewGame();
    }
}
