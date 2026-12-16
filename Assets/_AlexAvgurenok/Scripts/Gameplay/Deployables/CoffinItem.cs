using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Carried coffin: a Carrier good installed on a train car only (DeployableItem + MountPlacementRules._trainOnly).
    /// Carries the CoffinMount charge across dismantle/reinstall, so a spent coffin can't be recharged by moving it.
    /// </summary>
    public class CoffinItem : DeployableItem
    {
        private readonly NetworkVariable<int> _usedAtStation = new(
            CoffinMount.NeverUsed, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private int _pendingUsedAtStation = CoffinMount.NeverUsed;

        /// <summary>Server, before Spawn (dismantle).</summary>
        public void Server_SetUsedAtStation(int station) => _pendingUsedAtStation = station;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            if (IsServer && _pendingUsedAtStation != CoffinMount.NeverUsed) _usedAtStation.Value = _pendingUsedAtStation;
        }

        protected override void Server_ConfigureMount(NetworkObject mount)
        {
            if (mount.TryGetComponent(out CoffinMount coffin)) coffin.Server_SetUsedAtStation(_usedAtStation.Value);
            else Debug.LogError($"[{nameof(CoffinItem)}] {mount.name} has no {nameof(CoffinMount)}.", this);
        }
    }
}
