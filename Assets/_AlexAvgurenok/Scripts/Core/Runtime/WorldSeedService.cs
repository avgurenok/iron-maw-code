using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Core
{
    internal sealed class WorldSeedService : IWorldSeedService
    {
        public bool HasSeed { get; private set; }
        public ulong Seed { get; private set; }

        private ulong? _forcedNextSeed;

        public ulong CreateNewSeed()
        {
            SetSeed(_forcedNextSeed ?? SeedGenerator.GenerateRandomSeed());
            _forcedNextSeed = null;
            return Seed;
        }

        public void ForceNextSeed(ulong seed) => _forcedNextSeed = seed;

        public void SetSeed(ulong seed)
        {
            Seed = seed;
            HasSeed = true;
            Debug.Log($"[{nameof(WorldSeedService)}] 🌱 World seed: {SeedGenerator.Format(seed)}");
        }

        public ulong GetOrCreateSeed() => HasSeed ? Seed : CreateNewSeed();
    }
}
