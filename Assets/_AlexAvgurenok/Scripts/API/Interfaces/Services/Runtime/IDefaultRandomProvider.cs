using System;
using System.Collections.Generic;
using System.Text;

namespace Avgurenok.API
{
    public interface IDefaultRandomProvider : IService
    {
        int Range(int minInclusive, int maxExclusive);
        float Range(float minInclusive, float maxInclusive);
        bool NextBool();
        /// <summary>
        ///[0,1)
        /// </summary>
        float NextFloat();
        void Shuffle<T>(IList<T> list);
    }
}
