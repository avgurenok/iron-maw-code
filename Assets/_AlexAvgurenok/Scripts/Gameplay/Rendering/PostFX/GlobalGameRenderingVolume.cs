using Avgurenok.API;
using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    [RequireComponent(typeof(Volume)),
    DefaultExecutionOrder(-50000)]
    public class GlobalGameRenderingVolume : MonoBehaviour, IRuntimable
    {
        public Volume Volume { get; private set; }
        private Lazy<IRuntimeRegistry> _registry =
            new Lazy<IRuntimeRegistry>(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private void Awake()
        {
            Volume = GetComponent<Volume>();
            _registry.Value.Register(this);
        }

        private void OnDestroy()
        {
            _registry.Value.Unregister(this);
        }
    }
}