using System;
using System.Collections.Generic;

namespace Avgurenok.API
{
    public class UnityRandomProvider : IDefaultRandomProvider
    {
        public int Range(int minInclusive, int maxExclusive) => UnityEngine.Random.Range(minInclusive, maxExclusive);
        public float Range(float minInclusive, float maxInclusive) => UnityEngine.Random.Range(minInclusive, maxInclusive);
        public bool NextBool() => UnityEngine.Random.value > 0.5f;
        public float NextFloat() => UnityEngine.Random.value;
        public void Shuffle<T>(IList<T> list)
        {
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = UnityEngine.Random.Range(0, i + 1);
                (list[i], list[j]) = (list[j], list[i]);
            }
        }
    }
}