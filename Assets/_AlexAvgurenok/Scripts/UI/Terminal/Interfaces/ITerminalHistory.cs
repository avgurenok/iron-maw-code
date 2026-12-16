using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.API
{
    public interface ITerminalHistory
    {
        public RectTransform History { get; }
        public Coroutine Clear();
        public IReadOnlyList<Transform> GetChilds();
    }
}