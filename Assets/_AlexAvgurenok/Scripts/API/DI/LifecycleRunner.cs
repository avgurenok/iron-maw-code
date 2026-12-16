using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.API
{
    public sealed class LifecycleRunner : MonoBehaviour
    {
        private readonly List<ILifeCycler> listeners = new();

        public void Register(ILifeCycler listener)
        {
            if (!listeners.Contains(listener)) listeners.Add(listener);
            if (!listener.IsInitialized) listener.Initialize(); 
        }
        public void Unregister(ILifeCycler l) => listeners.Remove(l);

        private void OnEnable() { foreach (var l in listeners) l.OnEnable(); }
        private void Start() { foreach (var l in listeners) l.Start(); }
        private void Update() { float dt = Time.deltaTime; foreach (var l in listeners) l.Update(dt); }
        private void OnDisable() { foreach (var l in listeners) l.OnDisable(); }
        private void OnDestroy() { foreach (var l in listeners) l.Dispose(); listeners.Clear(); }
    }
}