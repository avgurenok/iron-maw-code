using System;
using System.Collections.Generic;

namespace Avgurenok.API
{
    public sealed class DeterministicRNG
    {
        // xoroshiro128+ state
        private ulong _s0;
        private ulong _s1;

        // Create from ulong seed (use SplitMix64 to initialize state)
        public DeterministicRNG(ulong seed)
        {
            var sm = new SplitMix64(seed);
            _s0 = sm.Next();
            _s1 = sm.Next();
            // avoid all-zero state (xoroshiro requirement)
            if (_s0 == 0 && _s1 == 0)
            {
                _s0 = 0x9E3779B97F4A7C15UL;
                _s1 = 0xBF58476D1CE4E5B9UL;
            }
        }

        /// <summary>
        /// Child stream that depends ONLY on (current state, salt). Advances the parent's state;
        /// use <see cref="Derive"/> for order-independent derivation.
        /// </summary>
        public DeterministicRNG Fork(ulong salt) => new(Mix(NextULong() ^ Mix(salt)));

        public DeterministicRNG Fork(string name) => Fork(Hash(name));

        /// <summary>
        /// Order-independent seed: (seed, salt) -> new seed, stateless.
        /// Host and clients get the same result regardless of the order systems request streams.
        /// </summary>
        public static ulong Derive(ulong seed, ulong salt) => Mix(seed ^ Mix(salt + 0x9E3779B97F4A7C15UL));

        public static ulong Derive(ulong seed, string name) => Derive(seed, Hash(name));

        /// <summary>FNV-1a 64 over UTF-16 code units; stable across platforms, unlike string.GetHashCode.</summary>
        public static ulong Hash(string name)
        {
            unchecked
            {
                ulong hash = 1469598103934665603UL;
                foreach (char ch in name)
                {
                    hash ^= ch;
                    hash *= 1099511628211UL;
                }
                return hash;
            }
        }

        private static ulong Mix(ulong z) => new SplitMix64(z).Next();

        // Core xoroshiro128+ next (returns 64-bit)
        public ulong NextULong()
        {
            ulong s0 = _s0;
            ulong s1 = _s1;
            ulong result = s0 + s1;

            s1 ^= s0;
            _s0 = Rotl(s0, 55) ^ s1 ^ (s1 << 14); // a, b
            _s1 = Rotl(s1, 36); // c

            return result;
        }

        // Returns uint (0..uint.MaxValue)
        public uint Nextuint()
        {
            return (uint)(NextULong() >> 32);
        }

        // Returns double in [0,1)
        public double NextDouble()
        {
            // use 53 bits precision
            const double inv = 1.0 / (1UL << 53);
            ulong v = NextULong() >> 11; // keep top 53 bits
            return v * inv;
        }

        // Returns float in [0,1)
        public float NextFloat()
        {
            return (float)NextDouble();
        }

        // Int range [minInclusive, maxExclusive)
        public int Range(int minInclusive, int maxExclusive)
        {
            if (minInclusive >= maxExclusive) throw new ArgumentException("min >= max");
            uint diff = (uint)(maxExclusive - minInclusive);
            // unbiased 32-bit rejection sampling
            uint x;
            uint threshold = (uint)((uint.MaxValue - diff + 1) % diff);
            do
            {
                x = Nextuint();
            } while (x < threshold);
            return (int)(minInclusive + (x % diff));
        }

        // Float range [min, max)
        public float Range(float min, float max)
        {
            return min + NextFloat() * (max - min);
        }

        public bool NextBool()
        {
            return (Nextuint() & 1u) != 0;
        }

        // shuffle in-place
        public void Shuffle<T>(IList<T> list)
        {
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = Range(0, i + 1);
                (list[i], list[j]) = (list[j], list[i]);
            }
        }

        // helper
        private static ulong Rotl(ulong x, int k) => (x << k) | (x >> (64 - k));
    }

    // SplitMix64 for seeding and for Fork stable mixing
    internal sealed class SplitMix64
    {
        private ulong _state;
        public SplitMix64(ulong seed) { _state = seed; }
        public ulong Next()
        {
            ulong z = (_state += 0x9E3779B97F4A7C15UL);
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }
}