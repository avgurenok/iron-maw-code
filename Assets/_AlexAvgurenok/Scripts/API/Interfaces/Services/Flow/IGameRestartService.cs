using Cysharp.Threading.Tasks;
using System;

namespace Avgurenok.API
{
    /// <summary>
    /// Restarts the game without unloading the Game scene. Network, lobby, Persistent and Game stay; the train,
    /// players, items, monster and procedural world (same or new seed) are recreated, and scene singletons are reset
    /// through <see cref="IGameSessionResettable"/>.
    ///
    /// Only the host decides and starts it. Clients receive commands through GameRestartRelay and run their local
    /// part (fade, world rebuild, singleton reset).
    /// </summary>
    public interface IGameRestartService : IService
    {
        /// <summary>true from the restart announcement until the new game's intro starts, on every machine.</summary>
        bool IsRestarting { get; }

        /// <summary>How many in-place restarts happened during this app session.</summary>
        int RestartCount { get; }

        /// <summary>
        /// Fires on EVERY machine during the world rebuild: the world is built for the new seed, the train and players
        /// do not exist yet. Subscribers reset their "game started" style flags.
        /// </summary>
        event Action OnLocalRebuilding;

        /// <summary>
        /// Host only. true = restart completed. false = refused (not host, no Game, already restarting) or aborted
        /// by an error; the reason is logged.
        /// </summary>
        UniTask<bool> RestartAsync(bool newSeed);

        /// <summary>Seed of the game played BEFORE the current one (stored on every in-place restart).</summary>
        bool HasPreviousSeed { get; }
        ulong PreviousSeed { get; }

        /// <summary>Host only. Restart with a specific seed.</summary>
        UniTask<bool> RestartWithSeedAsync(ulong seed);

        /// <summary>Fire-and-forget for consoles and buttons that don't need the result.</summary>
        void Restart(bool newSeed);

        /// <summary>
        /// Dev flag RestartInPlaceOnGameEnd is on: game end restarts in place instead of returning to MainMenu,
        /// and the death flow reports here instead of leaving the session.
        /// </summary>
        bool RestartsInPlaceOnGameEnd { get; }

        /// <summary>
        /// Infinite restart: the game ended and returned to MainMenu, where LobbyFlowCoordinator must start a new one
        /// immediately. Consumed once by LobbyFlowCoordinator. Nothing arms it since the route became endless
        /// (route end was the only game end that left to MainMenu).
        /// </summary>
        void RequestMenuAutoStart();
        bool ConsumeMenuAutoStart();

        /// <summary>
        /// Cheat: full reload through MainMenu. The game is left exactly like a pause-menu leave (network shut down,
        /// Game unloaded), then LobbyFlowCoordinator starts a new game right away. Raises OnMenuRestartRequested,
        /// which PauseMenuFlowCoordinator handles while in Game and LobbyFlowCoordinator while in MainMenu.
        /// </summary>
        void RequestMenuRestart(MenuRestartRequest request);
        event Action<MenuRestartRequest> OnMenuRestartRequested;
        bool TryConsumeMenuRestart(out MenuRestartRequest request);
    }

    public enum MenuRestartMode
    {
        /// <summary>Local NGO host, no Auth/Relay/Lobby (not on WebGL).</summary>
        Offline,
        /// <summary>A real public lobby with only the host in it (needs online boot, not Offline Netcode).</summary>
        EmptyLobby,
    }

    public readonly struct MenuRestartRequest
    {
        public readonly MenuRestartMode Mode;
        public readonly bool HasSeed;
        public readonly ulong Seed;

        public MenuRestartRequest(MenuRestartMode mode, ulong? seed)
        {
            Mode = mode;
            HasSeed = seed.HasValue;
            Seed = seed ?? 0;
        }
    }
}
