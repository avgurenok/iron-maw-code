namespace Avgurenok.API
{
    /// <summary>
    /// Hands out deterministic streams from one master seed. Each stream is derived purely from
    /// (seed, name[, id]) with no shared state, so request order does not matter and host and
    /// clients generate identically from a single ulong.
    /// </summary>
    public sealed class RNGManager
    {
        public RNGManager(ulong masterSeed) => MasterSeed = masterSeed;

        public ulong MasterSeed { get; }

        /// <summary>Fresh stream for a subsystem ("Railroad", "Props", ...). Each call starts from the beginning.</summary>
        public DeterministicRNG GetStream(string name)
            => new(DeterministicRNG.Derive(MasterSeed, name));

        /// <summary>Stream for a specific object within a subsystem (tile i, POI k).</summary>
        public DeterministicRNG CreateForObject(string streamName, ulong localId)
            => new(DeterministicRNG.Derive(DeterministicRNG.Derive(MasterSeed, streamName), localId));
    }
}
