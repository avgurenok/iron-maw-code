using Avgurenok.API;
using System;
using System.Collections;
using UnityEngine;

namespace Avgurenok.Core
{
    public class CoroutinePerformer : MonoBehaviour, ICoroutinePerformer
    {

        public Coroutine Run(IEnumerator enumerator) => StartCoroutine(enumerator);

        public void Stop(Coroutine coroutine) => StopCoroutine(coroutine);

        public void Stop(IEnumerator enumerator) => StopCoroutine(enumerator);


    }
}