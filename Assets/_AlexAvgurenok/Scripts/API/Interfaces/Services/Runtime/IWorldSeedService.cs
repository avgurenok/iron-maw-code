namespace Avgurenok.API
{
    /// <summary>
    /// World seed of the current session. The host creates it when setting up the lobby (in the main menu, before
    /// "start") and stores it in lobby data; clients read it on join. By the time Game loads everyone has the same
    /// seed, so ProceduralWorldDirector builds the same world.
    /// </summary>
    public interface IWorldSeedService : IService
    {
        bool HasSeed { get; }
        ulong Seed { get; }

        /// <summary>Host: a fresh random seed for a new session.</summary>
        ulong CreateNewSeed();

        /// <summary>Client: the seed received from the host.</summary>
        void SetSeed(ulong seed);

        /// <summary>Game started bypassing the lobby (Play directly in Game): the seed is created here.</summary>
        ulong GetOrCreateSeed();

        /// <summary>Cheat: the next CreateNewSeed returns this seed instead of a random one (once).</summary>
        void ForceNextSeed(ulong seed);
    }
}
