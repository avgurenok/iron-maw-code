using Avgurenok.API;
using System;
using System.Collections.Generic;

namespace Avgurenok.API
{
    public class DeterministicRandomProvider : IDefaultRandomProvider
    {
        private readonly DeterministicRNG _rng;
        public DeterministicRandomProvider(DeterministicRNG rng) => _rng = rng;
        public int Range(int a, int b) => _rng.Range(a, b);
        public float Range(float a, float b) => _rng.Range(a, b);
        public bool NextBool() => _rng.NextBool();
        public float NextFloat() => _rng.NextFloat();
        public void Shuffle<T>(IList<T> list) => _rng.Shuffle(list);
    }
}