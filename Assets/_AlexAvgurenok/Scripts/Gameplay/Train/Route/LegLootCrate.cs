using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Scenery crate of an authored loot entry (LegLootEntry.InCrate), placed by RailroadGenerator with the leg on every
    /// machine. LegLootSpawner (server) finds it by leg and entry and drops the real items into it.
    /// </summary>
    [RequireComponent(typeof(ShopCoalBox))]
    public class LegLootCrate : MonoBehaviour, IRuntimable
    {
        [SerializeField] private int _leg;
        [SerializeField] private int _entry;

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private ShopCoalBox _box;

        public int Leg => _leg;
        public int Entry => _entry;
        public ShopCoalBox Box => _box != null ? _box : _box = GetComponent<ShopCoalBox>();

        public void Bind(int leg, int entry)
        {
            _leg = leg;
            _entry = entry;
        }

        private void OnEnable()
        {
            if (Application.isPlaying) _registry.Value.Register(this);
        }

        private void OnDisable()
        {
            if (Application.isPlaying && ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
        }
    }
}
