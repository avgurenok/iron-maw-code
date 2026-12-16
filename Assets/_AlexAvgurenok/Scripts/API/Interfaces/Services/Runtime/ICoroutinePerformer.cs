using System.Collections;
using UnityEngine;

namespace Avgurenok.API
{
    public interface ICoroutinePerformer : IService
    {
        Coroutine Run(IEnumerator enumerator);
        void Stop(Coroutine coroutine);
        void Stop(IEnumerator enumerator);
    }
}